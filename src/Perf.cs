using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ModSwitcher2;

public partial class App
{
    /// <summary>--perf OUT.txt APPDATA_DIR: an off-screen window in pack mode that times itself and exits (no single-app lock:
    /// the real app may be open). PERF_SOFT=1 draws everything in software, as on a PC with no usable graphics card.</summary>
    void StartPerf(string outFile, string appData)
    {
        AppSettings.DirOverride = appData;
        Environment.SetEnvironmentVariable("SBG_PACKS_ONLY", "1");   // the players' app: packs only
        if (Environment.GetEnvironmentVariable("PERF_SOFT") == "1") RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        ModSwitcher2.MainWindow.PerfOut = outFile;
        new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = 0, ShowActivated = false, ShowInTaskbar = false }.Show();
    }
}

/// <summary>
/// Hidden timing mode (not in any help text): SBGModSwitcher.exe --perf OUT.txt APPDATA_DIR
/// APPDATA_DIR holds a settings.json whose GamePath is a sandbox game folder: GoWR.exe plus sbg_sandbox.txt (or an empty
/// GoWR.exe). The window opens off screen and measures UI-thread time only: frames on the graphics thread are not seen.
/// Groups, in this order (env PERF_ONLY=a,b picks some of them):
///   (start)  the status reads a normal start does (sandbox only), not timed as a click
///   tabs     first visit of each tab, later visits, 200 tab clicks
///   memory   private bytes after the check, after all tabs, after 200 tab clicks
///   scroll   20 steps down each tab
///   hover    mouse enter / leave raised on every mod card (not a real pointer: IsMouseOver styles do not run)
///   presets  a preset clicked on every mod card, alone and while every other mod has an edit (no file is written)
///   loadout  the Kratos loadout card (glyph, burden, search, pill, runic) before and after a drop-down, and a behaviour
///            trace to compare two builds
///   refresh  the window re-activated (mod check)
///   shell    sidebar, Ctrl+K, top search, clean-state row, pictures of the shell
///   install  10 made-up packs in a row and one pack of many small files: time and longest UI stall (sandbox only; the
///            packs are deleted again)
/// Line forms in OUT.txt:  NAME median(n=K): code C layout L to-idle T | first F max M
///                         NAME median(n=K): total T | first F max M
///                         NAME value: V UNIT
///                         NAME VOID: why          (nothing was measured: never a number)
/// Nothing is applied to the game. In a sandbox the start reads may write missing script dumps into it, and the loadout
/// group changes mod\sbg_loadout_cfg.lua and puts it back.
/// Env PERF_REFRESH=0 skips the refresh group; PERF_TEXTWARM=1 focuses another text box before Ctrl+K.
/// </summary>
public partial class MainWindow
{
    public static string? PerfOut;
    readonly List<string> _perf = new();
    readonly List<(string name, double before, double after)> _perfSum = new();

    Task Idle() => Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    /// <summary>One sample: the action, a forced layout, then until the dispatcher is idle (= what the player waits for).</summary>
    async Task<(double fn, double layout, double idle)> PerfOne(Action a)
    {
        await Idle();
        var sw = Stopwatch.StartNew();
        a();
        double fn = sw.Elapsed.TotalMilliseconds;
        UpdateLayout();
        double lay = sw.Elapsed.TotalMilliseconds;
        await Idle();
        return (fn, lay - fn, sw.Elapsed.TotalMilliseconds);
    }

    static double PerfMedian(IEnumerable<double> xs)
    {
        var v = xs.OrderBy(x => x).ToList();
        return v.Count == 0 ? double.NaN : v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }

    double PerfLine(string name, List<(double fn, double layout, double idle)> rs)
    {
        if (rs.Count == 0) return PerfVoid(name, "no sample");
        double med = PerfMedian(rs.Select(r => r.idle));
        _perf.Add($"{name,-46} median(n={rs.Count}): code {PerfMedian(rs.Select(r => r.fn)),6:0.0} layout {PerfMedian(rs.Select(r => r.layout)),6:0.0} "
                  + $"to-idle {med,6:0.0} | first {rs[0].idle,6:0.0} max {rs.Max(r => r.idle),6:0.0}");
        return med;
    }

    void PerfTotals(string name, List<double> ms)
    {
        if (ms.Count == 0) { PerfVoid(name, "no sample"); return; }
        _perf.Add($"{name,-46} median(n={ms.Count}): total {PerfMedian(ms),8:0.0} | first {ms[0],8:0.0} max {ms.Max(),8:0.0}");
    }

    void PerfValue(string name, double value, string unit) => _perf.Add($"{name,-46} value: {value:0.0} {unit}");

    /// <summary>A case that measured nothing: said so, with why. NaN = no number.</summary>
    double PerfVoid(string name, string why)
    {
        _perf.Add($"{name,-46} VOID: {why}");
        return double.NaN;
    }

    /// <summary>n samples of make(i); setup(i) runs untimed before each one. hit() is asked after each sample: did the action
    /// do what the case times? No sample with a hit = a VOID line, never a number. Returns the median to-idle time.</summary>
    async Task<double> PerfCase(string name, int n, Func<int, Action> make, Action<int>? setup = null, Func<bool>? hit = null,
                                string noHit = "no sample had an effect", List<(double fn, double layout, double idle)>? into = null)
    {
        var rs = new List<(double fn, double layout, double idle)>();
        int hits = 0;
        for (int i = 0; i < n; i++)
        {
            if (setup != null) { setup(i); await Idle(); }
            rs.Add(await PerfOne(make(i)));
            if (hit == null || hit()) hits++;
        }
        if (hits == 0) return PerfVoid(name, noHit);
        into?.AddRange(rs);
        double med = PerfLine(name, rs);
        if (hits < n) _perf.Add($"  ({name}: only {hits} of {n} samples had an effect)");
        return med;
    }

    static string PerfUia() => string.Join(",", Enum.GetValues<AutomationEvents>().Where(AutomationPeer.ListenerExists).Select(e => e.ToString()));

