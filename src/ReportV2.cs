using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ModSwitcher2;

/// <summary>
/// "Report a problem" v2 (release plan 2.0.5 step 2, research/switcher2/release_plan.md): one plain .txt the player can
/// read first. Versions, loader state, the file owner map, mods, log tails (load noise filtered), settings without
/// paths, the last Apply, and a crash section from the newest game crash dump. Facts only, no verdict text.
/// Scrubbed with <see cref="ReportText.Scrub"/>, capped at ~200 KB. No network code: the player copies the text.
/// Pure reads; build it off the UI thread.
/// </summary>
public static class ReportV2
{
    public const int Cap = 200_000, LineCap = 300;
    public const int NoteChars = 1500, NoteWrap = 100;
    const int ActivityTail = ReportText.ActivityTail, MioTail = ReportText.MioTail, LoaderTail = 40, CrashLines = 30;
    const long LogBytes = 4L << 20;   // our loader's log grows from run to run (it is never cut): only its end is read
    const string SbgLog = @"mod\sbg_loader.log";
    static readonly string[] FailWords = ReportText.FailWords;   // one copy, in ReportText
    static readonly Regex ActTime = new(@"^\d\d:\d\d:\d\d  ", RegexOptions.Compiled);
    static readonly Regex MioNoise = new(@"^(VS|LUA): (loading|dumping) file ", RegexOptions.Compiled);
    static readonly Regex SbgNoise = new(@"\[SBG\] (VS|LUA): dumping file ", RegexOptions.Compiled);
    static readonly Regex SbgStamp = new(@"^(?<t>\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\.\d{3} \[SBG\] ", RegexOptions.Compiled);
    static readonly Regex MioLuaLoad = new(@"^LUA: loading file ""(?<f>[^""]+)""", RegexOptions.Compiled);
    static readonly Regex Stamp = new(@"^\[(?<t>\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)(\.\d+)?\] \[(?<src>[^\]]+)\] \[(?<lvl>[^\]]+)\] (?<msg>.*)$", RegexOptions.Compiled);
    static readonly Regex ScriptLoad = new(@"load \(script\): (?<f>@?\S+)", RegexOptions.Compiled);

    /// <param name="Note">What the player wrote; null = nobody was asked (the section is left out).</param>
    /// <param name="Problem">The Activity lines of the Apply that failed, when the report is about one.</param>
    /// <param name="ModsOn">One line per mod that is on in the game, from the window; null = not known here.</param>
    /// <param name="Waiting">One line per change that waits for Apply.</param>
    public sealed record Input(string AppVersion, string Activity, string? Game, string? DataRoot,
                               string? UserDir, string? UserName, AppSettings? Settings,
                               string? PcName = null, string? Note = null, IReadOnlyList<string>? Problem = null,
                               IReadOnlyList<string>? ModsOn = null, IReadOnlyList<string>? Waiting = null);

    /// <summary>A piece of our own text, cleaned as the whole report is (Help's "Copy log").</summary>
    public static string CleanText(string text, string? game, string? userDir, string? userName, AppSettings? settings, string? pcName = null) =>
        ReportText.Scrub(text, game?.TrimEnd('\\', '/'), userDir, userName, pcName ?? Environment.MachineName, SettingsFolders(settings));

