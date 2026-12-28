using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace ModSwitcher2;

/// <summary>
/// Home: the title, one status, one big button, and what is on. The status is the most important problem (TopProblem) or
/// "Ready to play"; the big button does the one thing that is missing, else it starts the game.
/// Speed: texts only. The chips are built again only when what they show has changed.
/// </summary>
public partial class MainWindow
{
    Action? _heroAction, _playAction, _emptyAction;
    int _activeCount;
    string _chipsShown = "\0";
    RadioButton? _lastModTab;

    bool OnHome => TabOverview.IsChecked == true;

    // ---------- status and the big button ----------

    void UpdateHero(Problem? p)
    {
        var game = _settings.GamePath;
        bool folder = GameLocator.IsGameDir(game);
        string title, sub = "", tone = "Ok";
        string? link = null;
        _heroAction = null;
        var loader = folder ? LoaderNow() : null;
        string? extra = null;
        if (p is { Loader: true } && loader != null)
        {
            title = p.Text;
            sub = SubOf(loader);
            extra = loader.Extra;
            tone = p.Tone;
            // a soft state keeps Play: its button is a small link. A hard one is the big button (UpdatePlay)
            if (loader.Main == null) { link = "Show me how"; _heroAction = () => ShowGuide(1); }
            else if (loader.Soft && loader.Enabled) { link = loader.Main; _heroAction = LoaderAction(loader.Id, false); }
        }
        else if (p is { } q)
        {
            int cut = q.Text.IndexOf(": ", StringComparison.Ordinal);
            title = cut > 0 ? q.Text[..cut] : q.Text;
            sub = cut > 0 ? q.Text[(cut + 2)..].Trim() : "";
            tone = q.Tone;
            if (folder) { link = q.Action; _heroAction = q.OnAction; }
        }
        else if (folder && _loaderState == null) { title = "Checking your game…"; tone = "Dim"; }
        else if (_loaderWait.Count > 0 && _ldr is { Present: false } && !_extra.ContainsKey("loaderon"))
        {
            title = "Almost ready"; tone = "Warn";
            sub = $"{_loaderWait.Count} mod{(_loaderWait.Count == 1 ? " waits" : "s wait")} for the script loader.";
            if (_ldr.Problem == null) { link = "Turn loader on"; _heroAction = () => StageLoaderOn(); } else sub = _ldr.Problem;
        }
        else title = "Ready to play";
        if (!folder && _startError == null && _saveError == null) sub = "It is the folder with GoWR.exe in it.";
        bool working = _loaderBusy && _loaderWords.Length > 0;
        if (working) { sub = _loaderWords + ". Do not start the game now."; extra = null; }
        HomeLoaderExtraText.Text = extra ?? "";
        HomeLoaderExtra.Visibility = Show(extra != null);
        LoaderBar(HomeLoaderBar, working);

        HeroTitle.Text = title;
        HeroDot.Fill = Brush(tone);
        HeroSub.Text = sub;
        HeroSub.Visibility = Show(sub.Length > 0);
        HeroAction.Content = link;
        HeroAction.Visibility = Show(link != null);

        FolderLine.Visibility = Show(folder);
        FactsLine.Visibility = Show(folder && loader is not { Soft: false, Main: not null });
        FolderValue.Text = folder ? game : "";
        FolderValue.ToolTip = folder ? game : null;
        bool on = _loaderState is { Ok: true } && loader == null;
        LoaderFact.Text = on ? LoaderRanLine() : "";
        LoaderFact.Visibility = Show(on);
        GameVerTitle.Text = _ldr == null ? "" : _ldr.ExeVersion is { } v ? "Game " + v : "Game version not found";
        FactsSep.Visibility = Show(on && GameVerTitle.Text.Length > 0);

        UpdatePlay(folder);
        HomeEmpty();
        HomeLayout();
    }

