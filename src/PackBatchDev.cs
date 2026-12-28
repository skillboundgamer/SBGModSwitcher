#if SBG_DEV
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ModSwitcher2;

public partial class App
{
    /// <summary>--batch-walk SCRIPT OUT APPDATA, --perf-batch OUT APPDATA, --batch-shots OUTDIR APPDATA (dev build only):
    /// the page Add mods in an off-screen window. APPDATA's settings must name a sandbox game folder (sbg_sandbox.txt).</summary>
    void StartBatchDev(string[] a)
    {
        var walk = a[0] == "--batch-walk";
        string outPath = walk ? a[2] : a[1], appData = walk ? a[3] : a[2];
        AppSettings.DirOverride = appData;
        var game = AppSettings.Load().GamePath ?? "";
        StartDevRun(a[0], outPath, appData, game.Length > 0 ? game : appData,
            w => walk ? w.RunBatchWalkAsync(a[1], outPath) : a[0] == "--perf-batch" ? w.RunBatchPerfAsync(outPath) : w.RunBatchShotsAsync(outPath));
    }
}

public partial class MainWindow
{
    // ---------- shared ----------

    async Task BatchWait(Func<bool> done, int ms = 20000)
    {
        var sw = Stopwatch.StartNew();
        while (!done() && sw.ElapsedMilliseconds < ms) await Task.Delay(25);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
    }

    int _batchScans;   // reads of the folder that have been shown (RenderList)

    /// <summary>Open the page and wait until the folder is read and the mods are checked.</summary>
    async Task BatchOpen()
    {
        int before = _batchScans;
        if (TabAdd.IsChecked == true) _ = RescanAsync(); else TabAdd.IsChecked = true;
        await BatchWait(() => _batchScans > before && !_modChecking);
        await Task.Delay(100);
    }

