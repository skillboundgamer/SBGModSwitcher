#if SBG_DEV
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace ModSwitcher2;

public partial class App
{
    /// <summary>--player-check OUT APPDATA STEPS: an off-screen window in pack mode runs the steps a player clicks and writes what it shows.</summary>
    void StartPlayerCheck(string outFile, string appData, string stepsFile)
    {
        AppSettings.DirOverride = appData;
        Environment.SetEnvironmentVariable("SBG_PACKS_ONLY", "1");
        ModSwitcher2.MainWindow.PlayerCheckOut = outFile;
        ModSwitcher2.MainWindow.PlayerCheckSteps = stepsFile;
        new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = 0, ShowActivated = false, ShowInTaskbar = false }.Show();
    }

    /// <summary>The start of a hidden test mode that needs a sandbox game (--ui-walk, --ui-shots). Refuses (exit code 2) a GAME
    /// folder without sbg_sandbox.txt, and this PC's own settings folder as APPDATA. Else GAME becomes the game path in
    /// APPDATA's settings, the window opens like --player-check (off screen, pack mode) and <paramref name="run"/> gets it once
    /// the status reads are in; its result is the exit code.</summary>
    void StartDevRun(string mode, string outPath, string appData, string game, Func<MainWindow, Task<int>> run)
    {
        string? why = null;
        var full = Path.GetFullPath(game);
        var own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SBGModSwitcher");
        if (!File.Exists(Path.Combine(full, "sbg_sandbox.txt")))
            why = $"the game folder {full} has no sbg_sandbox.txt (sandbox game folders only, never the real game)";
        else if (string.Equals(Path.GetFullPath(appData).TrimEnd(Path.DirectorySeparatorChar), own, StringComparison.OrdinalIgnoreCase))
            why = "APPDATA is this PC's own settings folder (give a test folder)";
        if (why != null)
        {
            Console.Error.WriteLine($"{mode} refused: {why}");
            Console.Error.Flush();
            Shutdown(2);
            return;
        }
        AppSettings.DirOverride = appData;
        var settings = AppSettings.Load();
        settings.GamePath = full;
        settings.Save();
        ModSwitcher2.MainWindow.DevRun = run;
        StartPlayerCheck(outPath, appData, "");
    }
}

/// <summary>
/// Hidden test mode (dev build only, not in any help text): SBGSwitcherDev.exe --player-check OUT APPDATA STEPS
/// APPDATA holds a settings.json whose GamePath is a SANDBOX game folder with a file sbg_sandbox.txt (else the mode refuses
/// to run). The window opens off screen in pack mode (SBG_PACKS_ONLY=1, no dev data root) like a player's app.
/// STEPS = one step per line: loader-on (the Overview button's handler), apply (Apply, no confirm box), update on / update off
/// (the Settings switch), refresh (the Refresh button), loader-remove (the loader card's Remove), wait (idle), guide (opens it at step 1),
/// guide-last (its last step), guide-next, guide-skip (its buttons), game-look (the watcher looks for the game).
/// Clicks on the window's own buttons (a button that is not on screen or is greyed is an error, as for a player):
///   preset GROUP N       opens the mod's tab and clicks preset N of its card
///   click ID             the button with this automation id (PcClickable: Apply, the list, Undo, restore all, loader links)
///   click-as ID TEXT     the same, with the button's text changed to TEXT first: a click must not depend on the words
/// After "start" and after each step, OUT gets key TAB value lines: packmode, dataroot, toast (all toasts since the last
/// step, joined by " || "), staged, overview, loader (card value | link), need (the needs-the-loader banner or "-"),
/// log (activity lines since the last step), other (the note about another mod loader), update, files,
/// clicked (id | text of the button a click step pressed), dll (the loader card's second link), cards (group=preset on disk,
/// ">N" = preset N picked, not applied), help (the texts of the page Help's left side), look (motion now | saved | tip of the title bar icon | text in Settings | its "i" | the photo), half (cards that read Custom: pill tooltip / amber line), bar (the Apply bar's count), changes (the count and the list's words), list (open or closed), result (the line after Apply), guide (open or -), guidestep (its steps | the step shown | the texts of the step, * = the picked card).
/// Only APPDATA and the sandbox game are written (by Apply).
/// </summary>
public partial class MainWindow
{
    public static string? PlayerCheckOut, PlayerCheckSteps;
    public static List<string>? PlayerCheckToasts;
    /// <summary>Another hidden test mode that uses this start-up (App.StartDevRun); null = --player-check itself.</summary>
    internal static Func<MainWindow, Task<int>>? DevRun;
    /// <summary>True while the window's game folder is still a sandbox. A test mode asks before every click that can write,
    /// because a click can change the game folder (Detect, Browse).</summary>
    internal bool DevInSandbox => _settings.GamePath is { Length: > 0 } g && File.Exists(Path.Combine(g, "sbg_sandbox.txt"));
    readonly List<string> PlayerCheckNotes = new();   // a wait that ran out: written into the report, never silent
    int _pcLogAt;                                     // the activity log written so far (each report has the new lines only)
    string? _pcClicked;
    /// <summary>The buttons a click step may press. Nothing that opens a dialog, a folder, a web page or the clipboard, and
    /// nothing that can change the game folder.</summary>
    static readonly string[] PcClickable =
    {
        "nav.home", "nav.back", "nav.forward", "apply.go", "apply.discard", "apply.list.toggle", "apply.result.close", "home.restoreAll", "mods.allOff", "help.allOff",
        "help.social.discord", "help.social.x", "help.social.youtube", "help.social.github",
        "settings.loader.main", "settings.loader.remove", "settings.loader.keep", "home.hero.action",
        "top.living", "settings.motion.full", "settings.motion.lite",
        "guide.look.living", "guide.look.lite",
    };