    static void PerfClick(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    Button PerfPill(string kind) => _loKinds.Children.OfType<Button>().First(b => (string)((Border)b.Content).Tag == kind);

    /// <summary>The visible glyph row with this label (the row layout: Button > Border > DockPanel [kind, mark, label]).</summary>
    Button PerfRow(string label) => _loList.Items.OfType<Button>().First(b => b.Visibility == Visibility.Visible && PerfRowLabel(b).Text == label);

    static TextBlock PerfRowLabel(Button b) => (TextBlock)((DockPanel)((Border)b.Content).Child).Children[2];

    string PerfBrush(Brush? b) => new[] { "Ok", "Dim", "Acc", "Txt", "Warn" }.FirstOrDefault(k => ReferenceEquals(Brush(k), b)) ?? b?.ToString() ?? "null";

    /// <summary>Every visible row of the glyph list as text: label, mark icon + colour, label colour, tooltip.</summary>
    List<string> PerfSnapshot()
    {
        var o = new List<string>();
        if (_loList == null) return o;
        foreach (UIElement e in _loList.Items)
        {
            if (e.Visibility != Visibility.Visible) continue;
            if (e is TextBlock t) { o.Add("TEXT " + t.Text + " " + PerfBrush(t.Foreground)); continue; }
            var b = (Button)e;
            var row = (DockPanel)((Border)b.Content).Child;
            var mark = (System.Windows.Shapes.Path)row.Children[1];
            string icon = ReferenceEquals(mark.Data, FindResource("IcCheck")) ? "check" : ReferenceEquals(mark.Data, FindResource("IcPlus")) ? "plus" : "?";
            o.Add($"{PerfRowLabel(b).Text} | {((TextBlock)row.Children[0]).Text} | {icon} {PerfBrush(mark.Stroke)} | {PerfBrush(PerfRowLabel(b).Foreground)} | {b.ToolTip}".Replace("\n", " / "));
        }
        return o;
    }

    /// <summary>How many rows are laid out (in the visual tree, with a height) and a PNG of the list beside OUT.txt.</summary>
    void PerfView(string tag)
    {
        var inView = _loList.Items.OfType<FrameworkElement>().Where(e => e.Visibility == Visibility.Visible && VisualTreeHelper.GetParent(e) != null && e.ActualHeight > 0).ToList();
        _perf.Add($"  in view ({tag}): {inView.Count} rows laid out, first '{(inView.FirstOrDefault() is Button b ? PerfRowLabel(b).Text : (inView.FirstOrDefault() as TextBlock)?.Text)}'");
        try
        {
            var host = (FrameworkElement)VisualTreeHelper.GetParent(_loList);
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)host.ActualWidth, (int)host.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();   // through a brush: the list at (0, 0), not at its place in the window
            using (var dc = dv.RenderOpen()) dc.DrawRectangle(new VisualBrush(host), null, new Rect(0, 0, host.ActualWidth, host.ActualHeight));
            bmp.Render(dv);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var f = File.Create(PerfOut + "." + tag + ".png");
            enc.Save(f);
        }
        catch (Exception ex) { _perf.Add("    png: " + ex.Message); }
    }

    async Task PerfStep(string step, Action a)
    {
        ToastText.Text = "";
        a();
        await Idle();
        var snap = PerfSnapshot();
        _perf.Add($"  {step,-34} | {_loCount?.Text} | toast: {ToastText.Text} | rows {snap.Count} | chips {_loChosen?.Children.Count} | "
                  + $"burden boxes {string.Join("/", _loBurdenCombos.Where(c => c != null).Select(c => $"{c.Items.Count}:{(c.SelectedItem as ComboBoxItem)?.Tag}"))} | pending {PendingCount}");
    }

    /// <summary>The same rows as a full rebuild would make? (in-place updates vs FillLoList)</summary>
    void PerfSame(string when, bool side = true)
    {
        int rows = PerfSnapshot().Count;
        var a = PerfSnapshot().Concat(side ? PerfSideSnapshot() : new()).ToList();
        if (side) { FillBurdenCombos(); FillLoChosen(); }
        FillLoList();
        var b = PerfSnapshot().Concat(side ? PerfSideSnapshot() : new()).ToList();
        var diff = a.Zip(b).Where(p => p.First != p.Second).Take(5).Select(p => $"\n      had  {p.First}\n      want {p.Second}");
        _perf.Add($"  same as a rebuild ({when}): " + (a.SequenceEqual(b) ? $"OK ({rows} rows{(side ? ", boxes + chips" : "")})" : $"FAIL ({a.Count} vs {b.Count} lines)" + string.Concat(diff)));
    }

    /// <summary>The 3 burden boxes (pick, every item) and the chips as text.</summary>
    List<string> PerfSideSnapshot()
    {
        var o = new List<string>();
        for (int i = 0; i < _loBurdenCombos.Length; i++)
        {
            var cb = _loBurdenCombos[i];
            o.Add($"box{i} pick {(cb.SelectedItem as ComboBoxItem)?.Tag} index {cb.SelectedIndex}");
            foreach (ComboBoxItem x in cb.Items) o.Add($"box{i} {x.Tag} | {x.Content} | {x.ToolTip}");
        }
        foreach (UIElement e in _loChosen.Children)
            o.Add(e is Button b ? $"chip {b.Content} | {b.ToolTip}" : $"chip text {((TextBlock)e).Text}");
        return o;
    }

    /// <summary>Back to the file on disk, no search, kind All (untimed, between cases).</summary>
    async Task PerfReset()
    {
        _loSearch.Text = "";
        if (_loKind != "") PerfClick(PerfPill(""));
        LoadLoadoutFromDisk();
        ToastText.Text = "";
        await Idle();
    }

    // ---------- the sandbox and the start ----------

    /// <summary>A game folder that tests may change: marked, or with an empty GoWR.exe.</summary>
    bool PerfSandbox => _settings.GamePath is { Length: > 0 } g
                        && (File.Exists(Path.Combine(g, "sbg_sandbox.txt")) || new FileInfo(Path.Combine(g, "GoWR.exe")) is { Exists: true, Length: 0 });

    /// <summary>Wait until the background reads are done (mod check, other loader, item list). False = they did not end.</summary>
    async Task<bool> PerfSettle(int seconds)
    {
        var sw = Stopwatch.StartNew();
        await Idle();
        while ((_modChecking || _otherLoaderBusy || _itemsBuilding) && sw.Elapsed.TotalSeconds < seconds) await Task.Delay(50);
        await Task.Delay(300);
        await Idle();
        return !(_modChecking || _otherLoaderBusy || _itemsBuilding);
    }

    /// <summary>What a normal start reads and shows (chips, cards on / off, loader card, item list): without it the cards are
    /// blank and the loadout has no items.</summary>
    async Task PerfStart()
    {
        if (!GameLocator.IsGameDir(_settings.GamePath)) return;
        if (!PerfSandbox) { _perf.Add("start reads: skipped (not a sandbox game folder)"); return; }
        var sw = Stopwatch.StartNew();
        await CheckGameAsync();
        RefreshStatus();
        await RefreshScriptLoaderAsync();
        bool done = await PerfSettle(120);
        if (done && _loList != null && _loItems.Count == 0)
        {
            // the first build can be saved under the key from before a missing script dump was written: ask once more
            await EnsureItemsAsync(false);
            done = await PerfSettle(120);
            _perf.Add($"  item list: empty after the first build, {_loItems.Count} items after asking again");
        }
        _perf.Add($"start reads: {(done ? "done" : "NOT done, the numbers below may be wrong")} after {sw.Elapsed.TotalSeconds:0.0} s (not a measure)");
    }

    // ---------- tabs, memory, scroll, hover ----------

    List<(string Name, RadioButton Tab, Panel View)> PerfTabs() =>
        new (string Name, RadioButton Tab, Panel View)[]
        {
            ("Overview", TabOverview, ViewOverview), ("Boss Fights", TabBoss, ViewBoss), ("Companions", TabCompanions, ViewCompanions),
            ("Valhalla", TabValhalla, ViewValhalla), ("Game Tweaks", TabTweaks, ViewTweaks), ("Settings", TabSettings, ViewSettings), ("Add mods", TabAdd, ViewAdd), ("Help", TabHelp, ViewHelp),
        }.Where(t => t.Tab.Visibility == Visibility.Visible).ToList();

    List<Card> PerfCards(Panel view) => _cards.Values.Where(c => view.Children.Contains(c.Root) && c.Root.Visibility == Visibility.Visible).ToList();

