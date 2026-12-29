using System.IO;
using System.Runtime.CompilerServices;

namespace ModSwitcher2;

/// <summary>
/// Mods of different packs that write the same game file (no UI, reads files only: call it off the UI thread, except
/// <see cref="Takes"/>, which compares names). A recipe always starts from the original file, so two such mods never
/// merge: the last one applied has the file. This class answers:
///  - Takes: which files does a preset take away from another mod that is on (the warning before an Apply);
///  - Read: which preset of a mod is on, when a file of it may belong to another mod now;
///  - ForOff: how is a mod turned off without taking away a file another mod uses now, or one that somebody changed after us;
///  - Changed: is a game file somebody else's (not the original, not what a mod of ours or the app wrote).
/// Mods of ONE pack are never compared: the pack's author wrote them to fit. Mods with no pack are not compared either.
/// </summary>
public sealed class PackClash
{
    const string SizeTable = @"exec\dc\pc_le\gbl_wadsizetable.dcb";   // a "slot" step also writes it (Apply.cs SlotSet)

    readonly List<ModGroup> _groups;
    readonly Func<string, ModMatcher> _matcher;

    /// <param name="matcher">The matcher of one data root (ModGroup.Root). It is called from worker threads.</param>
    public PackClash(IEnumerable<ModGroup> groups, Func<string, ModMatcher> matcher)
    {
        _groups = groups.ToList();
        _matcher = matcher;
    }

