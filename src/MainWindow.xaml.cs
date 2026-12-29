using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ModSwitcher2;

public partial class MainWindow : Window
{
    /// <summary>Raise when the disclaimer text changes, so every player sees it once more.</summary>
    const int DisclaimerVersion = 1;

    readonly AppSettings _settings = AppSettings.Load();
    readonly DispatcherTimer _watch = new(DispatcherPriority.Background);
    bool? _gameRunning;
    bool _checking;
    Action? _bannerAction;
    string? _saveError; // sticky: stays on the banner until a save works
    string? _startError; // sticky: a start-up failure stays visible
    Edition? _edition;   // data\edition.json: the same app with only some groups (Edition.cs); null = the normal app

    public MainWindow()
    {
        LoadLook();   // SettingsLook.cs: theme and motion before anything is drawn
        InitializeComponent();
        HomeTitle.Text = Brand.Name;
        HomeLine.Text = Brand.Line;
        TabOverview.IsChecked = true;
        Motion.Attach(this);
        Root.SizeChanged += (_, _) => { HomeLayout(); ModHeadLayout(); };
        ViewOverview.SizeChanged += (_, _) => HomeLayout();
        InitModPage();
        InitNav();       // NavView.cs
        InitResult();    // ResultView.cs
        BuildSocials();  // SocialsView.cs
        StateChanged += (_, _) => FitMaximised();
        try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/logo/app.ico")); } catch { }   // window + taskbar icon
        SourceInitialized += (_, _) => { UseDarkTitleBar(); FitMaximised(); SuggestMotion(); };
        Loaded += OnFirstLoaded;
        _watch.Tick += async (_, _) => await CheckGameAsync();   // GameWatch.cs

        RadioButton[] tabs = { TabOverview, TabBoss, TabCompanions, TabValhalla, TabTweaks };
        for (int i = 0; i < tabs.Length; i++) NavTip(tabs[i], $"Ctrl+{i + 1}");
        if (LoadEdition()) tabs = ApplyEditionChrome(tabs);
        NavTip(NavMods, ""); NavTip(TabAdd, ""); NavTip(TabHelp, ""); NavTip(TabSettings, "");
        TabAdd.Visibility = Show(_packMode);
        for (int i = 0; i < tabs.Length; i++)
        {
            var tab = tabs[i];
            InputBindings.Add(new KeyBinding(new Relay(() => { if (!Rail.IsEnabled) return; tab.IsChecked = true; tab.Focus(); }),
                                             Key.D1 + i, ModifierKeys.Control));
        }
        InputBindings.Add(new KeyBinding(new Relay(() => { if (SearchBox.IsVisible) SearchText.Focus(); }), Key.F, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new Relay(FocusTopSearch), Key.K, ModifierKeys.Control));
        SearchRowsBuild();
        InputBindings.Add(new KeyBinding(new Relay(() => { if (Rail.IsEnabled && !DialogOpen) _ = ApplyNowAsync(); }), Key.S, ModifierKeys.Control));
        // Coming back from the old Switcher or the game: check the files again (cheap, results are cached).
        Activated += (_, _) => { if (DateTime.UtcNow - _lastModCheck > TimeSpan.FromSeconds(3)) _ = RefreshModsAsync(); };
    }

    /// <summary>Read data\edition.json. A broken file gives an empty edition (no tabs, no groups) and a start-up banner.</summary>
    bool LoadEdition()
    {
        LoadPacks();
        if (_packMode) { _edition = MergedPacksEdition(); return true; }
        try { _edition = Edition.Load(DataRoot.Find()); }
        catch (Exception ex)
        {
            _edition = new Edition { Title = "Edition error" };
            _startError = ex.Message;
        }
        return _edition != null;
    }