    void UpdatePlay(bool folder)
    {
        var loader = folder ? LoaderNow() : null;
        var hard = loader is { Soft: false, Main: not null } ? loader : null;
        _homeSecondRun = null;
        string? second = null;
        if (!folder) Set("Set the game folder", "IcFolder", true, () => Browse_Click(this, new RoutedEventArgs()));
        // Repair writes the loader files, or they are not read yet: the game must not start in between
        else if (_repairing || _loaderReading && _loaderState == null) Set("Play", "IcPlay", false, null);
        else if (hard != null)
        {
            Set(hard.Main!, LoaderButtonIcon(hard), hard.Enabled && !_loaderBusy, LoaderAction(hard.Id, false));
            if (!_loaderBusy && hard.Second != null) { second = hard.Second; _homeSecondRun = LoaderAction(hard.Id, true); }
        }
        else if (_gameRunning == true) Set("Running", null, false, null);
        else Set("Play", "IcPlay", !_loaderBusy, PlayGame);
        HomeSecond.Content = second;
        HomeSecond.IsEnabled = hard is { SecondEnabled: true };
        HomeSecond.Visibility = Show(second != null);

        void Set(string text, string? icon, bool enabled, Action? run)
        {
            bool big = text is "Play" or "Running";
            PlayText.Text = big ? text.ToUpperInvariant() : text;
            PlayText.Spacing = big ? 0.12 : 0.05;
            PlayText.Tag = big;
            PlayIcon.Visibility = Show(icon != null);
            if (icon != null) PlayIcon.Data = (Geometry)FindResource(icon);
            // the triangle is filled, the other signs are drawn as lines; bound, because the colour changes when the button turns grey
            var ink = new System.Windows.Data.Binding("Foreground") { Source = PlayButton };
            PlayIcon.ClearValue(icon == "IcPlay" ? System.Windows.Shapes.Shape.StrokeProperty : System.Windows.Shapes.Shape.FillProperty);
            PlayIcon.SetBinding(icon == "IcPlay" ? System.Windows.Shapes.Shape.FillProperty : System.Windows.Shapes.Shape.StrokeProperty, ink);
            PlayButton.IsEnabled = enabled;
            System.Windows.Automation.AutomationProperties.SetName(PlayButton, text);
            _playAction = run;
        }
    }

    void Play_Click(object sender, RoutedEventArgs e) => _playAction?.Invoke();
    void HeroAction_Click(object sender, RoutedEventArgs e) => _heroAction?.Invoke();

    async void PlayGame()
    {
        var game = _settings.GamePath;
        if (!GameLocator.IsGameDir(game) || _repairing) return;
        try
        {
            var how = await Task.Run(() => GameStart.Run(game!));
            Log(how);
            ShowToast(GameStart.Held(game!) != null ? how : "Starting the game", "Acc");
        }
        catch (Exception ex) { Log("The game did not start: " + ex.Message, "Bad"); ShowToast("The game did not start: " + ex.Message, "Bad"); }
    }

    // ---------- what is on ----------

    sealed record HomeMod(ModGroup Group, string State, bool Bad, string Tip);

