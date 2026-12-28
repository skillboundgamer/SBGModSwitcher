using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shapes;

namespace ModSwitcher2;

/// <summary>One page of ours on the web. Icon = a small sign of our own (App.xaml), never the logo of the site.</summary>
public sealed record Social(string Id, string Name, string What, string Icon, string Url);

/// <summary>
/// The section "Socials" of the page Help: four fixed addresses. A click opens the player's browser, nothing else; the app itself
/// loads nothing. A mod file cannot add or change one (its own links go through Edition.SafeUrl).
/// </summary>
public static class Socials
{
    public static readonly Social[] All =
    {
        new("discord", "Discord", "chat and help", "IcVoice", ReportText.DiscordInvite),
        new("x", "X", "news", "IcMegaphone", "https://x.com/SkillBoundGamer"),
        new("youtube", "YouTube", "videos", "IcPlayRound", "https://www.youtube.com/@SkillBoundGamer"),
        new("github", "GitHub", "updates", "IcUpRound", "https://github.com/skillboundgamer/SBGModSwitcher/releases"),
    };
}

public partial class MainWindow
{
    void BuildSocials()
    {
        foreach (var s in Socials.All)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Background = System.Windows.Media.Brushes.Transparent };
            row.Children.Add(new Path { Style = (Style)FindResource("ThSmallIcon"), Data = (System.Windows.Media.Geometry)FindResource(s.Icon), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = s.Name, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = s.What, Foreground = Brush("Dim"), FontSize = 12.5, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Style = (Style)HelpCards.FindResource("HelpQuiet"), Content = row, Margin = new Thickness(0, 0, 0, 9), ToolTip = "Opens in your browser: " + s.Url["https://".Length..] };
            AutomationProperties.SetAutomationId(b, "help.social." + s.Id);
            AutomationProperties.SetName(b, $"{s.Name}, {s.What}");
            b.Click += (_, _) => OpenWeb(s.Url);
            SocialRows.Children.Add(b);
        }
    }

    /// <summary>One Process.Start in the player's own browser.</summary>
    static void OpenWeb(string url)
    {
#if SBG_DEV
        if (PlayerCheckToasts != null) { PlayerCheckToasts.Add("opens " + url); return; }   // a hidden test mode never opens a browser
#endif
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch { /* no browser: nothing to do */ }
    }
}