    static DependencyObject? PcFind(DependencyObject root, string id)
    {
        if (System.Windows.Automation.AutomationProperties.GetAutomationId(root) == id) return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (PcFind(child, id) is { } hit) return hit;
        return null;
    }

    void PcClick(ButtonBase b, string name)
    {
        if (!b.IsVisible || !b.IsEnabled)
            throw new InvalidOperationException($"a player cannot click {name} now ({(b.IsVisible ? "greyed" : "not on screen")})");
        _pcClicked = $"{name} | {b.Content as string ?? "-"}";
        if (b is RadioButton tab) tab.IsChecked = true;   // a tab: what a click does to a radio button
        else b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    /// <summary>A click step (see the class comment); false = not one of them.</summary>
    bool PcClickStep(string step)
    {
        var w = step.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (w.Length == 3 && w[0] == "preset")
        {
            if (!_cards.TryGetValue(w[1], out var card)) throw new InvalidOperationException("no mod card " + w[1]);
            (TabFor(card.Group.Tab) ?? TabBoss).IsChecked = true;
            UpdateLayout();   // a page shown for the first time has its content only after a layout
            PcClick((ButtonBase)card.Presets[int.Parse(w[2])].Box.Parent, $"preset {w[1]} {w[2]}");
            return true;
        }
        if (!(w.Length == 2 && w[0] == "click" || w.Length == 3 && w[0] == "click-as")) return false;
        if (!PcClickable.Contains(w[1])) throw new InvalidOperationException("not a button a click step may press: " + w[1]);
        var button = PcFind(this, w[1]) as ButtonBase ?? throw new InvalidOperationException("no button with the id " + w[1]);
        // the button is on another page: go there first, as a player would (a button of a closed box stays refused)
        foreach (var page in new[] { "overview", "settings", "help", "add" })
            if (ViewFor(page) is { IsVisible: false } view && PcFind(view, w[1]) != null) { TabFor(page)!.IsChecked = true; UpdateLayout(); }
        if (w[0] == "click-as") button.Content = w[2];
        PcClick(button, w[1]);
        return true;
    }

    /// <summary>The status reads a normal start does, and a wait until their answers are on screen.</summary>
    async Task PcStartAsync()
    {
        PlayerCheckToasts = new List<string>();
        RefreshStatus();
        await RefreshScriptLoaderAsync();
        _otherLoaderScanned = null; await RefreshOtherLoaderAsync();
        await PcSettle();
    }

    async Task RunDevAsync(Func<MainWindow, Task<int>> run)
    {
        int code = 1;
        try
        {
            await PcStartAsync();
            foreach (var note in PlayerCheckNotes) Console.Error.WriteLine(note);
            code = await run(this);
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); }
        Console.Error.Flush();
        Application.Current.Shutdown(code);
    }