    /// <summary>An edition: its name in the title and the rail, only its tabs. Returns the tabs left (for Ctrl+1..).</summary>
    RadioButton[] ApplyEditionChrome(RadioButton[] tabs)
    {
        if (!_packMode) Title = RailTitle.Text = _edition!.Title;
        var left = new List<RadioButton>();
        foreach (var t in tabs)
        {
            if (TabKeys.TryGetValue(t, out var key) && !_edition!.ShowsTab(key)) { t.Visibility = Visibility.Collapsed; continue; }
            left.Add(t);
            NavTip(t, $"Ctrl+{left.Count}");
        }
        ShowCommunity();
        return left.ToArray();
    }

    Dictionary<RadioButton, string> TabKeys => new() { [TabBoss] = "boss", [TabCompanions] = "companions", [TabValhalla] = "valhalla", [TabTweaks] = "tweaks" };

    void ShowCommunity()
    {
        // Community row: URLs were checked when the edition was read (Edition.SafeUrl); empty = button hidden.
        // Our own Discord is a fixed address of the section Socials (SocialsView.cs): the one in a mod file is not shown.
        NexusButton.Tag = _edition.Nexus;
        NexusButton.Visibility = CommunityRow.Visibility = Show(_edition.Nexus.Length > 0);
    }

    /// <summary>Open the button's link in the default browser: one Process.Start, no other work.</summary>
    void Community_Click(object sender, RoutedEventArgs e)
    {
        var url = Edition.SafeUrl((sender as Button)?.Tag as string);   // checked again: only https and our sites
        if (url.Length > 0) OpenWeb(url);
    }

    async void OnFirstLoaded(object? sender, RoutedEventArgs e)
    {
        Loaded -= OnFirstLoaded; // Loaded can fire again; start-up runs once
        try { await StartAsync(); }
        catch (Exception ex) { _startError = ex.Message; UpdateBanner(); }
    }

