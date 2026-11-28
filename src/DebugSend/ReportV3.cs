using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ModSwitcher2;

/// <summary>
/// Problem report v3 (debug build only; research plan "auto crash send", sections 3 and 4): one plain text with the
/// facts of v2 plus older runs of the activity log, graphics card and RAM, recent crashes, the version of every game
/// file a mod may touch and each mod's preset. Every line is scrubbed (<see cref="ReportScrub"/>) and cut at 300;
/// the whole text stays under 200,000 characters, and says what it left out. No network code. Reads files only; build
/// it off the UI thread. The text is <see cref="Report.Text"/>: the preview shows exactly that.
/// </summary>
public static class ReportV3
{
    public const int Cap = 200_000, LineCap = 300;
    public const int ActivityLines = 600, ActivityChars = 60_000, LogChars = 60_000, CrashChars = 40_000;
    public const int LoaderLinesMax = 150, ModLinesMax = 100, NoteChars = 500, NoteLines = 10;
    const int NoteReserve = 700, HeadReserve = 600, ActivityTailBytes = 4 << 20;
    const string Nl = "\r\n", CodeLetters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    // how the app logs the end of an apply: a mod or tweak that was written, left as it was or failed (" failed:" also
    // takes the other failed actions, such as a pack install), and the Kratos loadout's own success line
    static readonly string[] ApplyResults = { ": done", ": no change", " failed:", "Kratos loadout: written" };

    static ReportV3() => CrashInfo.KnownAddresses[0xE8DC25] = "known address: D3D Device Crash box, does not name the cause";

    public sealed record Input(string AppVersion, string SessionActivity, string? Game, string? DataRoot, string? UserDir,
                               string? UserName, string? PcName, AppSettings? Settings)
    {
        public string Trigger { get; init; } = "manual";
        public uint? ExitCode { get; init; }
        public string? Code { get; init; }
        public string? EditionLine { get; init; }
        /// <summary>The mods as the window shows them; null = read them from the files.</summary>
        public List<string>? ModState { get; init; }
        public int Cap { get; init; } = ReportV3.Cap;
        public long HashLimit { get; init; } = ReportFacts.HashLimit;
    }

    /// <summary>A built report. Only the player note changes after the build.</summary>
    public sealed class Report
    {
        readonly ReportScrub _scrub;
        public string Code { get; }
        public string Head { get; }
        public string Body { get; }
        public long HashedBytes { get; init; }
        public int HashedFiles { get; init; }
        internal Report(string code, string head, string body, ReportScrub scrub) { Code = code; Head = head; Body = body; _scrub = scrub; }

        /// <summary>The note section; it sits between <see cref="Head"/> and <see cref="Body"/>.</summary>
        public string NoteBlock(string? note)
        {
            var t = _scrub.Apply((note ?? "").Replace("\r", "").Trim());   // scrub first: a cut must not leave half a name
            if (t.Length > NoteChars) t = t[..NoteChars];
            var lines = t.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (lines.Count > NoteLines) { lines[NoteLines - 1] = string.Join(" ", lines.Skip(NoteLines - 1)); lines.RemoveRange(NoteLines, lines.Count - NoteLines); }
            if (lines.Count == 0) lines.Add("(none)");
            var sb = new StringBuilder(Nl + "== Player note ==" + Nl);
            foreach (var l in lines) sb.Append(CapLine("  " + l)).Append(Nl);
            return sb.ToString();
        }

        public string Text(string? note) => Head + NoteBlock(note) + Body;
    }

    enum Kind { Keep, Activity, GameLog, FileList }

    sealed class Sec
    {
        public string Title = "";
        public List<string> Lines = new();
        public Kind Kind;
        public int Cut;   // lines the total limit took out
        public int Size => Title.Length + 10 + Lines.Sum(l => l.Length + 2);
    }

    public static string NewCode() =>
        "SBG-" + new string(Enumerable.Range(0, 6).Select(_ => CodeLetters[RandomNumberGenerator.GetInt32(CodeLetters.Length)]).ToArray());

