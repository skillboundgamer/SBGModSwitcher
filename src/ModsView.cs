using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ModSwitcher2;

/// <summary>The mod cards of the Boss Fights / Companions / Valhalla / Game Tweaks tabs and the Overview chips.
/// A click only marks an edit (see Pending.cs); nothing is written before Apply. What a card shows: ModCard.cs.</summary>
public partial class MainWindow
{
    sealed class Card
    {
        public required ModGroup Group;
        public required Border Root;
        public required FrameworkElement Spinner;
        public required Border CustomPill;
        public required Border EditedTag;
        public required TextBlock WarnLine;                       // rule warnings (phase 7), amber, under the choices
        public readonly List<(Border Box, TextBlock Text)> Presets = new();   // one per preset, in order; Box sits in a button
        public readonly Dictionary<int, string> Missing = new();  // preset index -> source file not found

        public string? Under;                                     // a second switch: the group whose card it stands under
        public TextBlock? UnderLabel;
        public TextBlock? State;
        public Button? Art, More, TurnOn, Drop;
        public UniformGrid? Segments;
        public TextBlock? DropText;
        public Grid? Shadow, Layout;
        public Medals? Medals;
        public bool IsWide;
    }

    const string CustomTip = "The files match none of these presets (changed by hand or by another tool)";
    /// <summary>Group id -> the names of the mods that have some of its files now, while it is only half in (PackClash.cs).</summary>
    readonly Dictionary<string, string> _lostTo = new();

    ModCatalog? _catalog;
    string? _dataRoot;
    readonly Dictionary<string, ModMatcher> _matchers = new(StringComparer.OrdinalIgnoreCase);
    string? _matcherGame;
    readonly Dictionary<string, Card> _cards = new();
    readonly Dictionary<string, int> _active = new();
    DateTime _lastModCheck = DateTime.MinValue;
    bool _modChecking, _modCheckAgain;
    readonly SemaphoreSlim _io = new(1, 1);

    // ---------- build ----------

    void BuildModCards()
    {
        if (_packMode)
        {
            // packs only (the release app): each pack is its own data root; the loadout uses the first pack that has it
            _catalog = new ModCatalog();
            foreach (var p in _packs) AddPackGroups(p);
            _dataRoot = _packs.FirstOrDefault(p => p.Info.Loadout)?.Root;
            BuildPacksSection();
        }
        else
        {
            _dataRoot = DataRoot.Find();
            if (_dataRoot == null) { _modsError = "Mod list (mods.json) not found"; HomeEmpty(); return; }
            try { _catalog = ModCatalog.Load(DataRoot.CatalogPath(_dataRoot), _edition); }
            catch (Exception ex) { _modsError = "Mod list could not be read: " + ex.Message; HomeEmpty(); return; }
            foreach (var g in _catalog.Groups) g.Root = _dataRoot;
        }

        foreach (var g in _catalog.Groups)
        {
            var card = MakeCard(g);
            _cards[g.Id] = card;
            TabPanel(g.Tab).Children.Add(card.Root);
        }
        if (_edition != null)   // an edition has no tweaks or Lab; the loadout and its item list only with "loadout": true
        {
            foreach (var cs in _edition.ComingSoon) TabPanel(cs.Tab).Children.Add(MakeComingSoonCard(cs));
            if (_edition.Loadout && _dataRoot != null) BuildLoadoutOnce();
            UpdateModTabs();
            return;
        }
        BuildLoadoutCard();
        BuildTweakCards();
        BuildLabCards();
        BuildItemsSettingsCard();
        UpdateModTabs();
    }

    Panel TabPanel(string tab) => tab switch
    {
        "companions" => ViewCompanions,
        "valhalla" => ViewValhalla,
        "tweaks" => ViewTweaks,
        _ => ViewBoss,
    };

