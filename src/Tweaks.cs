using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ModSwitcher2;

/// <summary>
/// The Game Tweaks of the old Switcher (BarNamesGet / BarNamesSet, MsgsGet / MsgsSet in switcher/ModSwitcher.ps1),
/// same files, same rules, same bytes, plus the walk speed reset:
///  - walk speed: hero_speed in mod\GOWR_MIO.ini, reset only (a ';' in front), read at game start;
///  - camera FOV: removed 2026-12-21 (research/own-loader/fov_remove_plan.md); no FOV line is read or written;
///  - boss bar names: local BAR_NAMES = "..." in mod\live.lua ("" = game default, # = boss number), hot reload;
///  - on-screen messages: local SHOW_MSGS = true|false in mod\live.lua, hot reload.
/// </summary>
public static class Tweaks
{
    public const string MioIni = @"mod\GOWR_MIO.ini";
    public const string Live = @"mod\live.lua";
    public const int NameMax = 40;
    static readonly UTF8Encoding NoBom = new(false);

    // ---------- walk speed (reset only) ----------

    /// <summary>MIO's hero_speed range: anything else (0, empty, out of range) is the game's own speed.</summary>
    public const int SpeedMin = 10, SpeedMax = 20;
    static readonly Regex SpeedLineRx = new(@"^([ \t]*)(hero_speed[ \t]*=[ \t]*)(\d*)", RegexOptions.IgnoreCase);

    /// <summary>The custom walk speed MIO would apply (hero_speed active, 10..20), or null = the game's own speed.</summary>
    public static int? SpeedGet(string gameRoot)
    {
        var ini = Path.Combine(gameRoot, MioIni);
        if (!File.Exists(ini)) return null;
        int? found = null;
        foreach (var l in File.ReadAllLines(ini, Encoding.Latin1))
        {
            var m = SpeedLineRx.Match(l);
            if (m.Success && int.TryParse(m.Groups[3].Value, out int v) && v >= SpeedMin && v <= SpeedMax) found = v;
        }
        return found;
    }

    /// <summary>
    /// Puts a ';' in front of every active hero_speed line (the player's own line stays, only commented out). One backup
    /// beside the ini, never over an older one. Bytes elsewhere are kept as they are (Latin1 round trip).
    /// Returns true when the file changed (full game restart needed). The app never sets a speed: this is reset only.
    /// </summary>
    public static bool SpeedReset(string gameRoot, Func<bool> gameRunning)
    {
        var ini = Path.Combine(gameRoot, MioIni);
        if (SpeedGet(gameRoot) == null) return false;
        if (gameRunning()) throw new InvalidOperationException("Close the game first: the speed is read at game start (nothing was changed)");
        var raw = File.ReadAllBytes(ini);
        var lines = Encoding.Latin1.GetString(raw).Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var m = SpeedLineRx.Match(lines[i]);
            if (m.Success && int.TryParse(m.Groups[3].Value, out int v) && v >= SpeedMin && v <= SpeedMax)
                lines[i] = ";" + lines[i];
        }
        var bak = ini + ".sbg_original";
        if (!File.Exists(bak)) File.WriteAllBytes(bak, raw);
        var tmp = ini + ".sbgtmp";
        File.WriteAllBytes(tmp, Encoding.Latin1.GetBytes(string.Join("\n", lines)));
        File.Move(tmp, ini, overwrite: true);
        if (SpeedGet(gameRoot) != null) throw new IOException("speed write verify failed");
        return true;
    }

    // ---------- boss bar names ----------

    static readonly Regex NamesRx = new("(?m)^local BAR_NAMES = \"((?:[^\"\\\\]|\\\\.)*)\"");

    /// <summary>null = live.lua missing or without the BAR_NAMES line (needs live v22+).</summary>
    public static string? BarNamesGet(string gameRoot)
    {
        var p = Path.Combine(gameRoot, Live);
        if (!File.Exists(p)) return null;
        var m = NamesRx.Match(File.ReadAllText(p));
        return m.Success ? Regex.Unescape(m.Groups[1].Value) : null;
    }

    public static void BarNamesSet(string gameRoot, string text)
    {
        var p = Path.Combine(gameRoot, Live);
        if (!File.Exists(p)) throw new FileNotFoundException("missing " + Live);
        if (text.Length > NameMax) throw new ArgumentException($"bar name: {NameMax} characters max");
        var esc = text.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var src = File.ReadAllText(p);
        var rx = new Regex("(?m)^local BAR_NAMES = \"(?:[^\"\\\\]|\\\\.)*\"");
        if (!rx.IsMatch(src)) throw new InvalidDataException("live.lua has no BAR_NAMES line (needs live v22+)");
        File.WriteAllText(p, rx.Replace(src, _ => "local BAR_NAMES = \"" + esc + "\"", 1), NoBom);
        if (BarNamesGet(gameRoot) != text) throw new IOException("live.lua write verify failed");
    }

    // ---------- on-screen messages ----------

    static readonly Regex MsgsRx = new(@"(?m)^local SHOW_MSGS = (true|false)");

    /// <summary>null = live.lua missing or without the SHOW_MSGS line (needs live v25+).</summary>
    public static bool? MsgsGet(string gameRoot)
    {
        var p = Path.Combine(gameRoot, Live);
        if (!File.Exists(p)) return null;
        var m = MsgsRx.Match(File.ReadAllText(p));
        return m.Success ? m.Groups[1].Value == "true" : null;
    }

    public static void MsgsSet(string gameRoot, bool on)
    {
        var p = Path.Combine(gameRoot, Live);
        var src = File.ReadAllText(p);
        if (!MsgsRx.IsMatch(src)) throw new InvalidDataException("live.lua has no SHOW_MSGS line (needs live v25+)");
        File.WriteAllText(p, MsgsRx.Replace(src, "local SHOW_MSGS = " + (on ? "true" : "false"), 1), NoBom);
        if (MsgsGet(gameRoot) != on) throw new IOException("live.lua write verify failed");
    }
}
