using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ModSwitcher2;

/// <summary>
/// The Help page and the one problem report. The page: report a problem, check and repair the game files (OverviewView.cs),
/// history in plain words (HistoryView.cs) and a few quiet links. The report is a panel over the app in two steps: "What
/// happened?", then the whole text, already cleaned. Copy takes exactly the text shown. The app never sends a report: the
/// player pastes it where they want.
/// Speed: the report is built off the UI thread; a click only shows the panel.
/// </summary>
public partial class MainWindow
{
    Grid? _report;                      // the panel, built when it is first opened and thrown away when closed
    TextBox? _reportNote, _reportText;
    Button? _reportCopy, _reportDiscord;
    TextBlock? _reportStatus;
    string _reportWords = "";           // what the player typed: it stays when the panel is closed by mistake
    bool _reportCopied;                 // the report went to the clipboard
    IReadOnlyList<string>? _reportAbout;   // the Activity lines of the failed change the report is about; null = none
    IInputElement? _reportBack;         // where the keyboard goes when the panel closes
    int _reportBuild;                   // a slow build of a closed or changed report is thrown away

    bool ReportOpen => _report != null;

    void ViewHelp_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true) return;
        HelpVersion.Text = $"{Brand.Name} {ShownVersion()}";
        ShowHelpLead();
        _ = RefreshHistoryAsync();
    }

    string ShownVersion() => _edition != null && !_packMode ? _edition.Version : AppVersionText();

    /// <summary>The line under "Is something wrong?": it names the mod when the last Apply of one failed.</summary>
    void ShowHelpLead() =>
        HelpLead.Text = (_problem is { } p
            ? $"The report will be about {p.Name}, which could not be {(p.TurningOn ? "turned on" : "changed")}."
            : "You get a report to read and post on Discord.") + " The app never sends anything by itself.";

    // ---------- the report: one text for Help, the problem card and the search ----------

    /// <summary>Everything the report needs, read from the window (memory only; the files are read while it is built).
    /// Every way into the report uses this, so they all make the same text.</summary>
    ReportV2.Input ReportInput(string note, IReadOnlyList<string>? about)
    {
        var on = new List<string>();
        var waiting = new List<string>();
        foreach (var g in _catalog?.Groups ?? new List<ModGroup>())
        {
            string Label(int i) => i < 0 ? "custom" : g.Presets[i].Label;
            bool known = _active.TryGetValue(g.Id, out var a);
            if (known && a != g.Vanilla) on.Add($"{g.Name}: {Label(a)}");
            if (_pending.TryGetValue(g.Id, out var to)) waiting.Add($"{g.Name}: {(known ? Label(a) : "?")} to {Label(to)}");
        }
        foreach (var x in _extra.Values) waiting.Add($"{x.Name}: {x.Change}");
        if (LoadoutEdited) waiting.Add("Kratos loadout: edited");
        return new ReportV2.Input(ShownVersion(), _activity.ToString(), _settings.GamePath, DataRoot.Find(),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, _settings,
            Environment.MachineName, note, about, on, waiting);
    }

    /// <summary>Opens the report panel at its first step. About = the lines of one failed change (from the History), else
    /// the failure the problem card shows, when there is one.</summary>
    void OpenReport(IReadOnlyList<string>? about = null)
    {
        if (ReportOpen) return;
        if (SearchPanel.IsVisible) SearchClose();
        _reportAbout = about ?? _problem?.Lines;
        _reportBack = Keyboard.FocusedElement;
        _report = new Grid { Background = (Brush)FindResource("Scrim") };
        AutomationProperties.SetAutomationId(_report, "report.overlay");
        Panel.SetZIndex(_report, 47);
        Grid.SetRowSpan(_report, 2);
        Grid.SetColumnSpan(_report, 2);
        _report.PreviewKeyDown += ReportKeys;
        ((Grid)Confirm.Parent).Children.Add(_report);
        ReportStep1();
    }

    void ReportKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; CloseReport(); }
        // the app's own keys (Ctrl+1.., Ctrl+S, Ctrl+K, Ctrl+F) belong to the app behind; keys that edit text pass
        else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key is (>= Key.D0 and <= Key.D9) or Key.S or Key.K or Key.F) e.Handled = true;
    }

    void CloseReport()
    {
        if (_report == null) return;
        _reportBuild++;
        if (_reportCopied) { _reportWords = ""; _reportCopied = false; }
        ((Grid)_report.Parent).Children.Remove(_report);
        _report = null; _reportNote = _reportText = null; _reportCopy = _reportDiscord = null; _reportStatus = null;
        (_reportBack as UIElement)?.Focus();
    }

    /// <summary>The card of one step: a title, what is in it, and the buttons at the bottom right.</summary>
    void ReportCard(double width, bool fill, string title, FrameworkElement body, UIElement? left, params Button[] buttons)
    {
        var grid = new DockPanel();
        var head = new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(head, Dock.Top);
        grid.Children.Add(head);
        var foot = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var b in buttons) { b.Margin = new Thickness(8, 0, 0, 0); right.Children.Add(b); }
        DockPanel.SetDock(right, Dock.Right);
        foot.Children.Add(right);
        if (left != null) { DockPanel.SetDock(left, Dock.Left); foot.Children.Add(left); }
        _reportStatus = new TextBlock { Foreground = Brush("Dim"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        foot.Children.Add(_reportStatus);
        DockPanel.SetDock(foot, Dock.Bottom);
        grid.Children.Add(foot);
        grid.Children.Add(body);
        var card = new Border
        {
            Background = Brush("Panel"), BorderBrush = Brush("LineHi"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(20), Margin = new Thickness(40, 28, 40, 28), MaxWidth = width,
            VerticalAlignment = fill ? VerticalAlignment.Stretch : VerticalAlignment.Center, Child = grid,
        };
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(card, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(card, KeyboardNavigationMode.Cycle);
        _report!.Children.Clear();
        _report.Children.Add(card);
    }

    Button ReportButtonOf(string text, string id, Action click, bool primary = false)
    {
        var b = new Button { Content = text, Style = (Style)FindResource(primary ? "BtnPri" : "Btn"), Padding = new Thickness(14, 8, 14, 8), MinWidth = 90 };
        AutomationProperties.SetAutomationId(b, id);
        b.Click += (_, _) => click();
        return b;
    }

    void ReportStep1()
    {
        var body = new StackPanel();
        if (_reportAbout is { Count: > 0 } about)
            body.Children.Add(new TextBlock
            {
                Text = "This is in the report already: " + PlainLine(about), Foreground = Brush("Warn"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
            });
        body.Children.Add(new TextBlock { Text = "What happened?", Margin = new Thickness(0, 0, 0, 6) });
        _reportNote = new TextBox
        {
            Height = 110, MaxLength = ReportV2.NoteChars, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = _reportWords,
        };
        AutomationProperties.SetAutomationId(_reportNote, "report.note");
        AutomationProperties.SetName(_reportNote, "What happened?");
        _reportNote.TextChanged += (_, _) => _reportWords = _reportNote!.Text;
        body.Children.Add(_reportNote);
        body.Children.Add(new TextBlock
        {
            Text = "You can leave this empty. One sentence about what you saw helps a lot.", Foreground = Brush("Dim"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
        });
        ReportCard(560, false, "Report a problem", body, null,
            ReportButtonOf("Cancel", "report.cancel", CloseReport), ReportButtonOf("Show the report", "report.show", () => _ = ReportStep2Async(), primary: true));
        var box = _reportNote;
        box.Loaded += (_, _) => { box.Focus(); box.CaretIndex = box.Text.Length; };
    }

    async Task ReportStep2Async()
    {
        _reportText = new TextBox
        {
            IsReadOnly = true, IsUndoEnabled = false, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Text = "Making the report...",
            FontFamily = new FontFamily("Consolas"), FontSize = 12, VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        AutomationProperties.SetAutomationId(_reportText, "report.preview");
        AutomationProperties.SetName(_reportText, "Your report");
        _reportCopy = ReportButtonOf("Copy only", "report.copy", () => CopyReport(false));
        _reportDiscord = ReportButtonOf("Copy and open Discord", "report.discord", () => CopyReport(true), primary: true);
        _reportCopy.IsEnabled = _reportDiscord.IsEnabled = false;
        var back = ReportButtonOf("Back", "report.back", ReportStep1);
        var body = new DockPanel();
        var note = new TextBlock { Text = "Your name and folders are taken out.", Foreground = Brush("Dim"), FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(note, Dock.Bottom);
        body.Children.Add(note);
        body.Children.Add(_reportText);
        ReportCard(900, true, "Your report", body, back,
            ReportButtonOf("Cancel", "report.cancel", CloseReport), _reportCopy, _reportDiscord);
        back.Focus();
        int build = ++_reportBuild;
        var box = _reportText;
        try
        {
            var input = ReportInput(_reportWords, _reportAbout);
            var text = await Task.Run(() => ReportV2.Build(input));
            if (build != _reportBuild || _reportText != box) return;   // closed, or Back and again
            box.Text = text;
            _reportCopy.IsEnabled = _reportDiscord.IsEnabled = true;
            _reportDiscord.Focus();
        }
        catch (Exception ex)
        {
            if (build == _reportBuild && _reportText == box) box.Text = "Could not make the report: " + ex.Message;
        }
    }

    void CopyReport(bool discord)
    {
        if (_reportText == null) return;
        try { Clipboard.SetText(_reportText.Text); }   // exactly what is on screen
        catch (Exception ex) { ShowToast("Could not copy: " + ex.Message, "Bad"); return; }
        _reportCopied = true;   // the words are used up when the panel closes
        if (!discord) { if (_reportStatus != null) _reportStatus.Text = "Report copied"; return; }
        CloseReport();
        try
        {
            Process.Start(new ProcessStartInfo(Edition.SafeUrl(ReportText.DiscordInvite)) { UseShellExecute = true })?.Dispose();
            ShowToast(ReportText.Hint, "Acc");
            Log(ReportText.Hint);
        }
        catch (Exception ex) { ShowToast("Copied, but Discord did not open: " + ex.Message, "Warn"); }
    }
}
