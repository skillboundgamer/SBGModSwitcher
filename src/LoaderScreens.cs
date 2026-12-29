using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace ModSwitcher2;

/// <summary>
/// The mod loader on screen: what Home, the Settings row and the line on the other pages show, what their buttons do, and the dialogs
/// "What changes?", "What to allow" and "Put GoWR MIO back?". The words are those of LoaderCards.cs and of the approved mock.
/// Speed: a paint sets texts only. The log of the last game start, the safe place and every file a button needs are read off the UI thread.
/// </summary>
public partial class MainWindow
{
    /// <summary>What there is to say about the loader now.</summary>
    /// <param name="Id">the card in LoaderCards.All</param>
    /// <param name="Line">the status line (Home, the line on the other pages)</param>
    /// <param name="Steps">numbered lines under the text; null = none</param>
    /// <param name="Main">the button; null = nothing to press</param>
    /// <param name="Enabled">false = the button is grey ("Close the game first")</param>
    /// <param name="Soft">Play stays the big button, <paramref name="Main"/> is a small link beside the line</param>
    sealed record LoaderShow(string Id, string Line, string Title, string Text, string? Extra, string[]? Steps,
                             string? Main, string? Second, bool Enabled, bool SecondEnabled, bool Soft, bool Bad);

    LoaderProof.Result? _loaderProof;   // the last game start in the loader's log; null = not read
    string? _loaderProofGame;           // the game folder it belongs to
    internal bool _proofReading;        // the hidden test modes wait for it (PlayerCheck.cs, UiWalk.cs)
    int _proofGen;
    bool _loaderSaved;                  // a GoWR MIO lies in the safe place and can be put back
    string? _loaderFail;                // the card of a button that could not finish, until the next try or check
    string _loaderFailWhy = "";         // the reason of the card "scripts"
    string _loaderWords = "";           // "Switching the mod loader", while a button of ours writes
    bool _loaderWaited;                 // a mod waited for the scripts at the last look
    bool _loaderAsking;                 // a dialog is being prepared: a second click does nothing
    bool? _loaderGameWas;
    Action? _homeSecondRun, _rowMainRun, _rowSecondRun;

    // ---------- what there is to say ----------

    static bool AfterStartFault(string card) => card is "poff" or "ppart" or "pnolog" or "pscript";
    static bool SoftCard(string card) => card is "oldloader" or "pnewgame" or "pmod" or "pcrash" or "asbefore" or "scripts" or "scriptsout";
    static bool WritesCard(string card) => LoaderCards.Writes(card) || card is "noaccess" or "pmio" or "poff" or "ppart" or "pnolog" or "pscript";

    /// <summary>One answer for every screen; null = the loader is fine, or not read yet.</summary>
    /// <param name="wantsMod">a mod is being turned on: after a full reset it says what is missing, not "as it was"</param>
    LoaderShow? LoaderNow(bool wantsMod = false)
    {
        var game = _settings.GamePath;
        if (_loaderState is not { } st || !GameLocator.IsGameDir(game)) return null;
        var proof = _loaderProofGame == game ? _loaderProof : null;
        if (_loaderFail is { } failed)
        {
            var c = LoaderCards.All[failed];
            return MakeShow(failed, c.Line ?? c.Title, c.Title, failed == "scripts" ? _loaderFailWhy : c.Text, null, c.Button, true);
        }
        if (_wasReset && !wantsMod && st.Card is ("noloader" or "mio" or "mioextras"))
        {
            var c = LoaderCards.All["asbefore"];
            return MakeShow("asbefore", c.Title + ".", c.Title + ".", c.Text, null, c.Button, true);
        }
        if (st.Ok && proof != null && AfterStartFault(proof.Card)) return FromProof(proof);
        if (!st.Ok || st.Card == "oldloader")
        {
            if (st.Card == "winmm" && proof?.Card == "pwinmm") return FromProof(proof);
            var c = LoaderCards.All[st.Card];
            var line = c.Line ?? c.Title;
            // a status of its own ("the loader folder is missing") is said in place of the card's text
            var text = st.Status == line ? st.Text : st.Status;
            if (st.Card is "mio" or "mioextras" && proof?.Card == "pmio") line = proof.Line;
            return MakeShow(st.Card, line, c.Title, text, st.Extra, st.Button, st.Enabled);
        }
        if (_loaderWait.Count > 0 && _ldr is { Present: false } ldr)
        {
            var c = LoaderCards.All["scriptsout"];
            var head = $"{_loaderWait.Count} mod{(_loaderWait.Count == 1 ? " does" : "s do")} not run yet";
            return MakeShow("scriptsout", head, head, ldr.Problem ?? string.Join(", ", WaitingNames()) + ".", null, ldr.Problem == null ? c.Button : null, true);
        }
        // "GoWR MIO is back" and "winmm.dll is in the way" of an old start say nothing once that file is gone
        return proof?.Card is "pnewgame" or "pmod" or "pcrash" ? FromProof(proof) : null;
    }

