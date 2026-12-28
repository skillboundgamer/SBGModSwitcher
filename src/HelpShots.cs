#if SBG_DEV
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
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

        var (failedId, asked) = await ShotFailedApplyAsync();
        await ShotSettle();
        await ShotAsync("help-failed");
        if (_problemCard?.Visibility != Visibility.Visible) { ShotVoid("problem-card", "no card after a failed Apply"); return; }
        Time("card: details", () => HelpPress(_problemCard, "problem.details"));
        await ShotAsync("problem-card");

        var texts = new List<(string From, string Text)>
        {
            ("card", await ReportFromAsync("card", () => HelpPress(_problemCard, "problem.report"), "report-1", "report-2")),
            ("help", await ReportFromAsync("help", () => ReportButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)))),
            ("search", await ReportFromAsync("search", () => RunSearchAction("bugreport"))),
        };

        // the date line holds the minute: it alone may differ
        string Same(string t) => Regex.Replace(t, @"(?m)^Date: .*$", "Date:");
        var verdict = texts.Select(x => Same(x.Text)).Distinct().Count() == 1 && texts.All(x => x.Text.Length > 200) ? "SAME" : "DIFFERENT";
        var paths = texts.Where(x => Regex.IsMatch(x.Text, @"(?<![A-Za-z0-9])[A-Za-z]:[\\/]") || x.Text.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase)).Select(x => x.From).ToList();
        foreach (var (from, text) in texts) File.WriteAllText(Path.Combine(_shotDir, $"report-{from}.txt"), text);
        File.WriteAllText(Path.Combine(_shotDir, "report-same.txt"),
            $"{verdict}; {string.Join(", ", texts.Select(x => $"{x.From} {x.Text.Length}"))}\n{(paths.Count == 0 ? "no path and no user name" : "PATH OR NAME in: " + string.Join(", ", paths))}\n");

        var edges = await ReportEdgesAsync();
        edges.Add(await TryAgainClashCheckAsync(failedId, asked));
        edges.Add(await TryAgainCheckAsync(failedId, asked));
        await ShotAsync("after-try-again");
        File.WriteAllLines(Path.Combine(_shotDir, "report-edges.txt"), edges);
        File.WriteAllLines(Path.Combine(_shotDir, "help-times.tsv"), _helpTimes);
        ClearProblem();
    }

    /// <summary>Back and Cancel while the text is still being built, Esc and a second open. One line per case.</summary>
    async Task<List<string>> ReportEdgesAsync()
    {
        var lines = new List<string>();
        void Say(string what, bool ok) => lines.Add($"{(ok ? "PASS" : "FAIL")}  {what}");
        int Panels() => Root.Children.OfType<Grid>().Count(g => AutomationProperties.GetAutomationId(g) == "report.overlay");

        _reportWords = "";
        OpenReport();
        await ShotSettle(300);
        _reportNote!.Text = "words that stay";
        HelpPress(_report!, "report.show");
        HelpPress(_report!, "report.back");   // at once: the text is still being built
        await ShotSettle(3000);
        Say("Back during the build: step 1 stays, with the words", ReportOpen && _reportNote is { IsVisible: true, Text: "words that stay" });

        HelpPress(_report!, "report.show");
        for (int i = 0; i < 200 && _reportCopy is { IsEnabled: false }; i++) await Task.Delay(100);
        Say("Show again after Back: the whole text is there", _reportText?.Text is { Length: > 200 } t && t.Contains("words that stay"));

        HelpPress(_report!, "report.back");
        HelpPress(_report!, "report.show");
        HelpPress(_report!, "report.cancel");   // at once
        await ShotSettle(3000);
        Say("Cancel during the build: closed, and it stays closed", !ReportOpen && Panels() == 0);

        OpenReport();
        await ShotSettle(300);
        _report!.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Say("Esc closes it", !ReportOpen && Panels() == 0);

        OpenReport();
        OpenReport();
        await ShotSettle(300);
        Say("a second open: one panel", ReportOpen && Panels() == 1);
        CloseReport();
        Say("closed after it", !ReportOpen && Panels() == 0);
        _reportWords = "";
        return lines;
    }

    /// <summary>The line was dropped and a mod of another pack that uses the same files went in meanwhile: Try again would
    /// turn that one off, so it writes nothing and the list shows both lines.</summary>
    async Task<string> TryAgainClashCheckAsync(string id, int asked)
    {
        var mine = _cards[id].Group;
        var found = _catalog!.Groups.Where(h => h.PackId.Length > 0 && h.PackId != mine.PackId && _cards.ContainsKey(h.Id))
            .SelectMany(h => h.Presets.Select((p, i) => (h, p, i)))
            .FirstOrDefault(x => x.i != x.h.Vanilla && !x.p.Disabled && PackClash.Takes(mine.Presets[asked], x.p).Count > 0);
        if (found.h == null) return "SKIP  no mod of another pack uses the files of the failed pick";
        var other = _cards[found.h.Id];
        _pending.Remove(id);
        UpdatePendingUi();
        StageEdit(other, found.i);
        await ApplyNowAsync();   // the other mod is in the game now
        int was = _active.GetValueOrDefault(id, -2);
        HelpPress(_problemCard!, "problem.retry");
        await ShotSettle(1500);
        bool ok = _active.GetValueOrDefault(found.h.Id, -2) == found.i && _active.GetValueOrDefault(id, -2) == was && was != asked
                  && _pending.TryGetValue(id, out var waits) && waits == asked && _pending.ContainsKey(found.h.Id)
                  && _listOpen && _problemCard!.Visibility == Visibility.Visible;
        Rect Where(FrameworkElement e) => e.TransformToAncestor(Root).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
        UpdateLayout();
        ok &= !Where(_problemCard!).IntersectsWith(Where(ApplyBar));   // the card does not lie over the list
        await ShotAsync("try-again-clash");
        _pending.Clear();   // back to the start of the next case: an empty list, the other mod off again
        _turnedOff.Clear();
        UpdatePendingUi();
        StageEdit(other, found.h.Vanilla);
        await ApplyNowAsync();
        return $"{(ok ? "PASS" : "FAIL")}  Try again with {found.h.Name} in the game (same files): nothing written, both lines in the open list";
    }

    /// <summary>The card's Try again after the player picked another option (or dropped the line, for a mod with one
    /// option): the failed change waits again and goes in, the card goes.</summary>
    async Task<string> TryAgainCheckAsync(string id, int asked)
    {
        var card = _cards[id];
        var pick = Enumerable.Range(0, card.Group.Presets.Count)
            .Where(i => i != asked && i != card.Group.Vanilla && !card.Group.Presets[i].Disabled).Select(i => (int?)i).FirstOrDefault();
        _pending.Remove(id);
        if (pick is { } another) StageEdit(card, another);
        UpdatePendingUi();
        Time("card: try again", () => HelpPress(_problemCard!, "problem.retry"));
        for (int i = 0; i < 200 && (_applying || _problemCard!.Visibility == Visibility.Visible); i++) await Task.Delay(100);
        await ShotSettle(300);
        bool ok = _problemCard!.Visibility != Visibility.Visible && _active.TryGetValue(id, out var now) && now == asked && !_pending.ContainsKey(id);
        return $"{(ok ? "PASS" : "FAIL")}  Try again after {(pick == null ? "the line was dropped" : "another option was picked")}: the failed change is in and the card is gone";
    }

    /// <summary>One Apply that really fails: every file of the sandbox game is held open, so the first one it reads or
    /// writes is "used by another program".</summary>
    async Task<(string Id, int Asked)> ShotFailedApplyAsync()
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
        return (group.Id, chosen.i);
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
