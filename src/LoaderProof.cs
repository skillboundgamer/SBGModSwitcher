using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModSwitcher2;

/// <summary>
/// Did the loader run in the last game start? Reads mod\sbg_loader.log backwards (at most 8 MB) to the last start of GoWR.exe and says it in one
/// line. One start = a line "loader: version.dll X loaded, exe ...\GoWR.exe", then its on / OFF lines. A quarter of a second later the game's
/// crash handler writes a block of its own, with "OFF unknown game exe" on every part: that says nothing about the game, so the parts are read
/// only up to the next head, and all the rest up to the next start of GoWR.exe. No path of the log is ever shown. Off the UI thread.
/// </summary>
public static class LoaderProof
{
    /// <param name="Card">id in LoaderCards.All ("ok" = it ran)</param>
    /// <param name="Block">the lines of that start (the problem report)</param>
    public sealed record Result(string Card, string Line, string Button, List<string> Block);

    const int MaxBytes = 8 * 1024 * 1024;
    const int StartTakes = 3;   // minutes from Play to the loader's first line, Steam included
    static readonly Regex HeadRx = new(@"^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}) \[SBG\] loader: version\.dll \S+ loaded, exe (.*)$");
    static readonly Regex OursRx = new(@"^public (\d+)$");

    // ---------- the two times the app knows ----------

    sealed class Times { public DateTime Changed { get; set; } public DateTime Played { get; set; } }
    static string TimesPath(string game) => Path.Combine(AppSettings.Dir, "loader", $"times-{LoaderSwitch.Key(game)}.json");

