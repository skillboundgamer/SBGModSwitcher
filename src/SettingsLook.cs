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
        (MotionLevel.Full, "Living", "Fire, frost and sky move, and cards follow the mouse."),
        (MotionLevel.Calm, "Calm", "Only the picture on Home moves."),
        (MotionLevel.Lite, "Lite", "The same photo, standing still. Uses less memory."),
    };
    readonly List<(string Id, Button Button, FrameworkElement Tick)> _themeButtons = new();
    readonly List<(MotionLevel Level, Button Button)> _motionButtons = new();
    TextBlock? _motionText;
    FrameworkElement? _motionInfo;

    /// <summary>The saved theme and motion, before the window is drawn.</summary>
    void LoadLook()
    {
        Palette.Now.Theme = _settings.Theme;
        if (MotionPicked is { } m) Motion.Level = m; else SuggestMotion();
    }

    MotionLevel? MotionPicked => Enum.TryParse<MotionLevel>(_settings.Motion, true, out var m) && Enum.IsDefined(m) && m != MotionLevel.Still ? m : null;   // Still = only what Windows asks for

    /// <summary>Not picked yet: still when Windows wants no animations, Lite where Living costs a lot (LivingCost), else Living.</summary>
    void SuggestMotion()
    {
        if (MotionPicked != null) return;
        Motion.Level = Motion.WindowsDefault == MotionLevel.Still ? MotionLevel.Still : LivingCost.LiteFirst(Scale) ? MotionLevel.Lite : MotionLevel.Full;
    }

#if SBG_DEV
    double Scale => double.TryParse(Environment.GetEnvironmentVariable("SBG_TEST_SCALE"), System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : VisualTreeHelper.GetDpi(this).DpiScaleX;
#else
    double Scale => VisualTreeHelper.GetDpi(this).DpiScaleX;
#endif

    /// <summary>The window came to a screen with another scale.</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        SuggestMotion();
        ShowLook();
    }

    /// <summary>The one place to read and set the choice Living (true) or Lite (false): the icon in the title bar, Settings and
    /// the first start use it. Setting it works at once and is saved.</summary>
    internal bool Living { get => Motion.Level is MotionLevel.Full or MotionLevel.Calm; set => PickMotion(value ? MotionLevel.Full : MotionLevel.Lite); }

    void Living_Click(object sender, RoutedEventArgs e) => Living = !Living;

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
            System.Windows.Automation.AutomationProperties.SetAutomationId(b, "settings.motion." + level.ToString().ToLowerInvariant());
            b.Click += (_, _) => PickMotion(level);
            seg.Children.Add(b);
            _motionButtons.Add((level, b));
        }
        _motionInfo = new Border { Background = Brushes.Transparent, Child = IconPath("IcInfo", "Dim", 0.75), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetAutomationId(_motionInfo, "settings.motion.info");
        seg.Children.Add(_motionInfo);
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
            bool on = level == Motion.Level || (level == MotionLevel.Lite && Motion.Level == MotionLevel.Still);
            b.Background = Brush(on ? "Acc2" : "Card");
            b.BorderBrush = Brush(on ? "Acc" : "Line");
        }
        if (_motionText != null)
            _motionText.Text = Motion.Level == MotionLevel.Still ? "Animation effects are off in Windows, so nothing moves."
                : MotionNames.First(m => m.Level == Motion.Level).Text + (Living ? " Always still while you play." : "");
        if (_motionInfo != null)
        {
            var (living, lite) = LivingCost.At(Scale);
            _motionInfo.ToolTip = $"Memory on this screen, about: Living up to {living} MB, Lite {lite} MB. A bigger window needs more.";
        }
        ShowGuideLook();                                              // the first start, when it stands at that step
        if (LivingIcon == null) return;                               // before the window is built
        LivingIcon.Data = (Geometry)FindResource(Living ? "IcWave" : "IcWaveOff");
        LivingButton.ToolTip = Living ? "Living background. Click for Lite: uses less memory" : "Lite background. Click for Living: the photo moves";
        System.Windows.Automation.AutomationProperties.SetName(LivingButton, Living ? "Living background" : "Lite background");
    }
}

/// <summary>
/// What Living and Lite cost, as measured 2026-12-27: the whole app, window 1180x760, private memory in MB. Up to 150 % the starts differ
/// by less than 10 MB. From 175 % on the graphics driver keeps many pictures as big as the window in some starts and not in others:
/// Living is the highest that was seen there (without them 300 to 370).
/// </summary>
static class LivingCost
{
    /// <summary>Lite comes first where Living needs more than this on top of it.</summary>
    const int TooMuch = 100;
    static readonly (double Scale, double Living, double Lite)[] Measured =
        { (1, 180, 137), (1.25, 276, 177), (1.5, 280, 187), (1.75, 520, 193), (2, 550, 199), (2.25, 570, 230) };

    static (double Living, double Lite) Between(double scale)
    {
        var m = Measured;
        int i = 1;
        while (i < m.Length - 1 && scale > m[i].Scale) i++;
        double t = Math.Clamp((scale - m[i - 1].Scale) / (m[i].Scale - m[i - 1].Scale), 0, 1);
        return (m[i - 1].Living + (m[i].Living - m[i - 1].Living) * t, m[i - 1].Lite + (m[i].Lite - m[i - 1].Lite) * t);
    }

    /// <summary>For the player to read: rounded to 10 MB.</summary>
    public static (int Living, int Lite) At(double scale) { var (a, b) = Between(scale); return ((int)Math.Round(a / 10) * 10, (int)Math.Round(b / 10) * 10); }

    public static bool LiteFirst(double scale) { var (a, b) = Between(scale); return a - b > TooMuch; }
}
