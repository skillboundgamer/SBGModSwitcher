#if SBG_DEV
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace ModSwitcher2;

public partial class App
{
    /// <summary>--ui-shots OUT APPDATA GAME: pictures of the screens of the window plus a layout check of each (dev build only).
    /// OUT is a folder. GAME must be a sandbox game folder (sbg_sandbox.txt), else exit code 2 (StartDevRun, PlayerCheck.cs).</summary>
    void StartUiShots(string outDir, string appData, string game) =>
        StartDevRun("--ui-shots", outDir, appData, game, w => w.RunUiShotsAsync(outDir));
}

/// <summary>
/// The screen pictures. A page that scrolls gets one more picture of the whole page (1180x760, 100 %). Environment
/// variables (all optional):
///   SBG_SHOTS_SET     screen groups, comma list: pages, guide, disclaimer, review, search, activity, toast, drop, banner, packs.
///                     Default: all but packs. "none" = no picture, only the start-up (it fills a new sandbox): exit code 3.
///   SBG_SHOTS_SIZES   window sizes in DIPs, "960x640,1180x760,..." (default: 960x640,1180x760,1280x680,1920x1040)
///   SBG_SHOTS_SCALES  display scales in percent (default 100,150)
///   SBG_SHOTS_ZIPS    for "packs": two zips of one made-up pack, older first, joined by ';'
/// A screen is set up in the live window (off screen). For each size and scale the window's content is moved into a root of
/// its own with that DPI (VisualTreeHelper.SetRootDpi), laid out, checked, drawn into a bitmap and moved back. So a size
/// larger than this PC's screen and a scale other than this PC's work the same way. The content size is the window size
/// the whole window: the title bar is our own (FrameW x FrameH is 0).
/// Frozen for equal pictures: endless animations are stopped at their start value, clock times, dates and ETA texts are
/// replaced, the game chip says "Game idle" (no process is looked at), the toast is hidden outside its own screen.
/// Output: OUT\&lt;screen&gt;@&lt;w&gt;x&lt;h&gt;-&lt;scale&gt;.png, OUT\checks.tsv, OUT\screens.tsv.
/// Exit code: 0 every screen drawn, 1 some screen is VOID (a line in screens.tsv says why), 3 no picture at all.
/// </summary>
public partial class MainWindow
{
    const double FrameW = 0, FrameH = 0;   // our own title bar: the content is the whole window

    string _shotDir = "";
    readonly List<(int W, int H)> _shotSizes = new();
    readonly List<int> _shotScales = new();
    readonly List<string> _shotScreens = new(), _shotChecks = new();
    int _shotCount, _shotVoid;
    string _shotFrame = "-";