    public static string Build(Input i)
    {
        var sb = new StringBuilder();
        var game = string.IsNullOrWhiteSpace(i.Game) ? null : i.Game!.TrimEnd('\\', '/');
        bool found = GameLocator.IsGameDir(game);
        var act = i.Activity.Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        FileOwners? owners = found ? new FileOwners(game!, i.DataRoot) : null;

        sb.AppendLine(Brand.Name + " problem report (v2)");
        sb.AppendLine("Date: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
        int head = sb.Length;   // "What happened" goes in here, after the cleaning
        if (i.Problem is { Count: > 0 })
        {
            Section(sb, "The problem");
            foreach (var l in i.Problem.Take(30)) sb.AppendLine("  " + l.Trim());
        }
        Section(sb, "Versions");
        sb.AppendLine("  Switcher: " + i.AppVersion);
        sb.AppendLine("  Windows: " + System.Runtime.InteropServices.RuntimeInformation.OSDescription);
        sb.AppendLine("  Game folder found: " + (found ? "yes" : "no"));
        if (found)
        {
            sb.AppendLine("  Game exe: " + ExeText(Path.Combine(game!, GameLocator.ExeName)));
            sb.AppendLine("  Game running: " + (GameLocator.IsGameRunningIn(game!) ? "yes" : "no"));
        }

        FailedAndApply(sb, act);
        if (found)
        {
            Section(sb, "Crash (newest game crash dump)");
            foreach (var l in CrashLinesFor(game!, owners!)) sb.AppendLine("  " + l);
            Section(sb, "Loader state");
            foreach (var l in LoaderLines(game!)) sb.AppendLine("  " + l);
            Section(sb, "Kratos loadout and boss bars");
            sb.AppendLine("  " + LoadoutText(game!, i.DataRoot));
            sb.AppendLine("  " + BarText(game!));
            Section(sb, "File owner map (game root and mod folder)");
            foreach (var l in owners!.Lines()) sb.AppendLine("  " + l);
            Section(sb, "Game files this app has a backup of");
            foreach (var l in owners.ChangedGameFiles(i.DataRoot)) sb.AppendLine(l);
            Section(sb, "Clean-state check (old or foreign files)");
            foreach (var l in CleanLines(game!, i.DataRoot)) sb.AppendLine("  " + l);
        }

        Section(sb, "Mods");
        foreach (var l in ModLines(i.ModsOn == null)) sb.AppendLine("  " + l);
        if (i.ModsOn != null) ListSection(sb, "Mods on", i.ModsOn);
        if (i.Waiting != null) ListSection(sb, "Waiting for Apply", i.Waiting);
        Section(sb, "Settings");
        sb.AppendLine("  " + SettingsText(i.Settings));

        Section(sb, $"Activity log, last {ActivityTail} lines");
        foreach (var l in act.TakeLast(ActivityTail)) sb.AppendLine("  " + l.TrimEnd());
        if (found) GameLogs(sb, game!);

        // one very long log line (a loader's list of every loaded wad) must not fill the report: cut each line at 300
        // scrub first: a cut inside a path must never leave part of a user or folder name
        string Clean(string s) => CleanText(s, game, i.UserDir, i.UserName, i.Settings, i.PcName);
        string Cut(string s) => string.Join(Environment.NewLine, s.Replace("\r", "").Split('\n')
                                 .Select(l => l.Length > LineCap ? l[..LineCap] + " …" : l));
        var raw = sb.ToString();
        var text = Cut(Clean(raw[..head]));
        if (i.Note != null) text += NoteBlock(Clean(i.Note.Length > NoteChars ? i.Note[..NoteChars] : i.Note));
        text += Cut(Clean(raw[head..]));
        if (text.Length > Cap) text = text[..Cap] + Environment.NewLine + "(report cut at 200 KB)" + Environment.NewLine;
        return text;
    }

    static void Section(StringBuilder sb, string title) { sb.AppendLine(); sb.AppendLine("== " + title + " =="); }

    static void ListSection(StringBuilder sb, string title, IReadOnlyList<string> lines)
    {
        Section(sb, $"{title} ({lines.Count})");
        if (lines.Count == 0) sb.AppendLine("  none");
        foreach (var l in lines) sb.AppendLine("  " + l);
    }

    /// <summary>The player's words: already cleaned, wrapped so no line of theirs is cut off.</summary>
    static string NoteBlock(string note)
    {
        var sb = new StringBuilder();
        Section(sb, "What happened");
        var lines = note.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0) sb.AppendLine("  (nothing written)");
        foreach (var line in lines)
        {
            var rest = line;
            while (rest.Length > NoteWrap)
            {
                int at = rest.LastIndexOf(' ', NoteWrap);
                if (at <= 0) at = NoteWrap;
                sb.AppendLine("  " + rest[..at]);
                rest = rest[at..].TrimStart();
            }
            sb.AppendLine("  " + rest);
        }
        return sb.ToString();
    }