    LoaderShow FromProof(LoaderProof.Result p)
    {
        var c = LoaderCards.All[p.Card];
        // the line names the mod or the part: it is the title too
        var title = p.Card is "pmod" or "ppart" ? p.Line : c.Title;
        return MakeShow(p.Card, p.Line, title, c.Text, null, c.Button == "-" ? null : c.Button, true);
    }

    LoaderShow MakeShow(string id,string line, string title, string text, string? extra, string? main, bool enabled)
    {
        var c = LoaderCards.All[id];
        bool running = _gameRunning == true && WritesCard(id);
        if (main != null && running) { main = LoaderCards.CloseGame; enabled = false; }
        return new(id, line, title, text, extra, id == "noaccess" ? LoaderCards.Allow : null, main, c.Second == "-" ? null : c.Second,
                   enabled, !(running && id == "half"), SoftCard(id) || main == null, id is "noaccess" or "gone");
    }

    static string SubOf(LoaderShow s) => s.Steps == null ? s.Text : s.Text + string.Concat(s.Steps.Select((x, i) => $"\n{i + 1}. {x}"));

    static string LoaderButtonIcon(LoaderShow s) => !s.Enabled ? "IcLock" : s.Id switch
    {
        "noloader" or "gone" or "pnolog" => "IcPlug",
        "mio" or "mioextras" or "pmio" or "oldloader" or "noaccess" => "IcRefresh",
        "winmm" or "otherloader" or "otherversion" or "pwinmm" => "IcFolder",
        _ => "IcCheck",
    };

    /// <summary>"The loader ran today at 21:14. ..." once the last start is read.</summary>
    string LoaderRanLine() =>
        _loaderProofGame == _settings.GamePath && _loaderProof is { Card: "ok" or "norun" or "early" } p ? p.Line : "The mod loader is on";

    // ---------- reading ----------

    /// <summary>The last game start and the safe place, off the UI thread; after every read of the loader's state (start, the window
    /// comes back, the game starts or closes, an Apply).</summary>
    async Task ReadLoaderProofAsync(string game)
    {
        if (_loaderState is not { } st) return;
        int gen = ++_proofGen;
        _proofReading = true;
        try
        {
            LoaderProof.Result? proof;
            bool saved, reset, shore;
            GameReset.Seen look;
            var data = _dataRoot;
            await _io.WaitAsync();   // it reads mod files: never while one is written
            try
            {
                (proof, saved, reset, look, shore) = await Task.Run(() =>
                    (st.Ok || st.Card is "mio" or "mioextras" or "winmm" ? LoaderProof.Read(game, data) : null, LoaderSwitch.CanGoBack(game),
                     GameReset.WasReset(game), GameReset.Look(game, changed: false), File.Exists(ShoreMark(game))));
            }
            finally { _io.Release(); }
            if (gen != _proofGen || game != _settings.GamePath) return;
            _loaderProof = proof;
            _loaderProofGame = game;
            _loaderSaved = saved;
            _wasReset = reset;
            _resetSeen = look;
            _shoreLeft = shore;
            PaintReset();   // ResetView.cs
            UpdateChips();
            UpdateBanner();
        }
        catch (Exception ex) { Log("Could not read the loader's log: " + ex.Message, "Warn"); }
        finally { if (gen == _proofGen) _proofReading = false; }
    }