    public static Report Build(Input i)
    {
        var game = string.IsNullOrWhiteSpace(i.Game) ? null : i.Game!.TrimEnd('\\', '/');
        bool found = GameLocator.IsGameDir(game);
        var scrub = new ReportScrub(game, i.UserDir, i.UserName, i.PcName);
        var owners = found ? new FileOwners(game!, i.DataRoot) : null;
        var hasher = new ReportFacts.Hasher(i.HashLimit);
        var act = ActivityLog(i.SessionActivity);
        var secs = new List<Sec>();
        Sec Add(string title, IEnumerable<string> lines, Kind kind = Kind.Keep)
        {
            // scrub the whole section before any cut, then indent and cap each line
            var text = scrub.Apply(string.Join("\n", lines.Select(l => l.Replace("\r", ""))));
            var s = new Sec { Title = title, Kind = kind };
            if (text.Length > 0) s.Lines = text.Split('\n').Select(l => CapLine("  " + l.TrimEnd())).ToList();
            secs.Add(s);
            return s;
        }

        Add("Versions", Versions(i, game, found));
        var failed = act.Where(l => ReportText.FailWords.Any(w => l.Contains(w, StringComparison.OrdinalIgnoreCase))).TakeLast(15).ToList();
        Add("What failed (from the Activity log)", failed.Count > 0 ? failed : new() { "(no failed line in activity.log)" });
        var apply = act.Where(l => ApplyResults.Any(w => l.Contains(w, StringComparison.OrdinalIgnoreCase))).TakeLast(8).ToList();
        Add("Last Apply", apply.Count > 0 ? apply : new() { "(no Apply in activity.log)" });
        if (found)
        {
            KeepStart(Add("Crash", CrashLines(i, game!, owners!)), int.MaxValue, CrashChars);
            var loader = ReportV2.V3LoaderLines(game!);
            loader.Add("Clean-state check (old or foreign files):");
            loader.AddRange(ReportV2.CleanLines(game!, i.DataRoot).Select(l => "  " + l));
            KeepStart(Add("Loader state and clean-state check", loader), LoaderLinesMax, int.MaxValue);
            Add("Game file versions", ReportFacts.GameFiles(game!, i.DataRoot, hasher), Kind.FileList);
            Add("File owner map (game root and mod folder)", owners!.Lines(), Kind.FileList);
        }
        KeepStart(Add("Mods", Mods(i, game, found)), ModLinesMax, int.MaxValue);
        Add("Settings", new[] { ReportV2.V3SettingsText(i.Settings) });
        var activity = Add($"Activity log, last {ActivityLines} lines of activity.log (all runs)", act.TakeLast(ActivityLines), Kind.Activity);
        KeepEnd(activity, ActivityChars);
        if (found) GameLogs(game!, Add);

        var cut = FitTotal(secs, i.Cap - HeadReserve - NoteReserve);
        var code = i.Code ?? NewCode();
        var head = new StringBuilder();
        head.Append("SBG Mod Switcher problem report (v3)").Append(Nl);
        head.Append("Report code: ").Append(code).Append(Nl);
        head.Append("Trigger: ").Append(i.Trigger == "crash" ? "crash" : "manual").Append(Nl);
        head.Append("Build: debug build, ").Append(i.AppVersion).Append(Nl);
        head.Append("Date: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm")).Append(" (local time)").Append(Nl);
        if (cut != null) head.Append("Cut to fit: ").Append(cut).Append(Nl);