    /// <summary>The folders the settings name (the God of War (2018) copy, the mods folder, any later one), each with the
    /// name it gets in a report. The game folder has its own.</summary>
    internal static IEnumerable<(string Folder, string Tag)> SettingsFolders(AppSettings? s)
    {
        foreach (var (name, value) in PathSettings(s))
            if (name != nameof(AppSettings.GamePath))
                yield return (value, name == nameof(AppSettings.Gow2018Path) ? "<GOD OF WAR 2018>" : name == "ModsFolder" ? "<MODS FOLDER>" : "<FOLDER>");
    }

    static List<(string Name, string Value)> PathSettings(AppSettings? s)
    {
        var o = new List<(string, string)>();
        if (s == null) return o;
        try
        {
            foreach (var (name, v) in JsonSerializer.SerializeToNode(s)!.AsObject())
                if (v is JsonValue j && j.TryGetValue<string>(out var str) && (str.Contains('\\') || str.Contains('/'))) o.Add((name, str));
        }
        catch (Exception) { }
        return o;
    }

    /// <summary>The clean-state check (2.0.6) as report lines: winmm kind, receipt / leftovers of another loader, each stale and foreign file, hints.</summary>
    internal static List<string> CleanLines(string game, string? data)
    {
        var o = new List<string>();
        try
        {
            var r = CleanState.Check(game, data);
            o.Add($"winmm.dll: {r.OtherLoader.Winmm}, {r.OtherLoader.WinmmSize:N0} bytes; other loader receipt: {(r.OtherLoader.Receipt ? "yes" : "no")}; other loader leftovers: {(r.OtherLoader.Leftovers ? "yes" : "no")}");
            if (r.IsClean) o.Add("(no old or foreign files)");
            foreach (var s in r.Stale) o.Add($"stale\t{s.Path}\t{s.Fix}\t{s.Why}");
            foreach (var f in r.Foreign) o.Add($"foreign\t{f.Path}\t{f.Fix}\t{f.Why}");
            foreach (var h in r.Hints) o.Add("hint: " + h);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { o.Add("(check failed: " + ex.Message + ")"); }
        return o;
    }

    /// <summary>The "What failed" and "Last Apply" sections, from the Activity log lines.</summary>
    static void FailedAndApply(StringBuilder sb, List<string> act)
    {
        Section(sb, "What failed (from the Activity log)");
        var failed = act.Where(l => FailWords.Any(w => l.Contains(w, StringComparison.OrdinalIgnoreCase))).TakeLast(15).ToList();
        if (failed.Count == 0) sb.AppendLine("  (no failed line in this session)");
        foreach (var l in failed) sb.AppendLine("  " + l.Trim());
        Section(sb, "Last Apply");
        var apply = act.Where(l => History.IsApplyResult(ActTime.Replace(l, "", 1))).TakeLast(8).ToList();
        if (apply.Count == 0) sb.AppendLine("  (no Apply in this session)");
        foreach (var l in apply) sb.AppendLine("  " + l.Trim());
    }

    /// <summary>What the loadout file in the game says, and the plug-in's version there and in the app.</summary>
    static string LoadoutText(string game, string? data)
    {
        try
        {
            var s = Loadout.Read(game);
            var root = FileOwners.PacksReadOnly().Where(p => p.Info.Loadout).Select(p => p.Root).FirstOrDefault() ?? data ?? AppContext.BaseDirectory;
            var code = Loadout.Code(game, root);
            return "Kratos loadout: " + (!s.Exists ? "none" : $"{(s.On ? "on" : "off")}, rev {s.Rev}, {s.Glyphs.Count} glyphs")
                   + $"; plug-in in the game {code.Game ?? "none"}, in the app {(code.AppExists ? code.App : "none")}";
        }
        catch (Exception ex) { return "Kratos loadout: (could not read: " + ex.Message + ")"; }
    }

    /// <summary>The boss bar names and the on-screen messages switch of mod\live.lua. The names are the player's own words: one line.</summary>
    static string BarText(string game)
    {
        try
        {
            var names = Tweaks.BarNamesGet(game);
            var msgs = Tweaks.MsgsGet(game);
            return "Boss bar names: " + (names == null ? "not set up" : names.Trim().Length == 0 ? "the game's own" : "\"" + OneLine(names) + "\"")
                   + "; on-screen messages: " + (msgs == null ? "not set up" : msgs.Value ? "on" : "off");
        }
        catch (Exception ex) { return "Boss bar names: (could not read: " + OneLine(ex.Message) + ")"; }   // the message can hold the names
    }

    /// <summary>A player's own words can never start a new line, and so a new part, of the report.</summary>
    static string OneLine(string s) => Regex.Replace(s, @"[\p{C}\p{Zl}\p{Zp}]+", " ");

    /// <summary>Our loader's log (script dump lines left out), the MIO log (load noise left out) and the other loader's log (bad
    /// lines, then the last 15). The MIO section also stands when there is no log at all, so a report always says what was looked for.</summary>
    static void GameLogs(StringBuilder sb, string game)
    {
        var sbg = ReadLines(Path.Combine(game, SbgLog), LogBytes);
        if (sbg.Count > 0 || SbgLoader.IsOurs(Path.Combine(game, SbgLoader.Dll)))
        {
            Section(sb, $"SBG loader log (sbg_loader.log, script dump lines left out), last {MioTail}");
            if (sbg.Count == 0) sb.AppendLine("  (no sbg_loader.log found: the game did not start with the SBG loader yet)");
            else foreach (var l in Filter(sbg, SbgNoise, "script dump").TakeLast(MioTail)) sb.AppendLine("  " + l);
        }
        var mio = ReadLines(Path.Combine(game, "mod", "GOWR_MIO.log"));
        if (mio.Count > 0 || sbg.Count == 0)
        {
            Section(sb, $"GOWR MIO log ({mio.Count} lines; file load lines left out), last {MioTail}");
            if (mio.Count == 0) sb.AppendLine("  (no GOWR_MIO.log found)");
            foreach (var l in FilterMio(mio).TakeLast(MioTail)) sb.AppendLine("  " + l);
        }
        var sl = ReadLines(Path.Combine(game, "GOWR-Script-Loader.log"));
        if (sl.Count == 0) return;
        Section(sb, $"Other loader log (GOWR-Script-Loader.log, {sl.Count} lines), warnings, errors and failed lines, last {LoaderTail}");
        var bad = sl.Where(l => !l.Contains("] [info] ") || FailWords.Concat(new[] { "not loaded", "cannot" }).Any(w => l.Contains(w, StringComparison.OrdinalIgnoreCase))).TakeLast(LoaderTail).ToList();
        if (bad.Count == 0) sb.AppendLine("  (none)");
        foreach (var l in bad) sb.AppendLine("  " + l);
        Section(sb, "Other loader log, last 15 lines");
        foreach (var l in sl.TakeLast(15)) sb.AppendLine("  " + l);
    }

    /// <summary>MIO log lines without the per-file "loading / dumping" noise; the count of what was left out goes first.</summary>
    public static List<string> FilterMio(List<string> lines) => Filter(lines, MioNoise, "file load");

    static List<string> Filter(List<string> lines, Regex noiseRx, string what)
    {
        int noise = lines.Count(l => noiseRx.IsMatch(l));
        var keep = lines.Where(l => !noiseRx.IsMatch(l)).Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList();
        keep.Insert(0, $"({noise} {what} lines left out)");
        return keep;
    }

    static string ExeText(string exe)
    {
        try
        {
            var fi = new FileInfo(exe);
            var ver = FileVersionInfo.GetVersionInfo(exe).FileVersion;
            var vt = string.IsNullOrWhiteSpace(ver) || ver.Replace("0", "").Replace(",", "").Replace(".", "").Trim() == "" ? "" : $"version {ver}, ";
            return $"{vt}{fi.Length:N0} bytes, build stamp {PeStamp(exe)}";
        }
        catch (Exception ex) { return "(could not read: " + ex.Message + ")"; }
    }

    /// <summary>The PE header TimeDateStamp of an exe or dll, as a UTC date (identifies the game build).</summary>
    public static string PeStamp(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var b = new byte[4096];
        int n = fs.Read(b, 0, b.Length);
        int pe = BitConverter.ToInt32(b, 0x3C);
        if (pe <= 0 || pe + 12 > n || b[pe] != 'P' || b[pe + 1] != 'E') return "?";
        uint ts = BitConverter.ToUInt32(b, pe + 8);
        return $"{DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime:yyyy-MM-dd HH:mm} UTC (0x{ts:x8})";
    }

    static List<string> LoaderLines(string game)
    {
        var o = new List<string>();
        try
        {
            var winmm = Path.Combine(game, "winmm.dll");
            o.AddRange(OurLoaderLines(game));
            o.Add("MIO (winmm.dll + mod\\GOWR_MIO.ini): " + (GameLocator.HasModLoader(game) ? "yes" : "no"));
            o.Add(File.Exists(winmm) ? $"winmm.dll: {new FileInfo(winmm).Length:N0} bytes, sha256 {FileOwners.Sha(winmm)[..16]}" : "winmm.dll: none");
            var ini = Path.Combine(game, Loader.Ini);
            if (File.Exists(ini))
            {
                var t = File.ReadAllText(ini);
                o.Add($"MIO switches: dump lua={On(t, "dump", "lua")} vs={On(t, "dump", "visualscript")}, replace lua={On(t, "replace", "lua")} vs={On(t, "replace", "visualscript")}");
            }
            var v = OtherLoaderReceipt.Read(game);
            bool receipt = OtherLoaderReceipt.Exists(game);
            o.Add("Other loader receipt: " + (!receipt ? "no" : v == null ? "yes (could not read it)"
                : $"yes, mod {(v.ModVersion == "" ? "?" : v.ModVersion)}, payload {Short(v.Payload)}, loader {Short(v.LoaderSha)}, tested with this Switcher: {(v.Tested ? "yes" : "no")}"));
            o.Add("Other loader backup folder: " + (Directory.Exists(Path.Combine(game, OtherLoaderMarks.BackupDir)) ? "yes" : "no"));
            if (OtherLoader.Leftovers(game)) o.Add("Other loader leftovers (backup folder, no receipt): it counts as not installed");
            var sl = Path.Combine(game, "GOWR-Script-Loader.ini");
            o.Add("Other loader ini (GOWR-Script-Loader.ini): " + (File.Exists(sl) ? "yes" : "no"));
            var mine = Loader.Mine(game);
            o.Add($"Our loader files (records of this app): {mine.Count}");
            foreach (var r in mine)
            {
                var p = Path.Combine(game, r.Game);
                string state = !File.Exists(p) ? "MISSING" : r.Matches(FileOwners.Sha(p)) ? "matches" : "CHANGED";
                o.Add($"  {r.Game}  sha256 {Short(r.Sha)}  {state}{(r.Backup != null ? ", backup kept" : "")}");
            }
            o.Add("Our Kratos stub wanted: " + (Loader.StubWanted(game) ? "yes" : "no (hook mode)"));
            o.Add("Loader problem: " + (Loader.Problem(game) ?? "none"));
        }
        catch (Exception ex) { o.Add("(could not read the loader state: " + ex.Message + ")"); }
        return o;
    }

    /// <summary>Which loader runs the scripts, the app's own words for the state, and our loader's file, version and switches.</summary>
    static List<string> OurLoaderLines(string game)
    {
        var o = new List<string>();
        var dll = Path.Combine(game, SbgLoader.Dll);
        var v = SbgLoader.Info(dll);
        var kind = SbgLoader.Effective(game);
        var st = LoaderInstall.State(game);
        o.Add("Loader that runs: " + SbgLoader.Name(kind) + (kind == SbgLoader.Sbg ? $" {v?.Version}" : ""));
        o.Add($"Loader check: {(st.Ok ? "ok" : "not ok")} ({st.Status})");
        o.Add(v == null ? "version.dll: none" : $"version.dll: {(v.Ours ? $"{SbgLoader.ProductName} {v.Version}{(v.Player ? " (player build)" : "")}" : "not ours")}, "
                                              + $"{new FileInfo(dll).Length:N0} bytes, sha256 {FileOwners.Sha(dll)[..16]}");
        bool ini = File.Exists(Path.Combine(game, SbgLoader.Ini));
        if (ini || v is { Ours: true })
            o.Add($"SBG loader ini ({SbgLoader.Ini}): {(ini ? "yes" : "no")}, mode={(SbgLoader.IniMode(game) is { Length: > 0 } m ? m : "auto")}, "
                  + string.Join(", ", new[] { "replace_lua", "replace_vs", "dump_lua", "dump_vs" }.Select(k => $"{k}={(SbgLoader.IniOn(game, k) ? 1 : 0)}")));
        return o;
    }

    static string On(string ini, string sec, string key) => Loader.IniOn(ini, sec, key) ? "1" : "0";
    static string Short(string s) => s.Length > 16 ? s[..16] : s == "" ? "?" : s;

    static List<string> ModLines(bool hint)
    {
        var o = new List<string>();
        try
        {
            var packs = FileOwners.PacksReadOnly();   // read only: never Packs.List here (it deletes hidden folders)
            o.Add($"Installed packs: {packs.Count}");
            foreach (var (_, info) in packs) o.Add($"  {info.Id}  version {info.Version}  ({info.Groups.Count} mod{(info.Groups.Count == 1 ? "" : "s")}: {string.Join(", ", info.Groups)})");
        }
        catch (Exception ex) { o.Add("(could not read the packs: " + ex.Message + ")"); }
        if (hint) o.Add("On / off per mod: see the Activity lines and the owner map (OURS files in the game = applied).");
        return o;
    }

    static string SettingsText(AppSettings? s)
    {
        if (s == null) return "(none)";
        try
        {
            var node = JsonSerializer.SerializeToNode(s)!.AsObject();
            node.Remove(nameof(AppSettings.GamePath));   // no paths
            foreach (var (name, _) in PathSettings(s)) node.Remove(name);
            return node.ToJsonString();
        }
        catch (Exception ex) { return "(could not read: " + ex.Message + ")"; }
    }

    /// <summary>All lines of a log the game may still hold open (shared read). Empty on any problem. tail = only the lines in the
    /// last so many bytes (0 = all).</summary>
    public static List<string> ReadLines(string path, long tail = 0)
    {
        var lines = new List<string>();
        try
        {
            if (!File.Exists(path)) return lines;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            bool cut = tail > 0 && fs.Length > tail;
            if (cut) fs.Seek(-tail, SeekOrigin.End);
            using var rd = new StreamReader(fs);
            if (cut) rd.ReadLine();   // the half line at the cut
            string? line;
            while ((line = rd.ReadLine()) != null) lines.Add(line);
        }
        catch (Exception) { }
        return lines;
    }

    /// <summary>The crash section: dump facts, stack modules with owner tags, a known-address fact, the loader's own
    /// crash report when it is from the same time, the loader log lines before the crash and the files loaded last.</summary>
    public static List<string> CrashLinesFor(string game, FileOwners owners)
    {
        var o = new List<string>();
        var dmp = CrashInfo.Newest(game);
        if (dmp == null) { o.Add("(no crash dump in .crashdata\\reports)"); return o; }
        DateTime when = dmp.LastWriteTime;
        try
        {
            var r = CrashInfo.Read(dmp.FullName, p => CrashInfo.TagModule(p, game));
            when = r.Time;
            o.Add($"Dump: {r.File}  time {r.Time:yyyy-MM-dd HH:mm:ss}  ({dmp.Length:N0} bytes, {CrashAge(r.Time)})");
            o.Add($"Exception 0x{r.Code:X8} at {r.Where}");
            if (r.AccessText != null) o.Add(r.AccessText);
            if (r.Known != null) o.Add(r.Known);
            o.Add("Modules on the crashing stack (hits, owner):");
            foreach (var (m, tag, n) in r.StackModules.Take(15)) o.Add($"  {m}  {n}  {tag}");
        }
        catch (Exception ex) { o.Add($"Dump: {dmp.Name}  (could not read: {ex.Message})"); }
        LoaderCrashBlock(o, game, owners, when);
        if (!SbgLinesBefore(o, game, owners, when)) LoaderLinesBefore(o, game, owners, when);
        MioLoadedLast(o, game, owners, when);
        return o;
    }

    /// <summary>The other loader's own crash report, newest block; says whether it is within 10 min of the dump.</summary>
    static void LoaderCrashBlock(List<string> o, string game, FileOwners owners, DateTime when)
    {
        var crashLog = ReadLines(Path.Combine(game, "GOWR-Script-Loader-Crash.log"));
        int start = crashLog.FindLastIndex(l => l.StartsWith("====") && l.Contains("crash report"));
        if (start >= 0)
        {
            var block = crashLog.Skip(start).ToList();
            var tline = block.FirstOrDefault(l => l.StartsWith("Time: ")) ?? "";
            bool near = DateTime.TryParseExact(tline.Length >= 25 ? tline.Substring(6, 19) : "", "yyyy-MM-dd HH:mm:ss",
                                               CultureInfo.InvariantCulture, DateTimeStyles.None, out var bt)
                        && Math.Abs((bt - when).TotalMinutes) <= 10;
            o.Add("");
            o.Add("Other loader crash report (GOWR-Script-Loader-Crash.log), newest block, "
                  + (near ? "same time as the dump:" : "NOT the same time as the dump (another crash or a first-chance report):"));
            foreach (var l in block.Skip(1).TakeWhile(l => !l.StartsWith("Registers:"))) o.Add("  " + l.Trim());
            int st = block.FindIndex(l => l.StartsWith("Stack:"));
            if (st >= 0) foreach (var l in block.Skip(st).TakeWhile(l => !l.StartsWith("Last ")).Take(20)) o.Add("  " + l.Trim());
            int ev = block.FindIndex(l => l.StartsWith("Last ") && l.Contains("events"));
            if (ev >= 0)
            {
                o.Add("  Last events before the crash (owner tag first):");
                foreach (var l in block.Skip(ev + 1).Where(l => l.Trim().Length > 0).TakeLast(CrashLines)) o.Add("    " + TagLine(l.Trim(), owners));
            }
        }
    }

    /// <summary>The last lines of our loader's log from the run that crashed. A run starts with a "loader: version.dll ... GoWR.exe"
    /// line; lines a script prints have no time stamp, so the run and the first line after the crash bound them. false = no such run.</summary>
    static bool SbgLinesBefore(List<string> o, string game, FileOwners owners, DateTime when)
    {
        var lines = ReadLines(Path.Combine(game, SbgLog), LogBytes);
        DateTime? Time(string l) => SbgStamp.Match(l) is { Success: true } m
            && DateTime.TryParseExact(m.Groups["t"].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
        bool Start(string l) => l.Contains("[SBG] loader: version.dll ", StringComparison.Ordinal) && l.Contains(@"\GoWR.exe", StringComparison.OrdinalIgnoreCase);
        var limit = when.AddSeconds(2);
        int from = lines.FindLastIndex(l => Start(l) && Time(l) <= limit);
        if (from < 0 || Time(lines[from]) < when.AddHours(-24)) return false;   // an old run: the loader was not in the crashed one
        var run = lines.Skip(from).TakeWhile(l => Time(l) is not { } t || t <= limit).Where(l => l.Trim().Length > 0 && !SbgNoise.IsMatch(l)).ToList();
        o.Add("");
        o.Add($"From sbg_loader.log: last {Math.Min(CrashLines, run.Count)} lines of the run that started {Time(lines[from]):yyyy-MM-dd HH:mm:ss}, up to the crash time (owner tag first):");
        foreach (var l in run.TakeLast(CrashLines)) o.Add("  " + (Time(l) == null && !l.Contains("[SBG]") ? $"{"lua",-7} {l}" : TagLine(l, owners)));
        return true;
    }

    /// <summary>The other loader's log lines (with time stamps) up to the crash time, from this run's or the previous run's log.</summary>
    static void LoaderLinesBefore(List<string> o, string game, FileOwners owners, DateTime when)
    {
        var before = new List<string>();
        foreach (var name in new[] { "GOWR-Script-Loader.log", "GOWR-Script-Loader.previous.log" })
        {
            var lines = ReadLines(Path.Combine(game, name));
            var hit = lines.Where(l => Stamp.Match(l) is { Success: true } m
                                       && DateTime.TryParseExact(m.Groups["t"].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                                       && t <= when.AddSeconds(2) && t >= when.AddMinutes(-10)).ToList();
            if (hit.Count == 0) continue;
            before.Add($"From {name}: last {Math.Min(CrashLines, hit.Count)} lines up to the crash time (owner tag first):");
            foreach (var l in hit.TakeLast(CrashLines)) before.Add("  " + TagLine(l, owners));
            break;
        }
        o.Add("");
        if (before.Count == 0) o.Add("Loader log: no lines from the 10 minutes before the crash (log of a later run, or no loader with a log).");
        o.AddRange(before);
    }

    /// <summary>Files loaded last according to the MIO log (only meaningful when the log is from the crashed run).</summary>
    static void MioLoadedLast(List<string> o, string game, FileOwners owners, DateTime when)
    {
        var mio = ReadLines(Path.Combine(game, "mod", "GOWR_MIO.log"));
        var loads = mio.Select(l => MioLuaLoad.Match(l)).Where(m => m.Success).Select(m => m.Groups["f"].Value).TakeLast(10).ToList();
        if (loads.Count > 0)
        {
            var mioTime = SafeTime(Path.Combine(game, "mod", "GOWR_MIO.log"));
            o.Add("");
            o.Add($"Lua files loaded last (GOWR_MIO.log, written {mioTime:yyyy-MM-dd HH:mm}{(mioTime < when.AddMinutes(-10) || mioTime > when.AddMinutes(10) ? ", NOT the crash run" : "")}):");
            foreach (var f in loads) o.Add($"  {owners.TagScript(f),-7} {f}");
        }
    }

    static DateTime SafeTime(string p) { try { return File.GetLastWriteTime(p); } catch (Exception) { return DateTime.MinValue; } }

    static string CrashAge(DateTime t)
    {
        var d = DateTime.Now - t;
        return d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min ago" : d.TotalDays < 2 ? $"{(int)d.TotalHours} h ago" : $"{(int)d.TotalDays} days ago";
    }

    /// <summary>One log line with an owner tag in front: the script of a "load (script)" line, OURS for an [SBG] line,
    /// "lua" for other script prints, "loader" for the loader's own lines.</summary>
    public static string TagLine(string line, FileOwners owners)
    {
        string tag;
        var m = ScriptLoad.Match(line);
        if (m.Success) tag = owners.TagScript(m.Groups["f"].Value);
        else if (line.Contains("[SBG]")) tag = FileOwners.Ours;
        else if (line.Contains("[lua]") || line.Contains("print:")) tag = "lua";
        else tag = "loader";
        return $"{tag,-7} {line}";
    }
}
