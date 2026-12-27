using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ModSwitcher2;

/// <summary>
/// The last step of the first start: two small cards, Living and Lite. Only a player who never finished the guide sees it; later the icon
/// in the title bar and Settings, card Look, do the same. The choice itself is <see cref="Living"/> (SettingsLook.cs), there is no second one:
/// a click works at once and is saved, and going on without a click keeps what the app picked for this screen and saves nothing.
/// Speed: two buttons are built when the step opens; a click changes their edge and tick, nothing is built again.
/// </summary>
public partial class MainWindow
{
    const int LookStep = 4;

    /// <summary>The steps of the guide that is open: with this one at the first start, without it afterwards.</summary>
    string[] _guideSteps = GuideNames;
    readonly List<(bool Living, Button Button, FrameworkElement Tick, TextBlock Memory)> _guideLooks = new();

    void GuideLookOpen()
    {
        _guideSteps = _settings.GuideDone ? GuideNames : [.. GuideNames, "Look"];
        _guideLooks.Clear();
    }

    FrameworkElement GuideLook()
    {
        var sp = GuideHead("IcWave", "Living or Lite", "Change it any time with the wave icon at the top right.");
        var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(-6, 18, -6, 0) };
        _guideLooks.Clear();
        foreach (var living in new[] { true, false })
        {
            var tick = IconPath("IcCheck", "Acc", 0.8);
            DockPanel.SetDock(tick, Dock.Right);
            var name = new DockPanel();
            name.Children.Add(tick);
            name.Children.Add(new TextBlock { Text = living ? "Living" : "Lite", FontSize = 16, FontWeight = FontWeights.SemiBold });
            var text = new StackPanel { Margin = new Thickness(16, 14, 16, 15) };
            text.Children.Add(name);
            text.Children.Add(new TextBlock { Text = living ? "Fire, frost and sky move." : "Same photo, standing still.", Foreground = Brush("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
            var memory = new TextBlock { Foreground = Brush("Dim"), TextWrapping = TextWrapping.Wrap };
            text.Children.Add(memory);
            var b = new Button { Style = (Style)FindResource("HomeChip"), Margin = new Thickness(6, 0, 6, 0) };
            b.Content = new Border { CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(2), Child = text };
            AutomationProperties.SetAutomationId(b, living ? "guide.look.living" : "guide.look.lite");
            b.Click += (_, _) => Living = living;
            row.Children.Add(b);
            _guideLooks.Add((living, b, tick, memory));
        }
        sp.Children.Add(row);
        ShowGuideLook(true);
        return sp;
    }

    /// <summary>Which card is picked, and what each costs on this screen. ShowLook calls it after every change of the choice or the screen.</summary>
    void ShowGuideLook(bool first = false)
    {
        if (_guideLooks.Count == 0 || _guideStep != LookStep) return;
        var (cost, less) = LivingCost.At(Scale);
        foreach (var (living, b, tick, memory) in _guideLooks)
        {
            bool on = living == Living;
            tick.Visibility = Show(on);
            ((Border)b.Content).BorderBrush = on ? Brush("Acc") : null;
            memory.Text = living ? $"Uses more memory: up to about {cost} MB." : $"About {less} MB.";
            AutomationProperties.SetName(b, (living ? "Living" : "Lite") + (on ? ", picked" : ""));
        }
        if (!first) GuideDots();   // its dot turns green
    }

#if SBG_DEV
    /// <summary>For --player-check: "Living*" = that card is picked.</summary>
    string GuideLookState() => _guideStep == LookStep
        ? string.Join(" ", _guideLooks.Select(c => (c.Living ? "Living" : "Lite") + (c.Tick.Visibility == Visibility.Visible ? "*" : ""))) : "-";
#endif
}
