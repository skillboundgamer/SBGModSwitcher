using System.IO;

namespace ModSwitcher2;

/// <summary>What the check found: Found = the other loader's receipt (OtherLoaderMarks) is there; Clash = files it saved that our mods also change.</summary>
/// Blocks = that loader is the one in the game: our mods do not use it (2.0.13, warn only).
public sealed record OtherLoaderResult(bool Found, List<string> Clash, bool StubInPlace, OtherLoaderInfo? Info = null, bool HookInPlace = false, bool Blocks = false)
{
    public const string NoClashText = "Another mod loader found, no clash with our mods.";

    /// <summary>The row text; null = nothing to show (no other loader). Never claims steps to remove it.</summary>
    public string? Text()
    {
        if (!Found) return null;
        var shown = string.Join(", ", Clash.Select(Path.GetFileName).Take(6)) + (Clash.Count > 6 ? $" and {Clash.Count - 6} more" : "");
        if (Blocks) return LoaderInstall.OtherLoaderText + (Clash.Count == 0 ? "" : $" Another mod also changed files our mods write: {shown}.");
        if (Info != null)   // a receipt: the version-based text
            return Info.Text(HookInPlace) + (Clash.Count == 0 ? "" : $" Another mod also changed files our mods write: {shown}.");
        if (Clash.Count == 0) return NoClashText;
        var t = $"Another mod loader found. These files clash with our mods: {shown}. Remove the other one first.";
        if (StubInPlace) t += " Our Kratos script is in place now: our plug-ins run, the other mod's Kratos script does not.";
        return t;
    }
}

/// <summary>
/// Finds another mod loader by the files it leaves (OtherLoaderMarks) and warns about files it shares with our mods (plan
/// 2026-11-17, batch C). READ ONLY: it never moves, deletes or edits a file. That loader keeps the originals of the files it
/// replaces in dated folders under OtherLoaderMarks.BackupDir; a file in that list that our presets or the loader chain also
/// write is a clash. Only its receipt tells that it is installed (2026-11-21): an uninstall keeps the backup folder, so that
/// folder alone is a leftover and counts as not installed.
/// ASSUMPTION: how a player uninstalls it is not checked, so no text names the steps.
/// </summary>
public static class OtherLoader
{
    const string KratosMain = @"mod\int9\gameart\scripts\characters\heroa00\main.lua";

    internal static string Norm(string p) => p.Replace('/', '\\').TrimStart('\\').ToLowerInvariant();

    /// <summary>The game file a preset step writes (lower case; null = none). Layouts: recipe [k, recipe, dest] · restore/rm [k, dest] · put [k, src, dest] · slot [k, wad, rel, mb] · kingvo [k, rel, mode].</summary>
    public static string? StepDest(string[] s)
    {
        if (s.Length == 0) return null;
        var dest = s[0] switch
        {
            "recipe" or "reciperestart" or "recipe2018" or "put"or "putrestart" or "slot" => s.Length > 2 ? s[2] : null,
            "restore" or "restorerestart" or "rm" or "kingvo" => s.Length > 1 ? s[1] : null,
            _ => null,
        };
        return dest != null && (dest.Contains('\\') || dest.Contains('/')) ? Norm(dest) : null;
    }

    /// <summary>Every game file our mods.json presets, installed packs and the loader chain may write (lower case, backslashes).</summary>
    public static HashSet<string> OurFiles(string dataRoot)
    {
        var set = new HashSet<string>();
        foreach (var f in Loader.Files) set.Add(Norm(f.Game));
        void Take(ModCatalog cat)
        {
            foreach (var g in cat.Groups) foreach (var p in g.Presets) foreach (var s in p.Steps)
            {
                if (StepDest(s) is { } dest) set.Add(dest);
            }
        }
        try { Take(ModCatalog.Load(DataRoot.CatalogPath(dataRoot))); } catch (Exception ex) when (ex is IOException or InvalidDataException) { }
        try { foreach (var p in Packs.List()) Take(PackManifest.FromFolder(p.Root, PackManifest.AppVersion).Catalog); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or PackError or UnauthorizedAccessException) { }
        return set;
    }