    internal async Task<int> RunUiShotsAsync(string outDir)
    {
        _shotDir = Path.GetFullPath(outDir);
        Directory.CreateDirectory(_shotDir);
        foreach (var s in (Environment.GetEnvironmentVariable("SBG_SHOTS_SIZES") is { Length: > 0 } sz ? sz : "960x640,1180x760,1280x680,1920x1040").Split(','))
        { var p = s.Trim().Split('x'); _shotSizes.Add((int.Parse(p[0]), int.Parse(p[1]))); }
        foreach (var s in (Environment.GetEnvironmentVariable("SBG_SHOTS_SCALES") is { Length: > 0 } sc ? sc : "100,150").Split(','))
            _shotScales.Add(int.Parse(s.Trim()));
        var set = (Environment.GetEnvironmentVariable("SBG_SHOTS_SET") is { Length: > 0 } st ? st : "pages,home,guide,disclaimer,review,search,activity,toast,drop,banner")
            .Split(',').Select(x => x.Trim()).ToHashSet();
        _shotScreens.Add("screen\tsize\tscale\tfile\tcontent\tpixels\tpage_scroll\tdpi");
        _shotChecks.Add("screen\tsize\tscale\tkind\telement\ttext\tdetail");

        // the window's frame on this PC, for the record (the pictures use the fixed one above)
        if (Content is FrameworkElement c0) _shotFrame = string.Format(CultureInfo.InvariantCulture, "{0:0.#}x{1:0.#}", ActualWidth - c0.ActualWidth, ActualHeight - c0.ActualHeight);
        _shotScreens.Add($"# frame on this PC {_shotFrame} DIP, used {FrameW}x{FrameH}; screen dpi {VisualTreeHelper.GetDpi(this).DpiScaleX * 100:0}%");

        _gameRunning = false;   // no process is looked at: other programs on this PC must not change a picture
        UpdateChips();
        Motion.Level = MotionLevel.Still;   // every short motion ends at once, the picture stands
        // a picture made in memory is drawn without the graphics card, where our shader cannot run: the art takes its own way
        // for a PC without one (the plain photo under dark gradients)
        Art.NoShader = true;
        await Art.ShowAsync(Palette.Now.Theme);
        _shotScreens.Add("# art: " + Art.State);
        UpdateBanner();
        await ShotSettle();

        async Task Group(string name, Func<Task> run)
        {
            if (!set.Contains(name)) return;
            try
            {
                if (!DevInSandbox) throw new InvalidOperationException("the game folder is no longer a sandbox");
                await run();
            }
            catch (Exception ex) { ShotVoid(name, ex.Message); Console.Error.WriteLine(name + ": " + ex); ShotHome(); await ShotSettle(); }
        }

        await Group("pages", ShotPagesAsync);
        await Group("home", ShotHomeStatesAsync);
        await Group("clean", async () =>
        {
            if (!await RunCleanCheckAsync(false)) throw new InvalidOperationException("the clean check did not run");
            TabOverview.IsChecked = true;
            await ShotSettle();
            await ShotAsync("home-repair");
            TabHelp.IsChecked = true;
            await ShotSettle();
            await ShotAsync("help-repair");
            TabSettings.IsChecked = true;
            await ShotSettle();
            await ShotAsync("banner-repair");
        });
        await Group("banner", ShotBannerAsync);
        await Group("search", ShotSearchAsync);
        await Group("activity", ShotActivityAsync);
        await Group("review", ShotReviewAsync);
        await Group("toast", async () =>
        {
            ShowToast("Applied 3 changes: restart the game. A second, longer sentence shows how a long result line wraps.", "Ok");
            _toastTimer?.Stop();
            await ShotAsync("toast", keepToast: true);
            Toast.Visibility = Visibility.Collapsed;
        });
        await Group("drop", async () =>
        {
            ShowDropGlow(true);
            await ShotAsync("drop-zone");
            ShowDropGlow(false);
        });
        await Group("guide", ShotGuideAsync);
        await Group("disclaimer", async () =>
        {
            ShowDisclaimer();
            await ShotAsync("disclaimer");
            Disclaimer.Visibility = Visibility.Collapsed;
            MainArea.IsEnabled = Rail.IsEnabled = true;
        });
        await Group("help", ShotHelpAsync);   // HelpShots.cs
        await Group("packs", ShotPacksAsync);

        File.WriteAllLines(Path.Combine(_shotDir, "screens.tsv"), _shotScreens);
        File.WriteAllLines(Path.Combine(_shotDir, "checks.tsv"), _shotChecks);
        Console.Out.WriteLine($"pictures {_shotCount}, void screens {_shotVoid}, check lines {_shotChecks.Count - 1}");
        return _shotCount == 0 ? 3 : _shotVoid > 0 ? 1 : 0;
    }

    void ShotVoid(string screen, string why)
    {
        _shotVoid++;
        _shotScreens.Add($"{screen}\t-\t-\tVOID\t{why.Replace('\n', ' ').Replace('\t', ' ')}\t-\t-\t-");
    }

    /// <summary>Back to Home with nothing open (also after a screen group failed half way).</summary>
    void ShotHome()
    {
        DemoDelayMs = 0;
        _listOpen = false; _applied = null;
        foreach (var o in new FrameworkElement[] { GuideOverlay, PackOverlay, Disclaimer, DropGlow, SearchPanel, SearchScrim, Toast })
        { o.BeginAnimation(OpacityProperty, null); o.Visibility = Visibility.Collapsed; o.Opacity = 1; }
        _packBusy = false;
        MainArea.IsEnabled = Rail.IsEnabled = true;
        TabOverview.IsChecked = true;
    }

    async Task ShotSettle(int ms = 650)
    {
        await PcSettle();
        for (int i = 0; i < 600 && _itemsBuilding; i++) await Task.Delay(100);
        if (_itemsBuilding) Console.Error.WriteLine("the item list was still being built after 60 s");
        for (int i = 0; i < 100 && ReferenceEquals(_search, SearchIndex.Empty) && _searchBuilt; i++) await Task.Delay(50);
        await Task.Delay(ms);   // one-shot animations (at most ~0.5 s) reach their end
        await Idle();
    }

    // ---------- the screen groups ----------

    IEnumerable<(string Name, RadioButton Tab)> ShotTabs() =>
        new[] { ("home", TabOverview), ("boss", TabBoss), ("companions", TabCompanions), ("valhalla", TabValhalla), ("tweaks", TabTweaks), ("add", TabAdd), ("help", TabHelp), ("settings", TabSettings) }
        .Where(t => t.Item2.Visibility == Visibility.Visible);

