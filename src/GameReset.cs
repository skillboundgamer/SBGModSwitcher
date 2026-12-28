using System.IO;

namespace ModSwitcher2;

/// <summary>
/// "Turn everything off" (Help): after the mods are off, everything else the app put into the game goes out, and what it moved away comes
/// back: the game is as it was before the app was used. That is not always the stock game: another mod's script, GoWR MIO with its
/// settings, a file the player changed himself come back or stay. The rule: what we did not put in is never touched.
/// Look reads only. Run is off the UI thread, with the game closed and every mod off (Pending.cs sees to that).
/// A part that fails never stops the others; Run says what is left, and the next press does the rest.
/// </summary>
public static class GameReset
{
    const string Log = @"mod\sbg_loader.log", DumpDir = @"mod\dump";
    /// <summary>The first line of every settings file this app or its loader ever brought. One without it was somebody else's.</summary>
    const string IniHead = "; sbg_loader.ini - settings of the SBG loader";

    /// <param name="Names">what goes out or comes back, in the player's words; empty = the game is as it was</param>
    /// <param name="Changed">game files that somebody changed after us (only when asked for): they stay</param>
    public sealed record Seen(List<string> Names, List<string> Changed);

    /// <param name="Left">one sentence per thing that stays or could not be done</param>
    /// <param name="Whole">false = a part failed and is still there</param>
    public sealed record Done(List<string> Lines, List<string> Left, bool Whole);

    // ---------- the mark: the game was reset, and nothing of ours went in since ----------

    static string Mark(string game) => Path.Combine(AppSettings.Dir, "loader", $"reset-{LoaderSwitch.Key(game)}");
    public static bool WasReset(string game) => File.Exists(Mark(game));
    internal static void Used(string game) { if (WasReset(game)) File.Delete(Mark(game)); }

    // ---------- what is there ----------

    static bool OurDll(string game) => SbgLoader.Info(Path.Combine(game, SbgLoader.Dll)) is { Ours: true, Player: true };
    /// <summary>A developer's own build of our loader: neither it nor its files are touched.</summary>
    static bool DevDll(string game) => SbgLoader.Info(Path.Combine(game, SbgLoader.Dll)) is { Ours: true, Player: false };

    static readonly string[] LoadoutFiles = { Loadout.CodeGame, Loadout.CfgGame };

    /// <summary>The saved game scripts that this app wrote. An older version kept no book: then they are ours when nothing else is in the
    /// folder (a mod loader that saves scripts saves hundreds).</summary>
    static List<string> OurDumps(string game)
    {
        var dir = Path.Combine(game, DumpDir);
        if (!Directory.Exists(dir)) return new();
        var there = DumpFill.Targets.Where(t => File.Exists(Path.Combine(game, t.DumpRel))).ToList();
        var ours = there.Where(t => Wrote.Is(game, t.DumpRel)).ToList();
        if (ours.Count < there.Count && Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Take(DumpFill.Targets.Length + 1).Count() == there.Count
            && there.All(t => Wrote.Sha(Path.Combine(game, t.DumpRel)) == t.Sha)) return there.Select(t => t.DumpRel).ToList();
        return ours.Select(t => t.DumpRel).ToList();
    }

    /// <summary>The files of ours whose folders may be ours too (an older version of the app wrote down no folder).</summary>
    static List<string> OurPaths(PackClash packs) =>
        packs.ModFiles().Concat(Loader.Files.Select(f => f.Game)).Concat(DumpFill.Targets.Select(t => t.DumpRel)).Append(SbgLoader.Ini).ToList();

    static readonly object Gate = new();
    static (string Game, ModMatcher M)? _matcher;   // keeps the checksums of the big files between two looks

    static ModMatcher Matcher(string game)
    {
        lock (Gate)
        {
            if (_matcher is not { } m || m.Game != game) _matcher = m = (game, new ModMatcher(game, AppContext.BaseDirectory));
            return m.M;
        }
    }