    void ShowHomeChips(List<HomeMod> on)
    {
        _activeCount = on.Count;
        int few = on.Count > 4 ? 3 : on.Count;
        var key = string.Join("\n", on.Select(m => $"{m.Group.PackId}|{m.Group.Id}|{m.Group.Name}|{m.State}|{m.Bad}|{m.Tip}"));
        if (key != _chipsShown)
        {
            _chipsShown = key;
            ActiveChips.Children.Clear();
            foreach (var m in on.Take(few)) ActiveChips.Children.Add(MakeHomeChip(m));
            if (on.Count > few)
            {
                var more = new Button
                {
                    Style = (Style)FindResource("HomeChip"), Width = 58, ToolTip = string.Join("\n", on.Skip(few).Select(m => m.Group.Name)),
                    Content = new TextBlock { Text = $"+{on.Count - few}", FontFamily = (FontFamily)FindResource("ThTitleFont"), FontWeight = FontWeights.SemiBold, FontSize = 18,
                                              HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
                System.Windows.Automation.AutomationProperties.SetAutomationId(more, "home.active.more");
                more.Click += (_, _) => OpenMods();
                ActiveChips.Children.Add(more);
            }
        }
        PaintModsOn(on);
        HomeEmpty();
        HomeLayout();
    }

    /// <summary>"3 mods on" and "Turn all mods off" under the tabs of the Mods page, only while a mod is on. It counts cards, as the
    /// tabs do: a second switch under a card is no mod of its own.</summary>
    void PaintModsOn(List<HomeMod> on)
    {
        _modsOn = on.Select(m => ParentOf(m.Group) ?? m.Group.Id).Distinct().Count();
        ModsOnText.Text = _modsOn == 1 ? "1 mod on" : $"{_modsOn} mods on";
        ShowModsOn();
    }

    int _modsOn;

    /// <summary>Also when the page changes: the line belongs to the Mods page, not to Add mods, Help or Settings.</summary>
    void ShowModsOn() => ModsOnLine.Visibility = Show(_modsOn > 0 && ModTabs.Visibility == Visibility.Visible);

    Button MakeHomeChip(HomeMod m)
    {
        // the first text in this grid is the mod's name: the click test finds the chip by it
        var g = new Grid();
        var side = new Grid { HorizontalAlignment = HorizontalAlignment.Right, ClipToBounds = true };
        if (Pics.Chip(m.Group.PackId, m.Group.Id) is { } pic)
        {
            var zoom = new ScaleTransform(1, 1);
            var img = new Image { Source = Pics.Cached(pic), Stretch = Stretch.Uniform, RenderTransform = zoom, RenderTransformOrigin = new Point(0.75, 0.4) };
            if (img.Source == null) _ = Fill(img, pic, m.Group);
            side.Children.Add(img);
            g.MouseEnter += (_, _) => Motion.Zoom(zoom, 1.06, 160);
            g.MouseLeave += (_, _) => Motion.Zoom(zoom, 1, 160);
        }
        else side.Children.Add(Sign(m.Group));
        g.Children.Add(side);
        var fade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        fade.GradientStops.Add(new GradientStop(Palette.Now["Chip"], 0.26));
        fade.GradientStops.Add(new GradientStop(Palette.Now["ChipClear"], 0.66));
        g.Children.Add(new Border { Background = fade });
        g.Children.Add(new Border { Width = 3, HorizontalAlignment = HorizontalAlignment.Left, Background = Brush(m.Bad ? "Warn" : "Acc") });
        g.Children.Add(new TextBlock
        {
            Text = m.Group.Name, FontFamily = (FontFamily)FindResource("ThTitleFont"), FontWeight = FontWeights.SemiBold, FontSize = 16.5, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
        });
        g.Children.Add(new TextBlock { Text = m.State, FontSize = 12.5, Foreground = Brush(m.Bad ? "Warn" : "Ok"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, TextTrimming = TextTrimming.CharacterEllipsis });
        g.SizeChanged += (_, e) => g.Clip = new RectangleGeometry(new Rect(e.NewSize), 7, 7);
        var b = new Button { Style = (Style)FindResource("HomeChip"), Content = g, ToolTip = m.Tip };
        System.Windows.Automation.AutomationProperties.SetName(b, $"{m.Group.Name}, {m.State}");
        b.Click += (_, _) => GoToCard(m.Group);
        return b;   // sizes: HomeLayout

        async Task Fill(Image img, string name, ModGroup group)
        {
            var got = await Pics.GetAsync(name);
            if (got != null) img.Source = got;
            else if (img.Parent is Grid at) { at.Children.Clear(); at.Children.Add(Sign(group)); }
        }
    }

    /// <summary>A mod without a picture: its drawn sign.</summary>
    FrameworkElement Sign(ModGroup g) => new System.Windows.Shapes.Path
    {
        Style = (Style)FindResource("Icon"), Data = TryFindResource(g.Icon) as Geometry ?? (Geometry)FindResource("IcRune"), Opacity = 0.7, StrokeThickness = 1.2,
        LayoutTransform = new ScaleTransform(1.8, 1.8), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 22, 0),
    };

    void ChipSize(Button b, bool small, double width)
    {
        b.Height = small ? 72 : 84;
        if (b.Content is not Grid g) return;
        b.Width = width;
        var t = g.Children.OfType<TextBlock>().ToList();
        double room = width * 0.58 - 18;
        t[0].Width = room;
        t[0].FontSize = FitName(t[0], room, small ? 15 : 16.5);
        t[0].LineHeight = Math.Round(t[0].FontSize * 1.15);
        t[0].MaxHeight = t[0].LineHeight * 2;
        t[0].Margin = new Thickness(18, 0, 0, small ? 25 : 26);
        t[1].MaxWidth = room;
        t[1].Margin = new Thickness(18, small ? 48 : 60, 0, 0);
    }

    /// <summary>The biggest letters with which the name fits in two lines. The title font has capitals only, so names are wide.</summary>
    static double FitName(TextBlock t, double room, double size)
    {
        var face = new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch);
        for (; size > 11.5; size -= 0.5)
        {
            var f = new FormattedText(t.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Brushes.Transparent, 1);
            double line = f.Height, word = f.MinWidth;
            f.MaxTextWidth = room;
            if (word <= room && f.Height <= line * 2.1) break;
        }
        return size;
    }

    /// <summary>"No mods yet" / "Nothing is on" in place of the chips, with the button that helps.</summary>
    void HomeEmpty()
    {
        bool folder = GameLocator.IsGameDir(_settings.GamePath);
        string? text = null, go = null;
        _emptyAction = null;
        if (!folder) { }   // the big button says what to do; nothing else belongs here
        else if (_modsError != null) text = _modsError;
        else if (_catalog?.Groups.Count == 0) { text = "No mods yet"; if (TabAdd.Visibility == Visibility.Visible) { go = "Add mods"; _emptyAction = () => TabAdd.IsChecked = true; } }
        else if (!_modsRead) text = "Checking your game files…";
        else if (_activeCount == 0) { text = "Nothing is on"; go = "Choose mods"; _emptyAction = OpenMods; }
        ActiveEmpty.Visibility = Show(text != null);
        ActiveEmptyText.Text = text ?? "";
        ActiveEmptyGo.Content = go;
        ActiveEmptyGo.Visibility = Show(go != null);
        HomeOnHead.Visibility = ActiveChips.Visibility = Show(folder && text == null && _activeCount > 0);
    }

    string? _modsError;   // the mod list or a check failed: Home says it instead of "nothing is on"
    bool _modsRead;       // one whole check of the mods has ended

    void ActiveEmptyGo_Click(object sender, RoutedEventArgs e) => _emptyAction?.Invoke();

    // ---------- sizes: they follow the window like the approved page ----------

    bool SmallWindow => Root.ActualWidth <= 1100;

    void HomeLayout()
    {
        double w = Root.ActualWidth, h = ViewOverview.ActualHeight;
        if (w < 1) return;
        bool small = SmallWindow, bar = ApplyBar.Visibility == Visibility.Visible;
        double left = small ? 26 : 34;
        SideCol.Width = new GridLength(small ? 56 : 66);
        MarkBox.Width = SideCol.Width.Value;
        if (!OnHome || h < 1) return;
        HomeTitle.Size = Math.Clamp(w * 0.047, 37, 72);
        HomeLine.Size = Math.Clamp(w * 0.0135, 14, 19);
        HomeStatus.Margin = new Thickness(0, small ? 14 : 22, 0, small ? 16 : 24);
        System.Windows.Documents.TextElement.SetFontSize(HomeStatus, small ? 13.5 : 14.5);
        double wide = Math.Min(620, w * 0.6);
        HeroTitle.MaxWidth = wide - 40 - (HeroAction.IsVisible ? 130 : 0);
        FolderValue.MaxWidth = wide - 70;
        HeroSub.MaxWidth = wide;
        HomeLoaderExtraText.MaxWidth = wide - 30;
        LoaderFact.MaxWidth = wide - 130;
        PlayButton.Height = HomeSecond.Height = small ? 56 : 66;
        PlayButton.MinWidth = small ? 196 : 236;
        PlayText.Size = PlayText.Tag is true ? (small ? 21 : 25) : small ? 16 : 18;
        // the Apply bar lies at the bottom: the chips move up so both can be seen
        HomeOn.Margin = new Thickness(left, 0, left, (small ? 18 : 26) + (bar ? 66 : 0));
        ActiveEmpty.Height = small ? 72 : 84;
        // up to four chips side by side: they get narrower together when the window is small
        var chips = ActiveChips.Children.OfType<Button>().ToList();
        int full = chips.Count(b => b.Content is Grid);
        double free = w - SideCol.Width.Value - 2 * left - (chips.Count - 1) * 14 - (chips.Count - full) * 58;
        double chip = full == 0 ? 252 : Math.Min(252, Math.Floor(free / full));
        foreach (var b in chips) { ChipSize(b, small, chip); b.Margin = new Thickness(0, 0, b == chips[^1] ? 0 : 14, 0); }

        HomeSay.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double say = HomeSay.DesiredSize.Height - HomeSay.Margin.Top;
        double room = h - HomeOn.Margin.Bottom - (small ? 110 : 122) - 10;   // never into the chips
        double top = Math.Max(4, Math.Min(h * 0.5 - say * 0.66, room - say));
        HomeSay.Margin = new Thickness(left, top, 0, 0);

        double status = 0;
        foreach (FrameworkElement line in HomeStatus.Children) if (line.Visibility == Visibility.Visible) status = Math.Max(status, line.DesiredSize.Width);
        double head = HomeTitle.DesiredSize.Height + HomeLine.DesiredSize.Height + HomeStatus.DesiredSize.Height - HomeStatus.Margin.Bottom;
        Art.TextArea = new Rect(SideCol.Width.Value + left, 40 + top, Math.Max(status, 200), head);
    }

    void OpenMods()
    {
        var tabs = new[] { TabBoss, TabCompanions, TabValhalla, TabTweaks }.Where(t => t.Visibility == Visibility.Visible).ToList();
        var to = _lastModTab != null && tabs.Contains(_lastModTab) ? _lastModTab : tabs.FirstOrDefault();
        if (to != null) to.IsChecked = true;
        else if (TabAdd.Visibility == Visibility.Visible) { TabAdd.IsChecked = true; ShowToast("No mods yet: add one here", "Acc"); }
        NavMods.IsChecked = to?.IsChecked == true;
    }

    void NavMods_Click(object sender, RoutedEventArgs e) => OpenMods();
}

/// <summary>Starts the game: through Steam, else its exe. In a test folder or a hidden test mode it only says so.</summary>
public static class GameStart
{
    const string SteamUrl = "steam://rungameid/2322010";

