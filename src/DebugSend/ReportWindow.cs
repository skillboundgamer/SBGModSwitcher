using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ModSwitcher2;

/// <summary>
/// The one report window of the debug build: the whole report, a box for the player's note, [Copy and open Discord] and
/// [Close]. The report is built off the UI thread; typing a note replaces only the note section of the preview, so the
/// preview always shows exactly what Copy puts on the clipboard. Nothing is sent from here.
/// </summary>
public sealed class ReportWindow : Window
{
    internal readonly TextBox Preview, Note;
    internal readonly Button CopyButton;
    readonly TextBlock _status;
    ReportV3.Report? _report;
    int _noteLength;

    /// <summary>Done when the report is in the preview (or could not be made).</summary>
    internal Task Ready { get; }
    internal ReportV3.Report? Report => _report;
    /// <summary>UI-thread time of putting the report into the preview, for --perf.</summary>
    internal double ShowTextMs { get; private set; }

    public ReportWindow(Func<ReportV3.Report> build, Action<string> copy)
    {
        Title = "Problem report (debug build)";
        Width = 920; Height = 660; MinWidth = 620; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = B("Bg"); Foreground = B("Txt"); FontSize = 13;

        var grid = new Grid { Margin = new Thickness(18) };
        foreach (var h in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
            grid.RowDefinitions.Add(new RowDefinition { Height = h });
        void Put(UIElement e, int row) { Grid.SetRow(e, row); grid.Children.Add(e); }

        Put(new TextBlock
        {
            Text = "This is the whole report. Read it first: Copy puts exactly this text on the clipboard. Nothing is sent from here.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
        }, 0);
        Preview = new TextBox
        {
            IsReadOnly = true, IsUndoEnabled = false, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"), FontSize = 12, Text = "Making the report...",
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        System.Windows.Automation.AutomationProperties.SetName(Preview, "Report preview");
        Put(Preview, 1);
        Put(new TextBlock { Text = "Your note (optional): what did you do, what happened?", Foreground = B("Dim"), Margin = new Thickness(0, 12, 0, 6) }, 2);
        Note = new TextBox
        {
            Height = 58, MaxLength = ReportV3.NoteChars, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        System.Windows.Automation.AutomationProperties.SetName(Note, "Your note");
        Put(Note, 3);

        var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var close = new Button { Content = "Close", Style = (Style)Application.Current.FindResource("Btn"), IsCancel = true, MinWidth = 90 };
        CopyButton = new Button
        {
            Content = "Copy and open Discord", Style = (Style)Application.Current.FindResource("BtnPri"),
            Margin = new Thickness(0, 0, 10, 0), IsEnabled = false,
        };
        DockPanel.SetDock(close, Dock.Right); DockPanel.SetDock(CopyButton, Dock.Right);
        row.Children.Add(close);
        row.Children.Add(CopyButton);
        _status = new TextBlock { Foreground = B("Dim"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        row.Children.Add(_status);
        Put(row, 4);
        Content = grid;

        close.Click += (_, _) => Close();
        Note.TextChanged += (_, _) => PutNote();
        CopyButton.Click += (_, _) =>
        {
            try { copy(Preview.Text); _status.Text = ReportText.Hint; }
            catch (Exception ex) { _status.Text = "Could not copy: " + ex.Message; }
        };
        Ready = LoadAsync(build);
    }

    static Brush B(string key) => (Brush)Application.Current.FindResource(key);

    async Task LoadAsync(Func<ReportV3.Report> build)
    {
        try
        {
            var report = await Task.Run(build);
            var text = report.Text(Note.Text);
            var sw = Stopwatch.StartNew();
            Preview.Text = text;
            UpdateLayout();
            ShowTextMs = sw.Elapsed.TotalMilliseconds;
            _noteLength = report.NoteBlock(Note.Text).Length;
            _report = report;
            CopyButton.IsEnabled = true;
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
