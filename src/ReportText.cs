using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ModSwitcher2;

/// <summary>
/// "Report a problem" text (2026-11-13): Switcher version, the failed lines of the activity log (they name the mod
/// and its version and hold the error), the last lines of the GOWR MIO log. Folders, names and other paths are taken out
/// (<see cref="Scrub"/>, the one cleaning every report uses). No network code.
/// Pure functions (no UI, no clipboard) so the text can be tested headless (--report-text).
/// </summary>
public static class ReportText
{
    public const string DiscordInvite = "https://discord.gg/3DZ8hHUVvm";   // same invite as the Community row (Edition.SafeUrl allows it)
    public const string Hint = "Copied. Paste it in #bug-reports on Discord.";
    internal const int ActivityTail = 40, MioTail = 60;   // shared with ReportV2 (one copy)
    internal static readonly string[] FailWords ={ "fail", "could not", "error", "not taken", "refused" };

    /// <summary>Takes everything personal out of a report text: the known folders get a name (&lt;GAME&gt;, &lt;USER&gt;,
    /// and the ones the caller knows, such as the God of War (2018) folder or the mods folder), then e-mail addresses, the
    /// PC name, the user name, every "Users\name", every other drive path, network shares and Steam ids. Where a rule
    /// cannot know where a name ends, it removes more, never less. Not removed: a user or PC name of 1-2 letters by name
    /// (paths are still covered) and plain words a player types.</summary>
    public static string Scrub(string text, string? gameDir, string? userDir, string? userName,
                               string? pcName = null, IEnumerable<(string Folder, string Tag)>? folders = null)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = Email.Replace(text, "<EMAIL>");   // first: an address often holds the user name
        var pairs = new List<(string Folder, string Tag, string After)>();
        void Known(string? folder, string tag, string after)
        {
            var f = folder?.Trim().TrimEnd('\\', '/') ?? "";
            if (f.Length > 3) pairs.Add((f, tag, after));   // never a drive root: it would swallow every path on that drive
        }
        // a known folder is replaced only where it ends: the folder of "Brun" must not turn a path of "Brunhild Quist" into
        // "<USER>hild Quist\a", and "E:\Mods" not "E:\Mods of Jane\a.zip" into "<MODS> of Jane\a.zip". What is left is
        // taken out whole by the rules below. The game folder may also be followed by words ("... closed"), as long as
        // no further backslash says that they are part of a longer folder name.
        const string Ends = @"(?=$|[\\/""'\r\n,;:)\]|<>]|\.(?=\s|$))";
        Known(gameDir, "<GAME>", Ends[..^1] + @"|\s(?![^\\/\r\n]*[\\/]))");
        Known(userDir, "<USER>", Ends);
        foreach (var (f, tag) in folders ?? Array.Empty<(string, string)>()) Known(f, tag, Ends);
        // longest first: one of these folders is often inside another
        foreach (var (p, tag, after) in pairs.OrderByDescending(x => x.Folder.Length))
            foreach (var spelling in new[] { p.Replace("\\", "\\\\"), p, p.Replace('\\', '/') })   // doubled backslashes: Lua / JSON errors
                text = Regex.Replace(text, Regex.Escape(spelling) + after, tag.Replace("$", "$$"),
                                     RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline, Limit);
        // a name, but never inside a placeholder of ours (a login "User" or "Game") and never the "Users" folder itself
        string Name(string s, string name, string tag, string before, string behind) =>
            Regex.Replace(s, @"(?<keep><[A-Z0-9 ]{2,20}>|(?<![A-Za-z0-9])(?i:Users)(?=[\\/]))|" + before + "(?i:" + Regex.Escape(name) + ")" + behind,
                          m => m.Groups["keep"].Success ? m.Value : tag, RegexOptions.CultureInvariant, Limit);
        if (!string.IsNullOrWhiteSpace(pcName) && pcName!.Length > 2) text = Name(text, pcName!, "<PC>", "(?<![A-Za-z0-9])", "(?![A-Za-z0-9])");
        if (!string.IsNullOrWhiteSpace(userName) && userName!.Length > 2) text = Name(text, userName!, "<USER>", "", "");
        text = UsersDir.Replace(text, "${head}<USER>");   // before the drive rule: "john.smith" would look like a file name
        var users = text;
        text = UserPath.Replace(users, m => UnderUser(m, quoted: m.Index > 0 && users[m.Index - 1] == '\''));
        text = LoaderDrive.Replace(text, @"<MOD>\");
        text = DrivePath.Replace(text, m => Shortened("<PATH>", m.Groups["tail"].Value, m.Value.EndsWith('\\') || m.Value.EndsWith('/')));
        text = Share.Replace(text, m =>
        {
            var segs = m.Groups["seg"].Captures;   // [share, folder.., last]: the share name itself is never kept
            return segs.Count < 2 ? "<NET>" : Shortened("<NET>", segs[^1].Value, segs[^1].Value.Length == 0);
        });
        return SteamId.Replace(text, "<STEAMID>");
    }