    List<T> BatchFind<T>(DependencyObject root) where T : DependencyObject
    {
        var all = new List<T>();
        void Walk(DependencyObject d)
        {
            if (d is T t) all.Add(t);
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk(root);
        return all;
    }

    AddRow BatchRow(string name) => _addRows.FirstOrDefault(r => r.Kind == "pack" && r.ToString() == name)
        ?? throw new InvalidOperationException("no row: " + name);

    ListBoxItem BatchContainer(AddRow r)
    {
        _addList!.ScrollIntoView(r);
        _addList.UpdateLayout();
        return _addList.ItemContainerGenerator.ContainerFromItem(r) as ListBoxItem ?? throw new InvalidOperationException("row not shown: " + r);
    }

    void BatchPress(string id)
    {
        var b = BatchFind<Button>(this).FirstOrDefault(x => System.Windows.Automation.AutomationProperties.GetAutomationId(x) == id && x.IsVisible && x.IsEnabled)
                ?? throw new InvalidOperationException("no button: " + id);
        b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    /// <summary>One click on the switch of a mod's card: on when it is off, else off.</summary>
    void BatchSwitch(string group)
    {
        if (!_cards.TryGetValue(group, out var c)) throw new InvalidOperationException("no card: " + group);
        ButtonOf(c, WantsOn(c.Group, WantOf(c.Group)) ? c.Group.Vanilla : OnChoice(c)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    void BatchKey(UIElement on, Key key) => on.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    FileStream? _batchHold;   // a file of the game that another program holds

    /// <summary>Alt and an arrow key through the window's own key bindings (the real keyboard is not touched).</summary>
    void BatchAlt(Key key)
    {
        var b = InputBindings.OfType<KeyBinding>().FirstOrDefault(x => x.Key == key && x.Modifiers == ModifierKeys.Alt) ?? throw new InvalidOperationException("no key: Alt+" + key);
        b.Command.Execute(null);
    }

    // ---------- walk ----------

    void BatchDump(List<string> o, string after)
    {
        o.Add($"after\t{after}");
        o.Add($"step\t{_addStep}");
        foreach (var r in _addRows.Where(r => r.Kind == "pack"))
            o.Add($"row\t{(r.Scan?.Kind.ToString() ?? "Installed")}\t{r}\t{Status(r).Item1}\t{(r.Ticked ? 1 : 0)}");
        // text left in a control's own black on the dark page (the list's rows once were)
        ViewAdd.UpdateLayout();
        var texts = BatchFind<TextBlock>(ViewAdd).Where(t => t.IsVisible).ToList();
        o.Add($"texts\t{texts.Count}");
        o.Add($"black\t{texts.Count(t => t.Foreground is SolidColorBrush { Color: var c } && c == Colors.Black)}");
        o.Add("page\t" + (NavHere() is { } at ? at.Tab.Tag + (at.Loadout ? " loadout" : "") : "-"));
        o.Add("arrows\t" + $"{(NavBack.IsEnabled ? 1 : 0)}{(NavForward.IsEnabled ? 1 : 0)}");
        o.Add("scroll\t" + (int)PageScroll.VerticalOffset);
        o.Add("listscroll\t" + (int)(AddScroller()?.VerticalOffset ?? 0));
        o.Add("states\t" + string.Join(",", _cards.Values.Where(c => c.State != null).Select(c => $"{c.Group.Id}={(c.State!.Visibility == Visibility.Visible ? c.State.Text : c.EditedTag.Visibility == Visibility.Visible ? "Waits" : "Custom")}").OrderBy(x => x, StringComparer.Ordinal)));
        o.Add("tabs\t" + string.Join("|", new[] { CountBoss, CountCompanions, CountValhalla, CountTweaks }.Select(t => t.Text)));
        o.Add("line\t" + (AddedLine.IsVisible ? $"{AddedText.Text} {AddedHint.Text}".TrimEnd() : "-"));
        o.Add("note\t" + (_addNote && ViewAdd.IsVisible ? string.Join(" ", BatchFind<TextBlock>(_addRoot!).Where(t => System.Windows.Automation.AutomationProperties.GetAutomationId(t) == "add.note").Select(t => new System.Windows.Documents.TextRange(t.ContentStart, t.ContentEnd).Text)) : "-"));   // made of two parts: Text is empty then
        o.Add("fails\t" + string.Join(",", _addRows.Where(r => r.Fail != null).Select(r => $"{r}={r.Fail!.Why}")));
        o.Add("banner\t" + (Banner.IsVisible ? BannerText.Text : "-"));
        o.Add("problem\t" + (_problemCard is { IsVisible: true } ? _problemTitle!.Text : "-"));
        o.Add("modson\t" + (ModsOnLine.IsVisible ? ModsOnText.Text : "-"));
        o.Add("result\t" + (ApplyBar.IsVisible && ApplyDone.IsVisible ? ApplyResultText.Text + " " + ApplyResultSub.Text + (ApplyPlay.IsVisible ? " [Play]" : "") : "-"));
        o.Add("panel\t" + (PackOverlay.IsVisible ? string.Join(" / ", BatchFind<TextBlock>(PackOverlay).Where(t => t.IsVisible && t.Text.Length > 0).Select(t => t.Text)) : "-"));
        o.Add("buttons\t" + string.Join(",", BatchFind<Button>(this).Where(b => b.IsVisible && b.IsEnabled).Select(System.Windows.Automation.AutomationProperties.GetAutomationId).Where(i => i.Length > 0)));
        var ldr = LoaderNow();
        o.Add($"loader\t{_loaderState?.Card}|{ldr?.Id ?? "-"}|{LoaderHead.Text}|{LoaderStateText.Text.Replace('\n', ' ')}|{(LoaderRowRemove.IsVisible ? "remove" : "-")}");
        o.Add($"hero\t{HeroTitle.Text}|{HeroSub.Text.Replace('\n', ' ')}|{HeroAction.Content as string ?? "-"}|{PlayText.Text}");
        o.Add($"reset\t{(HelpAllOff.IsEnabled ? 1 : 0)}|{HelpAllOffNote.Text}");
        o.Add("chip\t" + (LoaderChip.IsVisible ? LoaderChipText.Text : "-"));
        o.Add("staged\t" + string.Join(" || ", _extra.Select(kv => $"{kv.Key}: {kv.Value.Name}: {kv.Value.Change}")));
        o.Add("folder\t" + (_settings.ModsFolder ?? ""));
        o.Add("guide\t" + (GuideOverlay.Visibility == Visibility.Visible ? _guideStep.ToString() : "closed"));
        o.Add("installed\t" + string.Join(",", _packs.Select(p => $"{p.Info.Id}@{p.Info.Version}").OrderBy(x => x, StringComparer.Ordinal)));
        o.Add("pending\t" + string.Join(",", _pending.Select(p => $"{p.Key}={p.Value}").OrderBy(x => x, StringComparer.Ordinal)));
        o.Add("toast\t" + string.Join(" || ", PlayerCheckToasts ?? new()));
        PlayerCheckToasts?.Clear();
    }

    internal async Task<int> RunBatchWalkAsync(string script, string outPath)
    {
        var o = new List<string>();
        try
        {
            PlayerCheckToasts = new List<string>();
            await PcStartAsync();
            foreach (var raw in File.ReadAllLines(script))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (!DevInSandbox) throw new InvalidOperationException("stopped: the game folder is no longer a sandbox");
                var cut = line.IndexOf(' ');
                string verb = cut < 0 ? line : line[..cut], arg = cut < 0 ? "" : line[(cut + 1)..];
                switch (verb)
                {
                    case "press-guide": ShowGuide(1); break;
                    case "open": await BatchOpen(); break;
                    case "folder": UseFolder(arg); await BatchOpen(); break;
                    case "drop":
                        if (_packMode && GuideAllowsDrop()) BatchDropped(arg.Split(';'));
                        await Task.Delay(600);
                        break;
                    case "tick": Tick(BatchRow(arg)); break;
                    case "space": { var c = BatchContainer(BatchRow(arg)); c.Focus(); BatchKey(c, Key.Space); break; }
                    case "enter": BatchKey(BatchContainer(_addRows.First(r => r.Kind == "pack")), Key.Enter); await BatchWait(() => _addStep != AddStep.Adding && !_packBusy); break;
                    case "add": await AddTickedAsync(); break;
                    case "switch": BatchSwitch(arg); break;
                    case "discard": DiscardAll_Click(this, new RoutedEventArgs()); break;
                    case "apply-while-busy":      // Ctrl+S and "Turn everything off" while mods are added or removed
                        _packBusy = true;
                        await ApplyNowAsync();
                        RestoreAll_Click(this, new RoutedEventArgs());
                        _packBusy = false;
                        break;
                    case "press": BatchPress(arg); await Task.Delay(400); await BatchWait(() => !_packBusy && !_modChecking); break;
                    case "leave":                 // adds the ticked ones and goes to another page at once
                        {
                            var run = AddTickedAsync();
                            TabFor(arg)!.IsChecked = true;
                            await run;
                            break;
                        }
                    case "add-stop":              // Stop as soon as the first one is in
                        {
                            var run = AddTickedAsync();
                            await BatchWait(() => _batch.Any(i => i.State == global::ModSwitcher2.BatchState.Done));
                            BatchPress("add.stop");
                            await run;
                            break;
                        }
                    case "nav": TabFor(arg)!.IsChecked = true; break;
                    case "loadout": LoOpenEditor(); break;
                    case "loadout-back": _loBack.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); break;
                    case "scroll": PageScroll.ScrollToVerticalOffset(double.Parse(arg)); break;
                    case "listscroll": AddScroller()!.ScrollToVerticalOffset(double.Parse(arg)); break;
                    case "size": { var wh = arg.Split('x'); Width = double.Parse(wh[0]); Height = double.Parse(wh[1]); break; }
                    case "alt": BatchAlt(arg == "left" ? Key.Left : Key.Right); break;
                    case "mouse": RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, arg == "back" ? MouseButton.XButton1 : MouseButton.XButton2) { RoutedEvent = Mouse.PreviewMouseDownEvent }); break;
                    case "guide": ShowGuide(1); break;
                    case "guide-close": CloseGuide(); break;
                    case "apply": await ApplyNowAsync(); break;
                    case "game": SetGameRunning(arg == "on"); break;
                    case "hold": File.WriteAllText(arg, "held"); goto case "lock";
                    case "lock": _batchHold = new FileStream(arg, FileMode.Open, FileAccess.Read, FileShare.Read); break;   // others can read it, not change it
                    case "script-on": await LoaderWorkAsync("scriptsout"); break;   // the one button of the loader
                    case "answer": { bool yes = arg.StartsWith("yes"); DialogAnswer = (title, text) => { PlayerCheckToasts?.Add($"[{title}] {text}"); return yes; }; break; }   // the next questions
                    case "loader": await LoaderWorkAsync(LoaderNow()?.Id ?? "noloader"); break;
                    case "retry": BatchPress("add.retry" + BatchRow(arg).Key); await Task.Delay(100); await BatchWait(() => _addStep != AddStep.Adding && !_packBusy && !_modChecking); break;
                    case "remove":                // the bin of one installed mod, or of each (*): its question, Remove, Done
                        foreach (var id in arg == "*" ? _packs.Select(p => p.Info.Id).ToList() : new List<string> { arg })
                        {
                            Button? Find(string text) => BatchFind<Button>(PackOverlay).FirstOrDefault(b => b.IsVisible && b.Content as string == text);
                            if (Find("Close") is { } old) { old.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); await BatchWait(() => !_packBusy); }   // the panel of the step before
                            _ = RemovePackAsync(id);   // what the bin does; its row can be out of view
                            await BatchWait(() => Find("Remove") != null);
                            Find("Remove")!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                            await BatchWait(() => Find("Done") != null);
                            Find("Done")!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                            await BatchWait(() => !_packBusy && !PackOverlay.IsVisible);
                            await BatchOpen();
                        }
                        break;
                    case "remove-all":
                        BatchPress("add.removeAll");
                        await Task.Delay(300);
                        BatchPress("add.removeAll-yes");
                        await Task.Delay(100);
                        await BatchWait(() => PackOverlay.IsVisible && BatchFind<Button>(PackOverlay).Any(b => b.IsVisible && b.Content is "Done" or "Close"));
                        break;
                    case "free": _batchHold?.Dispose(); _batchHold = null; break;
                    case "result-time": _resultFor = double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture); break;
                    case "mouse-on-card": ResultMouse(new Point(_resultMouse.X + 5, _resultMouse.Y)); break;
                    case "mouse-off-card": ResultTime(true); break;
                    case "wait": await Task.Delay(int.Parse(arg)); break;
                    case "shot": BatchShot(System.IO.Path.GetDirectoryName(outPath)!, arg); break;   // a picture beside the report
                    case "search-open": TabOverview.IsChecked = true; TopSearch.Text = arg; await Idle(); OpenHit(); await Task.Delay(300); break;
                    case "loader-out": await RemoveDllAsync(_settings.GamePath!); break;
                    case "undo":
                        BatchPress("mods.added.undo");
                        await Task.Delay(300);
                        BatchPress("add.undo-yes");
                        await BatchWait(() => !_packBusy);
                        await Task.Delay(600);
                        break;
                    case "search": o.Add("search\t" + arg + "\t" + string.Join(" || ", _search.Query(arg, 8).Select(h => h.ToString()))); break;
                    default: throw new InvalidOperationException("unknown step: " + verb);
                }
                await PcSettle();
                BatchDump(o, line);
            }
        }
        catch (Exception ex) { o.Add("error\t" + ex.Message.Replace('\n', ' ')); }
        File.WriteAllLines(outPath, o);
        Application.Current.Shutdown(0);
        return 0;
    }

    // ---------- timing ----------

    async Task<double> BatchTimed(Action a)
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        var sw = Stopwatch.StartNew();
        a();
        UpdateLayout();
        var ms = sw.Elapsed.TotalMilliseconds;
        await Task.Delay(20);
        return ms;
    }

    /// <summary>ModsFolder of the settings = a folder with about 10 new packs; SBG_BATCH_BIG = a folder with 500.</summary>
    internal async Task<int> RunBatchPerfAsync(string outPath)
    {
        var o = new List<string>();
        void Line(string name, List<double> ms) => o.Add($"{name}\t{ms.OrderBy(x => x).ElementAt(ms.Count / 2):0.0}\t{ms.Max():0.0}");
        try
        {
            await PcStartAsync();
            var ten = _settings.ModsFolder!;
            var big = Environment.GetEnvironmentVariable("SBG_BATCH_BIG") ?? ten;
            UseFolder(big);
            await BatchOpen();
            o.Add($"rows\t{_addRows.Count(r => r.Kind == "pack")}");
            var open = new List<double>();
            for (int i = 0; i < 5; i++)
            {
                TabOverview.IsChecked = true;
                open.Add(await BatchTimed(() => TabAdd.IsChecked = true));
                await Task.Delay(300);
            }
            Line("open", open);
            await BatchOpen();
            var rows = _addRows.Where(r => r.Kind == "pack" && r.CanTick).Take(40).ToList();
            var tick = new List<double>();
            foreach (var r in rows) tick.Add(await BatchTimed(() => Tick(r)));
            if (tick.Count > 0) Line("tick", tick);
            var all = new List<double>();
            for (int i = 0; i < 6; i++) all.Add(await BatchTimed(() => TickAll(i % 2 == 0)));
            Line("tick-all", all);
            var sv = BatchFind<ScrollViewer>(_addList!).First();
            var scroll = new List<double>();
            for (int i = 0; i < 40; i++) scroll.Add(await BatchTimed(() => sv.ScrollToVerticalOffset(sv.VerticalOffset + 90)));
            Line("scroll", scroll);
            o.Add($"realized\t{BatchFind<ListBoxItem>(_addList!).Count}");

            UseFolder(ten);
            await BatchOpen();
            double worst = 0;
            var stop = false;
            var beat = Task.Run(() =>
            {
                while (!stop)
                {
                    var sw = Stopwatch.StartNew();
                    Dispatcher.Invoke(() => { }, DispatcherPriority.Input);
                    worst = Math.Max(worst, sw.Elapsed.TotalMilliseconds);
                    Thread.Sleep(5);
                }
            });
            var adding = Stopwatch.StartNew();
            await AddTickedAsync();
            stop = true;
            await beat;
            o.Add($"adding\t{_batch.Count(i => i.State == BatchState.Done)}\t{adding.ElapsedMilliseconds}");
            o.Add($"stall\t{worst:0.0}\t{worst:0.0}");
            await BatchWait(() => !_modChecking);
            var turn = new List<double>();
            foreach (var id in _cards.Keys.Take(20).ToList()) turn.Add(await BatchTimed(() => BatchSwitch(id)));
            if (turn.Count > 0) Line("turn-on", turn);
            var off = new List<double>();
            for (int i = 0; i < 6; i++) off.Add(await BatchTimed(() => ModsOff_Click(this, new RoutedEventArgs())));
            Line("all-off", off);
            foreach (var t in new[] { TabOverview, TabAdd, TabHelp, TabSettings, TabBoss, TabOverview, TabBoss, TabHelp }) { t.IsChecked = true; await Task.Delay(150); }
            var arrow = new List<double>();
            for (int i = 0; i < 14; i++) { arrow.Add(await BatchTimed(() => NavGo(i / 7 % 2 == 0 ? -1 : 1))); await Task.Delay(120); }
            Line("arrow", arrow);
        }
        catch (Exception ex) { o.Add("error\t" + ex.Message.Replace('\n', ' ')); }
        File.WriteAllLines(outPath, o);
        Application.Current.Shutdown(0);
        return 0;
    }

    // ---------- pictures ----------

    void BatchShot(string dir, string name)
    {
        foreach (var (w, h) in new[] { (1180, 760), (960, 640) })
        {
            Width = w;
            Height = h;
            UpdateLayout();
            FitAddList();
            UpdateLayout();
            var root = (FrameworkElement)Content;
            var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var f = File.Create(Path.Combine(dir, $"add-{name}-{_settings.Theme}-{w}x{h}.png"));
            enc.Save(f);
        }
    }

    /// <summary>No folder, the list, adding (stood still in the middle), the Mods page after it, the installed list, "Remove all", one
    /// that failed, a mod on with the card after its Apply, Help; 3 themes, 2 sizes. The folder to read is SBG_BATCH_BIG, else ModsFolder of the settings.</summary>
    internal async Task<int> RunBatchShotsAsync(string outDir)
    {
        try
        {
            Directory.CreateDirectory(outDir);
            await PcStartAsync();
            Motion.Level = MotionLevel.Still;
            var folder = Environment.GetEnvironmentVariable("SBG_BATCH_BIG") ?? _settings.ModsFolder!;
            async Task Themes(string name)
            {
                foreach (var theme in new[] { "sky", "night", "fire" })
                {
                    PickTheme(theme);
                    RenderAdd();
                    await Task.Delay(500);
                    BatchShot(outDir, name);
                }
            }
            _settings.ModsFolder = null;
            await BatchOpen();
            await Themes("nofolder");
            UseFolder(folder);
            await BatchOpen();
            await Themes("list");
            var rows = _addRows.Where(r => r.Ticked && r.CanTick).ToList();
            var keep = _addRows.ToList();
            _batch = rows.Select(r => new BatchItem { Row = r.Scan! }).ToList();
            foreach (var (r, item) in rows.Zip(_batch)) r.Item = item;
            if (_batch.Count > 0) _batch[0].State = global::ModSwitcher2.BatchState.Done;
            if (_batch.Count > 1) _batch[1].State = global::ModSwitcher2.BatchState.Working;
            _addRows.Clear();
            _addRows.AddRange(rows);
            _addStep = AddStep.Adding;
            await Themes("adding");
            foreach (var r in rows) r.Item = null;
            _addRows.Clear();
            _addRows.AddRange(keep);
            _addStep = AddStep.List;
            await AddTickedAsync();
            await BatchWait(() => !_modChecking);
            await Task.Delay(1500);   // the flash of the first new card
            await Themes("mods-new");
            TabAdd.IsChecked = true;
            await BatchOpen();
            await Themes("installed");
            var ask = RemoveAllAsync();
            await Task.Delay(500);
            await Themes("remove-all");
            BatchPress("add.removeAll-no");
            await ask;
            await Task.Delay(400);
            // two made-up packs: one goes in, the other one's zip changes after the scan (SBG_BATCH_SWAP) and fails
            if (Environment.GetEnvironmentVariable("SBG_BATCH_TWO") is { Length: > 0 } two)
            {
                BatchDropped(two.Split(';'));
                await Task.Delay(800);
                await AddTickedAsync();
                await BatchWait(() => !_modChecking && !_packBusy);
                await Themes("failed");
                _resultFor = 120;   // the green card stays for its pictures
                TabBoss.IsChecked = true;
                BatchSwitch(_batch.First(i => i.State == global::ModSwitcher2.BatchState.Done).Row.Id);
                await ApplyNowAsync();
                await BatchWait(() => !_modChecking);
                await Themes("mods-on");
            }
            TabHelp.IsChecked = true;
            await Task.Delay(500);
            await Themes("help");
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(outDir, "error.txt"), ex.ToString()); }
        Application.Current.Shutdown(0);
        return 0;
    }
}
#endif
