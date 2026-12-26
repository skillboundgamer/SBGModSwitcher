using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ModSwitcher2;

/// <summary>Settings, card "Look": three pictures for the theme, three words for the motion. A click changes both at once and saves.</summary>
public partial class MainWindow
{
    static readonly (string Id, string Name)[] ThemeNames = { ("sky", "Sky"), ("night", "Night"), ("fire", "Fire") };
    static readonly (MotionLevel Level, string Name, string Text)[] MotionNames =
    {
        (MotionLevel.Full, "Full", "The picture lives and cards follow the mouse."),
        (MotionLevel.Calm, "Calm", "Only the picture on Home moves."),
        (MotionLevel.Still, "Still", "Nothing moves."),
    };
    readonly List<(string Id, Button Button, FrameworkElement Tick)> _themeButtons = new();
    readonly List<(MotionLevel Level, Button Button)> _motionButtons = new();
    TextBlock? _motionText;

    /// <summary>The saved theme and motion, before the window is drawn. No saved motion = what Windows says.</summary>
    void LoadLook()
    {
        Palette.Now.Theme = _settings.Theme;
        Motion.Level = Enum.TryParse<MotionLevel>(_settings.Motion, true, out var m) && Enum.IsDefined(m) ? m : Motion.WindowsDefault;
    }

    void BuildLookCard()
    {
        var sp = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        head.Children.Add(new Border { Style = (Style)FindResource("IcoBox"), Child = IconPath("IcEye", "Acc", 1) });
        head.Children.Add(new TextBlock { Text = "Look", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(head);

        var looks = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(-4, 0, -4, 14) };
        foreach (var (id, name) in ThemeNames)
        {
            var img = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Right };
            _ = FillLook(img, id);
            var tick = IconPath("IcCheck", "Acc", 0.75);
            tick.HorizontalAlignment = HorizontalAlignment.Right;
            tick.Margin = new Thickness(0, 0, 10, 0);
            var text = new Grid { Height = 32, VerticalAlignment = VerticalAlignment.Bottom, Background = Brush("ChipGlass") };
            text.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            text.Children.Add(tick);
            var box = new Grid { Height = 96, ClipToBounds = true, Background = new SolidColorBrush(Palette.Token(id, "bg")) };
            box.Children.Add(img);
            box.Children.Add(text);
            var b = new Button { Style = (Style)FindResource("HomeChip"), Content = box, Margin = new Thickness(4, 0, 4, 0), ToolTip = name + " theme" };
            System.Windows.Automation.AutomationProperties.SetAutomationId(b, "settings.theme." + id);
            System.Windows.Automation.AutomationProperties.SetName(b, name + " theme");
            b.Click += (_, _) => PickTheme(id);
            looks.Children.Add(b);
            _themeButtons.Add((id, b, tick));
        }
        sp.Children.Add(looks);

        var row = new DockPanel();
        row.Children.Add(new TextBlock { Text = "Motion", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0) });
        var seg = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (level, name, tip) in MotionNames)
        {
            var b = new Button { Style = (Style)FindResource("Btn"), Content = name, Padding = new Thickness(18, 5, 18, 6), Margin = new Thickness(0, 0, 6, 0), ToolTip = tip };
            System.Windows.Automation.AutomationProperties.SetAutomationId(b, "settings.motion." + name.ToLowerInvariant());
            b.Click += (_, _) => PickMotion(level);
            seg.Children.Add(b);
            _motionButtons.Add((level, b));
        }
        row.Children.Add(seg);
        sp.Children.Add(row);
        _motionText = new TextBlock { Foreground = Brush("Dim"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        sp.Children.Add(_motionText);
        ViewSettings.Children.Insert(0, new Border { Style = (Style)FindResource("CardBox"), Width = 460, Child = sp });
        ShowLook();
    }

    static async Task FillLook(Image img, string id) => img.Source = await Pics.GetAsync(id + "/still.jpg", 480);

    void PickTheme(string id)
    {
        if (Palette.Now.Theme == id) return;
        Palette.Now.Theme = _settings.Theme = id;
        _chipsShown = "\0";   // the chips' soft edge is a gradient with values of its own
        UpdateActiveChips();
        _ = Art.ShowAsync(id);
        ShowLook();
        TrySave();
    }

    void PickMotion(MotionLevel level)
    {
        Motion.Level = level;
        _settings.Motion = level.ToString();
        ShowLook();
        TrySave();
    }

    void ShowLook()
    {
        foreach (var (id, _, tick) in _themeButtons) tick.Visibility = Show(id == Palette.Now.Theme);
        foreach (var (level, b) in _motionButtons)
        {
            bool on = level == Motion.Level;
            b.Background = Brush(on ? "Acc2" : "Card");
            b.BorderBrush = Brush(on ? "Acc" : "Line");
        }
        if (_motionText != null)
            _motionText.Text = MotionNames.First(m => m.Level == Motion.Level).Text + " It starts with your Windows setting and is always still while you play.";
    }
}