    async Task ShotPagesAsync()
    {
        foreach (var (name, tab) in ShotTabs().ToList())
        {
            tab.IsChecked = true;
            await ShotSettle();
            await ShotAsync("tab-" + name, full: true);
            // the loadout editor is a page of its own behind "Edit loadout" (LoadoutEditor.cs)
            if (tab == TabValhalla && _loadoutRoot is { Visibility: Visibility.Visible })
            {
                LoOpenEditor();
                await ShotSettle();
                await ShotAsync("tab-" + name + "-loadout");
                LoCloseEditor();
            }
        }
        TabOverview.IsChecked = true;
    }

    /// <summary>Home while the game runs, with an edit that waits, and in the other two themes; Settings and Help in them too.</summary>
    async Task ShotHomeStatesAsync()
    {
        TabOverview.IsChecked = true;
        _gameRunning = true; UpdateChips(); UpdateBanner();
        await ShotSettle(100);
        await ShotAsync("home-running");
        _gameRunning = false; UpdateChips(); UpdateBanner();
        if (_cards.Values.FirstOrDefault(c => c.Group.Presets.Count > 1 && _active.ContainsKey(c.Group.Id)) is { } card)
        {
            int now = _active[card.Group.Id];
            StageEdit(card, Enumerable.Range(0, card.Group.Presets.Count).First(i => i != now && !card.Group.Presets[i].Disabled));
            await ShotSettle(100);
            await ShotAsync("home-edit");
            DiscardAll_Click(this, new RoutedEventArgs());
            ShotNoToast();
        }
        // chips: the answers of the disk are replaced for the picture, nothing is written
        var disk = _active.ToDictionary(k => k.Key, k => k.Value);
        var some = _catalog?.Groups.Where(g => g.Presets.Count > 1).ToList() ?? new();
        foreach (var n in new[] { 1, 4, some.Count }.Where(n => n > 0 && n <= some.Count).Distinct())
        {
            foreach (var g in some) _active[g.Id] = g.Vanilla;
            foreach (var g in some.Take(n)) _active[g.Id] = Enumerable.Range(0, g.Presets.Count).First(i => i != g.Vanilla);
            UpdateActiveChips();
            await ShotSettle(300);
            await ShotAsync(n == some.Count ? "home-on-all" : "home-on-" + n);
        }
        foreach (var id in new[] { "night", "fire" })
        {
            Palette.Now.Theme = id;
            _chipsShown = "\0";
            UpdateActiveChips();
            await Art.ShowAsync(id);
            foreach (var (name, tab) in new[] { ("home", TabOverview), ("help", TabHelp), ("settings", TabSettings) })
            {
                tab.IsChecked = true;
                ShowLook();
                await ShotSettle(100);
                await ShotAsync($"{name}-{id}");
            }
        }
        foreach (var (id, i) in disk) _active[id] = i;
        Palette.Now.Theme = "sky";
        _chipsShown = "\0";
        UpdateActiveChips();
        ShowLook();
        await Art.ShowAsync("sky");
        TabOverview.IsChecked = true;
        await ShotSettle(100);
    }

    void ShotNoToast() { _toastTimer?.Stop(); Toast.Visibility = Visibility.Collapsed; }

    /// <summary>The problem banner (only on pages other than Home): a restart that waits.</summary>
    async Task ShotBannerAsync()
    {
        _restartPending.Add("Test mod with a long name");
        _restartPending.Add("Second test mod");
        var tab = ShotTabs().Select(t => t.Tab).FirstOrDefault(t => t != TabOverview) ?? TabSettings;
        tab.IsChecked = true;
        UpdateBanner();
        await ShotSettle();
        await ShotAsync("banner-page");
        TabOverview.IsChecked = true;
        UpdateBanner();
        await ShotSettle();
        await ShotAsync("banner-home");
        _restartPending.Clear();
        UpdateBanner();
    }

    async Task ShotSearchAsync()
    {
        TabOverview.IsChecked = true;
        await ShotSettle();
        TopSearch_GotFocus(this, null!);   // the focus look, without the keyboard focus of a window that is not in front
        await ShotAsync("search-open");
        foreach (var (name, q) in new[] { ("search-results", "a"), ("search-none", "qzqzqz") })
        {
            TopSearch.Text = q;
            await ShotSettle(200);
            if (SearchPanel.Visibility != Visibility.Visible) throw new InvalidOperationException("the search panel did not open for " + q);
            await ShotAsync(name);
        }
        TopSearch.Text = "";
        TopSearch_LostFocus(this, null!);
    }