    /// <summary>The app version as the release names it: 2.0.4, or 2.0.4.1 for a hotfix (the 4th number only when set).</summary>
    internal static string AppVersionText()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        if (v == null) return "2";
        return v.Revision > 0 ? $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}" : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    async Task StartAsync()
    {
        VersionValue.Text = "v" + (_edition != null && !_packMode ? _edition.Version : AppVersionText());

        BuildModCards();
        BuildSetupCard();
        BuildLookCard();     // SettingsLook.cs
        _ = Art.ShowAsync(Palette.Now.Theme);
        foreach (var part in new UIElement[] { HomeSay, HomeOn, Rail, Header, WinButtons }) LivingArt.Keep(part);   // they lie on the moving photo
        BuildUpdateCard();   // UpdateView.cs: the Settings card (GitHub build: the switch; Nexus build: text only)
        RebuildSearch();   // off the UI thread (SearchIndex.cs)
        GuideButton.Visibility = _packMode ? Visibility.Visible : Visibility.Collapsed;
        if (GuideDemoOut != null) { await RunGuideDemoAsync(); return; }   // hidden --guide-demo mode (GuideDemo.cs)
        bool demo = PerfOut != null || PackDemoOut != null;
#if SBG_DEV
        demo |= PlayerCheckOut != null;
#endif   // the timing / demo modes take their own screenshots
        if (_packMode && !_settings.GuideDone && !demo) ShowGuide();   // the guide holds the disclaimer as its step 3
        else if (_settings.DisclaimerAccepted < DisclaimerVersion) ShowDisclaimer();
        if (PerfOut != null) { await RunPerfAsync(); return; }   // hidden --perf timing mode (Perf.cs)
        if (PackDemoOut != null) { await RunPackDemoAsync(); return; }   // hidden --pack-demo mode (PacksDemo.cs)
#if SBG_DEV
        if (PlayerCheckOut != null) { await RunPlayerCheckAsync(); return; }   // hidden --player-check mode (PlayerCheck.cs)
#endif

        // Path detection reads the registry and Steam's library list: off the UI thread.
        if (!GameLocator.IsGameDir(_settings.GamePath))
        {
            var found = await Task.Run(GameLocator.Detect);
            if (found != null) { _settings.GamePath = found; TrySave(); }
        }
        RefreshStatus();
        StartUpdateCheck();   // UpdateView.cs: once, off the UI thread (GitHub build; the Nexus build does nothing)
        GuideRefresh();   // the search may have found the game after the guide was drawn
        await CheckGameAsync();
        bool updated = _settings.GuideDone && _settings.LastSeenVersion != AppVersionText();   // read before the check below notes this version
        _ = CleanFirstRunAsync();   // OverviewView.cs: the clean-state check, once per new app version
        StartWatch();   // GameWatch.cs
        if (updated) _ = LoaderCardOnceAsync();   // LoaderScreens.cs
        await FirstOpenSpeedAsync();   // SpeedFirstOpen.cs: a custom walk speed in the MIO ini goes back to default, once
    }

    // ---------- status ----------

    void RefreshStatus()
    {
        var path = _settings.GamePath;
        bool ok = GameLocator.IsGameDir(path);
        PathBox.Text = ok ? path : "Not set";
        _loaderState = null;   // read again off the UI thread (OverviewView.cs); until then nothing is said about it
        _loaderFail = null;
        _loaderReading = ok;   // and Play waits for it
        UpdateChips();
        if (_searchBuilt) RebuildSearch();   // a new game folder: its Back blades presets
        UpdateBanner();
        _ = RefreshModsAsync();
        _ = RefreshOtherLoaderAsync();   // OtherLoaderView.cs: scans once per game folder, off the UI thread
        _ = RefreshScriptLoaderAsync();   // OverviewView.cs: loader files + GoWR.exe version, off the UI thread
        FillLanguages();
        _ = EnsureItemsAsync(false);   // the loadout item list from this PC's game files (8b), once per language
    }

    /// <summary>Loader = the mod loader is the problem: Home's big button does it then.</summary>
    internal sealed record Problem(string Text, string Tone, string? Action = null, Action? OnAction = null, bool Loader = false);

    LoaderState? _loaderState;   // LoaderInstall.State of the game folder, read off the UI thread; null = not read yet
    bool _loaderReading;         // that read is running; cleared when it ends, also when it failed

    /// <summary>The most important problem first; null = none. The banner shows it on every page but Home, where the status says it.</summary>
    Problem? TopProblem()
    {
        if (_startError != null) return new("Start-up failed: " + _startError, "Bad");
        if (_saveError != null) return new("Could not save settings: " + _saveError, "Bad");
        if (!GameLocator.IsGameDir(_settings.GamePath))
            return new("Game folder not found", "Bad", "Set folder", () => { TabSettings.IsChecked = true; Browse_Click(this, new RoutedEventArgs()); });
        // every word about the loader comes from LoaderNow (LoaderScreens.cs): one answer in the whole app. Its button here
        // opens the card, it never writes at once. A soft state waits behind everything else
        var loader = LoaderNow();
        Problem? said = loader == null || loader.Id == "asbefore" && !OnHome ? null   // calm: only Home says it
            : loader.Main == null ? new(loader.Line, "Warn", "Show me how", () => ShowGuide(1), true)
            : new(loader.Line, loader.Bad ? "Bad" : "Warn", loader.Enabled ? loader.Main : null, () => ShowLoaderCard(first: false), true);
        if (loader is { Soft: false } || loader is { Main: null }) return said;
        if (_restartPending.Count > 0)
            return new($"Restart the game to apply {_restartPending.Count} change{(_restartPending.Count == 1 ? "" : "s")}: "
                       + string.Join(", ", _restartPending), "Warn");
        if (_oldSwitcherOpen) return new("The old Mod Switcher is open: both write the same files. Use one at a time.", "Warn");
        if (_gameRunning == true) return new("Game is running: some changes need it closed", "Warn");
        if (_clean is { IsClean: false } && TabHelp.IsChecked != true)
            return new("Some game files need a repair", "Warn", "Check and repair", OpenRepair);
        return said;
    }

    void OpenRepair() { TabHelp.IsChecked = true; FlashCard(RepairCard); }

    /// <summary>One banner, most important problem first; hidden on the Overview, where the hero says it.</summary>
    void UpdateBanner()
    {
        PaintStates();   // "Restart the game" on a card comes and goes with the same news
        var p = TopProblem();
        if (p != null && !OnHome) ShowBanner(p.Text, p.Tone, p.Action, p.OnAction);
        else Banner.Visibility = Visibility.Collapsed;
        UpdateHero(p);
        PaintResult();      // ResultView.cs: the card after an Apply says the same about the loader
        PaintReset();       // Help, "Turn everything off" (ResetView.cs)
        PaintLoaderRow();   // Settings, card Mod loader (LoaderScreens.cs)
    }

    void ShowBanner(string text, string tone, string? action, Action? onAction)
    {
        BannerText.Text = text;
        BannerText.Foreground = Brush(tone);
        BannerIcon.Stroke = Brush(tone);
        Banner.Background = Brush(tone == "Bad" ? "BadBg" : "WarnBg");
        _bannerAction = onAction;
        BannerAction.Content = action;
        BannerAction.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        Banner.Visibility = Visibility.Visible;
    }

    void BannerAction_Click(object sender, RoutedEventArgs e) => _bannerAction?.Invoke();

    Brush Brush(string key) => (Brush)FindResource(key);

    // ---------- tabs and rail ----------

    void Tab_Checked(object sender, RoutedEventArgs e)
    {
        var tab = (RadioButton)sender;
        var name = (string)tab.Tag;
        PageTitle.Text = name;
        bool mods = TabKeys.ContainsKey(tab), home = OnHome;
        FrameworkElement[] views = { ViewOverview, ViewBoss, ViewCompanions, ViewValhalla, ViewTweaks, ViewAdd, ViewHelp, ViewSettings };
        RadioButton[] tabs = { TabOverview, TabBoss, TabCompanions, TabValhalla, TabTweaks, TabAdd, TabHelp, TabSettings };
        for (int i = 0; i < tabs.Length; i++) views[i].Visibility = Show(tabs[i] == tab);
        PageScroll.Visibility = PageHead.Visibility = Show(!home);
        PageTitle.Visibility = Show(!mods);
        ModTabs.Visibility = SearchBox.Visibility = Show(mods);
        NavMods.IsChecked = mods;
        if (mods) _lastModTab = tab;
        NavNote();          // NavView.cs: a new stop, at the top of the page
        PaintAdded();       // AddedView.cs: that line belongs to the Mods page
        ShowModsOn();       // HomeView.cs: that one, too
        CloseSheet();       // "More" belongs to the page that is left
        ModHeadLayout();
        ShowModEmpty();
        Art.Playing = home;
        Art.Dim = !home;
        if (SearchPanel.IsVisible) SearchClose();
        UpdateChips();
        UpdateBanner();   // the banner hides on Home (the status says it there)
        if (IsLoaded) Motion.Fade(home ? ViewOverview : PageScroll, 0, 1, 120);
    }

    static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    // ---------- the Mods page: picture tabs, filter, room for the cards ----------

    void InitModPage()
    {
        foreach (var grid in new[] { ViewBoss, ViewCompanions, ViewValhalla, ViewTweaks }) { grid.Host = PageScroll; grid.Win = Root; }
        PageScroll.SizeChanged += (_, _) => { foreach (var grid in new[] { ViewBoss, ViewCompanions, ViewValhalla, ViewTweaks }) grid.InvalidateMeasure(); };
        foreach (var (tab, key) in TabKeys) _ = TabPictureAsync(tab, key);
        ApplyBar.SizeChanged += (_, _) => ModRoom();          // ModCard.cs
        ApplyBar.IsVisibleChanged += (_, _) => ModRoom();
    }

    static async Task TabPictureAsync(RadioButton tab, string key)
    {
        var art = await Pics.GetAsync($"tabs/{key}.jpg", 560);
        if (art != null) tab.Background = new ImageBrush(art) { Stretch = Stretch.UniformToFill };
    }

    /// <summary>The page's margins and the tabs' height follow the window; the other pages keep theirs.</summary>
    void ModHeadLayout()
    {
        bool mods = ModTabs.Visibility == Visibility.Visible;
        double width = Root.ActualWidth, height = Root.ActualHeight;
        bool narrow = width is > 0 and <= 1100, low = height is > 0 and <= 700;
        double side = narrow ? 24 : 34;
        PageHead.Margin = mods ? new Thickness(side, low ? 10 : 14, side, 4) : new Thickness(28, 14, 28, 8);
        PageBody.Margin = mods ? new Thickness(side, 12, side - 12, 22) : new Thickness(28, 6, 12, 28);
        ModTabs.Height = low ? 56 : 76;
        foreach (var tab in new[] { TabBoss, TabCompanions, TabValhalla, TabTweaks })
            if (tab.Content is Grid g && g.Children[0] is StackPanel words)
            {
                words.Margin = new Thickness(narrow ? 12 : 16, 0, 4, 0);
                ((TextBlock)words.Children[0]).FontSize = narrow ? 15 : 18;
            }
        foreach (var grid in new[] { ViewBoss, ViewCompanions, ViewValhalla, ViewTweaks }) grid.RoomX = 2 * side + 12;
    }

    void SearchBox_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!SearchText.IsKeyboardFocusWithin) { SearchText.Focus(); e.Handled = true; }
    }

    void SearchText_FocusChanged(object sender, KeyboardFocusChangedEventArgs e) =>
        SearchBox.Width = SearchText.IsKeyboardFocused || SearchText.Text.Length > 0 ? 190 : 40;

    /// <summary>The tooltip of a page button: its name and the key ("Boss Fights, Ctrl+2"); screen readers get the key too.</summary>
    void NavTip(FrameworkElement tab, string keys)
    {
        System.Windows.Automation.AutomationProperties.SetHelpText(tab, keys);
        bool side = tab is not RadioButton r || !TabKeys.ContainsKey(r);
        tab.ToolTip = new ToolTip { Style = (Style)FindResource("ThNavTip"), Placement = side ? System.Windows.Controls.Primitives.PlacementMode.Right : System.Windows.Controls.Primitives.PlacementMode.Bottom,
                                    Content = tab.Tag + (keys.Length > 0 ? "   " + keys : "") };
    }

    /// <summary>The two chips of the title bar: only when there is something to say, and not on Home (its status says it).</summary>
    void UpdateChips()
    {
        LoaderGameLook();   // the game started or closed: read the loader again (LoaderScreens.cs)
        bool folder = GameLocator.IsGameDir(_settings.GamePath), bad = !folder || _loaderState is { Ok: false };
        SetChip(GameDot, GameDotText, _gameRunning == true ? "Game is running" : "Game idle", _gameRunning == true ? "Warn" : "Ok");
        SetChip(LoaderDot, LoaderChipText, !folder ? "No game folder" : bad ? "Mods do not load" : "Mod loader is on", !folder ? "Bad" : bad ? "Warn" : "Ok");
        GameChip.Visibility = Show(_gameRunning == true && !OnHome);
        LoaderChip.Visibility = Show(bad && !OnHome && LoaderNow()?.Id != "asbefore");   // after a full reset nothing is wrong
    }

    /// <summary>A title bar chip: dot colour + text.</summary>
    void SetChip(System.Windows.Shapes.Ellipse dot, TextBlock text, string value, string tone)
    {
        dot.Fill = Brush(tone);
        text.Text = value;
        text.Foreground = Brush(tone is "Bad" or "Warn" ? tone : "Dim");
    }

    RadioButton? TabFor(string tab) => tab switch
    {
        "overview" => TabOverview, "boss" => TabBoss, "companions" => TabCompanions, "valhalla" => TabValhalla,
        "tweaks" => TabTweaks, "settings" => TabSettings, "add" => TabAdd, "help" => TabHelp, _ => null,
    };

    Panel? ViewFor(string tab) => tab switch
    {
        "overview" => ViewOverview, "boss" => ViewBoss, "companions" => ViewCompanions, "valhalla" => ViewValhalla,
        "tweaks" => ViewTweaks, "settings" => ViewSettings, "add" => ViewAdd, "help" => ViewHelp, _ => null,
    };

    // ---------- settings ----------

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Pick the God of War Ragnarök folder (the one with GoWR.exe)" };
        if (GameLocator.IsGameDir(_settings.GamePath)) dlg.InitialDirectory = _settings.GamePath;
        if (dlg.ShowDialog(this) != true) return;

        if (!GameLocator.IsGameDir(dlg.FolderName))
        {
            Tell("Wrong folder", $"{GameLocator.ExeName} is not in that folder.", "Warn", "IcWarn");
            return;
        }
        _settings.GamePath = dlg.FolderName;
        TrySave();
        RefreshStatus();
    }

    async void Detect_Click(object sender, RoutedEventArgs e)
    {
        var btn = (Button)sender;
        btn.IsEnabled = false;
        var found = await Task.Run(GameLocator.Detect);
        btn.IsEnabled = true;
        if (found == null)
        {
            Tell("Not found", "Could not find the game in your Steam libraries. Use Browse.", "Warn", "IcSearch");
            return;
        }
        _settings.GamePath = found;
        TrySave();
        RefreshStatus();
    }

    void OpenSettingsDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppSettings.Dir}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) { ShowBanner("Could not open the settings folder: " + ex.Message, "Bad", null, null); }
    }

    void TrySave()
    {
        try { _settings.Save(); _saveError = null; }
        catch (Exception ex) { _saveError = ex.Message; }
        UpdateBanner();
    }

    // ---------- disclaimer ----------

    void ShowDisclaimer_Click(object sender, RoutedEventArgs e) => ShowDisclaimer();

    void ShowDisclaimer()
    {
        AgreeBox.IsChecked = _settings.DisclaimerAccepted >= DisclaimerVersion;
        Disclaimer.Visibility = Visibility.Visible;
        MainArea.IsEnabled = Rail.IsEnabled = false; // keeps Tab focus inside the box
        AgreeBox.Focus();
    }

    void Agree_Click(object sender, RoutedEventArgs e)
    {
        _settings.DisclaimerAccepted = DisclaimerVersion;
        TrySave();
        Disclaimer.Visibility = Visibility.Collapsed;
        MainArea.IsEnabled = Rail.IsEnabled = true;
    }

    // ---------- window chrome ----------

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int what, uint dpi);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);

    /// <summary>Windows lays a maximised window over the edge of the screen by the width of its frame: the content keeps clear of it.</summary>
    void FitMaximised()
    {
        bool max = WindowState == WindowState.Maximized;
        WinMaxIcon.Data = Geometry.Parse(max ? "M0.5 2.5h8v8h-8zM2.500 2.500v-2h8v8h-2" : "M0.5 0.5h10v10h-10z");
        double edge = 0;
        if (max)
        {
            uint dpi = GetDpiForWindow(new WindowInteropHelper(this).Handle);
            if (dpi == 0) dpi = 96;
            edge = (GetSystemMetricsForDpi(32 /* SM_CXSIZEFRAME */, dpi) + GetSystemMetricsForDpi(92 /* SM_CXPADDEDBORDER */, dpi)) * 96.0 / dpi;
        }
        Root.Margin = new Thickness(edge);
    }

    void WinMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void WinMax_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void WinClose_Click(object sender, RoutedEventArgs e) => Close();

    void UseDarkTitleBar()
    {
        int on = 1;
        var hwnd = new WindowInteropHelper(this).Handle;
        _ = DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
    }

    sealed class Relay(Action run) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? p) => true;
        public void Execute(object? p) => run();
    }
}
