using System;
using System.Text.RegularExpressions;

namespace ModSwitcher2;

/// <summary>
/// Report v3 scrub rules (debug build only): everything v2 removes (<see cref="ReportText.Scrub"/>: game folder, user
/// folder, user name) plus e-mail addresses, the PC name, any "Users\name", the folder names under a user folder
/// (AppData stays), any other drive path, network shares and Steam ids. Pure text work. Where a rule cannot know
/// where a name ends, it removes more, never less.
/// Not removed: a user or PC name of 1-2 letters by name (paths are still covered) and plain words a player types.
/// </summary>
public sealed class ReportScrub
{
    readonly string? _game, _userDir, _userName, _pc;

    public ReportScrub(string? game, string? userDir, string? userName, string? pcName)
    {
        _game = game; _userDir = userDir; _userName = userName; _pc = pcName;
    }

    // one backslash, a doubled one (Lua / JSON error texts) or a forward slash
    const string Sep = @"(?:\\{1,2}|/)";
    // one part of a path: everything Windows allows in a name, plus the placeholders the earlier rules put in
    const string Part = @"(?:<USER>|<PC>|[^\\/:*?""<>|\r\n])*";

    static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    static Regex Rx(string p) => new(p, RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Limit);

    // the bounded local part keeps a very long line without "@" cheap
    static readonly Regex Email = Rx(@"(?<![A-Z0-9._%+\-])[A-Z0-9._%+\-]{1,64}@[A-Z0-9\-]{1,63}(?:\.[A-Z0-9\-]{1,63})*\.[A-Z]{2,24}");
    static readonly Regex UsersDir = Rx(@"(?<![A-Z0-9])(?<head>Users" + Sep + @")(?!<USER>)[^\\/:*?""<>|\r\n]+");
    static readonly Regex DrivePath = Rx(@"(?<![A-Z0-9])[A-Z]:" + Sep + "(?:" + Part + Sep + ")*(?<tail>" + Part + ")");
    // like Part, but it stops where the next path starts (a drive, or "<USER>\" after a space or quote), so that path
    // is still found by its own rule
    const string UserPart = @"(?:(?!(?<=[\s""'(\[=,;])<USER>[\\/]|(?<![A-Z0-9])[A-Z]:[\\/])(?:<USER>|<PC>|[^\\/:*?""<>|\r\n]))*";
    // a path under the user folder; "<USER>" inside a longer name (a name that is part of a word) does not start one
    static readonly Regex UserPath = Rx(@"(?<![A-Z0-9_\-])<USER>" + Sep + "(?<rest>(?:" + UserPart + Sep + ")*(?<tail>" + UserPart + "))");
    static readonly Regex AppData = Rx(@"^AppData(?:[\\/'),;\]]|$)");
    static readonly Regex ClosingQuote = Rx(@"'(?![\p{L}\p{N}])");   // not the one in "Carol's"
    // \\server\share, also JSON-doubled and \\?\UNC\server\share; only where a path can start, so "mod\\x.lua" and
    // "<GAME>\\mod" stay
    static readonly Regex Share = Rx(@"(?<![^\s""'(\[{=,;:])\\{2,4}(?:[?.]\\{1,2}UNC\\{1,2}|(?![?.]\\))[A-Z0-9_$\-][A-Z0-9_.$\-]*"
                                     + @"(?:\\{1,2}(?<seg>" + Part + "))*");
    // the mod loader's own drive for the game's mod\ folder ("z:\int9\...\main.lua" in its logs): nothing of the
    // player's, and the script's folder is a fact the report needs
    static readonly Regex LoaderDrive = Rx(@"(?<![A-Z0-9])z:\\{1,2}(?=int9\\)");
    static readonly Regex SteamId = Rx(@"(?<!\d)7656119\d{10}(?!\d)");
    static readonly Regex FileLike = Rx(@"\.[A-Z0-9_]{1,10}(?![A-Z0-9_])");
    static readonly char[] TailEnds = { ',', ';', ')', ']', '\'' };

    public string Apply(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = Email.Replace(text, "<EMAIL>");   // first: an address often holds the user name
        text = ReportText.Scrub(text, _game, _userDir, null);
        if (!string.IsNullOrWhiteSpace(_pc) && _pc!.Length > 2)
            text = Regex.Replace(text, @"(?<![A-Za-z0-9])" + Regex.Escape(_pc) + @"(?![A-Za-z0-9])", "<PC>",
                                 RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Limit);
        text = ReportText.Scrub(text, null, null, _userName);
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
        if (tail[0] == '<') return tag + "\\" + tail;
        int cut = tail.IndexOfAny(TailEnds);
        // a file name may hold brackets ("save (2).bin"): look for the extension first
        if (FileLike.IsMatch(tail)) return tag + "\\" + tail;
        return cut < 0 ? tag : tag + tail[cut..];
    }
}