    /// <summary>Why the game must not be started from here; null = it may.</summary>
    public static string? Held(string game)
    {
        if (File.Exists(Path.Combine(game, "sbg_sandbox.txt"))) return "test folder";
        if (Environment.GetCommandLineArgs().Skip(1).Any(a => a.StartsWith("--", StringComparison.Ordinal))) return "test mode";
        if (Environment.GetEnvironmentVariable("SBG_APPDATA") is { Length: > 0 }) return "test settings";
        return null;
    }

    public static string Run(string game)
    {
        if (Held(game) is { } why) return $"Play: the game is not started here ({why})";
        bool steam;
        using (var k = Registry.ClassesRoot.OpenSubKey("steam")) steam = k?.GetValue("URL Protocol") != null;
        var exe = Path.Combine(game, GameLocator.ExeName);
        var start = steam ? new ProcessStartInfo(SteamUrl) { UseShellExecute = true }
                          : new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = game };
        Process.Start(start)?.Dispose();
        return steam ? "Play: asked Steam to start the game" : "Play: started GoWR.exe";
    }
}

/// <summary>One line of text with space between the letters (WPF's TextBlock has none). Shade = a dark copy one pixel lower, much
/// cheaper than a shadow effect over a picture that moves.</summary>
public sealed class SpacedText : FrameworkElement
{
    static DependencyProperty Reg<T>(string name, T def) => DependencyProperty.Register(name, typeof(T), typeof(SpacedText),
        new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((SpacedText)d)._marks = null));

    public static readonly DependencyProperty TextProperty = Reg("Text", "");
    public static readonly DependencyProperty SizeProperty = Reg("Size", 14.0);
    public static readonly DependencyProperty SpacingProperty = Reg("Spacing", 0.05);
    public static readonly DependencyProperty WeightProperty = Reg("Weight", FontWeights.Normal);
    public static readonly DependencyProperty FillProperty = Reg<Brush?>("Fill", null);
    public static readonly DependencyProperty ShadeProperty = Reg("Shade", true);

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    /// <summary>Space after each letter, in parts of the font size.</summary>
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }
    public FontWeight Weight { get => (FontWeight)GetValue(WeightProperty); set => SetValue(WeightProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public bool Shade { get => (bool)GetValue(ShadeProperty); set => SetValue(ShadeProperty, value); }

    List<(Geometry Shape, double X)>? _marks;
    double _width, _height;

    void Build()
    {
        if (_marks != null) return;
        _marks = new();
        _width = _height = 0;
        var face = new Typeface((FontFamily)FindResource("ThTitleFont"), FontStyles.Normal, Weight, FontStretches.Normal);
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var c in Text)
        {
            var f = new FormattedText(c.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, Size, Brushes.Transparent, dip);
            _height = Size * 1.14;   // the font's own line is much higher than its letters
            _marks.Add((f.BuildGeometry(new Point(_width, _height * 0.82 - f.Baseline)), _width));
            _width += f.WidthIncludingTrailingWhitespace + Size * Spacing;
        }
        _width = Math.Max(0, _width - Size * Spacing);
    }

    protected override Size MeasureOverride(Size room) { Build(); return new Size(Math.Ceiling(_width), Math.Ceiling(_height)); }

    protected override void OnRender(DrawingContext dc)
    {
        Build();
        if (_marks == null || _marks.Count == 0) return;
        var all = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var (shape, _) in _marks) all.Children.Add(shape);
        if (Shade)
        {
            dc.PushOpacity(0.7);
            dc.PushTransform(new TranslateTransform(0, 1.2));
            dc.DrawGeometry(new SolidColorBrush(Palette.Now["Shadow"]), null, all);
            dc.Pop();
            dc.Pop();
        }
        dc.DrawGeometry(Fill, null, all);
    }
}