    Card MakeCard(ModGroup g)
    {
        var spinner = Spinner();
        spinner.LayoutTransform = new ScaleTransform(0.75, 0.75);
        spinner.VerticalAlignment = VerticalAlignment.Center;
        var custom = new Border
        {
            Visibility = Visibility.Collapsed, ToolTip = CustomTip, Background = Brushes.Transparent,
            Child = new TextBlock { Text = "Custom", Foreground = Brush("Warn"), TextWrapping = TextWrapping.Wrap },
        };
        var edited = new Border
        {
            Visibility = Visibility.Collapsed, ToolTip = "Edited, not applied yet: press Apply changes (or undo it on the card)", Background = Brushes.Transparent,
            Child = new TextBlock { Text = "Waits for Apply", Foreground = Brush("Warn"), TextWrapping = TextWrapping.Wrap },
        };
        var warn = new TextBlock { Foreground = Brush("Warn"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        var root = new Border { BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(10) };
        var card = new Card { Group = g, Root = root, Spinner = spinner, CustomPill = custom, EditedTag = edited, WarnLine = warn };
        // a preset whose source file is missing cannot be applied: greyed, the reason on hover (phase 7)
        if (g.Root.Length > 0)
            for (int i = 0; i < g.Presets.Count; i++)
                foreach (var st in g.Presets[i].Steps)
                    if (st.Length > 1 && st[0] is "put" or "putrestart" or "recipe" or "reciperestart" or "recipe2018" &&!System.IO.File.Exists(System.IO.Path.Combine(g.Root, st[1])))
                    { card.Missing[i] = st[1]; break; }
        for (int i = 0; i < g.Presets.Count; i++) PresetButton(card, i);
        card.Under = ParentOf(g);
        ModGrid.SetKey(root, g.Id);
        if (card.Under != null) SecondLine(card);
        else StoneLayout(card);
        PaintCard(card);
        return card;
    }

    /// <summary>A second switch of a mod: its label and a small switch, under the card of the first one.</summary>
    void SecondLine(Card card)
    {
        var g = card.Group;
        var row = new DockPanel { MinHeight = 34 };
        var sw = BuildSwitch(card, true);
        DockPanel.SetDock(sw, Dock.Right);
        row.Children.Add(sw);
        DockPanel.SetDock(card.Spinner, Dock.Right);
        row.Children.Add(card.Spinner);
        card.CustomPill.VerticalAlignment = VerticalAlignment.Center;
        card.CustomPill.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(card.CustomPill, Dock.Right);
        row.Children.Add(card.CustomPill);
        card.UnderLabel = new TextBlock
        {
            Text = Seconds[g.Id].Label, FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = g.Note, Margin = new Thickness(0, 0, 8, 0), Background = Brushes.Transparent,
        };
        row.Children.Add(card.UnderLabel);
        var body = new StackPanel { Margin = new Thickness(8, 2, 8, 0) };
        body.Children.Add(row);
        body.Children.Add(card.WarnLine);
        card.Root.Child = body;
        card.Root.VerticalAlignment = VerticalAlignment.Top;
        ModGrid.SetUnder(card.Root, card.Under!);
    }

    /// <summary>The stone picture (a click opens "More"), then the state word, "More" and the switch, the other choices
    /// and the warning line.</summary>
    void StoneLayout(Card card)
    {
        var g = card.Group;
        var title = TitleOf(g);
        var art = new Button { Style = (Style)FindResource("Bare"), Content = StoneOf(g), ToolTip = title, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        System.Windows.Automation.AutomationProperties.SetAutomationId(art, $"mod.{g.Id}.art");
        System.Windows.Automation.AutomationProperties.SetName(art, "More about " + title);
        art.Click += (_, _) => OpenSheet(card);
        art.MouseEnter += (_, _) => PaintState(card);
        art.MouseLeave += (_, _) => PaintState(card);
        art.GotKeyboardFocus += (_, _) => PaintState(card);
        art.LostKeyboardFocus += (_, _) => PaintState(card);
        card.Art = art;

        var dots = new Path
        {
            Data = Geometry.Parse("M5 12h.1M12 12h.1M19 12h.1"), Stroke = Brush("Dim"), StrokeThickness = 2.6, Width = 24, Height = 24,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        };
        var more = new Button { Style = (Style)FindResource("Bare"), Content = new Border { Background = Brushes.Transparent, Child = dots }, ToolTip = "More", Margin = new Thickness(0, 0, 6, 0) };
        System.Windows.Automation.AutomationProperties.SetAutomationId(more, $"mod.{g.Id}.more");
        System.Windows.Automation.AutomationProperties.SetName(more, "More about " + title);
        more.Click += (_, _) => OpenSheet(card);
        card.More = more;

        var main = new DockPanel { MinHeight = 34 };
        var sw = BuildSwitch(card, false);
        DockPanel.SetDock(sw, Dock.Right);
        main.Children.Add(sw);
        DockPanel.SetDock(more, Dock.Right);
        main.Children.Add(more);
        DockPanel.SetDock(card.Spinner, Dock.Right);
        main.Children.Add(card.Spinner);
        card.State = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(card.State);
        words.Children.Add(card.CustomPill);
        words.Children.Add(card.EditedTag);
        main.Children.Add(words);

        var foot = new StackPanel { Margin = new Thickness(8, 10, 8, 0) };
        foot.Children.Add(main);
        int choices = Choices(g).Count;
        if (choices > 1)
        {
            var other = ShortChoices(g) ? BuildSegments(card) : BuildDrop(card);
            other.Margin = new Thickness(0, 2, 0, 0);
            foot.Children.Add(other);
        }
        foot.Children.Add(card.WarnLine);

        var column = new StackPanel();
        column.Children.Add(art);
        column.Children.Add(foot);
        // how many lines of 36 px the foot can have: the picture's size is set by this, not by what stands there now
        int seconds = _catalog!.Groups.Count(o => ParentOf(o) == g.Id);
        ModGrid.SetLines(card.Root, 1 + (choices > 1 ? 1 : 0) + seconds + 1);
        card.Root.VerticalAlignment = VerticalAlignment.Top;
        if (!HasPeople(g) || card.Drop == null) { card.Root.Child = column; return; }

        card.Medals = BuildMedals(card);
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        layout.Children.Add(column);
        Grid.SetColumn(card.Medals.Root, 2);
        layout.Children.Add(card.Medals.Root);
        card.Layout = layout;
        card.Root.Child = layout;
        ModGrid.SetWide(card.Root, new WideCard(card));
    }

    /// <summary>The mod's carved stone card; without a picture of its own the empty frame with the mod's sign in it.</summary>
    StoneCard StoneOf(ModGroup g)
    {
        var art = Pics.Card(g.PackId, g.Id, g.Tab, out var own);
        return new StoneCard(art, PlateOf(g), own ? null : TryFindResource(g.Icon) as Geometry);
    }

    /// <summary>A grey card for something that is not ready (edition file "comingSoon"). Not a mod group: it is not in
    /// _cards, so it has no status, no search hit, no edit and never reaches Apply.</summary>
    Border MakeComingSoonCard(ComingSoon cs)
    {
        var body = new StackPanel();
        body.Children.Add(new StoneCard(Pics.Card("", "", cs.Tab, out _), cs.Title, null));
        body.Children.Add(new TextBlock { Text = cs.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 10, 8, 4) });
        body.Children.Add(new TextBlock { Text = cs.Text, Foreground = Brush("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 8, 0) });
        return new Border
        {
            Opacity = 0.45, Child = body, VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false, Focusable = false, IsEnabled = false,   // no hover, no click, no keyboard focus
        };
    }

    /// <summary>The amber "Edited" tag every card shows while it holds an edit that is not applied yet.</summary>
    Border EditedPill() => new()
    {
        Style = (Style)FindResource("Pill"), Background = Brush("WarnBg"), Visibility = Visibility.Collapsed,
        Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 4, 10, 4), VerticalAlignment = VerticalAlignment.Center,
        ToolTip = "Edited, not applied yet: press Apply changes (or undo it on the card)",
        Child = new TextBlock { Text = "Edited", Foreground = Brush("Warn"), FontSize = 12 },
    };

    static (string Icon, string Tone, string Tip) ReloadBadge(string reload) => reload switch
    {
        "hot" => ("IcBolt", "Ok", "Applies at once"),
        "checkpoint" => ("IcRestart", "Acc", "Restart from checkpoint"),
        "full" => ("IcRestart", "Bad", "Full game restart"),
        _ => ("IcMenu", "Warn", "Main menu → Continue"),
    };

    Path IconPath(string key, string tone, double scale) => new()
    {
        Style = (Style)FindResource("Icon"), Data = (Geometry)FindResource(key), Stroke = Brush(tone),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        LayoutTransform = new ScaleTransform(scale, scale),
    };

    FrameworkElement Spinner()
    {
        var arc = new Path
        {
            Data = Geometry.Parse("M12 3a9 9 0 0 1 9 9"), Stroke = Brush("Acc"), StrokeThickness = 2.4,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = 24, Height = 24, RenderTransformOrigin = new Point(0.5, 0.5),
            Margin = new Thickness(0, 0, 8, 0),
            Visibility = Visibility.Collapsed, ToolTip = "Checking the files…",
        };
        return arc;
    }

    /// <summary>A spinner turns only while it is shown: hidden ones cost nothing (they used 1.6 % of a core before).</summary>
    static void ShowSpinner(FrameworkElement s, bool on)
    {
        s.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Motion.Spin(s, on);
    }

    // ---------- status ----------

    async Task RefreshModsAsync()
    {
        if (_catalog == null) return;
        if (!GameLocator.IsGameDir(_settings.GamePath)) { HomeEmpty(); _ = RefreshSetupAsync(); return; }
        if (_modChecking) { _modCheckAgain = true; return; }
        _modChecking = true;
        try
        {
            do
            {
                _modCheckAgain = false;
                foreach (var c in _cards.Values) ShowSpinner(c.Spinner, true);
                await _io.WaitAsync(); // never check while a preset is being written
                try
                {
                    // Each group is checked on the thread pool; each card updates as soon as its own answer is in.
                    string gameNow = _settings.GamePath!;
                    _loaderWait.Clear();   // a removed pack's group never answers again: start empty, each group sets its own
                    var clash = Clash();
                    var custom = new List<ModGroup>();   // asked again below, when every other answer is in
                    await Task.WhenAll(_catalog.Groups.ToList().Select(async g =>
                    {
                        var m = Matcher(g.Root);
                        var (idx, wait) = await Task.Run(() =>
                        {
                            int i = m.Check(g), w = -1;
                            // loader out: are this group's "loader" files still in? Then it waits for the loader (Overview banner)
                            if (i < 0 && g.Presets.Any(p => p.UsesLoader) && !Loader.Present(gameNow))
                            {
                                w = m.Check(g, true);
                                if (w >= 0 && !g.Presets[w].UsesLoader) w = -1;
                            }
                            return (i, w);
                        });
                        if (!_cards.TryGetValue(g.Id, out var card)) return;   // its pack was removed meanwhile
                        if (wait >= 0) _loaderWait[g.Id] = wait; else _loaderWait.Remove(g.Id);
                        if (idx < 0 && wait < 0) { custom.Add(g); return; }
                        ShowState(g, new(idx, new()));
                    }));
                    // no preset fits: another mod may have its files (the hashes are cached now, so this is quick)
                    foreach (var (g, st) in await Task.Run(() => custom.Select(g => (g, clash.Read(g))).ToList())) ShowState(g, st);
                }
                finally { _io.Release(); }
                _lastModCheck = DateTime.UtcNow;
                _modsRead = true;
                _modsError = null;
                _loaderState = await Task.Run(() => LoaderInstall.State(_settings.GamePath!));   // file checks: off the UI thread
                UpdateActiveChips();
                if (_loList != null && !LoDirty) LoadLoadoutFromDisk(); // never throw away unsaved picks
                if (_extra.Count == 0) LoadTweaksFromDisk(); else TweakChanged(); // the probe note follows the probe card
                if (_slotTarget.Count == 0) LoadSlotsFromDisk();
                _ = RefreshSetupAsync();
                _ = RefreshScriptLoaderAsync();   // an Apply may have put the loader in (a "loader" preset)
            } while (_modCheckAgain);
        }
        catch (Exception ex)
        {
            // Fire-and-forget callers never see an exception: show it instead of a card stuck on "checking".
            _modsError = "Could not check the mods: " + ex.Message;
            HomeEmpty();
            foreach (var c in _cards.Values) ShowSpinner(c.Spinner, false);
        }
        finally { _modChecking = false; ReleaseMemory(); }
    }

    /// <summary>
    /// A check unpacks several big wads at once (hundreds of MB of short-lived arrays). One compacting collection
    /// right after it lets the segments GC (csproj System.GC.Name) give that memory back to Windows (8c release test).
    /// </summary>
    internal static void ReleaseMemory()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);    }

    /// <summary>The installed mods for one piece of file work. Made on the UI thread (a copy of the list), used off it.</summary>
    PackClash Clash()
    {
        var groups = _catalog!.Groups.ToList();
        var matchers = groups.Select(g => g.Root).Distinct().ToDictionary(r => r, r => Matcher(r));
        return new PackClash(groups, r => matchers[r]);
    }

    /// <summary>What the disk says about one mod, into its card (a mod whose pack was removed meanwhile is skipped).</summary>
    void ShowState(ModGroup g, PackClash.State st)
    {
        if (!_cards.TryGetValue(g.Id, out var card)) return;
        _active[g.Id] = st.Index;
        if (st.Index < 0 && st.Others.Count > 0) _lostTo[g.Id] = string.Join(" and ", st.Others.Select(n => $"\"{n}\"")); else _lostTo.Remove(g.Id);
        ShowActive(card, st.Index);
    }

    void ShowActive(Card c, int idx)
    {
        ShowSpinner(c.Spinner, false);
        // an edit that is already on the disk (applied elsewhere, or by the old app) is no longer an edit
        if (_pending.TryGetValue(c.Group.Id, out var p) && p == idx) _pending.Remove(c.Group.Id);
        RenderCard(c);
        UpdatePendingUi();
        if (_reviewOpen && Confirm.IsVisible) // keep an open review list true to what Apply will write
        {
            if (PendingCount == 0) CloseReview(); else FillReview();
        }
    }

    void UpdateActiveChips()
    {
        if (_catalog == null) return;
        // no loader runs our mods here (LoaderInstall.State): nothing in mod\ counts as loaded, so those mods do not run
        bool noLoader = _loaderState is { Ok: false };
        var on = new List<HomeMod>();
        foreach (var g in _catalog.Groups)
        {
            if (!_active.TryGetValue(g.Id, out var idx) || idx == g.Vanilla) continue;
            bool waits = idx < 0 && _loaderWait.TryGetValue(g.Id, out var w) && (idx = w) >= 0;   // files in, loader out
            bool usesLoader = idx >= 0 && g.Presets[idx].UsesLoader;
            bool dead = LoaderUse.NotRunning(noLoader, g, idx);
            on.Add(new HomeMod(g, dead ? "Not running" : waits ? "Needs the loader" : idx < 0 ? "Custom" : g.Presets[idx].Label, dead || waits,
                dead ? "No mod loader runs our mods here: this mod does not run. The guide's step 2 (Settings) says what to do."
                : waits ? "Its files are in, but the script loader is off: it does not run. Turn the loader on (above)."
                : usesLoader ? "Runs through the script loader. Show this mod" : "Show this mod"));
        }
        ShowHomeChips(on);   // HomeView.cs
        UpdateNeedBanner();   // OverviewView.cs
        UpdateBanner();
        UpdateModTabs();     // ModCard.cs
    }

    /// <summary>A short accent line around a card, then back to the style's own.</summary>
    static void FlashBorder(Border b)
    {
        b.BorderBrush = (Brush)b.FindResource("Acc");
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        t.Tick += (_, _) => { t.Stop(); b.ClearValue(Border.BorderBrushProperty); };
        t.Start();
    }

    void GoToCard(ModGroup g)
    {
        var tab = g.Tab switch { "companions" => TabCompanions, "valhalla" => TabValhalla, "tweaks" => TabTweaks, _ => TabBoss };
        SearchText.Text = "";
        tab.IsChecked = true;
        var root = _cards[g.Id].Root;
        root.BringIntoView();
        FlashBorder(root);
    }

    // ---------- search ----------

    void Search_Changed(object sender, TextChangedEventArgs e)
    {
        var q = SearchText.Text.Trim();
        bool Hit(Card c) => q.Length == 0
                            || c.Group.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || TitleOf(c.Group).Contains(q, StringComparison.OrdinalIgnoreCase)
                            || (c.Group.Note?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                            || c.Group.Presets.Any(p => p.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
        foreach (var c in _cards.Values)
        {
            // a card and the second-switch lines under it show and hide together
            var head = c.Under != null && _cards.TryGetValue(c.Under, out var parent) ? parent : c;
            c.Root.Visibility = Show(SecondsOf(head).Prepend(head).Any(Hit));
        }
        ShowModEmpty();
    }

    /// <summary>Help, "Check the files": mods, both loader cards and the clean check again, with one answer at the end.</summary>
    async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (!GameLocator.IsGameDir(_settings.GamePath)) { SayChecked("Set the game folder first."); return; }
        CheckFiles.IsEnabled = false;
        SayChecked("Checking…");
        try
        {
            _ = RefreshModsAsync();
            _ = RefreshScriptLoaderAsync();
            _otherLoaderScanned = null; _ = RefreshOtherLoaderAsync();
            bool runs = _cleanBusy;                                   // one that runs already says its result here itself
            if (!await RunCleanCheckAsync(false) && !runs) SayChecked("The check did not work this time. The list below says why.");
        }
        finally { CheckFiles.IsEnabled = true; }
    }
}