    /// <summary>The game started or closed: the loader's buttons and the line about the last start change with it.</summary>
    void LoaderGameLook()
    {
        if (_gameRunning == _loaderGameWas) return;
        bool first = _loaderGameWas == null;
        _loaderGameWas = _gameRunning;
        if (!first) _ = RefreshScriptLoaderAsync();
    }

    async Task LoaderRereadAsync()
    {
        await RefreshScriptLoaderAsync();
        _ = RefreshModsAsync();
        _otherLoaderScanned = null;
        _ = RefreshOtherLoaderAsync();
    }

    // ---------- what the buttons do ----------

    /// <summary>What a card's button does. One delegate per button, so a click runs only its own road.</summary>
    Action? LoaderAction(string id, bool second)
    {
        if (second)
            return id switch
            {
                "mio" or "mioextras" or "pmio" => () => _ = WhatChangesAsync(),
                "half" => () => _ = PutBackAsync(ask: false),
                "winmm" or "otherloader" or "otherversion" or "pwinmm" => () => _ = CheckAgainAsync(id),
                "noaccess" => () => OpenGameFolder_Click(this, new RoutedEventArgs()),
                "gone" => ShowWhatToAllow,
                _ => null,
            };
        return id switch
        {
            "winmm" or "otherloader" or "otherversion" or "pwinmm" => () => OpenLoaderFile(LoaderCards.All[id].File),
            "pnewgame" => GoToUpdates,
            "pmod" or "pcrash" => GoToReport,
            _ => () => _ = LoaderWorkAsync(id),
        };
    }

    /// <summary>Add, Switch, Finish, Update, Fix it: one road (LoaderInstall.Install).</summary>
    async Task LoaderWorkAsync(string id)
    {
        var game = _settings.GamePath;
        if (_loaderBusy || _repairing || !GameLocator.IsGameDir(game)) return;
        // "Try again" and "Add it again" after a failed switch are the switch again
        var kind = id is "noaccess" or "gone" or "asbefore" ? _loaderState?.Card ?? id : id;
        var (words, said) = kind switch
        {
            "mio" or "mioextras" or "pmio" => ("Switching the mod loader", "The mod loader is on"),
            "half" => ("Finishing the switch", "The mod loader is on"),
            "oldloader" => ("Updating the mod loader", "The mod loader is up to date"),
            "inimissing" or "inioff" or "poff" or "ppart" or "pscript" => ("Repairing the mod loader", LoaderCards.All[kind].Did ?? "The mod loader is on"),
            "scripts" or "scriptsout" => ("Turning it on", "The mod loader is on"),
            _ => ("Adding the mod loader", "The mod loader is on"),
        };
        var data = _dataRoot ?? _packs.FirstOrDefault()?.Root;
        _loaderFail = null;
        _extra.Remove("loaderdll");
        _loaderBusy = true;
        _loaderWords = words;
        UpdateBanner();
        GuideRefresh();
        await _io.WaitAsync();
        try
        {
            LoaderBoth.Done done;
            bool ours = false;
            while (true)
            {
                bool use = ours;
                done = await Task.Run(() => LoaderBoth.Put(game!, data, use));
                foreach (var l in done.Lines) Log("  " + l);
                if (!done.Asks || ours) break;
                // never in silence: another mod's script goes only with the player's yes
                if (!AskScripts()) { Log("  the other mod's script stays: mods with scripts wait", "Warn"); break; }
                ours = true;
            }
            // the last start proves nothing now; a script that was not put back stays a fault
            bool script = done.Lines.Any(l => l.StartsWith(@"mod\live.lua <- ", StringComparison.Ordinal));
            if (AfterStartFault(id) && (id != "pscript" || script)) await Task.Run(() => LoaderProof.Changed(game!));
            if (done.Wrote || ours) Log(kind switch { "oldloader" => "Mod loader updated", "inimissing" or "inioff" or "poff" or "ppart" or "pscript" => said, _ => "Mod loader added" }, "Ok");
            if (done.Failed is { } why)
            {
                _loaderFail = "scripts";
                _loaderFailWhy = why;
                Log("Mod loader: the scripts could not go in: " + why, "Bad");
                ShowToast(LoaderCards.All["scripts"].Title, "Bad");   // the reason stands on the card
            }
            else if (id == "pscript" && !script) ShowToast("Your own script is kept, nothing was changed", "Warn");
            else ShowToast(said, "Ok");
        }
        catch (Exception ex)
        {
            if (ex is LoaderCardException { Card: "noaccess" or "gone" } card) _loaderFail = card.Card;
            Log("Mod loader: " + ex.Message, "Bad");
            ShowToast(ex.Message, "Bad");
        }
        finally
        {
            _io.Release();
            _loaderBusy = false;
            _loaderWords = "";
            await LoaderRereadAsync();
            UpdateBanner();
            GuideRefresh();
            if (_loList != null) LoCheckLoader();
        }
    }