    async Task ShotActivityAsync()
    {
        TabHelp.IsChecked = true;
        Log("a long activity line that shows how a full path and a long message wrap: exec\\dc\\pc_le\\gbl_wadloadtable.dcb was put back to the original file of the game", "Warn");
        if (ActivityList.Visibility != Visibility.Visible) ActivityToggle_Click(this, new RoutedEventArgs());
        await ShotSettle();
        await ShotAsync("activity");
        ActivityToggle_Click(this, new RoutedEventArgs());
    }

    /// <summary>Picks in the cards only (nothing is written), the Apply bar, its list, Undo, then the result line (shown only).</summary>
    async Task ShotReviewAsync()
    {
        ModGroup? first = null;
        foreach (var card in _cards.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Value).ToList())
        {
            var g = card.Group;
            int now = _active.TryGetValue(g.Id, out var a) ? a : -1;
            for (int i = 0; i < g.Presets.Count; i++)
                if (i != now && i != g.Vanilla && !g.Presets[i].Disabled && !card.Missing.ContainsKey(i)) { StageEdit(card, i); first ??= g; break; }
        }
        if (first == null) throw new InvalidOperationException("no mod card has a preset to pick");
        (TabFor(first.Tab) ?? TabBoss).IsChecked = true;
        await ShotSettle();
        await ShotAsync("apply-bar");
        _listOpen = true;
        UpdatePendingUi();
        await ShotSettle();
        await ShotAsync("apply-list");
        DiscardAll_Click(this, new RoutedEventArgs());
        ShotNoToast();
        _applied = (2, "full");
        UpdatePendingUi();
        await ShotSettle();
        await ShotAsync("apply-done");
        _applied = null;
        UpdatePendingUi();
        TabOverview.IsChecked = true;
        await ShotSettle();
    }

    async Task ShotGuideAsync()
    {
        TabOverview.IsChecked = true;
        for (int i = 0; i < GuideNames.Length; i++)
        {
            ShowGuide(i);
            await ShotSettle();
            await ShotAsync($"guide-{i + 1}");
        }
        // closed without CloseGuide(): that would write GuideDone
        GuideOverlay.BeginAnimation(OpacityProperty, null);
        GuideOverlay.Visibility = Visibility.Collapsed;
        GuideOverlay.Children.Clear();
        MainArea.IsEnabled = Rail.IsEnabled = true;
    }

    async Task<Button> ShotPackButton(Func<Button, bool> which, string name)
    {
        for (int i = 0; i < 200; i++)
        {
            var b = FindAll<Button>(PackOverlay).FirstOrDefault(x => which(x) && x.IsVisible);
            if (b != null) return b;
            await Task.Delay(50);
        }
        throw new InvalidOperationException("the pack panel showed no button: " + name);
    }

    static void ShotPress(Button b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    /// <summary>The real install, update and remove flows on a made-up pack (two zips: version 1 and 2 of one pack).</summary>
    async Task ShotPacksAsync()
    {
        var zips = (Environment.GetEnvironmentVariable("SBG_SHOTS_ZIPS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        if (zips.Length != 2 || !zips.All(File.Exists)) throw new InvalidOperationException("SBG_SHOTS_ZIPS needs two zip files");
        TabOverview.IsChecked = true;
        var before = _packs.Select(p => p.Info.Id).ToHashSet();

        DemoDelayMs = 0;
        var install = InstallPackAsync(zips[0]);
        var yes = await ShotPackButton(b => b.IsDefault, "Install");
        await ShotSettle();
        await ShotAsync("pack-preview");
        ShotPress(yes);
        await install;
        await ShotSettle();
        var id = _packs.Select(p => p.Info.Id).FirstOrDefault(x => !before.Contains(x))
                 ?? throw new InvalidOperationException("the made-up pack was not installed: " + _activity.ToString().TrimEnd().Split('\n').Last());
        await ShotAsync("pack-done");
        ClosePackPanel();
        await ShotSettle();

        // the update stops at "turn the old version off" long enough for its picture
        var update = InstallPackAsync(zips[1]);
        yes = await ShotPackButton(b => b.IsDefault, "Install (update)");
        DemoDelayMs = 30000;
        ShotPress(yes);
        for (int i = 0; i < 200 && _catalog!.Groups.Any(g => g.PackId == id); i++) await Task.Delay(50);
        await ShotSettle(1200);
        if (update.IsCompleted) throw new InvalidOperationException("the update ended before its picture");
        await ShotAsync("pack-progress");
        DemoDelayMs = 0;
        await update;
        await ShotSettle();
        ClosePackPanel();
        await ShotSettle();

        var remove = RemovePackAsync(id);
        var go = await ShotPackButton(b => !b.IsCancel, "Remove");
        await ShotSettle();
        await ShotAsync("pack-remove");
        ShotPress(go);
        await remove;
        await ShotSettle();
        await ShotAsync("pack-removed");
        ClosePackPanel();
        await ShotSettle();
    }

    // ---------- one screen in every size ----------

    async Task ShotAsync(string screen, bool full = false, bool keepToast = false)
    {
        try
        {
            if (!keepToast) { Toast.BeginAnimation(OpacityProperty, null); Toast.Visibility = Visibility.Collapsed; }
            UpdateLayout();
            ShotFreeze(this);
            var variants = _shotSizes.SelectMany(s => _shotScales.Select(k => (s.W, s.H, Scale: k, Full: false))).ToList();
            if (full) variants.Add((1180, 760, 100, true));
            foreach (var v in variants) ShotOne(screen, v.W, v.H, v.Scale, v.Full);
        }
        catch (Exception ex) { ShotVoid(screen, ex.Message); Console.Error.WriteLine(screen + ": " + ex); }
        await Idle();
    }

    void ShotOne(string screen, int w, int h, int scale, bool fullPage)
    {
        var content = (FrameworkElement)Content;
        double cw = w - FrameW, ch = h - FrameH, k = scale / 100.0;
        Content = null;
        var host = new Border { Background = Background, UseLayoutRounding = true, Child = content };
        TextElement.SetForeground(host, Foreground);
        TextElement.SetFontFamily(host, FontFamily);
        TextElement.SetFontSize(host, FontSize);
        try
        {
            VisualTreeHelper.SetRootDpi(host, new DpiScale(k, k));
            void Lay(double height)
            {
                host.Measure(new Size(cw, height));
                host.Arrange(new Rect(0, 0, cw, height));
                host.UpdateLayout();
            }
            PageScroll.ScrollToTop();
            Lay(ch);
            if (fullPage)
            {
                if (PageScroll.ScrollableHeight < 1) return;   // the page fits: no second picture
                ch = Math.Ceiling(ch + PageScroll.ScrollableHeight);
                Lay(ch);
            }
            if (ActivityList.Visibility == Visibility.Visible) { ActivityScroll.ScrollToEnd(); host.UpdateLayout(); }

            string size = $"{w}x{h}", name = fullPage ? screen + "-full" : screen;
            int pw = (int)Math.Round(cw * k), ph = (int)Math.Round(ch * k);
            var bmp = new RenderTargetBitmap(pw, ph, 96 * k, 96 * k, PixelFormats.Pbgra32);
            bmp.Render(host);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            var file = $"{name}@{size}-{scale}.png";
            using (var f = File.Create(Path.Combine(_shotDir, file))) enc.Save(f);
            _shotCount++;
            _shotScreens.Add(string.Format(CultureInfo.InvariantCulture, "{0}\t{1}\t{2}\t{3}\t{4:0.#}x{5:0.#}\t{6}x{7}\t{8:0}\t{9:0.##}",
                name, size, scale, file, cw, ch, pw, ph, PageScroll.ScrollableHeight, VisualTreeHelper.GetDpi(PageTitle).DpiScaleX));
            if (!fullPage) ShotCheck(host, name, size, scale, cw, ch);
        }
        finally
        {
            host.Child = null;
            Content = content;
            UpdateLayout();
        }
    }

    // ---------- freeze ----------

    static readonly (Regex Find, string Put)[] ShotTexts =
    {
        (new Regex(@"\d+% · (a moment left|about \d+ s left)"), "50% · a moment left"),
        (new Regex(@"Done in \d+[.,]\d+ s"), "Done in 0.0 s"),
        (new Regex(@"\d{8}[_-]\d{6}([_-]\d{3})?"), "00000000_000000"),
        (new Regex(@"\b\d{4}-\d{2}-\d{2}\b"), "2000-01-01"),
        (new Regex(@"\b\d{1,2}:\d{2}:\d{2}\b"), "00:00:00"),
    };

    void ShotFreeze(DependencyObject d)
    {
        if (d is UIElement u)
        {
            if (u.RenderTransform is RotateTransform r && r.HasAnimatedProperties) { r.BeginAnimation(RotateTransform.AngleProperty, null); r.Angle = 0; }
            if (u is Shape shape && shape.HasAnimatedProperties)
            {
                shape.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
                if (shape is Ellipse && IsInside(shape, PackOverlay)) { shape.BeginAnimation(OpacityProperty, null); shape.Opacity = 1; }
            }
            if (u.Effect is DropShadowEffect fx && fx.HasAnimatedProperties && IsInside(u, DropGlow))
            { fx.BeginAnimation(DropShadowEffect.OpacityProperty, null); fx.Opacity = 1; }
        }
        if (d is TextBlock t && t.Inlines.Count <= 1)
        {
            var text = t.Text;
            foreach (var (find, put) in ShotTexts) text = find.Replace(text, put);
            if (text != t.Text) t.Text = text;
        }
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) ShotFreeze(VisualTreeHelper.GetChild(d, i));
    }

    static bool IsInside(DependencyObject d, DependencyObject parent)
    {
        for (DependencyObject? x = d; x != null; x = VisualTreeHelper.GetParent(x))
            if (x == parent) return true;
        return false;
    }

    // ---------- the layout check ----------

    /// <summary>The part of rect (in el's coordinates) that is on screen, in root coordinates, and how much width and height
    /// was cut away on the way up. scrolled = a part a player can reach by scrolling counts as shown.</summary>
    static (Rect Shown, double LostW, double LostH) ShotVisible(Visual el, Rect rect, Visual root, bool scrolled)
    {
        double lw = 0, lh = 0;
        bool Cut(Rect by)
        {
            var inter = Rect.Intersect(rect, by);
            if (inter.IsEmpty) { lw += rect.Width; lh += rect.Height; rect = Rect.Empty; return false; }
            lw += rect.Width - inter.Width; lh += rect.Height - inter.Height;
            rect = inter;
            return true;
        }
        DependencyObject cur = el;
        while (true)
        {
            if (cur is FrameworkElement fe)
            {
                if (LayoutInformation.GetLayoutClip(fe) is { } lc && !Cut(lc.Bounds)) break;
                if (fe.Clip != null && !Cut(fe.Clip.Bounds)) break;
                if (fe.ClipToBounds && !Cut(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight))) break;
            }
            if (cur == root) break;
            var parent = VisualTreeHelper.GetParent(cur);
            if (parent == null) break;
            rect = ((Visual)cur).TransformToAncestor((Visual)parent).TransformBounds(rect);
            if (parent is ScrollContentPresenter scp && scp.TemplatedParent is ScrollViewer sv && scrolled)
            {
                if (sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
                {
                    rect.Height = Math.Min(rect.Height, scp.ActualHeight);
                    rect.Y = Math.Clamp(rect.Y, 0, Math.Max(0, scp.ActualHeight - rect.Height));
                }
                if (sv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled)
                {
                    rect.Width = Math.Min(rect.Width, scp.ActualWidth);
                    rect.X = Math.Clamp(rect.X, 0, Math.Max(0, scp.ActualWidth - rect.Width));
                }
            }
            cur = parent;
        }
        return (rect, lw, lh);
    }

    static Size ShotNatural(TextBlock tb, string text, double width)
    {
        var c = new TextBlock
        {
            Text = text, FontFamily = tb.FontFamily, FontSize = tb.FontSize, FontStyle = tb.FontStyle, FontWeight = tb.FontWeight,
            FontStretch = tb.FontStretch, LineHeight = tb.LineHeight, LineStackingStrategy = tb.LineStackingStrategy,
            TextWrapping = double.IsPositiveInfinity(width) ? TextWrapping.NoWrap : TextWrapping.Wrap,
        };
        Typography.SetCapitals(c, Typography.GetCapitals(tb));
        TextOptions.SetTextFormattingMode(c, TextOptions.GetTextFormattingMode(tb));
        c.Measure(new Size(width, double.PositiveInfinity));
        return c.DesiredSize;
    }

    static string ShotOneLine(string s, int max = 90)
    {
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > max ? s[..max] + "…" : s;
    }

    /// <summary>The automation id, else the nearest parent's id and the element's type.</summary>
    string ShotName(DependencyObject d)
    {
        foreach (var (id, card) in _cards)
            for (int i = 0; i < card.Presets.Count; i++)
                if (ReferenceEquals(card.Presets[i].Box.Parent, d)) return $"mod.{id}.preset.{i}";
        for (DependencyObject? x = d; x != null; x = VisualTreeHelper.GetParent(x))
        {
            var id = AutomationProperties.GetAutomationId(x);
            foreach (var (gid, card) in _cards)
                if (ReferenceEquals(card.Root, x)) id = "mod." + gid;
            if (!string.IsNullOrEmpty(id)) return x == d ? id : id + " > " + d.GetType().Name;
        }
        return d.GetType().Name;
    }

    void ShotCheck(FrameworkElement root, string screen, string size, int scale, double width, double height)
    {
        // behind a scrim or the search panel nothing can be clicked: only the top layer is checked
        DependencyObject top = new FrameworkElement[] { Disclaimer, DropGlow, PackOverlay, GuideOverlay, SearchPanel }
            .FirstOrDefault(o => o.Visibility == Visibility.Visible) ?? (DependencyObject)root;
        var found = new HashSet<string>();
        void Add(string kind, DependencyObject d, string text, string detail)
        {
            var line = $"{screen}\t{size}\t{scale}\t{kind}\t{ShotName(d)}\t{ShotOneLine(text)}\t{detail}";
            if (found.Add(line)) _shotChecks.Add(line);
        }
        static string N(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        var window = new Rect(0, 0, width, height);
        var controls = new List<(FrameworkElement El, Rect Now, string Text)>();

        string TextIn(DependencyObject d) => ShotOneLine(string.Join(" ", FindAll<TextBlock>(d).Where(t => t.Visibility == Visibility.Visible)
            .Select(t => new TextRange(t.ContentStart, t.ContentEnd).Text)), 60);

        void Walk(DependencyObject d, bool inControl)
        {
            if (d is UIElement u && (u.Visibility != Visibility.Visible || u.Opacity < 0.01)) return;
            if (d is SpacedText st && st.ActualWidth > 0 && st.DesiredSize.Width > ((FrameworkElement)VisualTreeHelper.GetParent(st)).ActualWidth + 0.5 + st.Margin.Left)
                Add("text-cut", st, st.Text, $"{N(st.DesiredSize.Width)} px wide");
            if (d is ScrollBar) return;

            if (d is ScrollViewer sv && sv.ComputedHorizontalScrollBarVisibility == Visibility.Visible)
                Add("hscroll", sv, "", $"{N(sv.ScrollableWidth)} px to the side");

            if (d is TextBlock tb && tb.ActualWidth > 0)
            {
                var text = new TextRange(tb.ContentStart, tb.ContentEnd).Text;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    var p = tb.Padding;
                    double availW = Math.Max(0, tb.ActualWidth - p.Left - p.Right), availH = Math.Max(0, tb.ActualHeight - p.Top - p.Bottom);
                    bool wrap = tb.TextWrapping != TextWrapping.NoWrap;
                    var one = ShotNatural(tb, text, double.PositiveInfinity);
                    // + 1: layout rounding can leave the box a fraction narrower than the line it holds (no real second line)
                    var nat = wrap ? ShotNatural(tb, text, availW + 1) : one;
                    if (!wrap && one.Width > availW + 0.75)
                        Add(tb.TextTrimming != TextTrimming.None ? "text-trimmed" : "text-clipped", tb, text, $"needs {N(one.Width)} has {N(availW)}");
                    else if (wrap && nat.Height > availH + 1)
                        Add("text-lines-cut", tb, text, $"needs height {N(nat.Height)} has {N(availH)}");
                    else
                    {
                        double inkW = Math.Min(nat.Width, availW), inkH = Math.Min(nat.Height, availH);
                        double x = p.Left + (tb.TextAlignment == TextAlignment.Center ? (availW - inkW) / 2 : tb.TextAlignment == TextAlignment.Right ? availW - inkW : 0);
                        var (shown, lw, lh) = ShotVisible(tb, new Rect(Math.Max(0, x), p.Top, inkW, inkH), root, true);
                        var (_, ow, oh) = shown.IsEmpty ? (shown, 0.0, 0.0) : (shown, Math.Max(0, shown.Width - Rect.Intersect(shown, window).Width), Math.Max(0, shown.Height - Rect.Intersect(shown, window).Height));
                        lw += ow; lh += oh;
                        if (shown.IsEmpty || lw > 1 || lh > 2) Add("text-cut-by-parent", tb, text, $"hidden width {N(lw)} height {N(lh)} of {N(inkW)}x{N(inkH)}");
                    }
                }
            }

            if (d is FrameworkElement fe && !inControl && fe is ButtonBase or TextBox or ComboBox or PasswordBox && fe.ActualWidth > 0 && fe.ActualHeight > 0)
            {
                var all = new Rect(0, 0, fe.ActualWidth, fe.ActualHeight);
                var (shown, lw, lh) = ShotVisible(fe, all, root, true);
                if (!shown.IsEmpty) { lw += shown.Width - Rect.Intersect(shown, window).Width; lh += shown.Height - Rect.Intersect(shown, window).Height; }
                var label = TextIn(fe);
                if (label.Length == 0) label = ShotOneLine(fe.ToolTip as string ?? "", 60);   // icon only buttons and switches
                if (shown.IsEmpty || !shown.IntersectsWith(window)) Add("control-outside", fe, label, $"{N(all.Width)}x{N(all.Height)} not on screen");
                else if (lw > 1 || lh > 1) Add("control-cut", fe, label, $"hidden width {N(lw)} height {N(lh)} of {N(all.Width)}x{N(all.Height)}");
                var now = ShotVisible(fe, all, root, false).Shown;
                if (!now.IsEmpty) controls.Add((fe, now, label));
                if (fe is TextBox box && box.ExtentWidth > box.ViewportWidth + 1 && box.Text.Length > 0)
                    Add("textbox-cut", fe, box.Text, $"needs {N(box.ExtentWidth)} has {N(box.ViewportWidth)}");
                inControl = true;
            }

            if (d is Border b && b.ActualWidth >= 180 && b.ActualHeight > 20 && (b.Background != null || b.BorderThickness.Left > 0))
            {
                var (shown, lw, _) = ShotVisible(b, new Rect(0, 0, b.ActualWidth, b.ActualHeight), root, true);
                if (!shown.IsEmpty) lw += shown.Width - Rect.Intersect(shown, window).Width;
                if (lw > 1.5) Add("box-cut", b, TextIn(b), $"hidden width {N(lw)} of {N(b.ActualWidth)}");
            }

            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i), inControl);
        }
        Walk(top, false);

        // controls on top of each other, inside one layer (the Apply bar and the toast lie over the page by design)
        DependencyObject Layer(DependencyObject d) =>
            new DependencyObject[] { ApplyBar, SearchPanel, Toast }.FirstOrDefault(l => IsInside(d, l)) ?? root;
        var layered = controls.Select(c => (c.El, c.Now, c.Text, Layer: Layer(c.El))).ToList();
        for (int i = 0; i < layered.Count; i++)
            for (int j = i + 1; j < layered.Count; j++)
            {
                if (layered[i].Layer != layered[j].Layer) continue;
                var x = Rect.Intersect(layered[i].Now, layered[j].Now);
                if (x.IsEmpty || x.Width <= 2 || x.Height <= 2) continue;
                Add("overlap", layered[i].El, layered[i].Text, $"with {ShotName(layered[j].El)} \"{layered[j].Text}\" {N(x.Width)}x{N(x.Height)}");
            }

        // the Apply bar lies over the page: a control it still covers with the page scrolled to its end cannot be clicked
        if (top == root && ApplyBar.Visibility == Visibility.Visible)
        {
            PageScroll.ScrollToBottom();
            root.UpdateLayout();
            var bar = ShotVisible(ApplyBar, new Rect(0, 0, ApplyBar.ActualWidth, ApplyBar.ActualHeight), root, false).Shown;
            foreach (var (el, _, text) in controls.Where(c => IsInside(c.El, PageScroll)))
            {
                var now = ShotVisible(el, new Rect(0, 0, el.ActualWidth, el.ActualHeight), root, false).Shown;
                var x = Rect.Intersect(now, bar);
                if (!x.IsEmpty && x.Width > 2 && x.Height > 2)
                    Add("under-apply-bar", el, text, $"page at its end: {N(x.Width)}x{N(x.Height)} of it under the bar");
            }
            // controls that were off screen above (not in the list) come into view at the end of the page
            bool OnPage(DependencyObject d)   // no collapsed parent (a hidden page keeps its old sizes)
            {
                for (DependencyObject? x = d; x != null && x != PageScroll; x = VisualTreeHelper.GetParent(x))
                    if (x is UIElement u && u.Visibility != Visibility.Visible) return false;
                return true;
            }
            foreach (var el in FindAll<ButtonBase>(PageScroll).Where(b => b.IsEnabled && b.ActualWidth > 0 && OnPage(b) && !controls.Any(c => c.El == b)))
            {
                var now = ShotVisible(el, new Rect(0, 0, el.ActualWidth, el.ActualHeight), root, false).Shown;
                var x = now.IsEmpty ? now : Rect.Intersect(now, bar);
                if (!x.IsEmpty && x.Width > 2 && x.Height > 2)
                    Add("under-apply-bar", el, TextIn(el), $"page at its end: {N(x.Width)}x{N(x.Height)} of it under the bar");
            }
            PageScroll.ScrollToTop();
            root.UpdateLayout();
        }
    }
}
#endif