    async Task RunPlayerCheckAsync()
    {
        if (DevRun is { } run) { await RunDevAsync(run); return; }
        var o = new List<string>();
        try
        {
            if (!DevInSandbox)
                throw new InvalidOperationException("refused: the game folder has no sbg_sandbox.txt (never the real game)");
            var game = _settings.GamePath!;
            await PcStartAsync();
            PcReport(o, "start", game);
            int n = 0;
            foreach (var raw in File.ReadAllLines(PlayerCheckSteps!))
            {
                var step = raw.Trim();
                if (step.Length == 0 || step.StartsWith("#")) continue;
                n++;
                if (!DevInSandbox) throw new InvalidOperationException("stopped: the game folder is no longer a sandbox");
                switch (step)
                {
                    case "loader-on": await LoaderWorkAsync("scriptsout"); break;
                    case "apply": await ApplyPendingAsync(new Dictionary<string, int>(_pending), _extra.Values.ToList(), LoadoutEdited); break;
                    case "wait": break;
                    case "refresh": Refresh_Click(this, new RoutedEventArgs()); break;
                    case "loader-remove": StageDllRemove(); break;
                    case "guide": ShowGuide(); break;                  // the start of the app opens it like this
                    case "guide-last": GuideGo(99, 1); break;
                    case "guide-next": PcClick(_guideFoot!.Children.OfType<Button>().Last(), "guide next"); break;   // Next or Finish
                    case "guide-skip": PcClick(_guideFoot!.Children.OfType<Button>().First(), "guide skip"); break;
                    case "game-look": await CheckGameAsync(); break;   // the watcher's look at the running programs
                    case "dialog-keys": await PcDialogKeys(); break;
#if !SBG_NEXUS
                    case "update on": _updSwitch.IsChecked = true; _updSwitch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); break;
                    case "update off": _updSwitch.IsChecked = false; _updSwitch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); break;
#endif
                    default:
                        if (!PcClickStep(step)) throw new InvalidOperationException("unknown step: " + step);
                        break;
                }
                await PcSettle();
                if (step.StartsWith("update on"))   // wait for the check to end (a closed port: a few ms)
                    for (int i = 0; i < 200 && PcUpdateChecking; i++) await Task.Delay(100);
                if (PcUpdateChecking) o.Add("timeout\tthe update check did not end in 20 s");
                await PcSettle();
                PcReport(o, $"{n} {step}", game);
            }
        }
        catch (Exception ex) { o.Add("error\t" + ex.Message.Replace('\n', ' ')); }
        File.WriteAllLines(PlayerCheckOut!, o);
        Application.Current.Shutdown(0);
    }

#if SBG_NEXUS
    bool PcUpdateChecking => false;   // that build has no update check
#else
    bool PcUpdateChecking => _updChecked && _updLast == null && _settings.CheckUpdates;
