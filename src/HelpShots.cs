#if SBG_DEV
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Path = System.IO.Path;

namespace ModSwitcher2;

/// <summary>
/// The "help" group of --ui-shots (dev build, sandbox only; SBG_SHOTS_SET=help): the Help page, the history, a really failed
/// Apply with its problem card, and the report. It opens the report from the card, from Help and from the search and writes
/// whether the three texts are the same (report-same.txt), and how long each click held the window (help-times.tsv).
/// It never presses Copy: the clipboard and the browser are not touched.
/// </summary>
public partial class MainWindow
{
    static readonly bool ButtonsWired = false;   // true once Actions.cs and Polish.cs open the panel
    readonly List<string> _helpTimes = new() { "click\tms" };

    async Task ShotHelpAsync()
    {
        foreach (var line in new[]
        {
            "installed Two Gna 1.0.0 (twogna.zip)", "Two Gna -> Hard: done, Main menu → Continue", "Kratos walk speed: done, full game restart needed",
            "Two Gna -> Off: done, Main menu → Continue", "installed Waist Guard 1.2.0 (waist.zip)", "removed Waist Guard 1.2.0", "Repair done",
        }) Log(line);
        TabHelp.IsChecked = true;
        await ShotSettle();
        await ShotAsync("help");
        Time("history: show all", () => HistoryMore.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));
        await ShotAsync("help-history-all");
        Time("history: details", () => ActivityToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));
        await ShotAsync("help-history-log");
        ActivityToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        HistoryMore.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        await ShotFailedApplyAsync();
        bool byApply = _problemCard?.Visibility == Visibility.Visible;
        if (!byApply && !ButtonsWired)   // until Apply calls it: the check makes the card itself, for the pictures
            ShowProblem("Two Gna", true, new IOException("in use", unchecked((int)0x80070020)), _activity.ToString().Trim().Split('\n').TakeLast(2).ToList(), () => Task.CompletedTask);
        await ShotSettle();
        await ShotAsync("help-failed");
        if (_problemCard?.Visibility != Visibility.Visible) { ShotVoid("problem-card", "no card after a failed Apply"); return; }
        Time("card: details", () => HelpPress(_problemCard, "problem.details"));
        await ShotAsync("problem-card");

        // the old report buttons copy and open Discord at once: they are pressed only when they lead to the panel
        var texts = new List<(string From, string Text)>
        {
            ("card", await ReportFromAsync("card", () => HelpPress(_problemCard, "problem.report"), "report-1", "report-2")),
            ("help", await ReportFromAsync("help", ButtonsWired ? () => ReportButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)) : () => OpenReport())),
        };
        if (ButtonsWired) texts.Add(("search", await ReportFromAsync("search", () => RunSearchAction("bugreport"))));

        // the date line holds the minute: it alone may differ
        string Same(string t) => Regex.Replace(t, @"(?m)^Date: .*$", "Date:");
        var verdict = texts.Select(x => Same(x.Text)).Distinct().Count() == 1 && texts.All(x => x.Text.Length > 200) ? "SAME" : "DIFFERENT";
        var paths = texts.Where(x => Regex.IsMatch(x.Text, @"(?<![A-Za-z0-9])[A-Za-z]:[\\/]") || x.Text.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase)).Select(x => x.From).ToList();
        foreach (var (from, text) in texts) File.WriteAllText(Path.Combine(_shotDir, $"report-{from}.txt"), text);
        File.WriteAllText(Path.Combine(_shotDir, "report-same.txt"),
            $"{verdict}{(ButtonsWired ? "" : " (buttons not wired: card made by the check, no search)")}, card by Apply: {byApply}; {string.Join(", ", texts.Select(x => $"{x.From} {x.Text.Length}"))}\n{(paths.Count == 0 ? "no path and no user name" : "PATH OR NAME in: " + string.Join(", ", paths))}\n");
        File.WriteAllLines(Path.Combine(_shotDir, "help-times.tsv"), _helpTimes);
        ClearProblem();
    }

    /// <summary>One Apply that really fails: every file of the sandbox game is held open, so the first one it reads or
    /// writes is "used by another program".</summary>
    async Task ShotFailedApplyAsync()
    {
        var pick = _catalog?.Groups.SelectMany(g => g.Presets.Select((p, i) => (g, p, i)))
            .FirstOrDefault(x => x.i != x.g.Vanilla && !x.p.Disabled && _cards.ContainsKey(x.g.Id) && (!_active.TryGetValue(x.g.Id, out var now) || now != x.i));
        if (pick is not { g: { } group } chosen) throw new InvalidOperationException("no mod to apply in this state");
        var held = new List<FileStream>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(_settings.GamePath!, "*", SearchOption.AllDirectories))
                if (!f.EndsWith("sbg_sandbox.txt", StringComparison.OrdinalIgnoreCase) && !f.EndsWith("GoWR.exe", StringComparison.OrdinalIgnoreCase))
                    held.Add(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None));
            _pending[group.Id] = chosen.i;
            await ApplyPendingAsync(new Dictionary<string, int> { [group.Id] = chosen.i }, new List<ExtraEdit>(), false);
        }
        finally { foreach (var s in held) s.Dispose(); }
    }

    /// <summary>Opens the report by one way in, takes the whole text from the preview, closes it.</summary>
    async Task<string> ReportFromAsync(string from, Action open, string? shot1 = null, string? shot2 = null)
    {
        _reportWords = "";
        Time($"report ({from}): open", open);
        if (!ReportOpen) return $"(no report panel from {from})";
        await ShotSettle(300);
        if (shot1 != null) await ShotAsync(shot1);
        _reportNote!.Text = "The second boss does not come.";
        Time($"report ({from}): show", () => HelpPress(_report!, "report.show"));
        for (int i = 0; i < 200 && _reportCopy is { IsEnabled: false }; i++) await Task.Delay(100);
        await ShotSettle(300);
        var text = _reportText?.Text ?? "";
        if (shot2 != null) await ShotAsync(shot2);
        Time($"report ({from}): layout", () => UpdateLayout());
        CloseReport();
        return text;
    }

    /// <summary>One click as the player does it, and the time until the window has laid itself out again.</summary>
    void Time(string what, Action click)
    {
        var sw = Stopwatch.StartNew();
        click();
        UpdateLayout();
        _helpTimes.Add($"{what}\t{sw.Elapsed.TotalMilliseconds:0.0}");
    }

    static void HelpPress(DependencyObject under, string id)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(under);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is Button b && AutomationProperties.GetAutomationId(b) == id) { b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); return; }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) stack.Push(VisualTreeHelper.GetChild(d, i));
        }
        throw new InvalidOperationException("no button " + id);
    }
}
#endif
