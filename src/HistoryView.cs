using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ModSwitcher2;

/// <summary>One thing that happened, in plain words. Raw = the Activity lines it stands for.</summary>
public sealed record HistoryEntry(DateTime When, string Text, string Icon, bool Bad, IReadOnlyList<string> Raw);

/// <summary>Reads the app's own activity.log ("yyyy-MM-dd HH:mm:ss  text", details indented by two spaces) into plain
/// words. Lines that change nothing (checks, "no change", notes) are left out; the full log stays under Details.</summary>
public static class History
{
    static readonly Regex Line = new(@"^(?<d>\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)  (?<t>.*)$", RegexOptions.Compiled);
    // a mod or option name may hold ": " ("Thor Tweaks: cape"): the name runs up to the app's own words
    static readonly Regex Failed = new(@"^(?<n>.+?)(?: -> (?<l>.+?))?: FAILED: ", RegexOptions.Compiled);
    static readonly Regex Applied = new(@"^(?<n>.+?) -> (?<l>.+?): done(?:,|$)", RegexOptions.Compiled);
    static readonly Regex Tweaked = new(@"^(?<n>.+?): done(?:,|$)", RegexOptions.Compiled);
    static readonly Regex Installed = new(@"^installed (?<t>.+?) (?<v>\d[\w.\-]*) \([^()]*(?:\([^()]*\)[^()]*)*\)$", RegexOptions.Compiled);
    static readonly Regex Removed = new(@"^removed (?<t>.+?) (?<v>\d[\w.\-]*)(?: \(a mod was left as it was\))?$", RegexOptions.Compiled);

    static readonly Regex Unchanged = new(@"^\S.*? -> .+: no change$", RegexOptions.Compiled);
    // the other lines the Apply list can end with: the loadout, the loaders and the settings of GoWR MIO
    static readonly Regex OtherResult = new(@"^(?:Kratos loadout: |(?:SBG|Loadout) loader(?: removed|: remove FAILED|: not removed)|Script loader(?: is in|: turn on FAILED)|GoWR MIO(?: restore FAILED)?: )", RegexOptions.Compiled);

    /// <summary>Is this how one change of an Apply ended (done, no change, failed)? text = an Activity line without its time.</summary>
    public static bool IsApplyResult(string text) =>
        text.Length > 0 && text[0] != ' ' && (Failed.IsMatch(text) || Applied.IsMatch(text) || Tweaked.IsMatch(text) || Unchanged.IsMatch(text) || OtherResult.IsMatch(text));

    /// <summary>Newest first. isOff(mod name, option) = that option is the mod's "not in the game" one.</summary>
    public static List<HistoryEntry> Read(IEnumerable<string> lines, Func<string, string, bool> isOff)
    {
        var o = new List<HistoryEntry>();
        var detail = new List<string>();   // indented lines that came before the next result line
        var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<string>? lastRaw = null;      // the newest entry's lines: an error's long text follows it
        foreach (var raw in lines)
        {
            var m = Line.Match(raw);
            if (!m.Success) { lastRaw?.Add(raw); continue; }
            var t = m.Groups["t"].Value;
            if (t.StartsWith("  ", StringComparison.Ordinal))
            {
                detail.Add(raw);
                if (detail.Count > 12) detail.RemoveAt(0);
                continue;
            }
            lastRaw = null;
            if (!DateTime.TryParseExact(m.Groups["d"].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)) continue;
            if (Plain(t.TrimEnd(), isOff, have) is { } p)
            {
                var its = new List<string>(detail) { raw };
                o.Add(new HistoryEntry(when, p.Text, p.Icon, p.Bad, its));
                lastRaw = its;
            }
            detail.Clear();
        }
        o.Reverse();
        return o;
    }

