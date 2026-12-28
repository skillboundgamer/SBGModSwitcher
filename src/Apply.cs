using System.IO;
using System.Security.Cryptography;

namespace ModSwitcher2;

/// <summary>An apply would write files the other loader's mod also changed. Thrown before anything is written.</summary>
public sealed class OtherLoaderClashException : InvalidOperationException
{
    public IReadOnlyList<string> Files { get; }
    public OtherLoaderClashException(IReadOnlyList<string> files)
        : base("Another mod also changed " + string.Join(", ", files.Select(Path.GetFileName)) + ". Applying this can break that mod, and its uninstall would put the old files back (nothing was changed)")
    { Files = files; }
}

/// <summary>What one apply did.</summary>
public sealed class ApplyResult
{
    public readonly List<string> Log = new();
    /// <summary>Plain sentences the player should read after this apply (what a "recipe2018" step did or skipped).</summary>
    public readonly List<string> Notes = new();
    /// <summary>A file the game reads at start changed (wad, load table, size table): full game restart.</summary>
    public bool FullRestart;
    /// <summary>Nothing on the disk changed (the preset was already there).</summary>
    public bool NoChange = true;
}

/// <summary>
/// Writes a preset to the game folder. Same rules as ApplyPreset / PutFile / RemoveOverride / SlotSet / KingVoiceSet in
/// switcher/ModSwitcher.ps1:
///  - a start-time file (wad, size table, load table) is never written while the game runs, checked before step 1 so a
///    preset never half-applies;
///  - the first time a file under exec\ is touched, its original goes to DataRoot.BackupDir (in development
///    {data}\originals\game_files\, shared with the old app; in a release %LOCALAPPDATA%\SBGModSwitcher\originals);
///  - every copy is read back and compared; removed files go to a recycle folder, never deleted.
/// </summary>
public sealed partial class ModApplier
{
    readonly string _game, _data, _recycle;
    readonly ModMatcher _m;
    readonly Func<bool> _gameRunning;

    public ModApplier(string gameRoot, string dataRoot, string recycleDir, ModMatcher matcher, Func<bool>? gameRunning = null)
    {
        _game = gameRoot; _data = dataRoot; _recycle = recycleDir; _m = matcher;
        _gameRunning = gameRunning ?? (() => GameLocator.IsGameRunningIn(gameRoot));
    }

    /// <summary>The player (or --force-other-loader) said "Apply anyway" to a clash with a file another mod changed.</summary>
    public bool AllowOtherLoaderClash { get; set; }

    /// <summary>The mod this apply is about, of an installed pack: what it wants from the loader (LoaderParts.cs). Null = nothing asked.</summary>
    public ModGroup? Group { get; set; }
    /// <summary>The mod goes off: it never needs the loader.</summary>
    public bool TurningOff { get; set; }
    /// <summary>Whose is a game file (rule: what we did not put in is never touched). Null = the installed packs are read when it is needed.</summary>
    public PackClash? Clash { get; set; }
    /// <summary>The player said "Use ours" to another mod's Kratos script (LoaderBoth.cs).</summary>
    public bool UseOurScripts { get; set; }

    ModGroup Self() => Group ?? new ModGroup { Root = _data };
    bool Theirs(string rel) => DataRoot.IsRelease(_data) && (Clash ??= PackClash.Installed(_game)).Changed(Self(), OtherLoader.Norm(rel));