    static Times Load(string game)
    {
        try { return File.Exists(TimesPath(game)) ? JsonSerializer.Deserialize<Times>(File.ReadAllText(TimesPath(game))) ?? new() : new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    static void Save(string game, Action<Times> change)
    {
        try
        {
            var t = Load(game);
            change(t);
            Directory.CreateDirectory(Path.GetDirectoryName(TimesPath(game))!);
            File.WriteAllText(TimesPath(game), JsonSerializer.Serialize(t));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // only the line about the last start is less exact then
    }

    /// <summary>The app changed the loader or its settings: an older start proves nothing about it.</summary>
    public static void Changed(string game) => Save(game, t => t.Changed = DateTime.Now);
    /// <summary>The app saw the game run (at = when that program started). The Play button alone notes nothing: it only asks Steam, and a
    /// start nobody saw (cancelled, or Steam downloads an update first) is never called a fault.</summary>
    public static void Played(string game, DateTime? at = null) => Save(game, t => t.Played = at ?? DateTime.Now);

    /// <summary>The watcher found a GoWR.exe: noted when it is the one of this folder. Its own start time counts, not the moment it was seen
    /// (the app can be opened hours later). A program Windows tells nothing about is not noted: no start seen, never a fault. Off the UI thread.</summary>
    public static void Seen(string game, uint pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            if (string.Equals(p.MainModule?.FileName, Path.GetFullPath(Path.Combine(game, GameLocator.ExeName)), StringComparison.OrdinalIgnoreCase)) Played(game, p.StartTime);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
    }

    // ---------- the log ----------

    /// <summary>The lines from the last start of GoWR.exe to the end; empty = none found; null = none in the last 8 MB of a longer log.</summary>
    static List<string>? LastStart(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);   // the game may be writing it
            for (long size = 256 * 1024; ; size *= 4)
            {
                long take = Math.Min(Math.Min(size, MaxBytes), f.Length);
                f.Seek(-take, SeekOrigin.End);
                var buf = new byte[take];
                f.ReadExactly(buf);
                var lines = Encoding.UTF8.GetString(buf).Split('\n').Select(l => l.TrimEnd('\r')).ToList();
                if (take < f.Length && lines.Count > 0) lines.RemoveAt(0);   // cut in the middle
                int at = lines.FindLastIndex(IsGame);
                if (at >= 0) return lines.GetRange(at, lines.Count - at);
                if (take == f.Length) return new();
                if (take == MaxBytes) return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(); }
    }

    static bool IsGame(string line) => HeadRx.Match(line) is { Success: true } m && m.Groups[2].Value.EndsWith(GameLocator.ExeName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The answer about the last start. changed / played: null = the times the app kept (tests give their own).</summary>
    public static Result Read(string game, string? dataRoot = null, DateTime? now = null, DateTime? changed = null, DateTime? played = null)
    {
        var times = Load(game);
        var today = now ?? DateTime.Now;
        var since = changed ?? times.Changed;
        var play = played ?? times.Played;
        if (play > today.AddMinutes(-StartTakes)) play = default;   // that start is still on its way: no line yet is no fault
        var found = LastStart(Path.Combine(game, "mod", "sbg_loader.log"));
        var block = found ?? new();
        DateTime? start = block.Count > 0 && DateTime.TryParseExact(HeadRx.Match(block[0]).Groups[1].Value, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

        Result Say(string card, string? line = null) => new(card, line ?? LoaderCards.All[card].Line ?? LoaderCards.All[card].Title, LoaderCards.All[card].Button, block);

        if (found == null) return Say("norun");   // the log is longer than what is read: not seen, no fault
        if (start == null || start < since)
            return play > since && (start == null || play > start) ? Say("pnolog") : Say("norun");
        if (play > start.Value.AddMinutes(1)) return Say("pnolog");   // a later start left no line

        int next = block.FindIndex(1, l => HeadRx.IsMatch(l));
        var parts = next < 0 ? block : block.GetRange(0, next);
        var rest = next < 0 ? new List<string>() : block.Skip(next + 1).SkipWhile(l => l.Contains(": OFF unknown game exe", StringComparison.Ordinal)).Where(l => l.Trim().Length > 0).ToList();
        bool Part(string text) => parts.Any(l => l.Contains("[SBG] " + text, StringComparison.Ordinal));

        if (Part("scripts: OFF winmm.dll loader present (MIO)")) return Say("pmio");
        if (Part("scripts: OFF winmm.dll loader present")) return Say("pwinmm");
        if (Part("scripts: OFF unknown game exe")) return Say("pnewgame");
        if (Part("scripts: OFF")) return Say("poff");
        if (LoaderParts.Needed(game).FirstOrDefault(p => p.Proof.Length > 0 && !Part(p.Proof)) is { } miss)
            return Say("ppart", miss.Name == "attack" ? null : $"{char.ToUpperInvariant(miss.Words[0])}{miss.Words[1..]} are off");

        var clock = start.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
        bool hasLive = File.Exists(Path.Combine(game, "mod", "live.lua"));   // none = no script of ours to wait for
        bool prints = SbgLoader.IniOn(game, "print");   // the player can switch the scripts' own lines off: then nothing more comes, and that is no fault
        if (prints && (next < 0 ? !block.Any(l => l.Contains(" file \"", StringComparison.Ordinal)) : rest.Count == 0))
            // the first line of the game comes seconds after the loader's: a start that is still young, or a game that runs, did not close
            return start.Value.AddMinutes(StartTakes) > today || Loader.GameRunning(game) ? Say("early", $"The loader ran at {clock}." + (hasLive ? " Load a save to start the mods." : "")) : Say("pcrash");
        var live = block.Select(l => Regex.Match(l, @"^\[SBG\] live\.lua loaded, version (.+)$")).FirstOrDefault(m => m.Success)?.Groups[1].Value.Trim();
        bool ourLive = Loader.Mine(game).Any(r => r.Game.Equals(@"mod\live.lua", StringComparison.OrdinalIgnoreCase));
        if (prints && live == null && hasLive) return Say("early", $"The loader ran at {clock}. Load a save to start the mods.");
        if (live != null && ourLive && !OursRx.IsMatch(live)) return Say("pscript");

        var (loaded, failed) = Mods(game, dataRoot, block);
        if (failed != null) return Say("pmod", LoaderCards.All["pmod"].Title.Replace("{mod}", failed));
        var day = start.Value.Date == today.Date ? "today" : "on " + start.Value.ToString("d MMMM", CultureInfo.InvariantCulture);
        var line = $"The loader ran {day} at {clock}.";
        if (LoaderParts.Needed(game).Any(p => p.Name == "attack")) line += " Exact turns on.";
        if (loaded > 0) line += loaded == 1 ? " 1 mod loaded." : $" {loaded} mods loaded.";
        return Say(LoaderCards.Ok, line);
    }

    /// <summary>The mods that left a sign in this start (their script file loaded, or a file of theirs in mod\int9 replaced), and the first one
    /// whose script file is there and did not load. A place of the game not visited yet gives no sign: that is never called a fault.</summary>
    static (int Loaded, string? Failed) Mods(string game, string? dataRoot, List<string> block)
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase), bad = new(StringComparer.OrdinalIgnoreCase);
        foreach (var l in block)
        {
            if (Regex.Match(l, @"^\[SBG\] plug-in (\S+) loaded,") is { Success: true } a) { seen.Add(@"mod\" + a.Groups[1].Value); bad.Remove(@"mod\" + a.Groups[1].Value); }
            else if (Regex.Match(l, @"^\[SBG\] plug-in (\S+) not loaded: (.*)$") is { Success: true } b && !b.Groups[2].Value.StartsWith("cannot open", StringComparison.Ordinal)) bad.Add(@"mod\" + b.Groups[1].Value);
            else if (Regex.Match(l, "replacing file \"([^\"]+)\"") is { Success: true } c) seen.Add(c.Groups[1].Value.Replace('/', '\\'));
        }
        int loaded = 0;
        string? failed = null;
        foreach (var (root, info) in FileOwners.PacksReadOnly())
        {
            List<ModGroup> groups;
            try { groups = PackClash.GroupsOf(root, info.Id); } catch (Exception ex) when (ex is IOException or PackError or InvalidDataException or UnauthorizedAccessException) { continue; }
            var m = new ModMatcher(game, root);
            foreach (var g in groups)
            {
                int on = m.Check(g, true);
                if (on < 0 || on == g.Vanilla) continue;
                var files = g.Presets[on].Steps.Where(s => s[0] is "put" or "putrestart" or "recipe" or "reciperestart").Select(OtherLoader.StepDest).OfType<string>().ToList();
                if (files.Any(bad.Contains)) failed ??= g.Name;
                else if (files.Any(seen.Contains)) loaded++;
            }
        }
        return (loaded, failed);
    }
}
