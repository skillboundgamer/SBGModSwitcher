using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ModSwitcher2;

/// <summary>
/// The one report window of the debug build: the whole report, a box for the player's note, [Copy and open Discord] and
/// [Close]. It is a panel over the app, like the app's other pop-ups (a second Windows window took 40-50 ms to open on
/// the UI thread). The report is built off the UI thread; typing a note replaces only the note section of the preview,
/// so the preview always shows exactly what Copy puts on the clipboard. Nothing is sent from here.
/// </summary>
public sealed class ReportView : Grid
{
    internal readonly TextBox Preview, Note;
    readonly Button _copy;
    readonly TextBlock _status;
    ReportV3.Report? _report;
    int _noteLength;
    bool _closed;

    /// <summary>Done when the report is in the preview (or could not be made).</summary>
    internal Task Ready { get; }
    internal ReportV3.Report? Report => _report;
    /// <summary>UI-thread time of putting the report into the preview, for --perf.</summary>
    internal double ShowTextMs { get; private set; }

    public ReportView(Func<ReportV3.Report> build, Action<string> copy, Action close)
    {
        Background = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0));

        var grid = new Grid();
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
            grid.RowDefinitions.Add(new RowDefinition { Height = h });
        void Put(UIElement e, int row) { SetRow(e, row); grid.Children.Add(e); }

        Put(new TextBlock { Text = "Problem report (debug build)", FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = B("Txt") }, 0);
        Put(new TextBlock
        {
            Text = "This is the whole report. Read it first: Copy puts exactly this text on the clipboard. Nothing is sent from here.",
            TextWrapping = TextWrapping.Wrap, Foreground = B("Dim"), Margin = new Thickness(0, 4, 0, 12),
        }, 1);
        Preview = new TextBox
        {
            IsReadOnly = true, IsUndoEnabled = false, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"), FontSize = 12, Text = "Making the report...",
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        System.Windows.Automation.AutomationProperties.SetName(Preview, "Report preview");
        Put(Preview, 2);
        Put(new TextBlock { Text = "Your note (optional): what did you do, what happened?", Foreground = B("Dim"), Margin = new Thickness(0, 12, 0, 6) }, 3);
        Note = new TextBox
        {
            Height = 72, MaxLength = ReportV3.NoteChars, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        System.Windows.Automation.AutomationProperties.SetName(Note, "Your note");
        Put(Note, 4);

        var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var closeButton = new Button { Content = "Close", Style = (Style)Application.Current.FindResource("Btn"), MinWidth = 90 };
        _copy = new Button
        {
            Content = "Copy and open Discord", Style = (Style)Application.Current.FindResource("BtnPri"),
            Margin = new Thickness(0, 0, 10, 0), IsEnabled = false,
        };
        DockPanel.SetDock(closeButton, Dock.Right); DockPanel.SetDock(_copy, Dock.Right);
        row.Children.Add(closeButton);
        row.Children.Add(_copy);
        _status = new TextBlock { Foreground = B("Dim"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        row.Children.Add(_status);
        Put(row, 5);

        var card = new Border
        {
            Background = B("Panel"), BorderBrush = B("LineHi"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(20), Margin = new Thickness(40, 28, 40, 28), MaxWidth = 1000, Child = grid,
        };
        // the keyboard stays in the card
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(card, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(card, KeyboardNavigationMode.Cycle);
        Children.Add(card);

        void Shut() { _closed = true; close(); }
        closeButton.Click += (_, _) => Shut();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Shut(); }
            // Ctrl+1.., Ctrl+S, Ctrl+K and Ctrl+F belong to the app behind; text editing keys pass
            else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0
                     && e.Key is (>= Key.D0 and <= Key.D9) or Key.S or Key.K or Key.F) e.Handled = true;
        };
        Note.TextChanged += (_, _) => PutNote();
        _copy.Click += (_, _) =>
        {
            try { copy(Preview.Text); _status.Text = ReportText.Hint; }
            catch (Exception ex) { _status.Text = "Could not copy: " + ex.Message; }
        };
        Loaded += (_, _) => Note.Focus();
        Ready = LoadAsync(build);
    }

    static Brush B(string key) => (Brush)Application.Current.FindResource(key);

    async Task LoadAsync(Func<ReportV3.Report> build)
    {
        try
        {
            var report = await Task.Run(build);
            if (_closed) return;
            var text = report.Text(Note.Text);
            var sw = Stopwatch.StartNew();
            Preview.Text = text;
            UpdateLayout();
            ShowTextMs = sw.Elapsed.TotalMilliseconds;
            _noteLength = report.NoteBlock(Note.Text).Length;
            _report = report;
            _copy.IsEnabled = true;
            _status.Text = $"Report {report.Code}, {text.Length:N0} characters.";
        }
        catch (Exception ex)
        {
            Preview.Text = "Could not make the report: " + ex.Message;
            _status.Text = Preview.Text;
        }
    }

    /// <summary>One edit in the preview: the note section only.</summary>
    void PutNote()
    {
        if (_report == null) return;   // LoadAsync reads the note when it fills the preview
        var block = _report.NoteBlock(Note.Text);
        Preview.Select(_report.Head.Length, _noteLength);
        Preview.SelectedText = block;
        Preview.Select(0, 0);
        _noteLength = block.Length;
    }
}