    /// <summary>Every installed pack, read from the disk without changing it (the command line; the window has its own list).</summary>
    public static PackClash Installed(string game)
    {
        var groups = new List<ModGroup>();
        foreach (var (root, info) in FileOwners.PacksReadOnly())
        {
            try { groups.AddRange(GroupsOf(root, info.Id)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or PackError or UnauthorizedAccessException) { }   // a broken pack owns nothing
        }
        var matchers = groups.Select(g => g.Root).Distinct().ToDictionary(r => r, r => new ModMatcher(game, r));
        return new PackClash(groups, r => matchers.TryGetValue(r, out var m) ? m : new ModMatcher(game, r));
    }

    /// <summary>The groups of one installed pack folder, with their root and pack id set.</summary>
    public static List<ModGroup> GroupsOf(string root, string packId)
    {
        var list = PackManifest.FromFolder(root, PackManifest.AppVersion).Catalog.Groups;
        foreach (var g in list) { g.Root = root; g.PackId = packId; }
        return list;
    }

    // ---------- names only ----------

    sealed record FileSets(HashSet<string> Touched, HashSet<string> Modded, HashSet<string> Whole);
    static readonly ConditionalWeakTable<ModPreset, FileSets> _sets = new();

    /// <summary>The game files of a preset (lower case): all it writes or removes, those it can leave changed, and those
    /// named by a step itself (not only through a memory slot).</summary>
    static FileSets SetsOf(ModPreset p) => _sets.GetValue(p, static p =>
    {
        var r = new FileSets(new(), new(), new());
        foreach (var s in p.Steps)
        {
            var files = new List<string>();
            if (s[0] == "waistpatch") files.AddRange(WaistPatch.GameFiles.Select(f => f.ToLowerInvariant()));
            else if (OtherLoader.StepDest(s) is { } dest) files.Add(dest);
            r.Whole.UnionWith(files);
            if (s[0] == "slot") files.Add(SizeTable);
            r.Touched.UnionWith(files);
            if (LeavesChanged(s)) r.Modded.UnionWith(files);
        }
        return r;
    });

    static bool LeavesChanged(string[] s) => s[0] switch
    {
        "put" or "putrestart" or "recipe" or "reciperestart" or "recipe2018" => true,
        "slot" => s[^1] != "orig",
        "kingvo" or "waistpatch" => s[^1] == "on",
        _ => false,   // restore, rm
    };

    static bool OtherPack(ModGroup a, ModGroup b) => a.PackId.Length > 0 && b.PackId.Length > 0 && a.PackId != b.PackId;

    /// <summary>The files the picked preset writes, removes or puts back that the other one needs changed. Empty = the other
    /// mod goes on working. Not the same both ways: a mod that only wants a file to be the original loses nothing.</summary>
    public static List<string> Takes(ModPreset picked, ModPreset other)
    {
        FileSets x = SetsOf(picked), y = SetsOf(other);
        var files = x.Touched.Intersect(y.Modded).ToHashSet();
        // two memory slots only change their own entries of the size table
        if (!x.Whole.Contains(SizeTable) && !y.Whole.Contains(SizeTable)) files.Remove(SizeTable);
        return files.OrderBy(f => f, StringComparer.Ordinal).ToList();
    }

    /// <summary>The mods of other packs that write or remove a file this mod does too: their cards can change with it.</summary>
    public List<ModGroup> Sharers(ModGroup g)
    {
        var mine = g.Presets.SelectMany(p => SetsOf(p).Touched).ToHashSet();
        return _groups.Where(h => OtherPack(g, h) && h.Presets.Any(p => SetsOf(p).Touched.Overlaps(mine))).ToList();
    }

    // ---------- the disk ----------

    /// <summary>Index = the preset that is on (-1 = custom). Others = names of the mods that have a file of this one now.</summary>
    public sealed record State(int Index, List<string> Others);

    /// <summary>
    /// As ModMatcher.Check, and (2.0.13 said "Custom" for both):
    ///  - a mod whose files are all off, except those another mod has now, reads as off: the player never used it;
    ///  - a mod that has all the files it changes reads as on, when another mod only has files this one wants to be the original.
    /// </summary>
    public State Read(ModGroup g)
    {
        var m = _matcher(g.Root);
        int now = m.Check(g);
        if (now >= 0 || m.Check(g, true) >= 0) return new(now, new());   // the second: its files are in, only the script loader is out
        for (int i = 0; i < g.Presets.Count; i++)
        {
            var p = g.Presets[i];
            if (i == g.Vanilla || SetsOf(p).Modded.Count == 0) continue;
            var stock = Kept(g, p, m, onlyStock: true);
            if (stock.Count > 0 && Matches(m, Without(p, stock))) return new(i, Names(stock));
        }
        var off = g.Presets[g.Vanilla];
        var kept = Kept(g, off, m);
        // files of somebody else are in the places of this mod: they are not ours, so the mod itself is off
        var theirs = off.Steps.Where(s => PutsBack(s) && !IsKept(s, kept) && !Holds(m, s) && Sure(() => Changed(g, OtherLoader.StepDest(s)!))).Select(s => OtherLoader.StepDest(s)!).ToHashSet();
        return kept.Count + theirs.Count == 0 ? new(-1, new()) : new(Matches(m, Without(off, kept, theirs)) ? g.Vanilla : -1, Names(kept));
    }

    /// <summary>A look at the state never fails: a file that another program holds is not known, so nothing is said about it.</summary>
    static bool Sure(Func<bool> look)
    {
        try { return look(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>A file that is damaged (cut off, not packed as the game packs) is simply not the one asked for. One that is held by another
    /// program is an error: nobody knows whose it is.</summary>
    static bool Whole(Func<bool> look)
    {
        try { return look(); }
        catch (Exception ex) when (ex is EndOfStreamException || ex is not (IOException or UnauthorizedAccessException or OutOfMemoryException)) { return false; }
    }

    static bool PutsBack(string[] s) => s[0] is "restore" or "restorerestart" or "rm";

    static bool Matches(ModMatcher m, ModPreset p)
    {
        try { return m.Matches(p); }
        catch (Exception) { return false; }   // a file that cannot be read: not active, as in Check
    }

    /// <summary>The steps that turn a mod off now: its "off" preset without the files another mod has. Log = one line per file left alone.</summary>
    /// <param name="packGoes">The pack is updated or removed: also a file both mods want with the same bytes stays.</param>
    /// <returns>Left = one sentence for the player per file that stays although no mod of ours has it.</returns>
    public (ModPreset Preset, List<string> Log, List<string> Left) ForOff(ModGroup g, bool packGoes)
    {
        var m = _matcher(g.Root);
        var off = g.Presets[g.Vanilla];
        foreach (var s in off.Steps) if (OtherLoader.StepDest(s) is { } f) m.Forget(f);   // a file copied over ours can have its size and time
        var kept = Kept(g, off, m);
        // the player turns off a mod whose files are all the other mod's too (the same bytes): leaving them would do nothing
        if (kept.Count > 0 && !packGoes && m.Check(g, true) is var now && now >= 0 && now != g.Vanilla
            && off.Steps.All(s => IsKept(s, kept) || Holds(m, s))) kept.Clear();
        // what we did not put in is not taken out, and a saved original that is not one never goes into the game
        var (stay, left) = (new HashSet<string>(), new List<string>());
        foreach (var s in off.Steps)
        {
            if (!PutsBack(s) || IsKept(s, kept) || Holds(m, s)) continue;
            var file = OtherLoader.StepDest(s)!;
            var why = Changed(g, file) ? LeftAlone(file) : s[0] != "rm" && !HasOriginal(g, file) ? NoOriginal(file) : null;
            if (why == null || !stay.Add(file)) continue;
            left.Add(why);
        }
        return kept.Count + stay.Count == 0 ? (off, new(), left)
            : (Without(off, kept, stay), kept.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"left alone: {k.Key} (\"{k.Value.Name}\" uses it now)").ToList(), left);
    }

    /// <summary>One sentence for the player: the file, that it stays, and what he can do.</summary>
    public static string LeftAlone(string file) => $"{Path.GetFileName(file)} was changed by something else after us, so it stays as it is. "
        + (file.StartsWith(@"exec\", StringComparison.Ordinal) ? "To get the game's own file back: Steam, check the game files." : "It is in the game's mod folder.");
    static string NoOriginal(string file) => $"{Path.GetFileName(file)} stays as it is: our copy of the original is missing or damaged. Steam can repair it: check the game files.";

    /// <summary>Our saved original is there and is the game's own file (as far as the app knows that file).</summary>
    bool HasOriginal(ModGroup g, string file)
    {
        var saved = Path.Combine(DataRoot.BackupDir(g.Root), file);
        return File.Exists(saved) && (!DataRoot.IsRelease(g.Root) || Whole(() => _matcher(g.Root).IsGameOriginal(file, saved) != false));
    }

    /// <summary>True when this game file belongs to somebody else: it is there, it is not the game's original, no mod of ours makes these
    /// bytes, and the app did not write them. Only in a release (the development tree has other rules). Reads the file.</summary>
    public bool Changed(ModGroup g, string file)
    {
        var m = _matcher(g.Root);
        var game = m.GameRoot;
        var path = Path.Combine(game, file);
        if (!DataRoot.IsRelease(g.Root) || !File.Exists(path)) return false;
        if (file.StartsWith(@"exec\", StringComparison.OrdinalIgnoreCase))
        {
            var saved = Path.Combine(DataRoot.BackupDir(g.Root), file);
            if (File.Exists(saved) && m.SameFile(saved, path) || Whole(() => m.IsGameOriginal(file) == true)) return false;
        }
        if (Wrote.Is(game, file)) return false;
        var all = _groups.Contains(g) ? _groups : _groups.Append(g).ToList();
        return !all.Any(h => MadeBy(h, file, _matcher(h.Root))) && !InPlace(all, g, file, path);
    }

    static bool MadeBy(ModGroup g, string file, ModMatcher m)
    {
        if (file == OtherLoader.Norm(WaistPatch.Wad))
            foreach (var s in g.Presets.SelectMany(p => p.Steps).Where(s => s[0] == "waistpatch"))
                try { if (m.WaistMakes(s[1])) return true; }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }   // its patch is gone, or the wad is damaged: it did not make this one
        foreach (var s in g.Presets.SelectMany(p => p.Steps).Where(s => OtherLoader.StepDest(s) == file))
            try
            {
                if (s[0] is "recipe" or "reciperestart" or "recipe2018" ? m.RecipeMatches(s[1], s[2]) : s[0] is "put" or "putrestart" && m.Holds(s)) return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }   // a source that is gone, or a damaged file: nobody made it
        return false;
    }

    /// <summary>A memory slot or a voice switch changes a few bytes of a wad in its place: the original with only those changed is ours
    /// (an older version of the app wrote it, so it is not in the book).</summary>
    static bool InPlace(List<ModGroup> all, ModGroup g, string file, string path)
    {
        var saved = Path.Combine(DataRoot.BackupDir(g.Root), file);
        bool slots = all.SelectMany(h => h.Presets).SelectMany(p => p.Steps).Any(s => s[0] == "slot");
        if (file == SizeTable && File.Exists(saved) && slots)   // each slot is one number in it: the same length is all an older version left to see
            return Whole(() => GowrTools.Lz4Read(path).Length == GowrTools.Lz4Read(saved).Length);
        if (!File.Exists(saved) || !all.SelectMany(h => h.Presets).SelectMany(p => p.Steps).Any(s => s[0] is "slot" or "kingvo" && OtherLoader.StepDest(s) == file)) return false;
        try
        {
            byte[] now = GowrTools.Lz4Read(path), was = GowrTools.Lz4Read(saved);
            if (now.Length != was.Length) return false;
            GowrTools.SetWadHeap(now, GowrTools.GetU32(now, 12), GowrTools.GetU32(was, 12));
            GowrTools.KingVoiceSet(now, false);
            GowrTools.KingVoiceSet(was, false);
            return now.AsSpan().SequenceEqual(was);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }   // not a wad we can read: not ours
    }

    /// <summary>Every game file these mods can change (lower case).</summary>
    public HashSet<string> AllFiles() => _groups.SelectMany(g => g.Presets).SelectMany(p => SetsOf(p).Touched).ToHashSet();

    /// <summary>Every path below mod\ that a step of these mods names.</summary>
    public IEnumerable<string> ModFiles() => _groups.SelectMany(g => g.Presets).SelectMany(p => SetsOf(p).Touched).Where(f => f.StartsWith(@"mod\", StringComparison.Ordinal)).Distinct();

    /// <summary>The game files our saved originals belong to that somebody else changed after us (the full reset asks about them).</summary>
    public List<string> ChangedOriginals()
    {
        var res = new List<string>();
        foreach (var g in _groups.Where(g => DataRoot.IsRelease(g.Root)).GroupBy(g => DataRoot.BackupDir(g.Root)).Select(x => x.First()))
        {
            var dir = DataRoot.BackupDir(g.Root);
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".sbgtmp", StringComparison.Ordinal)))
            {
                var rel = OtherLoader.Norm(Path.GetRelativePath(dir, f));
                _matcher(g.Root).Forget(rel);
                if (Sure(() => Changed(g, rel) && HasOriginal(g, rel))) res.Add(rel);
            }
        }
        return res.Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    /// <summary>After an Apply: every pack's matcher forgets the files of this preset. Each pack root has its own cache (path, size,
    /// time), and a copied file keeps its time: two packs' files of one size and time looked the same to the other matcher.</summary>
    public void Forget(ModPreset p)
    {
        foreach (var m in _groups.Select(g => g.Root).Distinct().Select(_matcher))
            foreach (var f in SetsOf(p).Touched) m.Forget(f);
    }

    /// <summary>The files of this preset that would change now but belong to another mod; onlyStock = only those it puts back or removes.</summary>
    Dictionary<string, ModGroup> Kept(ModGroup g, ModPreset p, ModMatcher m, bool onlyStock = false)
    {
        var kept = new Dictionary<string, ModGroup>();
        foreach (var s in p.Steps)
            if (!(onlyStock && LeavesChanged(s)) && OtherLoader.StepDest(s) is { } file && !kept.ContainsKey(file) && !Holds(m, s) && Owner(g, file, m) is { } owner)
                kept[file] = owner;
        return kept;
    }

    /// <summary>The mod of another pack that has this file now: a mod that is on and changes it; else (a mod that is only
    /// half in) one whose step made exactly these bytes, when no step of the mod itself makes them.</summary>
    ModGroup? Owner(ModGroup g, string file, ModMatcher m)
    {
        var others = _groups.Where(h => OtherPack(g, h) && h.Presets.Any(p => SetsOf(p).Modded.Contains(file))).ToList();
        foreach (var h in others)
        {
            int on = _matcher(h.Root).Check(h, true);
            if (on >= 0 && on != h.Vanilla && SetsOf(h.Presets[on]).Modded.Contains(file)) return h;
        }
        if (Makes(g, file, m)) return null;
        return others.FirstOrDefault(h => Makes(h, file, _matcher(h.Root)));
    }

    /// <summary>True when the game file is now as a "put" or "recipe" step of this mod makes it.</summary>
    static bool Makes(ModGroup g, string file, ModMatcher m) =>
        g.Presets.SelectMany(p => p.Steps).Any(s => s[0] is "put" or "putrestart" or "recipe" or "reciperestart" && OtherLoader.StepDest(s) == file && Holds(m, s));

    static bool Holds(ModMatcher m, string[] s)
    {
        try { return m.Holds(s); }
        catch (Exception) { return false; }   // a missing source or recipe
    }

    static bool IsKept(string[] s, Dictionary<string, ModGroup> kept) => OtherLoader.StepDest(s) is { } f && kept.ContainsKey(f);

    static ModPreset Without(ModPreset p, Dictionary<string, ModGroup> kept, HashSet<string>? also = null) => new()
    {
        Name = p.Name, Short = p.Short, Warn = p.Warn, UsesLoader = p.UsesLoader, Steps = p.Steps.Where(s => !IsKept(s, kept) && !(also != null && PutsBack(s) && also.Contains(OtherLoader.StepDest(s)!))).ToList(),
    };

    static List<string> Names(Dictionary<string, ModGroup> kept) => kept.Values.Select(h => h.Name).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
}