    /// <summary>"Put GoWR MIO back" (Settings, and the switch that stopped half way).</summary>
    async Task PutBackAsync(bool ask)
    {
        var game = _settings.GamePath;
        if (_loaderBusy || _loaderAsking || _repairing || !GameLocator.IsGameDir(game)) return;
        if (_gameRunning == true) { ShowToast(LoaderCards.CloseGame, "Warn"); return; }
        if (ask)
        {
            List<string> stop;
            _loaderAsking = true;
            try { stop = await Task.Run(() => LoaderParts.Users(game!)); }
            catch (Exception ex) { ShowToast(ex.Message, "Bad"); return; }
            finally { _loaderAsking = false; }
            var names = stop.Count == 0 ? ""
                : (stop.Count == 1 ? "This mod needs our loader and stops:\n" : "These mods need our loader and stop:\n") + string.Concat(stop.Select(n => $"•  {n}\n")) + "\n";
            if (!Ask("Put GoWR MIO back?", names + "Our loader goes out. GoWR MIO is as it was before. No mod can be turned on until you switch again.",
                     "Put it back", "Cancel", "Warn", "IcUndo")) return;
        }
        _loaderFail = null;
        _loaderBusy = true;
        _loaderWords = "Putting GoWR MIO back";
        UpdateBanner();
        await _io.WaitAsync();
        try
        {
            foreach (var l in await Task.Run(() => LoaderSwitch.Back(game!))) Log("  " + l);
            _extra.Remove("loaderdll");
            UpdatePendingUi();
            Log("GoWR MIO put back", "Ok");
            ShowToast("GoWR MIO is back", "Ok");
        }
        catch (Exception ex) { Log("Mod loader: " + ex.Message, "Bad"); ShowToast(ex.Message, "Bad"); }
        finally
        {
            _io.Release();
            _loaderBusy = false;
            _loaderWords = "";
            await LoaderRereadAsync();
            UpdateBanner();
            if (_loList != null) LoCheckLoader();
        }
    }

    /// <summary>"Check again" after the player moved a file out.</summary>
    async Task CheckAgainAsync(string id)
    {
        if (_loaderBusy) return;
        _loaderFail = null;
        await LoaderRereadAsync();
        var card = LoaderCards.All[id];
        if (LoaderNow()?.Id == id) ShowToast(card.Title, "Warn");
        else if (card.File != null)
            ShowToast(_loaderState?.Card == "noloader" ? $"{card.File} is gone. Now the mod loader can go in" : $"{card.File} is gone", "Ok");
    }