        var body = new StringBuilder();
        foreach (var s in secs)
        {
            body.Append(Nl).Append("== ").Append(s.Title).Append(" ==").Append(Nl);
            foreach (var l in s.Lines) body.Append(l).Append(Nl);
        }
        return new Report(code, head.ToString(), body.ToString(), scrub) { HashedBytes = hasher.Spent, HashedFiles = hasher.Files };
    }

    static string CapLine(string l) => l.Length > LineCap ? l[..(LineCap - 2)] + " …" : l;

    // ---------- sections ----------

    static List<string> Versions(Input i, string? game, bool found)
    {
        var o = new List<string> { "Switcher: " + i.AppVersion };
        if (i.EditionLine != null) o.Add("Edition: " + i.EditionLine);
        o.Add("Windows: " + System.Runtime.InteropServices.RuntimeInformation.OSDescription);
        o.Add("Game folder found: " + (found ? "yes" : "no"));
        if (found) o.Add("Game exe: " + ReportV2.V3ExeText(Path.Combine(game!, GameLocator.ExeName)));
        o.AddRange(ReportFacts.Graphics());
        o.Add(ReportFacts.Ram());
        return o;
    }

    static List<string> CrashLines(Input i, string game, FileOwners owners)
    {
        var o = new List<string>
        {
            "Game exit code: " + (i.ExitCode is { } c ? $"0x{c:X8}" : "not recorded (the app did not see this game run end)"),
        };
        o.AddRange(ReportFacts.RecentDumpLines(game, owners));
        o.AddRange(ReportFacts.LoaderCrashSummaries(game));
        o.Add("Newest dump:");
        o.AddRange(ReportV2.CrashLinesFor(game, owners));
        return o;
    }

    static List<string> Mods(Input i, string? game, bool found)
    {
        var o = new List<string>();
        try
        {
            var packs = FileOwners.PacksReadOnly();
            o.Add($"Installed packs: {packs.Count}");
            foreach (var (_, info) in packs) o.Add($"  {info.Id}  version {info.Version}  ({info.Groups.Count} mod{(info.Groups.Count == 1 ? "" : "s")}: {string.Join(", ", info.Groups)})");
        }
        catch (Exception ex) { o.Add("(could not read the packs: " + ex.Message + ")"); }
        o.Add("Preset of each mod now:");
        if (i.ModState != null) o.AddRange(i.ModState);
        else if (found) o.AddRange(ReportFacts.ModState(game!, i.DataRoot));
        return o;
    }

    static void GameLogs(string game, Func<string, IEnumerable<string>, Kind, Sec> add)
    {
        var secs = new List<Sec>();
        var mio = ReportV2.ReadLines(Path.Combine(game, "mod", "GOWR_MIO.log"));
        secs.Add(add($"GOWR MIO log ({mio.Count} lines; file load lines left out), last {ReportText.MioTail}",
                     mio.Count == 0 ? new List<string> { "(no GOWR_MIO.log found)" } : ReportV2.FilterMio(mio).TakeLast(ReportText.MioTail), Kind.GameLog));
        var sl = ReportV2.ReadLines(Path.Combine(game, "GOWR-Script-Loader.log"));
        if (sl.Count > 0)
        {
            var words = ReportText.FailWords.Concat(new[] { "not loaded", "cannot" }).ToArray();
            var bad = sl.Where(l => !l.Contains("] [info] ") || words.Any(w => l.Contains(w, StringComparison.OrdinalIgnoreCase))).TakeLast(40).ToList();
            secs.Add(add($"Script loader log (GOWR-Script-Loader.log, {sl.Count} lines), warnings, errors and failed lines, last 40",
                         bad.Count > 0 ? bad : new() { "(none)" }, Kind.GameLog));
            secs.Add(add("Script loader log, last 15 lines", sl.TakeLast(15), Kind.GameLog));
        }
        int over = secs.Sum(s => s.Lines.Sum(l => l.Length + 2)) - LogChars;
        foreach (var s in secs)
        {
            if (over <= 0) break;
            int before = s.Lines.Sum(l => l.Length + 2);
            KeepEnd(s, Math.Max(0, before - over));
            over -= before - s.Lines.Sum(l => l.Length + 2);
        }
    }

    static List<string> ActivityLog(string session)
    {
        var path = Path.Combine(AppSettings.Dir, "activity.log");
        var text = "";
        try
        {
            if (File.Exists(path))
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                bool part = fs.Length > ActivityTailBytes;
                if (part) fs.Seek(-ActivityTailBytes, SeekOrigin.End);
                using var rd = new StreamReader(fs, Encoding.UTF8);
                if (part) rd.ReadLine();   // half a line
                text = rd.ReadToEnd();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (text.Trim().Length == 0) text = session;
        return text.Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0).Select(l => l.TrimEnd()).ToList();
    }

    // ---------- limits ----------

    /// <summary>The first lines, at most <paramref name="lines"/> of them and <paramref name="chars"/> characters.</summary>
    static void KeepStart(Sec s, int lines, int chars)
    {
        int keep = 0, size = 0;
        bool over = s.Lines.Count > lines || s.Lines.Sum(l => (long)l.Length + 2) > chars;
        if (!over) return;
        while (keep < s.Lines.Count && keep < lines - 1 && size + s.Lines[keep].Length + 2 <= chars - 100) size += s.Lines[keep++].Length + 2;
        int gone = s.Lines.Count - keep;
        s.Lines.RemoveRange(keep, gone);
        s.Lines.Add($"  (cut: {gone} more lines left out)");
    }

    /// <summary>The newest (last) lines, at most <paramref name="chars"/> characters.</summary>
    static void KeepEnd(Sec s, int chars)
    {
        if (s.Lines.Sum(l => (long)l.Length + 2) <= chars) return;
        int from = s.Lines.Count, size = 0;
        while (from > 0 && size + s.Lines[from - 1].Length + 2 <= chars - 100) size += s.Lines[--from].Length + 2;
        s.Lines.RemoveRange(0, from);
        s.Lines.Insert(0, $"  (cut: {from} older lines left out)");
    }

    /// <summary>Total limit: the oldest activity lines go first, then game log lines, then file lists (from the end,
    /// the owner map before the game file versions). Versions, crash and the short sections are never cut.
    /// Returns what was cut, or null.</summary>
    static string? FitTotal(List<Sec> secs, int budget)
    {
        int over = secs.Sum(s => s.Size) - budget;
        if (over <= 0) return null;
        var order = secs.Where(s => s.Kind == Kind.Activity).Concat(secs.Where(s => s.Kind == Kind.GameLog))
                        .Concat(secs.Where(s => s.Kind == Kind.FileList).Reverse()).ToList();
        foreach (var s in order)
        {
            if (over <= 0) break;
            over += 60;   // the line that says what was cut
            int n = 0;
            if (s.Kind == Kind.FileList)
                while (over > 0 && s.Lines.Count > 0) { over -= s.Lines[^1].Length + 2; s.Lines.RemoveAt(s.Lines.Count - 1); n++; }
            else
            {
                while (over > 0 && n < s.Lines.Count) over -= s.Lines[n++].Length + 2;
                s.Lines.RemoveRange(0, n);
            }
            s.Cut = n;
            var note = $"  (cut to fit: {n} {(s.Kind == Kind.FileList ? "" : "older ")}lines left out)";
            if (s.Kind == Kind.FileList) s.Lines.Add(note); else s.Lines.Insert(0, note);
        }
        int Sum(Kind k) => secs.Where(s => s.Kind == k).Sum(s => s.Cut);
        return $"{Sum(Kind.Activity)} activity lines, {Sum(Kind.GameLog)} game log lines, {Sum(Kind.FileList)} file list lines left out";
    }
}