    async Task PerfTabsFirstAndLater()
    {
        var tabs = PerfTabs();
        _perf.Add($"--- tabs (UIA listeners: {(PerfUia() is { Length: > 0 } u ? u : "none")})");
        _perf.Add("  mod cards per tab: " + string.Join(", ", tabs.Select(t => $"{t.Name} {PerfCards(t.View).Count}")));
        var first = new List<(double fn, double layout, double idle)>();
        foreach (var t in tabs.Where(t => t.Tab != TabOverview))   // the Overview was drawn when the window opened
            await PerfCase($"tab first visit: {t.Name}", 1, _ => () => t.Tab.IsChecked = true, hit: () => t.View.IsVisible, into: first);
        PerfLine("tabs: first visit (all tabs)", first);
        await PerfTabsLater("tab later visit", "tabs: later visit (all tabs)");
        TabOverview.IsChecked = true; await Idle();
    }

    /// <summary>A click on a theme in Settings: every colour of the window at once.</summary>
    async Task PerfThemes()
    {
        TabSettings.IsChecked = true; await Idle();
        var order = new[] { "night", "fire", "sky" };
        await PerfCase("theme: switch", 12, i => () => PickTheme(order[i % 3]), hit: () => ((SolidColorBrush)Brush("Acc")).Color == Palette.Now["Acc"], noHit: "the brushes did not follow");
        TabOverview.IsChecked = true; await Task.Delay(2500);   // the pictures are read off the UI thread, then cleaned up
        await PerfMemory("after 12 theme clicks");
    }