    void OpenLoaderFile(string? file)
    {
        var game = _settings.GamePath;
        if (!GameLocator.IsGameDir(game)) return;
        var path = file == null ? null : Path.Combine(game!, file);
        if (path == null || !File.Exists(path)) { OpenGameFolder_Click(this, new RoutedEventArgs()); return; }
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false })?.Dispose(); }
        catch (Exception ex) { ShowToast("Could not open the folder: " + ex.Message, "Bad"); }
    }

    void GoToUpdates()
    {
        TabSettings.IsChecked = true;
        if (FindCard(ViewSettings, "Updates") is { } card) FlashCard(card);
    }

    void GoToReport()
    {
        TabHelp.IsChecked = true;
        FlashCard(ActivityCard);
    }

    /// <summary>A mod's switch while the loader blocks: the pick is not taken and the card opens. Off always works.</summary>
    /// <returns>true = do not take the pick</returns>
    bool LoaderHoldsPick(ModGroup g, int index)
    {
        if (index == g.Vanilla || _loaderState is not { Blocks: true } || !LoaderUse.NotRunning(true, g, index)) return false;
        Dispatcher.BeginInvoke(() => ShowLoaderCard(first: true));
        return true;
    }

    /// <summary>A player who updates gets no guide: with GoWR MIO in the game the card opens once by itself.</summary>
    async Task LoaderCardOnceAsync()
    {
        for (int i = 0; i < 100 && _loaderState == null; i++) await Task.Delay(100);
        if (_loaderState is not { Card: "mio" or "mioextras" } || GameReset.WasReset(_settings.GamePath!)) return;   // after a full reset MIO is there on purpose
        if (GuideOverlay.Visibility == Visibility.Visible || Disclaimer.Visibility == Visibility.Visible) return;
        ShowLoaderCard(first: false);
    }

    // ---------- paint: Home's second button and bar, the Settings row ----------

    void HomeSecond_Click(object sender, RoutedEventArgs e) => _homeSecondRun?.Invoke();
    void LoaderRowMain_Click(object sender, RoutedEventArgs e) => _rowMainRun?.Invoke();
    void LoaderRowSecond_Click(object sender, RoutedEventArgs e) => _rowSecondRun?.Invoke();

    void LoaderRowKeep_Click(object sender, RoutedEventArgs e)
    {
        if (!_extra.TryGetValue("loaderdll", out var row)) return;
        row.Revert();
        UpdatePendingUi();
    }

    void LoaderRowRemove_Click(object sender, RoutedEventArgs e) => StageDllRemove();

    void LoaderRowMore_Click(object sender, RoutedEventArgs e)
    {
        bool running = _gameRunning == true;
        OpenModMenu(LoaderRowMore, new[]
        {
            new ModMenuItem("Put GoWR MIO back", running ? LoaderCards.CloseGame : null, false, !running, () => _ = PutBackAsync(ask: true)),
            new ModMenuItem("Open the safe place", null, false, true, OpenSafePlace),
        });
    }

    void OpenSafePlace()
    {
        var game = _settings.GamePath;
        if (!GameLocator.IsGameDir(game)) return;
        try
        {
            var dir = LoaderSwitch.SafePlace(game!) is { } safe && Directory.Exists(safe) ? safe : Path.Combine(AppSettings.Dir, "saved");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex) { ShowToast("Could not open the folder: " + ex.Message, "Bad"); }
    }

    /// <summary>The thin bar under "Do not start the game now".</summary>
    void LoaderBar(Border track, bool on)
    {
        if (track.Visibility == Show(on)) return;
        track.Visibility = Show(on);
        Motion.Fill((ScaleTransform)((Border)track.Child).RenderTransform, on);
    }

    /// <summary>The row of the Settings card "Mod loader". Texts only.</summary>
    void PaintLoaderRow()
    {
        var s = LoaderNow();
        string icon = "IcPlug", tone = "Dim", head, sub = "";
        string? extra = null;
        bool more = false, keep = false, remove = false;
        LoaderShow? buttons = null;
        if (_loaderBusy) { tone = "Acc"; head = _loaderWords.Length > 0 ? _loaderWords : "One moment"; sub = "Do not start the game now."; }
        else if (!GameLocator.IsGameDir(_settings.GamePath)) { head = "Set the game folder first"; sub = "Then the mod loader can go in."; }
        else if (_loaderState == null) head = "Checking your game…";
        else if (_extra.ContainsKey("loaderdll")) { tone = "Acc"; head = "It goes out with the next Apply"; sub = "The loader goes out when you press Apply."; keep = true; }
        else if (s != null)
        {
            (icon, tone) = s.Soft && s.Main != null ? ("IcPlug", "Acc") : ("IcWarn", s.Bad ? "Bad" : "Warn");
            bool absent = s.Id == "noloader" && s.Main != null;
            remove = s.Id is not "asbefore" && (_loaderState.Managed || _ldr is { Mine: true });
            if (s.Id == "asbefore") (icon, tone) = ("IcCheck", "Ok");
            head = absent ? "It is not in the game yet" : s.Title;
            sub = absent ? "No mod works without it." : SubOf(s);
            extra = s.Extra;
            buttons = s;
        }
        else
        {
            bool running = _gameRunning == true;
            (icon, tone) = running ? ("IcLock", "Dim") : ("IcCheck", "Ok");
            head = "The mod loader is on";
            sub = running ? "Close the game first to change it." : LoaderRanLine();
            more = _loaderSaved;
            remove = _loaderState.Managed || _ldr is { Mine: true };
        }

        LoaderRowIcon.Data = (Geometry)FindResource(icon);
        LoaderRowIcon.Stroke = Brush(tone);
        LoaderHead.Text = head;
        LoaderStateText.Text = sub;
        LoaderStateText.Visibility = Show(sub.Length > 0);
        LoaderRowExtra.Text = extra ?? "";
        LoaderRowExtra.Visibility = Show(extra != null);
        LoaderBar(LoaderRowBar, _loaderBusy);

        _rowMainRun = buttons?.Main == null ? null : LoaderAction(buttons.Id, false);
        LoaderRowMain.Content = buttons?.Main;
        LoaderRowMain.IsEnabled = buttons is { Enabled: true };
        LoaderRowMain.Visibility = Show(buttons?.Main != null);
        _rowSecondRun = buttons?.Second == null ? null : LoaderAction(buttons.Id, true);
        LoaderRowSecond.Content = buttons?.Second;
        LoaderRowSecond.IsEnabled = buttons is { SecondEnabled: true };
        LoaderRowSecond.Visibility = Show(buttons?.Second != null);
        LoaderRowKeep.Visibility = Show(keep);
        LoaderRowMore.Visibility = Show(more);
        LoaderRowRemove.Visibility = Show(remove);
        LoaderRowRemove.IsEnabled = _gameRunning != true;
        LoaderRowButtons.Visibility = Show(buttons?.Main != null || buttons?.Second != null || keep || more || remove);
    }

    // ---------- the dialogs ----------

    sealed record PanelButton(string Key, string Text, string Style, bool Left = false, bool Enabled = true);

    /// <summary>A panel like <see cref="Ask"/> (AppDialog.cs), for a card with rows and up to three buttons.</summary>
    /// <param name="spoken">what it says, for the hidden test modes</param>
    /// <param name="fill">puts the rows in; its second argument closes the panel with a key</param>
    /// <returns>the key of the button pressed; null = Esc</returns>
    string? LoaderPanel(string title, string spoken, double width, Action<StackPanel, Action<string?>> fill, params PanelButton[] buttons)
    {
#if SBG_DEV
        if (DialogAnswer != null) return DialogAnswer(title, spoken) ? buttons[^1].Key : null;
#endif
        var frame = new DispatcherFrame();
        string? picked = null;
        void Done(string? key) { picked = key; frame.Continue = false; }

        var head = new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        AutomationProperties.SetAutomationId(head, "dialog.title");
        var body = new StackPanel();
        fill(body, Done);

        var foot = new DockPanel { Margin = new Thickness(0, 20, 0, 0), LastChildFill = false };
        Button? safe = null;
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(right, Dock.Right);
        foreach (var x in buttons)
        {
            var b = new Button { Content = x.Text, Style = (Style)FindResource(x.Style), Padding = new Thickness(18, 9, 18, 9), MinWidth = 96, IsEnabled = x.Enabled };
            AutomationProperties.SetAutomationId(b, "dialog." + x.Key);
            b.Click += (_, _) => Done(x.Key);
            safe ??= b;
            if (x.Left) { DockPanel.SetDock(b, Dock.Left); foot.Children.Add(b); }
            else { b.Margin = new Thickness(10, 0, 0, 0); right.Children.Add(b); }
        }
        foot.Children.Add(right);

        var inside = new StackPanel();
        inside.Children.Add(head);
        inside.Children.Add(new ScrollViewer { MaxHeight = 400, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = body });
        inside.Children.Add(foot);
        var box = new Border
        {
            Width = width, Background = Brush("Panel"), BorderBrush = Brush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18),
            Padding = new Thickness(28), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = inside,
        };
        KeyboardNavigation.SetTabNavigation(box, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(box, KeyboardNavigationMode.Cycle);

        // as AppDialog: below the window buttons, above every other layer; no close while it is open
        var over = new Grid { Background = Brush("Scrim"), AllowDrop = true };
        AutomationProperties.SetAutomationId(over, "dialog.overlay");
        Grid.SetRowSpan(over, 9);
        Grid.SetColumnSpan(over, 9);
        Panel.SetZIndex(over, 57 + _dialogs);
        over.Children.Add(box);
        over.KeyDown += (_, e) => { if (e.Key == Key.Escape) Done(null); e.Handled = !MovesFocus(e.Key); };
        DragEventHandler refuse = (_, e) => { e.Effects = DragDropEffects.None; e.Handled = true; };
        over.DragEnter += refuse;
        over.DragOver += refuse;
        over.Drop += refuse;

        System.ComponentModel.CancelEventHandler stay = (_, e) => e.Cancel = true;
        var before = Keyboard.FocusedElement;
        Closing += stay;
        Root.Children.Add(over);
        _dialogs++;
        try
        {
            over.UpdateLayout();
            safe?.Focus();
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            _dialogs--;
            Closing -= stay;
            Root.Children.Remove(over);
            before?.Focus();
        }
        return picked;
    }

    TextBlock LoaderWordsBlock(string text, string tone = "Dim") =>
        new() { Text = text, FontSize = 13, LineHeight = 20, TextWrapping = TextWrapping.Wrap, Foreground = Brush(tone) };

    /// <summary>The game folder the dialog talks about, with "Change".</summary>
    FrameworkElement LoaderPathLine(Action<string?> done)
    {
        var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var icon = IconPath("IcFolder", "Dim", 0.6);
        icon.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        var change = new Button { Style = (Style)FindResource("ThLink"), Content = "Change", Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(change, "dialog.change");
        change.Click += (_, _) => done("change");
        DockPanel.SetDock(change, Dock.Right);
        row.Children.Add(change);
        var path = LoaderWordsBlock(_settings.GamePath ?? "");
        path.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(path);
        return row;
    }

    /// <summary>The card as a dialog: from the line on the other pages, from a mod's switch and once after an update.</summary>
    void ShowLoaderCard(bool first)
    {
        if (DialogOpen || _loaderBusy || LoaderNow(wantsMod: first) is not { } s) return;
        var title = first ? LoaderCards.All[s.Id].First ?? s.Title : s.Title;
        var buttons = new List<PanelButton> { new("later", "Later", "Btn", Left: true) };
        if (s.Second != null) buttons.Add(new("second", s.Second, "Btn", Enabled: s.SecondEnabled));
        if (s.Main != null) buttons.Add(new("main", s.Main, "BtnPri", Enabled: s.Enabled));
        var picked = LoaderPanel(title, SubOf(s), 540, (body, done) =>
        {
            body.Children.Add(LoaderWordsBlock(SubOf(s)));
            if (s.Extra != null) body.Children.Add(LoaderWordsBlock(s.Extra, "Warn"));
            body.Children.Add(LoaderPathLine(done));
        }, buttons.ToArray());
        if (picked == "change") Browse_Click(this, new RoutedEventArgs());
        else if (picked is "main" or "second") LoaderAction(s.Id, picked == "second")?.Invoke();
    }

    async Task WhatChangesAsync()
    {
        var game = _settings.GamePath;
        if (_loaderBusy || _loaderAsking || !GameLocator.IsGameDir(game)) return;
        var data = _dataRoot;
        int others = 0;
        string? on = null;
        _loaderAsking = true;
        try { (others, on) = await Task.Run(() => (LoaderSwitch.OthersCount(game!, data), LoaderSwitch.Extras(game!))); }
        catch (Exception ex) { Log("Mod loader: could not count the files of other mods: " + ex.Message, "Warn"); }
        finally { _loaderAsking = false; }
        if (DialogOpen) return;

        var switchNow = LoaderNow() is { Main: not null, Id: "mio" or "mioextras" or "pmio" } s ? s : null;
        var buttons = new List<PanelButton> { new("close", "Close", "Btn") };
        if (switchNow != null) buttons.Add(new("main", switchNow.Main!, "BtnPri", Enabled: switchNow.Enabled));
        var stays = "All mods." + (others == 0 ? "" : others == 1 ? " 1 file of other mods is loaded by ours." : $" {others} files of other mods are loaded by ours.");
        var picked = LoaderPanel("What changes?", stays, 560, (body, done) =>
        {
            void Row(string icon, string tone, string head, string text, string? care = null, UIElement? more = null)
            {
                var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
                var mark = IconPath(icon, tone, 0.7);
                mark.VerticalAlignment = VerticalAlignment.Top;
                mark.Margin = new Thickness(0, 0, 12, 0);
                DockPanel.SetDock(mark, Dock.Left);
                row.Children.Add(mark);
                var words = new StackPanel();
                words.Children.Add(new TextBlock { Text = head, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                words.Children.Add(LoaderWordsBlock(text));
                if (care != null) words.Children.Add(LoaderWordsBlock(care, "Warn"));
                if (more != null) words.Children.Add(more);
                row.Children.Add(words);
                body.Children.Add(row);
            }
            var where = new Button { Style = (Style)FindResource("ThLink"), Content = "Where?", HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetAutomationId(where, "dialog.where");
            where.Click += (_, _) => OpenSafePlace();
            Row("IcShield", "Ok", "To a safe place", "GoWR MIO: winmm.dll and GOWR_MIO.ini. Nothing is deleted.", more: where);
            Row("IcPlug", "Ok", "Into the game", $"Our mod loader {LoaderInstall.PlayerVersion} and its settings.");
            Row("IcCheck", "Ok", "Stays", stays);
            Row("IcInfo", "Warn", "Goes with GoWR MIO", LoaderCards.MioGone, on == null ? null : "On now: " + on + ".");
            Row("IcUndo", "Acc", "The way back", "Settings, Mod loader, Put GoWR MIO back.");
            body.Children.Add(LoaderPathLine(done));
        }, buttons.ToArray());
        if (picked == "change") Browse_Click(this, new RoutedEventArgs());
        else if (picked == "main") LoaderAction(switchNow!.Id, false)?.Invoke();
    }

    void ShowWhatToAllow()
    {
        var game = _settings.GamePath;
        if (DialogOpen || !GameLocator.IsGameDir(game)) return;
        var dll = Path.Combine(game!, SbgLoader.Dll);
        var again = LoaderNow() is { Id: "gone", Main: not null } s ? s : null;
        var buttons = new List<PanelButton> { new("copy", "Copy the path", "Btn", Left: true) };
        if (again != null) buttons.Add(new("main", again.Main!, "BtnPri", Enabled: again.Enabled));
        var picked = LoaderPanel("What to allow", "Open your antivirus and look for a blocked file: " + dll, 540, (body, _) =>
        {
            body.Children.Add(LoaderWordsBlock("Open your antivirus and look for a blocked file:"));
            var path = LoaderWordsBlock(dll, "Txt");
            path.FontFamily = new FontFamily("Consolas");
            path.Margin = new Thickness(0, 12, 0, 12);
            body.Children.Add(path);
            body.Children.Add(LoaderWordsBlock("Put it back or allow it. Then press Add it again."));
        }, buttons.ToArray());
        if (picked == "copy") CopyLoaderPath(dll);
        else if (picked == "main") LoaderAction("gone", false)?.Invoke();
    }

    void CopyLoaderPath(string path)
    {
        try { Clipboard.SetText(path); ShowToast("Path copied", "Acc"); }
        catch (Exception ex) { ShowToast("Could not copy: " + ex.Message, "Bad"); }
    }
}