#endif

    /// <summary>Opens a real question and a real loader panel and works each with the keyboard: close the window (must not
    /// close), Tab from the safe button, Enter.</summary>
    async Task PcDialogKeys()
    {
        static string Focused() => Keyboard.FocusedElement is DependencyObject d ? AutomationProperties.GetAutomationId(d) : "-";
        void Press(Key key) => InputManager.Current.ProcessInput(
            new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent });
        var panels = new (string Name, Func<string> Open)[]
        {
            ("ask", () => Ask("Test question", "Tab, then Enter.", "Yes", "No") ? "yes" : "no"),
            ("loader", () => LoaderPanel("Test panel", "test", 520, (_, _) => { },
                                         new PanelButton("no", "No", "Btn"), new PanelButton("yes", "Yes", "BtnPri")) ?? "none"),
        };
        foreach (var (name, open) in panels)
        {
            string first = "-", second = "-";
            bool stayed = false;
            var keys = Dispatcher.InvokeAsync(async () =>   // runs inside the panel's own message loop
            {
                await Task.Delay(300);
                Close();
                stayed = DialogOpen && IsLoaded;
                first = Focused();
                Press(Key.Tab);
                await Task.Delay(100);
                second = Focused();
                Press(Key.Enter);
                await Task.Delay(300);
                if (DialogOpen) Press(Key.Escape);   // never leave the test window waiting
            }, DispatcherPriority.ApplicationIdle);
            var said = open();
            await await keys;   // its last look (the Esc) must not reach the next panel
            PlayerCheckNotes.Add($"dialog-{name}\t{first} > {second} > {said}, window stayed={stayed}");
        }
    }

    async Task PcSettle()
    {
        await Idle();
        for (int i = 0; i < 100 && (_modChecking || _otherLoaderBusy || _proofReading); i++) await Task.Delay(100);
        if (_modChecking || _otherLoaderBusy || _proofReading) PlayerCheckNotes.Add("timeout\tthe mod / other loader check did not end in 10 s");
        // a click starts Apply or Restore all and returns at once: wait until it is through
        bool Writing() => _restoring || _applying;
        for (int i = 0; i < 300 && Writing(); i++) await Task.Delay(100);
        if (Writing()) PlayerCheckNotes.Add("timeout\tApply or Restore all did not end in 30 s");
        await Task.Delay(250);
        await Idle();
    }

    void PcReport(List<string> o, string tag, string game)
    {
        o.Add($"== {tag}");
        o.AddRange(PlayerCheckNotes);
        PlayerCheckNotes.Clear();
        o.Add("packmode\t" + (_packMode ? "true" : "false"));
        o.Add("dataroot\t" + (_dataRoot ?? "-"));
        o.Add("toast\t" + string.Join(" || ", PlayerCheckToasts!));
        PlayerCheckToasts!.Clear();
        o.Add("staged\t" + string.Join(" || ", _extra.Select(kv => $"{kv.Key}: {kv.Value.Name}: {kv.Value.Change}")));
        o.Add("overview\t" + string.Join(" | ", FindAll<TextBlock>(ViewOverview).Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t))));
        o.Add("loader\t" + LoaderHead.Text + " | " + (LoaderRowMain.Visibility == Visibility.Visible ? LoaderRowMain.Content as string : "-"));
        o.Add("need\t" + (LoaderNow() is { Id: "scriptsout" } waits ? waits.Title : "-"));
        var act = _activity.ToString();
        o.Add("log\t" + string.Join(" || ", act[Math.Min(_pcLogAt, act.Length)..].Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim())));
        _pcLogAt = act.Length;
        o.Add("other\t" + (OtherLoaderBanner.Visibility == Visibility.Visible ? OtherLoaderText.Text : "-"));
        o.Add("update\t" + _updStatus.Text);
        o.Add("files\t" + string.Join(" | ", Directory.EnumerateFiles(game, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(game, f).Replace('\\', '/')).OrderBy(x => x)));
        o.Add("clicked\t" + (_pcClicked ?? "-"));
        _pcClicked = null;
        o.Add("dll\t" + (LoaderRowRemove.Visibility == Visibility.Visible ? LoaderRowRemove.Content as string : "-"));
        o.Add("cards\t" + string.Join(" | ", _cards.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(k =>
            $"{k}={(_active.TryGetValue(k, out var on) ? on : -1)}" + (_pending.TryGetValue(k, out var pick) ? $">{pick}" : ""))));
        o.Add("half\t" + string.Join(" | ", _cards.Values.Where(c => c.CustomPill.Visibility == Visibility.Visible)
            .Select(c => $"{c.Group.Id}: {c.CustomPill.ToolTip} / {c.WarnLine.Text}").OrderBy(x => x, StringComparer.Ordinal)));
        bool waiting = ApplyBar.Visibility == Visibility.Visible && ApplyFoot.Visibility == Visibility.Visible;
        o.Add("bar\t" + (waiting ? ApplyBarText.Text : "-"));
        // the lines Apply will write, also while the list is closed
        o.Add("changes\t" + (waiting ? ApplyBarText.Text + " | " + string.Join(" | ", FindAll<TextBlock>(ApplyList).Select(x => x.Text)) : "-"));
        o.Add("list\t" + (waiting ? ApplyListBox.Visibility == Visibility.Visible ? "open" : "closed" : "-"));
        o.Add("result\t" + (ApplyBar.Visibility == Visibility.Visible && ApplyDone.Visibility == Visibility.Visible
            ? ApplyResultText.Text + " | " + ApplyResultSub.Text : "-"));
        o.Add("look\t" + string.Join(" | ", Motion.Level, _settings.Motion, LivingButton.ToolTip, _motionText?.Text, _motionInfo?.ToolTip, Art.State));
        o.Add("help\t" + string.Join(" | ", FindAll<TextBlock>(SocialsBox).Select(t => t.Text)) + " | nexus " + (CommunityRow.Visibility == Visibility.Visible ? NexusButton.Tag : "-"));
        o.Add("guide\t" + (GuideOverlay.Visibility == Visibility.Visible ? "open" : "-"));
        o.Add("guidestep\t" + (GuideOverlay.Visibility == Visibility.Visible && _guideBody?.Child is { } at
            ? string.Join(", ", _guideSteps) + " | " + _guideSteps[_guideStep] + " | " + string.Join(" | ", FindAll<TextBlock>(at).Select(x => x.Text)) + " | " + GuideLookState() : "-"));
    }
}
#endif
