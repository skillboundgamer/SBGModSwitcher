#if SBG_DEV
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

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
/// (the Settings switch), refresh (the Refresh button), loader-remove (the loader card's Remove), wait (idle).
/// After "start" and after each step, OUT gets key TAB value lines: packmode, dataroot, toast (all toasts since the last
/// step, joined by " || "), staged, overview, loader (card value | link), need (the needs-the-loader banner or "-"),
/// log (activity lines since the last step), other (the note about another mod loader), update, files.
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
                switch (step)
                {
                    case "loader-on": StageLoaderOn(); break;
                    case "apply": await ApplyPendingAsync(new Dictionary<string, int>(_pending), _extra.Values.ToList(), LoadoutEdited); break;
                    case "wait": break;
                    case "refresh": Refresh_Click(this, new RoutedEventArgs()); break;
                    case "loader-remove": StageLoaderRemove(); break;
#if !SBG_NEXUS
                    case "update on": _updSwitch.IsChecked = true; _updSwitch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); break;
                    case "update off": _updSwitch.IsChecked = false; _updSwitch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); break;
#endif
                    default: throw new InvalidOperationException("unknown step: " + step);
                }
                await PcSettle();
                if (step.StartsWith("update on"))   // wait for the check to end (a closed port: a few ms)
                    for (int i = 0; i < 200 && _updStatus.Text == "Checking..."; i++) await Task.Delay(100);
                if (_updStatus.Text == "Checking...") o.Add("timeout\tthe update check did not end in 20 s");
                await PcSettle();
                PcReport(o, $"{n} {step}", game);
            }
        }
        catch (Exception ex) { o.Add("error\t" + ex.Message.Replace('\n', ' ')); }
        File.WriteAllLines(PlayerCheckOut!, o);
        Application.Current.Shutdown(0);
    }

    async Task PcSettle()
    {
        await Idle();
        for (int i = 0; i < 100 && (_modChecking || _otherLoaderBusy); i++) await Task.Delay(100);
        if (_modChecking || _otherLoaderBusy) PlayerCheckNotes.Add("timeout\tthe mod / other loader check did not end in 10 s");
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
        o.Add("loader\t" + ScriptLoaderValue.Text + " | " + (ScriptLoaderLink.Visibility == Visibility.Visible ? ScriptLoaderLink.Content as string : "-"));
        o.Add("need\t" + (NeedBanner.Visibility == Visibility.Visible ? NeedText.Text : "-"));
        var act = _activity.ToString();
        o.Add("log\t" + string.Join(" || ", act[Math.Min(_pcLogAt, act.Length)..].Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim())));
        _pcLogAt = act.Length;
        o.Add("other\t" + (OtherLoaderBanner.Visibility == Visibility.Visible ? OtherLoaderText.Text : "-"));
        o.Add("update\t" + _updStatus.Text);
        o.Add("files\t" + string.Join(" | ", Directory.EnumerateFiles(game, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(game, f).Replace('\\', '/')).OrderBy(x => x)));
    }
}
#endif