    /// <summary>A preset that only works with our loader: its script files, or any file it puts below mod\ (few packs carry the flag).</summary>
    static bool NeedsLoader(ModPreset p) => p.UsesLoader || p.Steps.Any(s =>
        s[0] is "put" or "putrestart" or "recipe" or "reciperestart" && OtherLoader.StepDest(s) is { } d && d.StartsWith(@"mod\", StringComparison.Ordinal));

    Edition? PackInfo() => Group is { PackId.Length: > 0 } ? PackManifest.ReadInfo(_data) : null;

    /// <summary>Before the mod's first file: newer settings of the loader, then what this mod wants from it.</summary>
    void LoaderFirst(Edition? info, ApplyResult r)
    {
        if (LoaderConfig.AtApply(_game, _gameRunning()) is { } line) r.Log.Add(line);
        foreach (var l in LoaderParts.Settle(_game, _gameRunning())) r.Log.Add(l);
        if (TurningOff || info == null || Group == null) return;
        // two mods that want one setting differently: the other one goes off in the same apply, with the reason
        foreach (var (pack, id, name) in LoaderParts.Clashes(_game, Group, info))
        {
            var clash = PackClash.Installed(_game);
            var root = Path.Combine(Packs.Dir, pack);
            if (PackClash.GroupsOf(root, pack).FirstOrDefault(g => g.Id == id) is not { } other) continue;
            var (off, left, stays) = clash.ForOff(other, packGoes: false);
            r.Log.AddRange(left);
            r.Notes.AddRange(stays);
            r.Log.AddRange(new ModApplier(_game, root, _recycle, new ModMatcher(_game, root), _gameRunning) { Group = other, TurningOff = true, Clash = clash }.Apply(off).Log);
            Changed(r, $"{name}: Off, it needs another setting of the mod loader than {Group.Name}");
            r.Notes.Add($"{name} is Off now: it needs another setting of the mod loader than {Group.Name}.");
        }
        foreach (var l in LoaderParts.On(_game, Group, info)) { Changed(r, l); r.FullRestart = true; }
    }

    public static string DefaultRecycle => Path.Combine(AppSettings.Dir, "removed");

    // the second wall (after PackManifest's checks, batch A 2026-10-26): every path is made full and must stay inside
    // the game's mod\ or exec\, the data root, or the backup folder, else nothing is read, written or deleted
    string Game(string rel)
    {
        var full = Path.GetFullPath(Path.Combine(_game, rel));
        if (!Under(full, Path.Combine(_game, "mod")) && !Under(full, Path.Combine(_game, "exec")))
            throw new InvalidOperationException($"refused: {rel} is outside the game's mod\\ and exec\\ folders (nothing was changed)");
        return full;
    }
    string Src(string rel) => Inside(_data, rel, "the mod's data folder");
    string Orig(string rel) => Inside(DataRoot.BackupDir(_data), Path.GetRelativePath(_game, Game(rel)), "the backup folder");

    static string Inside(string root, string rel, string what)
    {
        var full = Path.GetFullPath(Path.Combine(root, rel));
        if (!Under(full, root)) throw new InvalidOperationException($"refused: {rel} is outside {what} (nothing was changed)");
        return full;
    }

    static bool Under(string full, string dir) =>
        full.StartsWith(Path.GetFullPath(dir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Every path of a preset through the wall, before step 1: a refusal never leaves it half-applied.</summary>
    void CheckPaths(ModPreset p)
    {
        foreach (var s in p.Steps)
        {
            if (s.Length == 0 || !PackManifest.StepKinds.TryGetValue(s[0], out var k) || s.Length != k.Len) continue;   // the switch below says why
            foreach (var i in k.Game) Game(s[i]);
            foreach (var i in k.Src) Src(s[i]);
        }
    }

    public ApplyResult Apply(ModPreset p)
    {
        if (p.Disabled) throw new InvalidOperationException($"'{p.Name}' cannot be applied: {p.DisabledWhy ?? "not built yet"}");
        CheckPaths(p);
        if (NeedsClosedGame(p) && _gameRunning())
            throw new InvalidOperationException("Close the game first: this preset changes a file the game reads at start (nothing was changed)");
        CheckOriginals(p);
        CheckSources(p, dumps: false);
        // B2: a game file the other loader's mod also changed: stop with the names (the app asks "Apply anyway?", the CLI needs --force-other-loader)
        if (!AllowOtherLoaderClash && OtherLoader.ClashFor(_game, p, WouldWrite) is { Count: > 0 } clash) throw new OtherLoaderClashException(clash);
        // no loader of ours in charge: nothing below mod\ would run, so the mod stays off and says what to do first
        if (!TurningOff && NeedsLoader(p) && LoaderInstall.State(_game) is { Blocks: true } card)
            throw new InvalidOperationException(LoaderCards.All[card.Card].Why + " (nothing was changed)");
        var info = PackInfo();
        if (!TurningOff && info != null) LoaderParts.CheckOn(_game, info, _gameRunning);
        // "loader": true (2.0.3): the loader chain must be able to run, else a plain reason and the preset stays off
        if (!TurningOff && p.UsesLoader && Loader.Problem(_game) is { } why) throw new InvalidOperationException(why + " (nothing was changed)");
        if (!TurningOff && p.UsesLoader && !UseOurScripts) LoaderBoth.AskFirst(_game);

        if (!TurningOff) GameReset.Used(_game);   // from here on the game is not "as it was" any more
        var r = new ApplyResult();
        // a missing MIO dump is taken from the player's own wad first (sha-checked; off the UI thread: Actions.ApplyAsync)
        foreach (var f in DumpFill.FillMissing(_game)) if (f.LogLine is { } fl) r.Log.Add(fl);
        CheckSources(p, dumps: true);
        // then the loader chain before step 1: Install checks every chain file of this data root (the pack folder or the
        // app's data) before it writes one, so a missing one leaves the game as it was
        if (p.UsesLoader)
        {
            foreach (var line in Loadout.OffWithoutCard(_game, _data)) r.Log.Add(line);   // an old choice must not start to run with our scripts
            foreach (var line in Loader.Install(_game, _data, UseOurScripts))
                if (line.Contains(" <- ")) Changed(r, line); else r.Log.Add(line);
        }
        bool had = Group != null && LoaderParts.Has(_game, Group);
        try { LoaderFirst(info, r); Steps(p, r); }
        catch (Exception)
        {
            if (!TurningOff && Group != null && !had) LoaderParts.Drop(_game, Group, _gameRunning());   // it did not go on: it wants nothing from the loader
            throw;
        }
        if (TurningOff && Group != null)
            foreach (var rel in Group.Presets.SelectMany(x => x.Steps).Select(OtherLoader.StepDest).OfType<string>().Where(f => !IsExec(f)).Distinct())
                if (Wrote.RoomBack(_game, rel)) { _m.Invalidate(Game(rel)); Changed(r, $"{rel}: the file of before is back"); }
                else if (File.Exists(Game(rel)) && Theirs(rel)) Wrote.ForgetRoom(_game, rel);   // a newer one of his is there: the old copy never comes back by itself
        if (TurningOff && Group != null) foreach (var l in LoaderParts.Off(_game, Group, _gameRunning())) { Changed(r, l); r.FullRestart = true; }
        return r;
    }

    void Steps(ModPreset p, ApplyResult r)
    {
        foreach (var s in p.Steps)
        {
            switch (s[0])
            {
                case "put":
                    if (!_m.SameFile(Src(s[1]), Game(s[2]))) { PutFile(Src(s[1]), s[2], r); Changed(r, "copied " + s[2]); }
                    break;
                case "putrestart":
                    if (!_m.SameFile(Src(s[1]), Game(s[2])))
                    {
                        if (_gameRunning()) throw new InvalidOperationException($"Close the game first: {Path.GetFileName(s[2])} is read at game start");
                        PutFile(Src(s[1]), s[2], r); Changed(r, "copied " + s[2]); r.FullRestart = true;
                    }
                    break;
                case "rm":
                    if (File.Exists(Game(s[1]))) { MakeRoom(s[1], r); Remove(s[1]); Changed(r, "removed " + s[1]); }
                    break;
                case "recipe":
                case "reciperestart":
                    if (!_m.RecipeMatches(s[1], s[2]))
                    {
                        if (s[0] == "reciperestart" && _gameRunning())
                            throw new InvalidOperationException($"Close the game first: {Path.GetFileName(s[2])} is read at game start");
                        PutRecipe(s[1], s[2], r); Changed(r, "built from recipe " + s[2]);
                        if (s[0] == "reciperestart") r.FullRestart = true;
                    }
                    break;
                case "recipe2018":
                    Step2018(s[1], s[2], r);
                    break;
                case "restore":
                case "restorerestart":
                    if (!_m.RestoreMatches(s[1]))
                    {
                        if (s[0] == "restorerestart" && _gameRunning())
                            throw new InvalidOperationException($"Close the game first: {Path.GetFileName(s[1])} is read at game start");
                        PutFile(Orig(s[1]), s[1], r); Wrote.Drop(_game, s[1]); Changed(r, "original back: " + s[1]);
                        if (s[0] == "restorerestart") r.FullRestart = true;
                    }
                    break;
                case "slot":
                    if (SlotSet(s[1], s[2], _m.SlotWant(s[1], s[3]))) { Changed(r, $"memory slot {s[1]} set"); r.FullRestart = true; }
                    break;
                case "kingvo":
                    int n = KingVoiceSet(s[1], s[2] == "on");
                    if (n > 0) { Changed(r, $"{n} King voice lines changed in {Path.GetFileName(s[1])}"); r.FullRestart = true; }
                    break;
                case "waistpatch":
                    StepWaist(s[1], s[2], r);
                    break;
                default:
                    throw new InvalidDataException("unknown step kind " + s[0]);
            }
        }
        if (!_m.Matches(p)) throw new IOException("read-back failed: the files do not match the preset after applying it");
    }

    static void Changed(ApplyResult r, string line) { r.Log.Add(line); r.NoChange = false; }

    /// <summary>
    /// The optional step: build a file from the player's Ragnarok original and their own God of War (2018). No 2018,
    /// or another version of its file: nothing is written, the game's own file stays, the rest of the preset goes on.
    /// </summary>
    void Step2018(string recipeRel, string rel, ApplyResult r)
    {
        var rec = _m.RecipeOf(recipeRel);
        if (_m.RecipeMatches(recipeRel, rel)) return;
        var state = _m.State2018(rec);
        if (state != Gow2018State.Ready)
        {
            r.Notes.Add(state == Gow2018State.NotFound ? rec.SayMissing : rec.SayOther);
            r.Log.Add($"skipped {rel}: {Gow2018.Title} {(state == Gow2018State.NotFound ? "was not found" : "has another version of " + Path.GetFileName(rec.File2018))}");
            return;
        }
        if (_gameRunning()) throw new InvalidOperationException($"Close the game first: {Path.GetFileName(rel)} is read at game start");
        PutRecipe(recipeRel, rel, r);
        Changed(r, $"built from recipe and your {Gow2018.Title}: {rel}");
        r.Notes.Add(rec.SayBuilt);
        r.FullRestart = true;
    }

    // ---------- Lab (experimental) ----------

    /// <summary>Memory slot -> newSize bytes (size table + wad header). Old app: the -2 MB / +2 MB buttons.</summary>
    public ApplyResult SetSlot(string wadName, string wadRel, uint newSize)
    {
        var r = new ApplyResult();
        if (newSize < Lab.Step) throw new ArgumentException("memory slot: already at the minimum");
        if (SlotSet(wadName, wadRel, newSize)) { Changed(r, $"memory slot {wadName} = {newSize / 1048576} MB"); r.FullRestart = true; }
        return r;
    }

    /// <summary>The original wad back and the original slot size. Old app: the "Original" button.</summary>
    public ApplyResult RestoreSlot(string wadName, string wadRel)
    {
        var r = new ApplyResult();
        uint want = _m.SlotWant(wadName, "orig");
        // no saved original wad (never touched by a Switcher): it is still the game's own, so only the size is reset
        bool haveOrig = File.Exists(Orig(wadRel));
        if (!haveOrig) r.Log.Add("no saved original of " + wadRel + ": size only");
        bool wadDiffers = haveOrig && !_m.SameFile(Orig(wadRel), Game(wadRel));
        if ((wadDiffers || _m.SlotNow(wadName) != want) && _gameRunning())
            throw new InvalidOperationException("Close the game first: the memory slot is read at game start (nothing was changed)");
        if (wadDiffers) { PutFile(Orig(wadRel), wadRel, r); Wrote.Drop(_game, wadRel); Changed(r, "original wad back: " + wadRel); r.FullRestart = true; }
        // without a saved original, the wad on disk may not be the game's own: never save it as "the original"
        if (SlotSet(wadName, wadRel, want, backupWad: haveOrig)) { Changed(r, $"memory slot {wadName} = original"); r.FullRestart = true; }
        return r;
    }

    /// <summary>
    /// King's Grave figures (old app: ApplyFighters): the dcb for 2 or 3 bosses and the patched encounter script.
    /// The script is also kept in DataRoot.LabDir under a new timestamped name, and the game copy is checked against it.
    /// </summary>
    public ApplyResult ApplyFighters(Lab.Fighters f)
    {
        var r = new ApplyResult();
        // the try 10 base script and the 2 / 3 boss dcbs are recipes on the player's own files (phase 8a)
        Lab.Validate(f);
        var (script, dcb) = Lab.BuildFighters(RecipeBytes(Lab.FightersBase, Lab.KingsVS), f);
        if (!_m.RecipeMatches(dcb, Lab.KingsDcb)) { PutRecipe(dcb, Lab.KingsDcb, r); Changed(r, "built from recipe " + Lab.KingsDcb); }
        var dst = Game(Lab.KingsVS);
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        var tag = f.V1 + "_" + f.V2 + (f.V3 == null ? "" : "_" + f.V3);
        var labDir = DataRoot.LabDir(_data);
        Directory.CreateDirectory(labDir);
        var repoCopy = Path.Combine(labDir, $"kingsarena_lab_{tag}_{DateTime.Now:yyyyMMdd-HHmmss}_enc.visualscript");
        File.WriteAllBytes(repoCopy, script);
        SaveReplaced(Lab.KingsVS, r);
        File.WriteAllBytes(dst, script);
        _m.Invalidate(dst);
        if (!SameFresh(dst, repoCopy)) throw new IOException("write verify failed");
        Wrote.Note(_game, Lab.KingsVS);
        Changed(r, $"King's Grave figures: {f.Describe()} (kept as {repoCopy})");
        return r;
    }

    /// <summary>False when Apply would skip this step (the file is already as the step wants it): the same tests as the
    /// step loop below, so a step that writes nothing is no clash. slot / kingvo are always checked there: true.</summary>
    bool WouldWrite(string[] s) => s[0] switch
    {
        "put" or "putrestart" => !_m.SameFile(Src(s[1]), Game(s[2])),
        "rm" => File.Exists(Game(s[1])),
        "recipe" or "reciperestart" => !_m.RecipeMatches(s[1], s[2]),
        "restore" or "restorerestart" => !_m.RestoreMatches(s[1]),
        _ => true,
    };

    /// <summary>Would this preset write a wad / size table (the files the game maps at start)?</summary>
    public bool NeedsClosedGame(ModPreset p)
    {
        foreach (var s in p.Steps)
        {
            bool pending = s[0] switch
            {
                "slot" => _m.SlotNow(s[1]) != _m.SlotWant(s[1], s[3]),
                "kingvo" => (s[2] == "on") != (_m.VoiceCount(Game(s[1]))[1] > 0),
                "put" or "putrestart" => s[2].EndsWith(".wad", StringComparison.OrdinalIgnoreCase) && !_m.SameFile(Src(s[1]), Game(s[2])),
                "recipe" => s[2].EndsWith(".wad", StringComparison.OrdinalIgnoreCase) && !_m.RecipeMatches(s[1], s[2]),
                "reciperestart" => !_m.RecipeMatches(s[1], s[2]),   // checked before step 1: never half-applied
                "recipe2018" => _m.Pending2018(s[1], s[2]),
                "restore" => s[1].EndsWith(".wad", StringComparison.OrdinalIgnoreCase) && !_m.RestoreMatches(s[1]),
                "restorerestart" => !_m.RestoreMatches(s[1]),
                "waistpatch" => !_m.WaistMatches(s[1], s[2]),
                _ => false,
            };
            if (pending) return true;
        }
        return false;
    }

    // ---------- steps ----------

    /// <summary>
    /// Build a file from a recipe and the player's own original (phase 8a): "dump" = the MIO dump copy of the script,
    /// "game" = the backup in originals\game_files when there is one, else the untouched game file. The recipe
    /// refuses an original with another hash (other game version or another mod).
    /// </summary>
    void PutRecipe(string recipeRel, string rel, ApplyResult r)
    {
        var bytes = RecipeBytes(recipeRel, rel);
        // a new file ("base" recipe) has no original to keep: off removes it
        if (IsExec(rel) && _m.RecipeOf(recipeRel).Base.Length == 0) EnsureBackup(rel);
        var dst = Game(rel);
        MakeRoom(rel, r);
        SaveReplaced(rel, r);
        Wrote.MakeDir(_game, Path.GetDirectoryName(dst)!);
        Wrote.Expect(_game, rel, Loader.Sha(bytes));
        GowrTools.SafeWrite(dst, bytes);   // whole or not at all
        _m.Invalidate(dst);
        if (!_m.RecipeMatches(recipeRel, rel)) throw new IOException("write verify failed for " + rel);
        Wrote.Note(_game, rel);
    }

    /// <summary>The bytes a recipe makes from the player's own original (packed again for LZ4 targets).</summary>
    byte[] RecipeBytes(string recipeRel, string rel)
    {
        var rec = _m.RecipeOf(recipeRel);
        if (!string.Equals(rec.Target, rel, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"recipe {recipeRel} is for {rec.Target}, not {rel}");
        string basePath = BasePath(rec, rel);
        if (!File.Exists(basePath)) throw new FileNotFoundException(MissingBase(rec, rel));
        return rec.Build(File.ReadAllBytes(basePath), d => File.ReadAllBytes(d == Recipe.Donor2018 ? File2018(rec) : OwnOriginal(d)));
        static string File2018(Recipe x) => Gow2018.Find(x.File2018) is { } dir
            ? Path.Combine(dir, x.File2018)
            : throw new FileNotFoundException(Gow2018.Title + " was not found");
    }

    void PutFile(string src, string rel, ApplyResult r)
    {
        if (!File.Exists(src)) throw new FileNotFoundException("missing source file " + src);
        if (rel.StartsWith(@"exec\", StringComparison.OrdinalIgnoreCase)) EnsureBackup(rel);
        var dst = Game(rel);
        MakeRoom(rel, r);
        SaveReplaced(rel, r);
        Wrote.MakeDir(_game, Path.GetDirectoryName(dst)!);
        Wrote.Expect(_game, rel, Wrote.Sha(src));
        var tmp = dst + ".sbgtmp";   // whole or not at all: a half file would be nobody's
        try
        {
            File.Copy(src, tmp, overwrite: true);
            File.SetAttributes(tmp, FileAttributes.Normal);
            File.Move(tmp, dst, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
        _m.Invalidate(dst);
        if (!SameFresh(src, dst)) throw new IOException("copy verify failed for " + rel);
        Wrote.Note(_game, rel);
    }

    /// <summary>Another mod's file under mod\ is in our place: it is saved and comes back when this mod goes off.</summary>
    void MakeRoom(string rel, ApplyResult r)
    {
        if (IsExec(rel) || !File.Exists(Game(rel)) || !Theirs(rel) || !Wrote.SaveRoom(_game, rel)) return;
        r.Notes.Add($"{Path.GetFileName(rel)} of another mod was in the place of this one. It is saved and comes back when you turn this mod off.");
    }

    /// <summary>
    /// The file about to be overwritten goes to the recycle folder first, unless it is the saved original (a wrong
    /// click can then always be undone by hand). Wads changed in place by slot / kingvo are not copied: those steps
    /// undo themselves with the other preset.
    /// </summary>
    void SaveReplaced(string rel, ApplyResult r)
    {
        var dst = Game(rel);
        if (!File.Exists(dst)) return;
        var o = Orig(rel);
        if (File.Exists(o) && SameFresh(o, dst)) return;
        Directory.CreateDirectory(_recycle);
        // the same bytes saved before (switching back and forth) are not saved again
        foreach (var old in Directory.EnumerateFiles(_recycle, Path.GetFileName(dst) + ".*.replaced"))
            if (SameFresh(old, dst)) return;
        var keep = Path.Combine(_recycle, $"{Path.GetFileName(dst)}.{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}.replaced");
        File.Copy(dst, keep);
        r.Log.Add("old file saved: " + keep);
    }

    void Remove(string rel)
    {
        var dst = Game(rel);
        Directory.CreateDirectory(_recycle);
        File.Move(dst, Path.Combine(_recycle, $"{Path.GetFileName(dst)}.{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}"));   // two same-name files in one millisecond
        _m.Invalidate(dst);
        Wrote.Drop(_game, rel);
    }

    void EnsureBackup(string rel)
    {
        RequireOriginal(rel);
        var o = Orig(rel);
        if (File.Exists(o) || !File.Exists(Game(rel))) return;
        Directory.CreateDirectory(Path.GetDirectoryName(o)!);
        // whole or not at all: this copy is made once and never again
        var tmp = o + ".sbgtmp";
        try { File.Copy(Game(rel), tmp, overwrite: true); File.Move(tmp, o); }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>
    /// Release only: its backups start empty, so a file another mod or tool already changed would be saved as the
    /// "original" and "Restore" would put the mod back (review 8c, MED). Refuse unless the file with no backup yet is
    /// the game's own (vanilla.json). Development backups predate every mod, so dev is unchanged.
    /// </summary>
    void RequireOriginal(string rel)
    {
        if (!DataRoot.IsRelease(_data) || !File.Exists(Game(rel))) return;
        if (File.Exists(Orig(rel)))
        {
            // ours or the original: go on. Somebody else's since then: the same answer as for one changed before us
            if (!TurningOff && Theirs(rel))
                throw new InvalidOperationException($"{Path.GetFileName(rel)} was changed by another mod or tool after us, so this app does not touch it. " +
                    "Take that mod out first, or: Steam -> Verify integrity of game files, then try again (nothing was changed).");
            return;
        }
        var ok = _m.IsGameOriginal(rel);
        if (ok == true) return;
        throw new InvalidOperationException(ok == null
            ? $"{Path.GetFileName(rel)}: the app does not know this file's original, so it does not change it (nothing was changed)"
            : $"{Path.GetFileName(rel)} is not the game's original (another mod or tool changed it, or a game update), so it cannot be backed up. " +
              "Steam -> Verify integrity of game files, then try again (nothing was changed).");
    }

    /// <summary>All of RequireOriginal for a preset, before its step 1, so a refusal never leaves it half-applied.</summary>
    void CheckOriginals(ModPreset p)
    {
        if (!DataRoot.IsRelease(_data)) return;
        foreach (var s in p.Steps)
        {
            switch (s[0])
            {
                case "put" or "putrestart" when IsExec(s[2]) && !_m.SameFile(Src(s[1]), Game(s[2])):
                    RequireOriginal(s[2]); break;
                case "recipe" or "reciperestart" when IsExec(s[2]) && !_m.RecipeMatches(s[1], s[2]):
                    var from = _m.RecipeOf(s[1]).Base; // a new file: the file it is made from must be the original
                    RequireOriginal(from.Length > 0 ? from : s[2]); break;
                case "recipe2018" when IsExec(s[2]) && _m.Pending2018(s[1], s[2]):
                    RequireOriginal(s[2]); break;
                // slot / kingvo can also write when only the wad header or some voice lines differ: always checked
                // (cheap once: the hash is cached, and a file with a backup returns at once)
                case "slot":
                    RequireOriginal(SizeTable); RequireOriginal(s[2]); break;
                case "kingvo":
                    RequireOriginal(s[1]); break;
                case "restore" or "restorerestart" when !TurningOff && !_m.RestoreMatches(s[1]) && File.Exists(Orig(s[1])):
                    RequireOriginal(s[1]); break;   // another choice of this mod wants the original: never over somebody else's file
                case "restore" or "restorerestart" when !_m.RestoreMatches(s[1]) && !File.Exists(Orig(s[1])):
                    throw new InvalidOperationException($"{Path.GetFileName(s[1])} is not the game's original and this app has no backup of it. " +
                                                        "Steam -> Verify integrity of game files (nothing was changed).");
            }
        }
    }

    static bool IsExec(string rel) => rel.StartsWith(@"exec\", StringComparison.OrdinalIgnoreCase);

    const string SizeTable = @"exec\dc\pc_le\gbl_wadsizetable.dcb";

    /// <summary>Size table entry + wad header heap size. True when either was written (both are read at game start).</summary>
    bool SlotSet(string wadName, string wadRel, uint newSize, bool backupWad = true)
    {
        var stPath = Game(SizeTable);
        var st = GowrTools.Lz4Read(stPath);
        uint old = GowrTools.GetWadSize(st, wadName);
        var w = GowrTools.Lz4Read(Game(wadRel));
        uint hdr = GowrTools.GetU32(w, 12);
        if (hdr == newSize && old == newSize) return false;
        if (_gameRunning()) throw new InvalidOperationException("Close the game first: the memory slot is read at game start");

        EnsureBackup(SizeTable);
        if (backupWad) EnsureBackup(wadRel);
        // a file somebody else changed stays theirs, also with our few bytes in it
        bool ours = !Theirs(wadRel), oursTable = !Theirs(SizeTable);
        if (hdr != newSize)
        {
            GowrTools.SetWadHeap(w, hdr, newSize);
            GowrTools.Lz4Write(Game(wadRel), w);
            _m.Invalidate(Game(wadRel));
            if (ours) Wrote.Note(_game, wadRel);
        }
        if (old != newSize)
        {
            GowrTools.SetWadSize(st, wadName, newSize);
            GowrTools.Lz4Write(stPath, st);
            _m.Invalidate(stPath);
            if (oursTable) Wrote.Note(_game, SizeTable);
        }
        if (GowrTools.GetWadSize(GowrTools.Lz4Read(stPath), wadName) != newSize) throw new IOException("size table read-back mismatch");
        if (GowrTools.GetU32(GowrTools.Lz4Read(Game(wadRel)), 12) != newSize) throw new IOException("wad header read-back mismatch");
        return true;
    }

    /// <summary>King banter speaker -> Source (on) / King (off), in place. Returns the lines changed.</summary>
    int KingVoiceSet(string wadRel, bool on)
    {
        var path = Game(wadRel);
        var w = GowrTools.Lz4Read(path);
        int n = GowrTools.KingVoiceSet(w, on);
        if (n > 0)
        {
            if (_gameRunning()) throw new InvalidOperationException("Close the game first: " + Path.GetFileName(wadRel) + " is read at game start");
            EnsureBackup(wadRel);
            bool ours = !Theirs(wadRel);
            GowrTools.Lz4Write(path, w);
            _m.Invalidate(path);
            if (ours) Wrote.Note(_game, wadRel);
        }
        var c = GowrTools.KingVoiceCount(GowrTools.Lz4Read(path));
        if (on ? c[1] == 0 : c[1] != 0) throw new IOException($"King voice read-back mismatch (King {c[0]}, Source {c[1]})");
        return n;
    }

    static bool SameFresh(string a, string b)
    {
        using var fa = File.OpenRead(a);
        using var fb = File.OpenRead(b);
        return fa.Length == fb.Length && SHA256.HashData(fa).AsSpan().SequenceEqual(SHA256.HashData(fb));
    }
}
