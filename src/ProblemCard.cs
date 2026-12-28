using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace ModSwitcher2;

/// <summary>
/// A change that did not go into the game: a card that stays until the player closes it or the same mod goes in. It names the
/// mod and why, and has Try again, Report and Details. Its Report is the same report as Help's (HelpView.cs).
/// It is built in code at the first failure, so a run without one pays nothing.
/// </summary>
public partial class MainWindow
{
    /// <summary>One failed change. Lines = the Activity lines about it (the report's "The problem").</summary>
    sealed record FailedChange(string Name, bool TurningOn, string Why, IReadOnlyList<string> Lines, Func<Task> Retry);

    FailedChange? _problem;
    Border? _problemCard;
    TextBlock? _problemTitle, _problemWhy, _problemLog;
    Button? _problemDetails;

    /// <summary>Why a change failed, in plain words. A message that says itself that nothing was changed stays as it is.
    /// Nothing is said about the game files unless the error says it: a failed change can stop half way.</summary>
    static string WhyText(Exception ex)
    {
        int code = ex.HResult & 0xFFFF;
        if (ex is IOException && code is 32 or 33)
            return "Another program is using a game file. Close the game and other mod tools, then try again.";
        if (ex is UnauthorizedAccessException)
            return "Windows did not let the app write a file of the game. Close the game and other mod tools, then try again.";
        if (ex is IOException && code is 112 or 39) return "The drive is full. Free some space, then try again.";
        return ex.Message;
    }

    void ShowProblem(string name, bool turningOn, Exception ex, IReadOnlyList<string> lines, Func<Task> retry)
    {
        _problem = new FailedChange(name, turningOn, WhyText(ex), lines, retry);
        _problemCard ??= BuildProblemCard();
        _problemTitle!.Text = turningOn ? $"{name} is not on" : $"{name} was not changed";
        _problemWhy!.Text = _problem.Why;
        _problemLog!.Text = string.Join("\n", lines.Select(l => l.Trim()));
        ShowProblemDetails(false);
        _problemCard.Visibility = Visibility.Visible;
        PlaceProblemCard();
        ShowHelpLead();
    }

    /// <summary>The card goes: the player closed it, or a change of the same mod went in (name), or all of them.</summary>
    void ClearProblem(string? name = null)
    {
        if (_problem == null || (name != null && _problem.Name != name)) return;
        _problem = null;
        if (_problemCard != null) _problemCard.Visibility = Visibility.Collapsed;
        ShowHelpLead();
    }

    /// <summary>Above the Apply bar while that shows. While the bar's list is open the card moves to the top, so the player
    /// can read the list.</summary>
    void PlaceProblemCard()
    {
        if (_problemCard == null) return;
        bool bar = ApplyBar.Visibility == Visibility.Visible, list = bar && ApplyListBox.Visibility == Visibility.Visible;
        _problemCard.VerticalAlignment = list ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        _problemCard.Margin = new Thickness(16, list ? 16 : 0, 16, list ? 0 : bar ? 84 : 16);
    }

    void ShowProblemDetails(bool open)
    {
        _problemLog!.Visibility = Show(open);
        _problemDetails!.Content = open ? "Hide details ▴" : "Details ▾";
    }

    Border BuildProblemCard()
    {
        Button Make(string text, string id, string style, Action click)
        {
            var b = new Button { Content = text, Style = (Style)FindResource(style), Padding = new Thickness(14, 8, 14, 8) };
            AutomationProperties.SetAutomationId(b, id);
            b.Click += (_, _) => click();
            return b;
        }

        var close = Make("✕", "problem.close", "Btn", () => ClearProblem());
        close.Padding = new Thickness(8, 2, 8, 2);
        close.VerticalAlignment = VerticalAlignment.Top;
        close.ToolTip = "Close";
        AutomationProperties.SetName(close, "Close");
        DockPanel.SetDock(close, Dock.Right);
        _problemTitle = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(_problemTitle, "problem.title");
        _problemWhy = new TextBlock { Foreground = Brush("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        AutomationProperties.SetAutomationId(_problemWhy, "problem.why");
        var words = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        words.Children.Add(_problemTitle);
        words.Children.Add(_problemWhy);
        var top = new DockPanel();
        var icon = IconPath("IcWarn", "Bad", 0.8);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(icon, Dock.Left);
        top.Children.Add(icon);
        top.Children.Add(close);
        top.Children.Add(words);

        _problemDetails = Make("Details ▾", "problem.details", "Btn", () => ShowProblemDetails(_problemLog!.Visibility != Visibility.Visible));
        Button retry = null!;
        retry = Make("Try again", "problem.retry", "BtnPri", async () =>
        {
            if (_problem is not { } p) return;
            retry.IsEnabled = false;   // a second click must not start a second Apply
            try { await p.Retry(); }
            finally { retry.IsEnabled = true; }
        });
        var report = Make("Report", "problem.report", "Btn", () => OpenReport());
        var foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(retry, Dock.Right);
        DockPanel.SetDock(report, Dock.Right);
        report.Margin = new Thickness(0, 0, 8, 0);
        foot.Children.Add(retry);
        foot.Children.Add(report);
        _problemDetails.HorizontalAlignment = HorizontalAlignment.Left;
        foot.Children.Add(_problemDetails);

        _problemLog = new TextBlock { FontFamily = new FontFamily("Consolas"), FontSize = 12, Foreground = Brush("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        AutomationProperties.SetAutomationId(_problemLog, "problem.log");

        var box = new StackPanel();
        box.Children.Add(top);
        box.Children.Add(foot);
        box.Children.Add(_problemLog);
        var card = new Border
        {
            Background = Brush("Popup"), BorderBrush = Brush("Bad"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(18), MaxWidth = 640, MaxHeight = 360, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center,
            Child = box,
        };
        AutomationProperties.SetAutomationId(card, "problem.card");
        Grid.SetRowSpan(card, 3);
        Panel.SetZIndex(card, 5);
        MainArea.Children.Add(card);
        ApplyBar.IsVisibleChanged += (_, _) => PlaceProblemCard();
        ApplyListBox.IsVisibleChanged += (_, _) => PlaceProblemCard();
        return card;
    }
}