    static (string Text, string Icon, bool Bad)? Plain(string t, Func<string, string, bool> isOff, HashSet<string> have)
    {
        if (t.StartsWith("SBG loader: install FAILED", StringComparison.Ordinal)) return ("The mod loader could not be added", "IcWarn", true);
        if (t.StartsWith("SBG loader: remove FAILED", StringComparison.Ordinal) || t.StartsWith("Loadout loader: remove FAILED", StringComparison.Ordinal))
            return ("The mod loader could not be removed", "IcWarn", true);
        if (t.StartsWith("Script loader: turn on FAILED", StringComparison.Ordinal)) return ("The script loader could not be turned on", "IcWarn", true);
        if (t.StartsWith("GoWR MIO fix FAILED", StringComparison.Ordinal) || t.StartsWith("GoWR MIO restore FAILED", StringComparison.Ordinal))
            return ("GoWR MIO could not be changed", "IcWarn", true);
        if (t.StartsWith("The SBG loader is in the game", StringComparison.Ordinal)) return ("Mod loader added", "IcPlug", false);
        if (t is "Mod loader added" or "Mod loader updated") return (t, "IcPlug", false);   // the loader's own button (LoaderScreens.cs)
        if (t.StartsWith("Script loader is in", StringComparison.Ordinal)) return ("Script loader turned on", "IcPlug", false);
        if (t.StartsWith("SBG loader removed", StringComparison.Ordinal) || t.StartsWith("Loadout loader removed", StringComparison.Ordinal))
            return ("Mod loader removed", "IcTrash", false);
        if (t.StartsWith("Kratos loadout: written", StringComparison.Ordinal)) return ("Kratos loadout changed", "IcCheck", false);
        if (t.StartsWith("UNEXPECTED ERROR", StringComparison.Ordinal)) return ("The app had an error", "IcWarn", true);
        if (t == "Game reset") return ($"Your game is as it was before {Brand.Name}", "IcUndo", false);
        if (t.StartsWith("Reset FAILED", StringComparison.Ordinal)) return ("The reset did not work", "IcWarn", true);
        if (t == "Repair done") return ("Original game files put back", "IcUndo", false);
        if (t.StartsWith("Repair failed", StringComparison.Ordinal)) return ("Repair did not work", "IcWarn", true);
        // a download is not yet an update: only the updater's own words after the restart say how it ended
        if (t.StartsWith("Update failed: ", StringComparison.Ordinal)) return ("The app update did not work", "IcWarn", true);
        if (t.StartsWith("Update installed", StringComparison.Ordinal)) return ("App updated", "IcRefresh", false);
        if (t.StartsWith("Update ", StringComparison.Ordinal) && t.IndexOf(": downloaded", StringComparison.Ordinal) is > 7 and var u)
            return ($"Update {t[7..u]} downloaded", "IcRefresh", false);

        int failed = t.IndexOf(" failed: ", StringComparison.Ordinal);
        if (t.StartsWith("install ", StringComparison.Ordinal) && failed > 8) return ($"{t[8..failed]} could not be added", "IcWarn", true);
        if (t.StartsWith("remove ", StringComparison.Ordinal) && failed > 7) return ($"{t[7..failed]} could not be removed", "IcWarn", true);
        if (t.StartsWith("remove ", StringComparison.Ordinal) && t.EndsWith(": a mod could not be turned off", StringComparison.Ordinal))
            return ($"{t[7..t.LastIndexOf(':')]} could not be removed", "IcWarn", true);
        if (Installed.Match(t) is { Success: true } i)
            return have.Add(i.Groups["t"].Value) ? ($"{i.Groups["t"].Value} {i.Groups["v"].Value} added", "IcAdd", false)
                                                  : ($"{i.Groups["t"].Value} updated to {i.Groups["v"].Value}", "IcRefresh", false);
        if (Removed.Match(t) is { Success: true } r)
        {
            have.Remove(r.Groups["t"].Value);
            return ($"{r.Groups["t"].Value} removed", "IcTrash", false);
        }
        if (Failed.Match(t) is { Success: true } f)
        {
            var name = f.Groups["n"].Value;
            bool off = f.Groups["l"].Success && isOff(name, f.Groups["l"].Value);
            return (!f.Groups["l"].Success ? $"{name} could not be changed" : $"{name} could not be turned {(off ? "off" : "on")}", "IcWarn", true);
        }
        if (Applied.Match(t) is { Success: true } a)
        {
            string name = a.Groups["n"].Value, option = a.Groups["l"].Value;
            if (isOff(name, option)) return ($"{name} turned off", "IcCheck", false);
            return (option == "On" ? $"{name} turned on" : $"{name} turned on: {option}", "IcCheck", false);
        }
        if (Tweaked.Match(t) is { Success: true } w) return ($"{w.Groups["n"].Value} changed", "IcCheck", false);
        return null;
    }