    /// <summary>
    /// The files the other loader's mod changed (lower case, relative to the game): every folder under its backup folder
    /// (<c>&lt;date&gt;</c>, <c>gamedata\&lt;date&gt;</c>, <c>legacy\&lt;date&gt;</c>; <c>legacy2018</c> holds no game paths) plus the file list
    /// of the receipt. null = not installed (no receipt; a backup folder alone is a leftover of an uninstall).
    /// </summary>
    public static HashSet<string>? BackupList(string gameRoot)
    {
        if (!OtherLoaderReceipt.Exists(gameRoot)) return null;
        var root = Path.Combine(gameRoot, OtherLoaderMarks.BackupDir);
        var rec = OtherLoaderReceipt.Files(gameRoot);
        var set = new HashSet<string>();
        // the receipt always lists its own Kratos script; our hook design leaves it alone, so it is no clash by itself
        if (rec != null) foreach (var f in rec) if (Norm(f) != Norm(KratosMain)) set.Add(Norm(f));
        if (!Directory.Exists(root)) return set;
        try
        {
            foreach (var top in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(top);
                if (name.Equals("legacy2018", StringComparison.OrdinalIgnoreCase)) continue;   // .bin files, not game paths
                bool group = name.Equals("gamedata", StringComparison.OrdinalIgnoreCase) || name.Equals("legacy", StringComparison.OrdinalIgnoreCase);
                foreach (var day in group ? Directory.EnumerateDirectories(top) : new[] { top })
                    foreach (var f in Directory.EnumerateFiles(day, "*", SearchOption.AllDirectories))
                        set.Add(Norm(Path.GetRelativePath(day, f)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return set;
    }

    /// <summary>B2: the game files this preset writes that the other loader's mod also changed (sorted, lower case); empty = no clash or no other loader. Reads files only.
    /// <paramref name="writes"/> (Apply's own step test) drops the steps that would write nothing (file already as wanted).</summary>
    public static List<string> ClashFor(string gameRoot, ModPreset p, Func<string[], bool>? writes = null)
    {
        var theirs = BackupList(gameRoot);
        if (theirs == null || theirs.Count == 0) return new();
        return p.Steps.Where(s => s.Length > 0 && (writes == null || writes(s))).Select(StepDest)
            .Where(d => d != null && theirs.Contains(d)).Select(d => d!).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    /// <summary>Reads files only. Runs off the UI thread, once per game folder.</summary>
    public static OtherLoaderResult Check(string gameRoot, string? dataRoot)
    {
        if (!OtherLoaderReceipt.Exists(gameRoot)) return new(false, new(), false);   // no receipt = not installed, leftovers or not
        var backup = BackupList(gameRoot);
        var info = OtherLoaderReceipt.Read(gameRoot);
        var ours = dataRoot == null ? new HashSet<string>(Loader.Files.Select(f => Norm(f.Game))) : OurFiles(dataRoot);
        var clash = (backup ?? new()).Where(ours.Contains).OrderBy(x => x, StringComparer.Ordinal).ToList();
        bool hook = File.Exists(Path.Combine(gameRoot, Loader.Files.First(f => f.Ours == "SBG hook").Game));
        return new(true, clash, clash.Contains(Norm(KratosMain)) && StubInPlace(gameRoot, dataRoot), info, hook, LoaderInstall.OtherLoaderIn(gameRoot));
    }

    /// <summary>True when the Kratos script in the game is our stub (same bytes as the app's copy).</summary>
    static bool StubInPlace(string gameRoot, string? dataRoot)
    {
        try
        {
            var stub = Loader.Files.First(f => Norm(f.Game) == Norm(KratosMain));
            if (dataRoot == null) return false;
            var want = Loader.SourceBytes(dataRoot, stub.Src); var dst = Path.Combine(gameRoot, KratosMain);
            return want != null && File.Exists(dst) && File.ReadAllBytes(dst).AsSpan().SequenceEqual(want);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Repair on every Switcher start (plan 5.3), off the UI thread. Only when this app installed its chain here and the other loader's
    /// receipt is there: it now owns core.color = say so and touch nothing; our hook missing = put the chain back (Loader.Install:
    /// dump fill, record first). Never writes a file of the other loader; never writes while the game runs. Returns log lines (empty = nothing to do).
    /// </summary>
    public static List<string> Repair(string gameRoot, string? dataRoot)
    {
        var log = new List<string>();
        if (LoaderInstall.OtherLoaderIn(gameRoot)) return log;   // the other loader runs: nothing of ours is put in beside it (2.0.13)
        if (!Loader.OtherLoaderActive(gameRoot) || dataRoot == null || Loader.Mine(gameRoot).Count == 0 || Loader.GameRunning(gameRoot)) return log;
        var info = OtherLoaderReceipt.Read(gameRoot);
        if (info is { OwnsColor: true }) { log.Add("Another mod now ships the file our hook uses: our Kratos mods stay off. " + info.Text(false)); return log; }
        var hook = Path.Combine(gameRoot, Loader.Files.First(f => f.Ours == "SBG hook").Game);
        if (File.Exists(hook) && Loader.Present(gameRoot)) return log;
        try { log.AddRange(Loader.Install(gameRoot, dataRoot)); log.Insert(0, "Repair: our Kratos hook was missing and was put back."); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        { log.Add("Repair: not done: " + ex.Message); }
        return log;
    }

    /// <summary>True when the other loader's backup folder is there without its receipt: leftovers of an uninstall (bug report line).</summary>
    public static bool Leftovers(string gameRoot) => !OtherLoaderReceipt.Exists(gameRoot) && Directory.Exists(Path.Combine(gameRoot, OtherLoaderMarks.BackupDir));

    /// <summary>--other-loader --game D [--data D] [--appdata D] : "found / clash / stub / text" lines (tests).</summary>
    public static int Cli(string game, string? data, TextWriter o)
    {
        var r = Check(game, data);
        o.WriteLine("found\t" + (r.Found ? "yes" : "no"));
        o.WriteLine("clash\t" + string.Join(";", r.Clash));
        o.WriteLine("stub\t" + (r.StubInPlace ? "yes" : "no"));
        o.WriteLine("receipt\t" + (r.Info == null ? "no" : "yes"));
        o.WriteLine("tested\t" + (r.Info == null ? "-" : r.Info.Tested ? "yes" : "no"));
        o.WriteLine("hook\t" + (r.HookInPlace ? "yes" : "no"));
        o.WriteLine("text\t" + (r.Text() ?? "-"));
        return 0;
    }
}
