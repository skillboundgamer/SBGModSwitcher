using System.IO;
using System.Runtime.CompilerServices;

namespace ModSwitcher2;

/// <summary>
/// Mods of different packs that write the same game file (no UI, reads files only: call it off the UI thread, except
/// <see cref="Takes"/>, which compares names). A recipe always starts from the original file, so two such mods never
/// merge: the last one applied has the file. This class answers:
///  - Takes: which files does a preset take away from another mod that is on (the warning before an Apply);
///  - Read: which preset of a mod is on, when a file of it may belong to another mod now;
///  - ForOff: how is a mod turned off without taking away a file another mod uses now.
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
        return kept.Count == 0 ? new(-1, new()) : new(Matches(m, Without(off, kept)) ? g.Vanilla : -1, Names(kept));
    }

    static bool Matches(ModMatcher m, ModPreset p)
    {
        try { return m.Matches(p); }
        catch (Exception) { return false; }   // a file that cannot be read: not active, as in Check
    }

    /// <summary>The steps that turn a mod off now: its "off" preset without the files another mod has. Log = one line per file left alone.</summary>
    /// <param name="packGoes">The pack is updated or removed: also a file both mods want with the same bytes stays.</param>
    public (ModPreset Preset, List<string> Log) ForOff(ModGroup g, bool packGoes)
    {
        var m = _matcher(g.Root);
        var off = g.Presets[g.Vanilla];
        var kept = Kept(g, off, m);
        // the player turns off a mod whose files are all the other mod's too (the same bytes): leaving them would do nothing
        if (kept.Count > 0 && !packGoes && m.Check(g, true) is var now && now >= 0 && now != g.Vanilla
            && off.Steps.All(s => IsKept(s, kept) || Holds(m, s))) kept.Clear();
        return kept.Count == 0 ? (off, new())
            : (Without(off, kept), kept.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"left alone: {k.Key} (\"{k.Value.Name}\" uses it now)").ToList());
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

    static ModPreset Without(ModPreset p, Dictionary<string, ModGroup> kept) => new()
    {
        Name = p.Name, Short = p.Short, Warn = p.Warn, UsesLoader = p.UsesLoader, Steps = p.Steps.Where(s => !IsKept(s, kept)).ToList(),
    };

    static List<string> Names(Dictionary<string, ModGroup> kept) => kept.Values.Select(h => h.Name).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
}