    // one backslash, a doubled one (Lua / JSON error texts) or a forward slash
    const string Sep = @"(?:\\{1,2}|/)";
    // one part of a path: everything Windows allows in a name, plus the placeholders the earlier rules put in
    const string Part = @"(?:<USER>|<PC>|<EMAIL>|[^\\/:*?""<>|\r\n])*";

    static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    static Regex Rx(string p) => new(p, RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Limit);

    // the bounded local part keeps a very long line without "@" cheap
    static readonly Regex Email = Rx(@"(?<![A-Z0-9._%+\-])[A-Z0-9._%+\-]{1,64}@[A-Z0-9\-]{1,63}(?:\.[A-Z0-9\-]{1,63})*\.[A-Z]{2,24}");
    static readonly Regex UsersDir = Rx(@"(?<![A-Z0-9])(?<head>Users" + Sep + @")(?!<USER>)[^\\/:*?""<>|\r\n]+");
    // like Part, but it stops where a second drive path starts ("C:\a\b.txt to 'E:\x'"), so that one is found by its own
    // match and not half eaten (its drive letter would count as part of the first path)
    const string DrivePart = @"(?:(?!(?<![A-Z0-9])[A-Z]:[\\/])(?:<USER>|<PC>|<EMAIL>|[^\\/:*?""<>|\r\n]))*";
    static readonly Regex DrivePath = Rx(@"(?<![A-Z0-9])[A-Z]:" + Sep + "(?:" + DrivePart + Sep + ")*(?<tail>" + DrivePart + ")");
    // like Part, but it stops where the next path starts (a drive, or "<USER>\" after a space or quote), so that path
    // is still found by its own rule
    const string UserPart = @"(?:(?!(?<=[\s""'(\[=,;])<USER>[\\/]|(?<![A-Z0-9])[A-Z]:[\\/])(?:<USER>|<PC>|<EMAIL>|[^\\/:*?""<>|\r\n]))*";
    // a path under the user folder; "<USER>" inside a longer name (a name that is part of a word) does not start one
    static readonly Regex UserPath = Rx(@"(?<![A-Z0-9_\-])<USER>" + Sep + "(?<rest>(?:" + UserPart + Sep + ")*(?<tail>" + UserPart + "))");
    static readonly Regex AppData = Rx(@"^AppData(?:[\\/'),;\]]|$)");
    static readonly Regex ClosingQuote = Rx(@"'(?![\p{L}\p{N}])");   // not the one in "Carol's"
    // \\server\share, also JSON-doubled and \\?\UNC\server\share; only where a path can start, so "mod\\x.lua" and
    // "<GAME>\\mod" stay
    static readonly Regex Share = Rx(@"(?<![^\s""'(\[{=,;:])\\{2,4}(?:[?.]\\{1,2}UNC\\{1,2}|(?![?.]\\))[\p{L}\p{N}_$\-][\p{L}\p{N}_.$\-]*"
                                     + @"(?:\\{1,2}(?<seg>" + Part + "))*");
    // the mod loader's own drive for the game's mod\ folder ("z:\int9\...\main.lua" in its logs): nothing of the
    // player's, and the script's folder is a fact the report needs
    static readonly Regex LoaderDrive = Rx(@"(?<![A-Z0-9])z:\\{1,2}(?=int9\\)");
    static readonly Regex SteamId = Rx(@"(?<!\d)7656119\d{10}(?!\d)");
    // a file, by an ending a game, a mod or this app really uses: "jane.smith" is a folder with a name, not a file. Nothing
    // before the ending may close a quote or start a new part of the sentence ("Jane Smith' (a.wad)" is no file name)
    static readonly Regex FileLike = Rx(@"^[^,;'\]]*\.(?:7z|bak|bank|bik|bin|bnk|cfg|cs|dat|dcb|dll|dmp|exe|ini|json|lnk|lodpack|log|lua|mp4|old|original|pak|pdb|png|jpg|rar|sbg_original|sav|texpack|tmp|toc|txt|visualscript|wad|wem|xml|zip)(?![A-Z0-9_])");
    static readonly char[] TailEnds = { ',', ';', ')', ']', '\'' };