    /// <summary>The end of the log file (it grows for ever), read while the app may be writing it. Empty on any problem.</summary>
    public static List<string> ReadFile(string path) => ReportV2.ReadLines(path, 256 * 1024);
}

public partial class MainWindow
{
    const int HistoryShort = 5, HistoryLong = 60;
    List<HistoryEntry> _history = new();
    string _historyShown = "";   // what the list was built from: it is built again only when that changes
    bool _historyAll;
    int _historyRead;

    bool OptionIsOff(string name, string option) =>
        _catalog?.Groups.FirstOrDefault(g => g.Name == name) is { } g ? g.Presets[g.Vanilla].Label == option : option is "Off";

    /// <summary>A failed change in plain words (the report panel says what is in it already). Its lines may begin with
    /// detail lines, and the window's own lines carry no date.</summary>
    string PlainLine(IReadOnlyList<string> lines)
    {
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            var l = lines[i].TrimEnd();
            var dated = l.Length > 8 && l[2] == ':' && l[5] == ':' ? "2000-01-01 " + l : l;
            if (History.Read(new[] { dated }, OptionIsOff) is [var e, ..]) return e.Text + ".";
        }
        var t = lines[^1].Trim();
        return t.Length > 90 ? t[..90] + "…" : t;
    }

    /// <summary>Reads the log off the UI thread while the Help page is open, and builds the rows again only on a change.</summary>
    async Task RefreshHistoryAsync()
    {
        int read = ++_historyRead;
        var path = Path.Combine(AppSettings.Dir, "activity.log");
        var lines = await Task.Run(() => History.ReadFile(path));
        if (read != _historyRead) return;   // a newer read is on its way
        _history = History.Read(lines, OptionIsOff);
        ShowHistory();
    }

    void HistoryMore_Click(object sender, RoutedEventArgs e)
    {
        _historyAll = !_historyAll;
        ShowHistory();
    }

    void ShowHistory()
    {
        var shown = _history.Take(_historyAll ? HistoryLong : HistoryShort).ToList();
        HistoryMore.Visibility = Show(_history.Count > HistoryShort);
        HistoryMore.Content = _historyAll ? "Show less" : $"Show all {Math.Min(_history.Count, HistoryLong)}";
        var today = DateTime.Today;
        var sign = $"{today:d}|{shown.Count}|" + string.Join("|", shown.Select(x => $"{x.When.Ticks}{x.Text}"));
        if (sign == _historyShown) return;
        _historyShown = sign;
        HistoryList.Children.Clear();
        if (shown.Count == 0)
        {
            HistoryList.Children.Add(new TextBlock { Text = "Nothing yet. What you change shows up here.", Foreground = Brush("Dim"), TextWrapping = TextWrapping.Wrap });
            return;
        }
        string day = "";
        foreach (var x in shown)
        {
            var d = x.When.Date == today ? "Today" : x.When.Date == today.AddDays(-1) ? "Yesterday"
                : x.When.ToString(x.When.Year == today.Year ? "d MMMM" : "d MMMM yyyy", CultureInfo.InvariantCulture);
            if (d != day)
                HistoryList.Children.Add(new TextBlock { Text = day = d, Foreground = Brush("Dim"), FontSize = 12, Margin = new Thickness(0, HistoryList.Children.Count == 0 ? 0 : 8, 0, 2) });
            HistoryList.Children.Add(HistoryRow(x));
        }
    }

    FrameworkElement HistoryRow(HistoryEntry x)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        var icon = IconPath(x.Icon, x.Bad ? "Bad" : "Dim", 0.55);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        var time = new TextBlock { Text = x.When.ToString("HH:mm", CultureInfo.InvariantCulture), Foreground = Brush("Dim"), FontSize = 12, Margin = new Thickness(12, 2, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(time, Dock.Right);
        row.Children.Add(time);
        if (x.Bad)
        {
            var report = new Button { Style = (Style)FindResource("ThLink"), Content = "Report", Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            AutomationProperties.SetAutomationId(report, "history.report");
            AutomationProperties.SetName(report, "Report: " + x.Text);
            report.Click += (_, _) => OpenReport(x.Raw);
            DockPanel.SetDock(report, Dock.Right);
            row.Children.Add(report);
        }
        row.Children.Add(new TextBlock { Text = x.Text, TextWrapping = TextWrapping.Wrap });
        return row;
    }
}