    static string Originals => Path.Combine(AppSettings.Dir, "originals", "game_files");

    /// <summary>Game files with the right content, but packed by us again (a memory slot or a voice switch): not the same bytes as before.</summary>
    static List<string> PackedAgain(string game)
    {
        var res = new List<string>();
        if (!Directory.Exists(Originals)) return res;
        var m = Matcher(game);
        foreach (var f in Directory.EnumerateFiles(Originals, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(Originals, f);
            var now = new FileInfo(Path.Combine(game, rel));
            try { if (now.Exists && !m.SameFile(f, now.FullName) && m.UnpackedSha(now) == m.UnpackedSha(new FileInfo(f))) res.Add(rel); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        return res;
    }

    /// <param name="changed">also look for game files that somebody changed after us (reads the installed mods; slower)</param>
    public static Seen Look(string game, bool changed = true)
    {
        var names = new List<string>();
        var packs = PackClash.Installed(game);
        bool dev = DevDll(game);
        bool has(string rel) => File.Exists(Path.Combine(game, rel));
        if (OurDll(game) || Loader.Mine(game).Count > 0) names.Add("the mod loader");
        if (LoaderSwitch.CanGoBack(game)) names.Add("GoWR MIO comes back");
        else if (Loader.IniBackupExists(game) && has(Loader.Ini)) names.Add("your first GoWR MIO settings");
        if (!dev && (OurIni(game) || has(Log))) names.Add("its settings and log");
        if (LoadoutFiles.Any(has)) names.Add("the Kratos loadout");
        if (OurDumps(game).Count > 0) names.Add("saved scripts");
        if (names.Count == 0 && PackedAgain(game).Count > 0) names.Add("game files packed again");
        if (names.Count == 0 && Wrote.AnyEmptyDir(game, OurPaths(packs))) names.Add("empty folders");
        return new(names, changed ? packs.ChangedOriginals() : new());
    }

    static bool Headed(string path) => File.ReadLines(path).FirstOrDefault("").TrimStart('\ufeff', ' ').StartsWith(IniHead, StringComparison.Ordinal);
    static bool FirstIsTheirs(string game) => LoaderConfig.First(game) is { } p && !Headed(p);
    /// <summary>The settings file in the game is ours: the app wrote it, or it is one the loader came with. One that a reset put back is not.</summary>
    static bool OurIni(string game) => File.Exists(Path.Combine(game, SbgLoader.Ini)) && !WasReset(game) && (LoaderConfig.WroteIt(game) || Headed(Path.Combine(game, SbgLoader.Ini)));

    // ---------- the reset ----------

    /// <param name="anyway">also while the Kratos loadout is on: the player's own items then stay as the loadout left them</param>
    public static Done Run(string game, bool anyway)
    {
        if (Loader.GameRunning(game)) throw new InvalidOperationException(LoaderInstall.GameRuns);
        if (!anyway && LoaderUse.RemoveBlock(game) is { } on) throw new InvalidOperationException(on);
        if (LoaderParts.Users(game) is { Count: > 0 } u) throw new InvalidOperationException($"{string.Join(", ", u)} needs the mod loader: turn it off first (nothing was changed).");
        LoaderInstall.CanWrite(game);
        List<string> log = new(), left = new();
        bool whole = true;
        void Part(string what, Action act)
        {
            try { act(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
            {
                whole = false;
                left.Add($"{what}: {ex.Message}");
            }
        }
        void Out(string rel) { var p = Path.Combine(game, rel); if (!File.Exists(p)) return; File.Delete(p); Wrote.Drop(game, rel); log.Add($"{rel}: removed"); }

        // the script files first (another mod's come back), our loader last: a break in between leaves a loader and this button
        Part("The script files", () =>
        {
            foreach (var l in Loader.Remove(game))
            {
                log.Add(l);
                if (l.Contains("left as it is", StringComparison.Ordinal)) left.Add(PackClash.LeftAlone(l[..l.IndexOf(':')].ToLowerInvariant()));
            }
        });
        Part("The Kratos loadout", () =>
        {
            var cfg = Path.Combine(game, Loadout.CfgGame);
            if (File.Exists(cfg)) Keep(cfg, $"loadout-{LoaderSwitch.Key(game)}.lua");   // the player's choice
            foreach (var f in LoadoutFiles) Out(f);
        });
        bool dev = DevDll(game);
        if (LoaderSwitch.CanGoBack(game)) Part("GoWR MIO", () => log.AddRange(LoaderSwitch.Back(game)));
        Part("GoWR MIO's settings", () => { if (File.Exists(Path.Combine(game, Loader.Ini)) && Loader.IniRestore(game) is { } l) { log.Add(l); if (l.Contains("left as it is")) left.Add(l + "."); } });
        if (!dev)
        {
            Part("The mod loader", () =>
            {
                if (!OurDll(game)) return;
                File.Delete(Path.Combine(game, SbgLoader.Dll));
                LoaderInstall.ForgetPut(game);
                log.Add($"{SbgLoader.Dll}: removed");
            });
            Part("Its settings", () =>
            {
                Out(Log);
                if (!OurIni(game)) return;
                var ini = Path.Combine(game, SbgLoader.Ini);
                if (LoaderConfig.IsOwn(game)) Keep(ini, $"sbg_loader-{LoaderSwitch.Key(game)}.yours.ini");
                if (FirstIsTheirs(game))
                {
                    LoaderInstall.Put(ini, File.ReadAllBytes(LoaderConfig.First(game)!), true);
                    log.Add($"{SbgLoader.Ini}: the file of before is back");
                }
                else Out(SbgLoader.Ini);
                LoaderConfig.Forget(game);
                LoaderParts.IniIsGone(game);
            });
        }
        Part("Saved scripts", () => { foreach (var f in OurDumps(game)) Out(f); });
        Part("The game's own files", () =>
        {
            foreach (var rel in PackedAgain(game))
            {
                LoaderInstall.Put(Path.Combine(game, rel), File.ReadAllBytes(Path.Combine(Originals, rel)), true);
                Matcher(game).Forget(rel);
                Wrote.Drop(game, rel);
                log.Add($"{rel}: the same bytes as before");
            }
        });
        Part("Empty folders", () => { if (Wrote.RemoveEmptyDirs(game, OurPaths(PackClash.Installed(game))) is > 0 and var n) log.Add($"{n} empty folder{(n == 1 ? "" : "s")} of ours removed"); });
        LoaderProof.Changed(game);
        if (whole) { Directory.CreateDirectory(Path.GetDirectoryName(Mark(game))!); File.WriteAllText(Mark(game), "1"); }
        return new(log, left, whole);

        void Keep(string from, string name)
        {
            var dir = Path.Combine(AppSettings.Dir, "saved");
            Directory.CreateDirectory(dir);
            File.Copy(from, Path.Combine(dir, name), overwrite: true);
            log.Add($"{Path.GetFileName(from)}: a copy is kept as {name}");
        }
    }

    /// <summary>The player asked for it: the game's own file from our saved copy over one that somebody changed after us.</summary>
    public static List<string> OriginalsBack(string game, IEnumerable<string> files)
    {
        if (Loader.GameRunning(game)) throw new InvalidOperationException(LoaderInstall.GameRuns);
        var log = new List<string>();
        foreach (var rel in files)
        {
            var to = Path.Combine(game, rel);
            var keep = Path.Combine(ModApplier.DefaultRecycle, $"{Path.GetFileName(rel)}.{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}.replaced");
            Directory.CreateDirectory(ModApplier.DefaultRecycle);
            if (File.Exists(to)) File.Copy(to, keep);
            LoaderInstall.Put(to, File.ReadAllBytes(Path.Combine(Originals, rel)), true);
            Wrote.Drop(game, rel);
            log.Add($"original back: {rel} (the other file is kept: {keep})");
        }
        return log;
    }
}