    /// <summary>A path under the user folder: AppData paths stay (the apps' own folders), every other one becomes
    /// "&lt;USER&gt;\...\file name" or "&lt;USER&gt;\...": a folder there can be a name ("OneDrive - Company"). A comma,
    /// bracket or apostrophe may be part of such a name, so text after a folder stays only behind the closing quote
    /// of a quoted path.</summary>
    static string UnderUser(Match m, bool quoted)
    {
        var rest = m.Groups["rest"].Value;
        if (rest.Length == 0 || AppData.IsMatch(rest)) return m.Value;
        var tail = m.Groups["tail"].Value;
        const string Gone = @"<USER>\...";
        if (tail.Length == 0) return Gone + "\\";
        var end = quoted ? ClosingQuote.Match(tail) : Match.Empty;
        var name = end.Success ? tail[..end.Index] : tail;
        if (FileLike.IsMatch(name)) return Gone + "\\" + tail;
        return end.Success ? Gone + tail[end.Index..] : Gone;
    }

    /// <summary>The replacement of one path: "TAG\file name" when the last part looks like a file (or is a
    /// placeholder), else only TAG: a folder name may be a person's name. Text after a comma or bracket stays.</summary>
    static string Shortened(string tag, string tail, bool endsWithSep)
    {
        if (tail.Length == 0) return endsWithSep ? tag + "\\" : tag;
        // a file name may hold brackets ("save (2).bin"): look for the ending first
        if (FileLike.IsMatch(tail)) return tag + "\\" + tail;
        if (tail[0] == '<') return tag + "\\" + tail[..(tail.IndexOf('>') + 1)];   // a name we already took out
        int cut = tail.IndexOfAny(TailEnds);
        return cut < 0 ? tag : tag + tail[cut..];
    }

    public static string Build(string appVersion, string activity, IEnumerable<string> mioLines,
                               string? gameDir, string? userDir, string? userName)
    {
        var act = activity.Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        var failed = act.Where(l => FailWords.Any(w => l.Contains(w, StringComparison.OrdinalIgnoreCase))).TakeLast(15).ToList();
        var sb = new StringBuilder();
        sb.AppendLine(Brand.Name + " problem report");
        sb.AppendLine("Switcher version: " + appVersion);
        sb.AppendLine("Date: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
        sb.AppendLine();
        sb.AppendLine("What failed (mod, version and error, from the Activity log):");
        if (failed.Count == 0) sb.AppendLine("(no failed line in this session)");
        foreach (var l in failed) sb.AppendLine("  " + l.Trim());
        sb.AppendLine();
        sb.AppendLine($"Activity log, last {ActivityTail} lines:");
        foreach (var l in act.TakeLast(ActivityTail)) sb.AppendLine("  " + l.TrimEnd());
        sb.AppendLine();
        sb.AppendLine($"GOWR MIO log, last {MioTail} lines:");
        var mio = mioLines.TakeLast(MioTail).ToList();
        if (mio.Count == 0) sb.AppendLine("(no GOWR_MIO.log found)");
        foreach (var l in mio) sb.AppendLine("  " + l.TrimEnd());
        return Scrub(sb.ToString(), gameDir, userDir, userName);
    }

    /// <summary>Last lines of mod\GOWR_MIO.log. The game may hold the file open, so it is opened shared. Empty on any problem.</summary>
    public static List<string> ReadMioTail(string? gameDir)
    {
        var lines = new List<string>();
        try
        {
            if (string.IsNullOrEmpty(gameDir)) return lines;
            var path = Path.Combine(gameDir, "mod", "GOWR_MIO.log");
            if (!File.Exists(path)) return lines;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var rd = new StreamReader(fs);
            var q = new Queue<string>();
            string? line;
            while ((line = rd.ReadLine()) != null) { q.Enqueue(line); if (q.Count > MioTail) q.Dequeue(); }
            lines.AddRange(q);
        }
        catch (Exception) { }
        return lines;
    }
}