    /// <summary>The app's brushes are not frozen (Palette.cs), so each could hold every chip it ever painted: 200 rebuilds, then who is left?</summary>
    async Task PerfChipMemory()
    {
        var groups = _catalog?.Groups.Take(4).ToList() ?? new();
        if (groups.Count == 0) { _perf.Add("chips: 200 rebuilds: VOID no mod in this state"); return; }
        var gone = new List<WeakReference>();
        void Round(int n)
        {
            for (int i = 0; i < n; i++)
            {
                _chipsShown = "\0";
                ShowHomeChips(groups.Select(g => new HomeMod(g, "On", i % 2 == 0, "")).ToList());
                foreach (var b in ActiveChips.Children) gone.Add(new WeakReference(b));
                UpdateLayout();
            }
        }
        async Task<double> Mb() { await Idle(); GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); return GC.GetTotalMemory(true) / 1048576.0; }
        Round(20);
        double before = await Mb();
        gone.Clear();
        Round(200);
        double after = await Mb();
        int alive = gone.Count(g => g.IsAlive), shown = ActiveChips.Children.Count;
        _perf.Add($"chips: 200 rebuilds: {alive} of {gone.Count} chips still in memory ({shown} are shown), {after - before:+0.00;-0.00} MB: {(alive <= shown * 2 ? "OK" : "FAIL")}");
        _chipsShown = "\0";
        UpdateActiveChips();
    }

    async Task PerfTabsLater(string each, string all)
    {
        var tabs = PerfTabs();
        var samples = new List<(double fn, double layout, double idle)>();
        foreach (var t in tabs)
        {
            var other = tabs.First(x => x.Tab != t.Tab).Tab;
            await PerfCase($"{each}: {t.Name}", 5, _ => () => t.Tab.IsChecked = true, _ => other.IsChecked = true,
                           () => t.View.IsVisible, into: samples);
        }
        PerfLine(all, samples);
    }

    async Task PerfTabsAfterDropDown()
    {
        // the loadout group has opened a drop-down; without it (no loadout) open any other one
        if (!_perfDropDown)
        {
            foreach (var t in PerfTabs())
            {
                t.Tab.IsChecked = true; await Idle();
                if (FindAll<ComboBox>(t.View).FirstOrDefault(c => c.IsVisible && c.IsEnabled) is { } cb) { await PerfOpenDropDown(cb); break; }
            }
        }
        if (!_perfDropDown) { PerfVoid("tabs: after a drop-down (all tabs)", "no drop-down on any tab"); return; }
        _perf.Add($"--- tabs after a drop-down (UIA listeners: {(PerfUia() is { Length: > 0 } u ? u : "none")})");
        await PerfTabsLater("tab after a drop-down", "tabs: after a drop-down (all tabs)");
        TabOverview.IsChecked = true; await Idle();
    }

    bool _perfDropDown;

    async Task PerfOpenDropDown(ComboBox cb)
    {
        cb.IsDropDownOpen = true; await Task.Delay(300);
        cb.IsDropDownOpen = false; await Task.Delay(300);
        Keyboard.ClearFocus();
        _perfDropDown = true;
    }

    async Task PerfMemory(string tag)
    {
        await Idle();
        ReleaseMemory();
        await Task.Delay(500);
        await Idle();
        using var p = Process.GetCurrentProcess();
        PerfValue($"memory: {tag}", p.PrivateMemorySize64 / 1048576.0, "MB");
        _perf.Add($"  (after a compacting GC: working set {p.WorkingSet64 / 1048576} MB, managed heap {GC.GetTotalMemory(false) / 1048576} MB)");
    }

    async Task PerfTabClicks()
    {
        var tabs = PerfTabs();
        var rs = new List<(double fn, double layout, double idle)>();
        for (int i = 0; i < 200; i++)
        {
            var t = tabs[(i + 1) % tabs.Count].Tab;
            rs.Add(await PerfOne(() => t.IsChecked = true));
        }
        PerfLine("tabs: 200 clicks", rs);
        TabOverview.IsChecked = true; await Idle();
        await PerfMemory("after 200 tab clicks");
    }

    async Task PerfScroll()
    {
        _perf.Add($"--- scroll (window {ActualWidth:0} x {ActualHeight:0})");
        var all = new List<(double fn, double layout, double idle)>();
        foreach (var t in PerfTabs())
        {
            t.Tab.IsChecked = true; PageScroll.ScrollToTop(); await Idle();
            double h = PageScroll.ScrollableHeight, last = PageScroll.VerticalOffset;
            var name = $"scroll step: {t.Name}";
            if (h < 1) { PerfVoid(name, $"the page is not longer than the window ({PerfCards(t.View).Count} mod cards)"); continue; }
            await PerfCase(name, 20, i => () => PageScroll.ScrollToVerticalOffset(h * (i + 1) / 20),
                           hit: () => { double v = PageScroll.VerticalOffset; bool moved = Math.Abs(v - last) > 0.01; last = v; return moved; },
                           into: all);
            PageScroll.ScrollToTop(); await Idle();
        }
        if (all.Count > 0) PerfLine("scroll: 20 steps a tab (all tabs)", all);
        else PerfVoid("scroll: 20 steps a tab (all tabs)", "no page is longer than the window");
        TabOverview.IsChecked = true; await Idle();
    }

    static void PerfMouse(UIElement el, RoutedEvent ev) =>
        el.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = ev });

    async Task PerfPresets()
    {
        // a preset the player can pick, on each card: the last one that is not Off and not on now
        var picks = new List<(Card Card, int Index, Button Button)>();
        foreach (var c in _cards.Values)
            for (int i = c.Presets.Count - 1; i >= 0; i--)
                if (i != c.Group.Vanilla && c.Presets[i].Box.Parent is Button { IsEnabled: true } b && !(_active.TryGetValue(c.Group.Id, out var on) && on == i))
                { picks.Add((c, i, b)); break; }
        const string alone = "mod card: preset click (no other edit)", full = "mod card: preset click (all other mods edited)";
        if (picks.Count < 2) { PerfVoid(alone, "fewer than two mod cards with a preset to pick"); PerfVoid(full, "the same"); return; }
        async Task Sample(string name)
        {
            int k = 0; bool was = false;
            await PerfCase(name, picks.Count * 2, i => () => PerfClick(picks[i / 2].Button),
                           i => { k = i / 2; was = _pending.ContainsKey(picks[k].Card.Group.Id); },
                           () => _pending.ContainsKey(picks[k].Card.Group.Id) != was, "no click changed an edit");
        }
        await Sample(alone);                                               // each card: picked, then taken back
        foreach (var x in picks) PerfClick(x.Button);
        await Sample(full);                                                // each card: taken back, then picked again
        foreach (var x in picks) if (_pending.ContainsKey(x.Card.Group.Id)) PerfClick(x.Button);
        if (_pending.Count > 0) _perf.Add($"ERROR in presets: {_pending.Count} edits left");
        await Idle();
    }

    async Task PerfHover()
    {
        const string name = "hover: card enter + leave (raised events)";
        var all = new List<(double fn, double layout, double idle)>();
        int cards = 0, changed = 0;
        foreach (var t in PerfTabs())
        {
            var here = PerfCards(t.View);
            if (here.Count == 0) continue;
            t.Tab.IsChecked = true; PageScroll.ScrollToTop(); await Idle();
            foreach (var c in here)
            {
                var button = c.Presets.Select(x => x.Box.Parent as Button).FirstOrDefault(b => b is { IsEnabled: true });
                if (button == null) continue;
                var box = (Border)button.Content;
                c.Root.BringIntoView(); await Idle();
                cards++;
                all.Add(await PerfOne(() =>
                {
                    var was = box.BorderBrush;
                    PerfMouse(c.Root, Mouse.MouseEnterEvent);
                    PerfMouse(button, Mouse.MouseEnterEvent);
                    if (!ReferenceEquals(was, box.BorderBrush)) changed++;
                    PerfMouse(button, Mouse.MouseLeaveEvent);
                    PerfMouse(c.Root, Mouse.MouseLeaveEvent);
                }));
            }
        }
        if (changed == 0) PerfVoid(name, cards == 0 ? "no mod card" : "no card reacted to the raised events");
        else
        {
            PerfLine(name, all);
            _perf.Add($"  (hover: {cards} cards, {changed} reacted; a raised event, not a real pointer: IsMouseOver styles do not run)");
        }
        PageScroll.ScrollToTop();
        TabOverview.IsChecked = true; await Idle();
    }

    // ---------- install ----------

    /// <summary>The longest time a player's input would have waited: a thread asks the UI thread to answer every few ms.</summary>
    sealed class PerfStall
    {
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
        volatile bool _run = true;
        double _max;
        readonly Thread _thread;

        public PerfStall(Dispatcher d)
        {
            _thread = new Thread(() =>
            {
                _ = timeBeginPeriod(1);   // else Sleep(2) sleeps ~15 ms and short stalls fall between two questions
                try
                {
                    while (_run)
                    {
                        var w = Stopwatch.StartNew();
                        d.Invoke(() => { }, DispatcherPriority.Input);
                        _max = Math.Max(_max, w.Elapsed.TotalMilliseconds);
                        Thread.Sleep(2);
                    }
                }
                catch (OperationCanceledException) { /* the app is closing */ }
                finally { _ = timeEndPeriod(1); }
            }) { IsBackground = true };
            _thread.Start();
        }

        public async Task<double> Stop()
        {
            _run = false;
            await Task.Run(() => _thread.Join(3000));
            return _max;
        }
    }

    /// <summary>A data-only pack like a real one: one mod (files > 0 adds that many small text files beside it).</summary>
    static void PerfMakePack(string zip, string id, string tab, int files)
    {
        var group = id + "_mod";
        var info = new { id, title = "Speed test pack " + id, version = "1.0.0", groups = new[] { group }, tabs = new[] { tab }, needsSwitcher = "2.0" };
        var steps = (string kind) => kind == "rm" ? new[] { new[] { "rm", $"mod\\sbg_{group}.lua" } } : new[] { new[] { "put", group + ".lua", $"mod\\sbg_{group}.lua" } };
        var mods = new
        {
            version = 1,
            groups = new[]
            {
                new
                {
                    id = group, name = "Speed test mod " + id, tab, reload = "hot", note = "A made up mod for a speed test.",
                    presets = new object[]
                    {
                        new Dictionary<string, object> { ["name"] = "Off", ["short"] = "Off", ["steps"] = steps("rm") },
                        new Dictionary<string, object> { ["name"] = "On", ["short"] = "On", ["steps"] = steps("put") },
                    },
                },
            },
        };
        using var z = ZipFile.Open(zip, ZipArchiveMode.Create);
        void Add(string name, string text)
        {
            using var w = new StreamWriter(z.CreateEntry(name).Open());
            w.Write(text);
        }
        Add("pack.json", JsonSerializer.Serialize(info));
        Add("switcher2/mods.json", JsonSerializer.Serialize(mods));
        Add(group + ".lua", "-- speed test\n");
        var line = new string('x', 200) + "\n";
        for (int i = 0; i < files; i++) Add($"notes/f{i:0000}.txt", line);
    }

    /// <summary>Install one zip the way a player does (the preview's default button = Install); false = it is not installed.</summary>
    async Task<(bool ok, double ms, double stall)> PerfInstallOne(string zip, string id)
    {
        var probe = new PerfStall(Dispatcher);
        var sw = Stopwatch.StartNew();
        var run = InstallPackAsync(zip);
        Button? yes = null;
        while (yes == null && !run.IsCompleted && sw.Elapsed.TotalSeconds < 60)
        {
            await Task.Delay(10);
            yes = FindAll<Button>(PackOverlay).FirstOrDefault(b => b.IsDefault);
        }
        if (yes != null) PerfClick(yes);
        await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(90)));
        double ms = sw.Elapsed.TotalMilliseconds;
        await PerfSettle(60);   // the mod check after an install is part of what the player feels
        double stall = await probe.Stop();
        bool ok = run.IsCompleted && _packs.Any(p => p.Info.Id == id);
        if (run.IsCompleted) ClosePackPanel();
        await Task.Delay(250);
        await Idle();
        return (ok, ms, stall);
    }

    async Task PerfInstall()
    {
        const string ten = "install: 10 packs in a row (each)", tenStall = "install: 10 packs in a row, longest UI stall",
                     many = "install: 3900 small files (one pack)", manyStall = "install: 3900 small files, longest UI stall";
        _perf.Add("--- install (made-up packs, deleted again)");
        var own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SBGModSwitcher");
        bool ownSettings = string.Equals(Path.GetFullPath(AppSettings.Dir).TrimEnd(Path.DirectorySeparatorChar), own, StringComparison.OrdinalIgnoreCase);
        if (!_packMode || !PerfSandbox || ownSettings || _catalog == null)
        {
            foreach (var n in new[] { ten, tenStall, many, manyStall }) PerfVoid(n, "needs pack mode, a sandbox game folder and a test settings folder");
            return;
        }
        var run = "perf-" + Guid.NewGuid().ToString("N")[..6];
        var dir = PerfOut + ".packs";
        var tabs = new[] { "boss", "companions", "valhalla", "tweaks" };
        var ids = Enumerable.Range(1, 10).Select(i => $"{run}-{i:00}").ToList();
        var big = run + "-files";
        try
        {
            Directory.CreateDirectory(dir);
            await Task.Run(() =>
            {
                for (int i = 0; i < ids.Count; i++) PerfMakePack(Path.Combine(dir, ids[i] + ".zip"), ids[i], tabs[i % tabs.Length], 0);
                PerfMakePack(Path.Combine(dir, big + ".zip"), big, "tweaks", 3900);
            });
            var times = new List<double>();
            var stalls = new List<double>();
            foreach (var id in ids)
            {
                var (ok, ms, stall) = await PerfInstallOne(Path.Combine(dir, id + ".zip"), id);
                if (!ok) break;
                times.Add(ms);
                stalls.Add(stall);
            }
            if (times.Count == ids.Count)
            {
                PerfTotals(ten, times);
                PerfValue(tenStall, stalls.Max(), "ms");
            }
            else
            {
                PerfVoid(ten, $"only {times.Count} of {ids.Count} packs installed (see activity.log)");
                PerfVoid(tenStall, "the 10 installs did not all run");
            }
            var one = await PerfInstallOne(Path.Combine(dir, big + ".zip"), big);
            if (one.ok)
            {
                PerfTotals(many, new() { one.ms });
                PerfValue(manyStall, one.stall, "ms");
            }
            else
            {
                PerfVoid(many, "the pack did not install (see activity.log)");
                PerfVoid(manyStall, "the pack did not install");
            }
        }
        finally
        {
            await Task.Run(() =>
            {
                foreach (var id in ids.Append(big)) try { Packs.Delete(id); } catch (Exception) { /* a sandbox: left over */ }
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception) { }
            });
        }
    }

    // ---------- the loadout card ----------

    static readonly string[] PerfLoadoutCases =
    {
        "glyph click (out / in)", "stat glyph click (in / out)", "burden pick (box 2: a glyph / None)",
        "search: first char ('' -> 's')", "search: next char ('s' -> 'sh')", "search: clear ('s' -> '')",
        "kind pill (Perk / All)", "runic / relic pick",
    };

    /// <summary>Why the loadout cases cannot measure anything; null = they can.</summary>
    string? PerfLoadoutVoid()
    {
        if (_loList == null || _loadoutRoot is { Visibility: not Visibility.Visible }) return "no loadout card (no installed pack has one)";
        if (_loItems.Count == 0) return "no item list (the game folder lacks the files it is built from)";
        bool Glyph(string n) => _loItems.Any(i => i.Name == n && Loadout.GlyphKinds.Contains(i.Kind));
        if (_loGlyphs.Count < 6 || !_loGlyphs.All(Glyph) || _loBurdenBox[0].Length == 0 || _loBurdenBox[1].Length == 0
            || !Glyph(_loBurdenBox[0]) || !Glyph(_loBurdenBox[1]))
            return "the game folder needs mod\\sbg_loadout_cfg.lua with 6 glyphs and 2 burdens from the item list";
        return null;
    }

    async Task PerfTimings(string phase)
    {
        _perf.Add($"--- {phase} (UIA listeners: {(PerfUia() is { Length: > 0 } u ? u : "none")})");
        var g = _loItems.First(i => i.Name == _loGlyphs[0]);
        var stat = _loItems.First(i => i.Kind == "Stat" && !_loStats.Contains(i.Name));
        var slot = _loCombos.Values.First();
        var bc = _loBurdenCombos[1];
        var res = new List<(string, double)>();
        await PerfReset();
        res.Add(("glyph click (out / in)", await PerfCase("glyph click (out / in)", 12, i => () => PerfClick(PerfRow(g.Label)))));
        await PerfReset();
        res.Add(("stat glyph click (in / out)", await PerfCase("stat glyph click (in / out)", 8, i => () => PerfClick(PerfRow(stat.Label)))));
        await PerfReset();
        res.Add(("burden pick", await PerfCase("burden pick (box 2: a glyph / None)", 12, i => () => bc.SelectedIndex = i % 2 == 0 ? 2 : 0)));
        await PerfReset();
        res.Add(("search first char", await PerfCase("search: first char ('' -> 's')", 7, i => () => _loSearch.Text = "s", i => _loSearch.Text = "")));
        res.Add(("search next char", await PerfCase("search: next char ('s' -> 'sh')", 7, i => () => _loSearch.Text = "sh", i => _loSearch.Text = "s")));
        res.Add(("search clear", await PerfCase("search: clear ('s' -> '')", 7, i => () => _loSearch.Text = "", i => _loSearch.Text = "s")));
        await PerfReset();
        res.Add(("kind pill", await PerfCase("kind pill (Perk / All)", 8, i => () => PerfClick(PerfPill(i % 2 == 0 ? "Perk" : "")))));
        await PerfReset();
        res.Add(("runic pick", await PerfCase("runic / relic pick", 12, i => () => slot.SelectedIndex = 1 + i % 3)));
        await PerfReset();
        foreach (var (n, ms) in res)
        {
            int k = _perfSum.FindIndex(s => s.name == n);
            if (k < 0) _perfSum.Add((n, ms, double.NaN)); else _perfSum[k] = (n, _perfSum[k].before, ms);
        }
    }

    /// <summary>A fixed list of clicks; each line shows what the player would see. Compare this block between two builds.</summary>
    async Task PerfTrace()
    {
        _perf.Add("--- behaviour trace");
        await PerfReset();
        var g = _loItems.First(i => i.Name == _loGlyphs[0]);
        var free = _loItems.Where(i => i.Kind == "Perk" && !_loGlyphs.Contains(i.Name) && !_loBurdenBox.Contains(i.Name)).ToList();
        var burden = _loItems.First(i => i.Name == _loBurdenBox[0]);
        var burden2 = _loItems.First(i => i.Name == _loBurdenBox[1]);
        var stat = _loItems.First(i => i.Kind == "Stat");
        await PerfStep("start", () => { });
        PerfView("start");
        await PerfStep("click chosen glyph (out)", () => PerfClick(PerfRow(g.Label)));
        await PerfStep("breaching on", () => _loBreaching.IsChecked = true);
        await PerfStep("click free glyph (cap 14)", () => PerfClick(PerfRow(free[0].Label)));
        await PerfStep("breaching off", () => _loBreaching.IsChecked = false);
        await PerfStep("click free glyph (in)", () => PerfClick(PerfRow(free[0].Label)));
        await PerfStep("breaching on (15 chosen)", () => _loBreaching.IsChecked = true);
        await PerfStep("click free glyph 2 (cap 15)", () => PerfClick(PerfRow(free[1].Label)));
        await PerfStep("click burden glyph (refused)", () => PerfClick(PerfRow(burden.Label)));
        PerfSame("after glyph clicks");
        await PerfStep("burden box 2 -> None", () => _loBurdenCombos[1].SelectedIndex = 0);
        await PerfStep("click free glyph (out)", () => PerfClick(PerfRow(free[0].Label)));
        await PerfStep("click old burden glyph (in)", () => PerfClick(PerfRow(burden2.Label)));
        await PerfStep("burden box 2 -> item 3", () => _loBurdenCombos[1].SelectedIndex = 3);
        await PerfStep("burden box 3 -> None", () => _loBurdenCombos[2].SelectedIndex = 0);
        PerfSame("after burden picks");
        await PerfStep("search 's'", () => _loSearch.Text = "s");
        await PerfStep("search 'sh'", () => _loSearch.Text = "sh");
        await PerfStep("kind Perk", () => PerfClick(PerfPill("Perk")));
        PerfView("sh-perk");
        await PerfStep("click first visible row", () => PerfClick(_loList.Items.OfType<Button>().First(b => b.Visibility == Visibility.Visible)));
        PerfSame("search 'sh' + kind Perk");
        await PerfStep("kind Stat", () => PerfClick(PerfPill("Stat")));
        await PerfStep("search ''", () => _loSearch.Text = "");
        await PerfStep("click a stat glyph (in)", () => PerfClick(PerfRow(stat.Label)));
        PerfSame("stat glyph in");
        await PerfStep("search 'zzz' (no match)", () => _loSearch.Text = "zzz");
        PerfView("nomatch");
        PerfSame("no match");
        await PerfStep("search ''", () => _loSearch.Text = "");
        await PerfStep("kind All", () => PerfClick(PerfPill("")));
        await PerfStep("chip 1 click (out)", () => PerfClick(_loChosen.Children.OfType<Button>().First()));
        PerfSame("chip click");
        await PerfStep("click free glyph 2 (in, before the stat chip)", () => PerfClick(PerfRow(free[1].Label)));
        await PerfStep("click chosen glyph (out, middle)", () => PerfClick(PerfRow(_loItems.First(i => i.Name == _loGlyphs[5]).Label)));
        PerfSame("glyph in + out with a stat chosen");
        await PerfStep("take all glyphs out", () => { foreach (var n in _loGlyphs.Concat(_loStats).ToList()) PerfClick(PerfRow(_loItems.First(i => i.Name == n).Label)); });
        PerfSame("no glyph chosen");
        await PerfStep("click free glyph (first chip)", () => PerfClick(PerfRow(free[0].Label)));
        PerfSame("first chip");
        await PerfStep("search 'e', reload item list", () => { _loSearch.Text = "e"; ReloadItems(); });
        PerfSame("after item list reload");
        await PerfStep("search '', disk reload (dirty: kept)", () => { _loSearch.Text = ""; if (!LoDirty) LoadLoadoutFromDisk(); });
        await PerfStep("discard (LoDropEdits)", () => LoDropEdits());
        PerfSame("after discard");
        await PerfStep("runic slot 1 -> item 2", () => _loCombos.Values.First().SelectedIndex = 2);
        await PerfStep("discard (LoDropEdits)", () => LoDropEdits());
    }

    /// <summary>No game folder set: the file is never read, the rows are built by the first key / pill (no crash, empty-list text).</summary>
    async Task PerfNoGame()
    {
        _perf.Add("--- behaviour trace, no game folder");
        if (_loList == null || _loItems.Count == 0)
        {
            PerfVoid("behaviour trace, no game folder", _loList == null ? "no loadout card (no installed pack has one)" : "no item list without a game folder");
            return;
        }
        await PerfStep("start", () => { });
        await PerfStep("search 's'", () => _loSearch.Text = "s");
        await PerfStep("kind Perk", () => PerfClick(PerfPill("Perk")));
        PerfSame("no game folder, search 's' + kind Perk", side: false);   // rows only: the chip panel stays empty until a glyph click (as before)
        await PerfStep("search 'zzz' (no match)", () => _loSearch.Text = "zzz");
        PerfSame("no game folder, no match", side: false);
        await PerfStep("search ''", () => _loSearch.Text = "");
        await PerfStep("kind All", () => PerfClick(PerfPill("")));
        await PerfStep("burden box 1 -> item 1", () => _loBurdenCombos[0].SelectedIndex = 1);
        await PerfStep("click first row (burden: refused)", () => PerfClick(_loList.Items.OfType<Button>().First()));
        await PerfStep("click a free row (in)", () => PerfClick(PerfRow(_loItems.First(i => i.Kind == "Perk" && !_loBurdenBox.Contains(i.Name)).Label)));
        PerfSame("no game folder, after clicks");
    }

    async Task PerfLoadout()
    {
        TabValhalla.IsChecked = true;
        LoOpenEditor();   // the clicks below are on the editor page
        await Idle();
        await Task.Delay(500);
        _perf.Add(_loList == null ? "items 0, no loadout card (no installed pack has one)"
                  : $"items {_loItems.Count}, glyph rows {_loList.Items.OfType<Button>().Count()}, chosen {_loGlyphs.Count}+{_loStats.Count}, burdens [{string.Join(",", _loBurdenBox)}]");
        if (PerfLoadoutVoid() is { } why)
        {
            PerfVoid("behaviour trace", why);
            foreach (var n in PerfLoadoutCases) PerfVoid(n, why);
            return;
        }
        await PerfTrace();
        await PerfTimings("before any dropdown opened");
        await PerfOpenDropDown(_loCombos.Values.First());
        await PerfTimings("after a dropdown opened");
    }

    // ---------- the window comes back ----------

    /// <summary>The Activated path (MainWindow.xaml.cs: Activated -> RefreshModsAsync -> LoadLoadoutFromDisk + ReleaseMemory) and the click after it.</summary>
    async Task PerfRefresh()
    {
        _perf.Add("--- window re-activated (RefreshModsAsync)");
        var why = PerfLoadoutVoid();
        if (why == null)
        {
            // what the Activated -> RefreshModsAsync path does with the card (ModsView.cs: never over unsaved picks)
            double same = await PerfCase("  re-activated, file unchanged", 6, i => () => { if (!LoDirty) LoadLoadoutFromDisk(); });
            _perfSum.Add(("re-activated, file unchanged", double.NaN, same));
            var cfg = Path.Combine(_settings.GamePath!, "mod", "sbg_loadout_cfg.lua");
            if (PerfSandbox && File.Exists(cfg))   // only in a sandbox game folder
            {
                var orig = File.ReadAllText(cfg);
                var other = orig.Replace($"    \"{_loGlyphs[0]}\",\n", "").Replace($"    \"{_loGlyphs[0]}\",\r\n", "");   // another app took one glyph out
                try
                {
                    if (other == orig) PerfVoid("  re-activated, file changed by another app", "the glyph line to take out was not found in the loadout file");
                    else
                    {
                        double changed = await PerfCase("  re-activated, file changed by another app", 6,
                                                        i => () => { if (!LoDirty) LoadLoadoutFromDisk(); }, i => File.WriteAllText(cfg, i % 2 == 0 ? other : orig));
                        _perfSum.Add(("re-activated, file changed", double.NaN, changed));
                    }
                    PerfSame("after the file changed on disk");
                    var b1 = _loBurdenBox[1];
                    var free = _loItems.First(i => i.Kind == "Perk" && !_loGlyphs.Contains(i.Name) && !_loBurdenBox.Contains(i.Name)).Name;
                    await PerfStep("cfg: another app changed burden 2", () => { File.WriteAllText(cfg, orig.Replace($"\"{b1}\"", $"\"{free}\"")); LoadLoadoutFromDisk(); });
                    PerfSame("burden changed on disk");
                    await PerfStep("cfg: back to the old burden", () => { File.WriteAllText(cfg, orig); LoadLoadoutFromDisk(); });
                    PerfSame("burden back on disk");
                    await PerfStep("cfg: unknown burden name", () => { File.WriteAllText(cfg, orig.Replace($"\"{b1}\"", "\"Glyph_NotInTheItemList_0\"")); LoadLoadoutFromDisk(); });
                    PerfSame("unknown burden (listed last)");
                    await PerfStep("cfg: unknown burden gone", () => { File.WriteAllText(cfg, orig); LoadLoadoutFromDisk(); });
                    PerfSame("unknown burden removed");
                    _perf.Add($"    file changed: the variant has {(other == orig ? "NO change (glyph line not found)" : "one glyph less")}");
                }
                finally { File.WriteAllText(cfg, orig); LoadLoadoutFromDisk(); await Idle(); }
            }
            else PerfVoid("  re-activated, file changed by another app", "not a sandbox game folder with a loadout file");
            await PerfCase("  piece LoadLoadoutFromDisk", 5, i => () => LoadLoadoutFromDisk());
        }
        else
            foreach (var n in new[] { "  re-activated, file unchanged", "  re-activated, file changed by another app", "  piece LoadLoadoutFromDisk" })
                PerfVoid(n, why);
        await PerfCase("  piece ReleaseMemory (compacting GC)", 5, i => () => ReleaseMemory());
        if (_catalog == null || _cards.Count == 0) { PerfVoid("RefreshModsAsync", "no mod card to check"); return; }
        for (int k = 0; k < 3; k++)
        {
            var probe = new PerfStall(Dispatcher);
            var sw = Stopwatch.StartNew();
            await RefreshModsAsync();
            double tot = sw.Elapsed.TotalMilliseconds;
            await Task.Delay(200);
            double stall = await probe.Stop();
            var line = $"  RefreshModsAsync #{k}: total {tot,6:0} ms, longest UI-thread stall {stall,6:0} ms";
            if (why == null)
            {
                var g = _loItems.First(i => i.Name == _loGlyphs[0]);
                var click = await PerfOne(() => PerfClick(PerfRow(g.Label)));
                PerfClick(PerfRow(g.Label));
                LoDropEdits();   // out + in moved the glyph to the end of the list (= edited): back to the file, so the next refresh reloads
                await Idle();
                line += $"; first glyph click after it: to-idle {click.idle,6:0.0} ms";
            }
            _perf.Add(line);
        }
    }

    // ---------- the window shell ----------

    /// <summary>Sidebar page click, Ctrl+K, the top search's key presses / arrow / Enter, the clean-state row, plus
    /// behaviour checks (query -> page + card): "shell check (...): OK / FAIL / VOID".</summary>
    async Task PerfShell()
    {
        for (int k = 0; k < 40 && _search.Count == 0; k++) await Task.Delay(50);   // the index is built off the UI thread
        _perf.Add($"--- shell: search index {_search.Count} entries");
        TabOverview.IsChecked = true; await Idle();

        // a page without a mod card costs nothing to show: the click is timed only between two pages that have cards
        const string side = "shell: sidebar page click (Boss / Tweaks)";
        var withCards = PerfTabs().Where(t => PerfCards(t.View).Count > 0).ToList();
        var pick = withCards.Where(t => t.Tab == TabBoss || t.Tab == TabTweaks).ToList();
        if (pick.Count < 2) pick = withCards.OrderByDescending(t => PerfCards(t.View).Count).Take(2).ToList();
        if (pick.Count < 2) PerfVoid(side, "fewer than two pages have a mod card");
        else
        {
            await PerfCase(side, 12, i => () => pick[i % 2].Tab.IsChecked = true, hit: () => pick.Any(t => t.View.IsVisible));
            _perf.Add($"  (pages used: {pick[0].Name} {PerfCards(pick[0].View).Count} cards, {pick[1].Name} {PerfCards(pick[1].View).Count} cards)");
        }
        TabOverview.IsChecked = true; await Idle();
        if (pick.Count >= 2)
        {
            foreach (var t in new[] { pick[0], pick[1], pick[0] }) { t.Tab.IsChecked = true; await Idle(); }
            await PerfCase("shell: back / forward arrow", 12, i => () => NavGo(i % 2 == 0 ? -1 : 1), hit: () => pick.Any(t => t.View.IsVisible));
            TabOverview.IsChecked = true; await Idle();
        }

        // the first keyboard focus of ANY text box in the process starts Windows' text input (one-time, not ours): shown apart
        if (Environment.GetEnvironmentVariable("PERF_TEXTWARM") == "1")
        {
            TabSettings.IsChecked = true; await Idle();
            var w = await PerfOne(() => PathBox.Focus());
            _perf.Add($"  first focus of another text box (warm-up): {w.idle,6:0.0} ms");
            Keyboard.ClearFocus(); TabOverview.IsChecked = true; await Idle();
        }
        await PerfCase("shell: Ctrl+K focus", 8, i => () => FocusTopSearch(), i => Keyboard.ClearFocus(),
                       () => TopSearch.IsKeyboardFocusWithin || ReferenceEquals(FocusManager.GetFocusedElement(this), TopSearch),
                       "the search box did not take the focus (a box is open over the window?)");

        // queries that find something in THIS build and pack set; else the case says VOID
        var names = _cards.Values.Select(c => c.Group.Name).ToList();
        bool Found(string q) => _search.Query(q, SearchMax).Count > 0;
        var first = Found("b") ? "b" : names.Select(n => n[..1].ToLowerInvariant()).FirstOrDefault(Found) ?? "b";
        var next = Found("blad") ? "blad" : names.Where(n => n.Length >= 4).Select(n => n[..4].ToLowerInvariant()).FirstOrDefault(Found) ?? "blad";
        var shorter = next[..^1];
        if (first != "b" || next != "blad") _perf.Add($"  (queries used for this pack set: '{first}', '{shorter}' -> '{next}')");
        bool Hits() => _hits.Count > 0 && SearchPanel.Visibility == Visibility.Visible;
        await PerfCase("shell: search first char ('' -> 'b')", 12, i => () => TopSearch.Text = first, i => TopSearch.Text = "", Hits, "the query finds nothing");
        await PerfCase("shell: search next char ('bla' -> 'blad')", 12, i => () => TopSearch.Text = next, i => TopSearch.Text = shorter, Hits, "the query finds nothing");
        bool hadHits = false;
        await PerfCase("shell: search clear ('blad' -> '')", 12, i => () => TopSearch.Text = "", i => { TopSearch.Text = next; hadHits = Hits(); },
                       () => hadHits && SearchPanel.Visibility != Visibility.Visible, "there were no results to clear");
        TopSearch.Text = "a"; await Idle();
        int was = _hitSel;
        await PerfCase("shell: arrow down in the results", 12, i => () => SelectHit((_hitSel + 1) % Math.Max(1, _hits.Count)),
                       hit: () => { bool moved = _hitSel != was; was = _hitSel; return moved; }, noHit: "fewer than two results");
        TopSearch.Text = ""; await Idle();

        // Enter: the old queries when they find a mod's card, else the names of two real cards on two pages
        var cardsShown = _cards.Values.Where(c => TabFor(c.Group.Tab) is { Visibility: Visibility.Visible }).GroupBy(c => c.Group.Tab).Select(g => g.First()).Take(2).ToList();
        bool Opens(string q) => _search.Query(q, SearchMax) is { Count: > 0 } h && h[0].Entry.Target is var t && (t.StartsWith("group:") || t.StartsWith("card:"))
                                && TabFor(h[0].Entry.Tab) is { Visibility: Visibility.Visible } && h[0].Entry.Tab != "overview"
                                && (t.StartsWith("group:") || FindCard(ViewFor(h[0].Entry.Tab)!, t[5..]) != null);
        var queries = new[] { "walk speed", "king's grave" }.Where(Opens).ToList();
        queries.AddRange(cardsShown.Select(c => c.Group.Name).Where(Opens));
        queries = queries.Distinct().Take(2).ToList();
        const string enter = "shell: Enter opens the hit ('walk speed' / 'kings')";
        if (queries.Count == 0) PerfVoid(enter, "no query finds a card to open");
        else
        {
            SearchEntry? want = null;
            await PerfCase(enter, 8, i => () => OpenHit(),
                           i => { TabOverview.IsChecked = true; TopSearch.Text = queries[i % queries.Count]; want = _hits.Count > 0 ? _hits[_hitSel].Entry : null; },
                           () => want != null && TabFor(want.Tab) is { IsChecked: true }, "Enter opened no page");
            _perf.Add($"  (queries used: {string.Join(" / ", queries.Select(q => $"'{q}'"))})");
        }

        // query -> the page it opens and the card that is in view (behaviour, not timing)
        // (no "back blades" query: the Back Blades card is dev only, so the public build would print a FAIL line)
        var checks = new List<(string q, string page, string card)> { ("walk speed", "Game Tweaks", "Kratos walk speed"), ("loader", "Settings", "Script loader") };
        if (cardsShown.Count > 0 && TabFor(cardsShown[0].Group.Tab) is { Tag: string page0 })
            checks.Add((cardsShown[0].Group.Name, page0, cardsShown[0].Group.Name));
        foreach (var (q, page, card) in checks)
        {
            TabOverview.IsChecked = true; TopSearch.Text = q; await Idle();
            var label = $"  shell check ('{q}' -> {page}, {card})";
            string got = _hits.Count > 0 ? _hits[0].Entry.Title : "(none)";
            bool have = _cards.Values.Any(c => c.Group.Name == card) || (FindCard(ViewSettings, card) ?? FindCard(ViewTweaks, card)) != null;
            if (!have) { _perf.Add($"{label}: VOID card not in this build or pack set (first hit '{got}')"); TopSearch.Text = ""; continue; }
            OpenHit(); await Idle(); await Task.Delay(100);
            bool ok = PageTitle.Text == page && got.StartsWith(card, StringComparison.OrdinalIgnoreCase);
            _perf.Add($"{label}: {(ok ? "OK" : $"FAIL first hit '{got}', page '{PageTitle.Text}'")}");
        }
        TopSearch.Text = "";
        TabOverview.IsChecked = true;
        // pictures of the shell beside OUT.txt (OUT.shell_*.png): Overview, the results panel, Game Tweaks.
        // The chips get their real checks first (without the start reads): the process list and the sandbox's loader files.
        await CheckGameAsync();
        await RefreshScriptLoaderAsync();   // the loader card and the chip read the sandbox
        await RefreshOtherLoaderAsync();    // and the note about another mod loader
        await Idle();
        // the UI part of "Check again" / Repair (the check itself runs off the UI thread): the clean-state row shows a report
        var fakeClean = new CleanReport("x", new() { new("a", "b", "restore") }, new() { new("c", "d", "restore") }, new(false, false, "none", 0), new() { "A hint." });
        TabHelp.IsChecked = true; await Idle();
        await PerfCase("overview: clean-state row", 12, i => () => ShowClean(fakeClean, i % 2 == 0 ? "restored\ta" : null),
                       hit: () => CleanBanner.IsVisible, noHit: "the row did not show");
        ShowClean(new CleanReport("x", new(), new(), new(false, false, "none", 0), new()), null);
        TabOverview.IsChecked = true; await Idle();
        await PerfShot("shell_overview");
        TopSearch.Text = next; await Idle();
        await PerfShot("shell_search");
        TopSearch.Text = ""; TabTweaks.IsChecked = true; await Idle();
        await PerfShot("shell_tweaks");
        TabOverview.IsChecked = true;
    }

    /// <summary>A PNG of the whole window content beside OUT.txt.</summary>
    async Task PerfShot(string tag)
    {
        await Task.Delay(150); await Idle();
        try
        {
            var host = (FrameworkElement)Content;
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)host.ActualWidth, (int)host.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();   // the window's own background first (Content alone is transparent)
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Background, null, new Rect(0, 0, host.ActualWidth, host.ActualHeight));
                dc.DrawRectangle(new VisualBrush(host), null, new Rect(0, 0, host.ActualWidth, host.ActualHeight));
            }
            bmp.Render(dv);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var f = File.Create(PerfOut + "." + tag + ".png");
            enc.Save(f);
        }
        catch (Exception ex) { _perf.Add("    png: " + ex.Message); }
    }

    // ---------- the run ----------

    /// <summary>One group of cases; a crash in it is written down and the other groups still run.</summary>
    async Task PerfGroup(string name, Func<Task> run)
    {
        var only = (Environment.GetEnvironmentVariable("PERF_ONLY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (only.Length > 0 && !only.Contains(name)) return;
        try { await run(); }
        catch (Exception ex) { _perf.Add($"ERROR in {name}: {ex}"); }
        try { File.WriteAllLines(PerfOut!, _perf); } catch (IOException) { /* written again at the end */ }
    }

    async Task RunPerfAsync()
    {
        try
        {
            bool soft = RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly;
            _perf.Add($"perf 2 | app {AppVersionText()} | drawing: {(soft ? "software (PERF_SOFT=1)" : $"graphics tier {RenderCapability.Tier >> 16}")} | "
                      + $"window {ActualWidth:0} x {ActualHeight:0} at {VisualTreeHelper.GetDpi(this).DpiScaleX * 100:0}% | {Environment.ProcessorCount} logical CPUs");
            if (Disclaimer.Visibility == Visibility.Visible) _perf.Add("the disclaimer is open over the window: set DisclaimerAccepted in settings.json");
            await PerfStart();
            _perf.Add($"packs {_packs.Count}, mod cards {_cards.Count}");
            if (!GameLocator.IsGameDir(_settings.GamePath))
            {
                await PerfGroup("loadout", async () =>
                {
                    TabValhalla.IsChecked = true;
                    await Idle();
                    await Task.Delay(500);
                    await PerfNoGame();
                });
                throw new OperationCanceledException("no game folder: trace only");
            }
            await PerfGroup("memory", () => PerfMemory("after check"));
            await PerfGroup("tabs", PerfTabsFirstAndLater);
            await PerfGroup("memory", () => PerfMemory("after all tabs"));
            await PerfGroup("tabs", PerfTabClicks);
            await PerfGroup("theme", PerfThemes);
            await PerfGroup("theme", PerfChipMemory);
            await PerfGroup("scroll", PerfScroll);
            await PerfGroup("hover", PerfHover);
            await PerfGroup("presets", PerfPresets);
            await PerfGroup("loadout", PerfLoadout);
            await PerfGroup("tabs", PerfTabsAfterDropDown);
            if (Environment.GetEnvironmentVariable("PERF_REFRESH") != "0") await PerfGroup("refresh", PerfRefresh);
            await PerfGroup("shell", PerfShell);
            await PerfGroup("install", PerfInstall);
            _perf.Add("--- summary: median to-idle ms (before / after a dropdown opened)");
            foreach (var (n, b, a) in _perfSum) _perf.Add($"  {n,-28} {b,6:0.0} / {a,6:0.0}");
        }
        catch (OperationCanceledException ex) { _perf.Add(ex.Message); }
        catch (Exception ex) { _perf.Add("ERROR " + ex); }
        File.WriteAllLines(PerfOut!, _perf);
        Application.Current.Shutdown(0);
    }
}
