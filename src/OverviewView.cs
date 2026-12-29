using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ModSwitcher2;

/// <summary>The Overview's loader questions without UI (tests: --loader uses): which active mods run through the
/// script loader (they stop on Remove), which have their files in while it is out (they wait), and may it go now.</summary>
public static class LoaderUse
{
    public static (List<string> Uses, List<string> Waits) Scan(ModCatalog cat, string game, string data)
    {
        var m = new ModMatcher(game, data);
        bool present = Loader.Present(game);
        var uses = new List<string>();
        var waits = new List<string>();
        foreach (var g in cat.Groups)
        {
            int i = m.Check(g);
            if (i >= 0 && g.Presets[i].UsesLoader) uses.Add(g.Name);
            else if (i < 0 && !present && g.Presets.Any(p => p.UsesLoader) && m.Check(g, true) is int w && w >= 0 && g.Presets[w].UsesLoader)
                waits.Add(g.Name);
        }
        return (uses, waits);
    }

    /// <summary>True when a step of the preset writes a file under mod\ (only a mod loader reads those).</summary>
    static bool InModFolder(ModPreset p) =>
        p.Steps.Any(s => OtherLoader.StepDest(s) is { } d && d.StartsWith(@"mod\", StringComparison.Ordinal));

    /// <summary>No loader runs our mods in this real game folder: the same answer as the guide, the chip and the hero line
    /// (LoaderInstall.State; another loader and an unknown winmm.dll count as none, 2.0.13).</summary>
    public static bool NoLoader(string? game) => GameLocator.IsGameDir(game) && !LoaderInstall.State(game!).Ok;

    /// <summary>The "not running" rule of the Overview chips: no loader, and the active preset (idx; idx &lt; 0 = any preset of the group)
    /// uses the script loader or writes under mod\. A preset outside mod\ stays plain.</summary>
    public static bool NotRunning(bool noLoader, ModGroup g, int idx) =>
        noLoader && (idx >= 0 ? g.Presets[idx].UsesLoader || InModFolder(g.Presets[idx]) : g.Presets.Any(InModFolder));

    /// <summary>Names of the active mods that do not run because there is no loader (tests: --loader uses, rows "notrunning").</summary>
    public static List<string> NotRunningList(ModCatalog cat, string game, string data)
    {
        var res = new List<string>();
        bool noLoader = NoLoader(game);
        var m = new ModMatcher(game, data);
        foreach (var g in cat.Groups)
        {
            int i = m.Check(g);
            if (i < 0 && m.Check(g, true) is int w && w >= 0) i = w;   // files in: same as the chip's "waits" case
            if (i == g.Vanilla || (i < 0 && !g.Presets.Any(InModFolder))) continue;
            if (i >= 0 && NotRunning(noLoader, g, i)) res.Add(g.Name);
        }
        return res;
    }

    /// <summary>Why Remove must wait (the loadout is On on disk: its plug-in needs the loader to give the player's own items
    /// back); null = it may go. Without our script files the plug-in does not run at all: then nothing waits for it.</summary>
    public static string? RemoveBlock(string game) =>
        Loadout.Read(game).On && Loader.Present(game) ? "refused: Kratos loadout is On (switch it Off and Apply first)" : null;
}

/// <summary>
/// What the loader's state is (read off the UI thread) and the check of the game files (Help). The loader's one line in Settings is
/// painted in LoaderScreens.cs, Home is HomeView.cs.
/// Speed: the loader files and the GoWR.exe version are read off the UI thread (RefreshScriptLoaderAsync, at start,
/// Refresh and after an Apply).
/// </summary>
public partial class MainWindow
{
    /// <summary>The script loader state, read off the UI thread. Mine = files this app put in (only then Remove).
    /// Sbg = our version.dll is the loader that runs the scripts (SbgLoader.cs).</summary>
    sealed record LoaderSnap(bool Present, bool Mine, string? Problem, string? ExeVersion, bool Sbg = false, LoaderState? Dll = null);
    LoaderSnap? _ldr;
    int _ldrGen;
    /// <summary>Group id -> the "loader" preset whose files are in while the loader is out (ModsView RefreshModsAsync).</summary>
    readonly Dictionary<string, int> _loaderWait = new();
    async Task RefreshScriptLoaderAsync()
    {
        var game = _settings.GamePath;
        int gen = ++_ldrGen;
        if (!GameLocator.IsGameDir(game)) { _ldr = null; _loaderState = null; _loaderProof = null; _loaderSaved = false; _loaderReading = false; UpdateScriptLoaderCard(); return; }
        LoaderSnap snap;
        try
        {
            snap = await Task.Run(() =>
            {
                string? problem;
                bool sbg = false;
                try { sbg = SbgLoader.Runs(game!); } catch (IOException) { }
                try { problem = Loader.Problem(game!); }
                catch (Exception ex) { problem = (sbg ? "Could not read the SBG loader files: " : "Could not read the mod loader files: ") + ex.Message; }
                bool present = false, mine = false;
                try { present = Loader.Present(game!); } catch (IOException) { }
                try { mine = Loader.Mine(game!).Count > 0; } catch (IOException) { }
                return new LoaderSnap(present, mine, problem, SetupCheck.ExeVersion(game!), sbg, LoaderInstall.State(game!));
            });
        }
        catch (Exception ex) { Log("Script loader check failed: " + ex.Message, "Warn"); return; }
        finally
        {
            // only the newest read may say "done"; a failed one must not leave Play grey for ever
            if (gen == _ldrGen) { _loaderReading = false; UpdatePlay(GameLocator.IsGameDir(_settings.GamePath)); }
        }
        if (gen != _ldrGen) return;   // a newer check started meanwhile
        _ldr = snap;
        _loaderState = snap.Dll;
        if (snap.Dll is { Ok: true, Card: LoaderCards.Ok } && (_loaderFail != "scripts" || snap.Present)) _loaderFail = null;   // put right some other way (the guide)
        UpdateScriptLoaderCard();
        UpdatePlay(true);
        _ = ReadLoaderProofAsync(game!);   // LoaderScreens.cs: after the state is on screen, it may take longer
    }

    /// <summary>Everything on screen that depends on the loader (texts only).</summary>
    void UpdateScriptLoaderCard()
    {
        UpdateChips();
        UpdateBanner();
    }

    IEnumerable<string> WaitingNames() =>
        _catalog?.Groups.Where(g => _loaderWait.ContainsKey(g.Id)).Select(g => g.Name) ?? Enumerable.Empty<string>();

    void OpenGameFolder_Click(object sender, RoutedEventArgs e)
    {
        var game = _settings.GamePath;
        if (!GameLocator.IsGameDir(game)) { ShowToast("Set the game folder first", "Warn"); return; }
        try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + game + "\"") { UseShellExecute = false })?.Dispose(); }
        catch (Exception ex) { ShowToast("Could not open the folder: " + ex.Message, "Bad"); }
    }

    void ChangeFolder_Click(object sender, RoutedEventArgs e) => Browse_Click(sender, e);

    // ---------- clean-state row (2.0.6): old / foreign files; checks and repairs run off the UI thread ----------

    internal CleanReport? _clean;   // the last report (the other-loader note reads it; no second scan)
    bool _cleanBusy;
    bool _repairing;   // Repair is writing: Play is off

    /// <summary>Once per new app version: check, then remember the version. No check at any other start (speed).</summary>
    async Task CleanFirstRunAsync()
    {
        var ver = AppVersionText();
        if (_settings.LastSeenVersion == ver || !GameLocator.IsGameDir(_settings.GamePath)) return;
        if (!await RunCleanCheckAsync(false)) return;   // failed or busy: ask again at the next start
        _settings.LastSeenVersion = ver;
        TrySave();
    }

    /// <summary>The answer under "Check the files"; empty = no line.</summary>
    void SayChecked(string text)
    {
        CheckAnswer.Text = text;
        CheckAnswer.Visibility = Show(text.Length > 0);
    }

    async void CleanCheck_Click(object sender, RoutedEventArgs e) => await RunCleanCheckAsync(true);

    /// <summary>true = the check ran and its report is shown.</summary>
    async Task<bool> RunCleanCheckAsync(bool byPlayer, string? after = null)
    {
        var game = _settings.GamePath;
        if (_cleanBusy || !GameLocator.IsGameDir(game)) return false;
        _cleanBusy = true;
        CleanCheck.IsEnabled = CleanRepair.IsEnabled = false;
        try
        {
            string? data = _dataRoot;
            var rep = await Task.Run(() => CleanState.Check(game!, data));
            _clean = rep;
            ShowClean(rep, after);
            UpdateBanner();
            ShowOtherLoader(_otherLoaderTxt, _kratosHookOffOk);   // its line about leftovers
            int theirs = rep.Foreign.Count(i => i.Kind == "other");   // a note: Repair never writes them
            var fine = theirs == 0 ? "Nothing to repair. All files are right."
                : $"Nothing to repair. {theirs} game file{(theirs == 1 ? " was" : "s were")} changed by another mod: not touched.";
            SayChecked(rep.IsClean ? fine : "");
            if (byPlayer && rep.IsClean) ShowToast(fine, "Ok");
            return true;
        }
        catch (Exception ex) { Log("Clean check failed: " + ex.Message, "Warn"); return false; }
        finally { _cleanBusy = false; CleanCheck.IsEnabled = CleanRepair.IsEnabled = true; }
    }

    /// <summary>Texts only: one row, hidden when clean. after = the repair log lines.</summary>
    void ShowClean(CleanReport rep, string? after)
    {
        bool show = !rep.IsClean;
        CleanBanner.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        CleanLog.Visibility = show && after != null ? Visibility.Visible : Visibility.Collapsed;
        CleanLog.Text = after ?? "";
        if (!show) return;
        var parts = new List<string>();
        if (rep.Stale.Count > 0) parts.Add($"{rep.Stale.Count} old file{(rep.Stale.Count == 1 ? "" : "s")} of this app");
        int other = rep.Foreign.Count(i => i.Fix != "none");
        if (other > 0) parts.Add($"{other} file{(other == 1 ? "" : "s")} from another tool");
        var text = "Found " + string.Join(" and ", parts) + " in the game folder." + (rep.Hints.Count > 0 ? " " + rep.Hints[0] : "");
        CleanText.Text = text;
        CleanText.ToolTip = string.Join("\n", rep.Stale.Concat(rep.Foreign).Select(i => i.Kind == "leftovers" ? i.Why : i.Path + ": " + i.Why).Concat(rep.Hints));
    }

    async void CleanRepair_Click(object sender, RoutedEventArgs e)
    {
        var game = _settings.GamePath;
        var rep = _clean;
        if (_cleanBusy || rep == null || !GameLocator.IsGameDir(game)) return;
        // files of other tools: one question first; No = only our own files
        var ask = rep.Foreign.Where(i => i.Fix == "restore").ToList();
        bool yes = false;
        if (ask.Count > 0)
        {
            var list = string.Join("\n", ask.Take(8).Select(i => "  " + i.Path)) + (ask.Count > 8 ? $"\n  and {ask.Count - 8} more" : "");
            yes = Ask("Repair", "These files were changed by another mod or tool. Put the originals back?\n\n" + list,
                      "Put them back", "Keep them", "Warn", "IcTools");
        }
        _cleanBusy = true;
        CleanCheck.IsEnabled = CleanRepair.IsEnabled = false;
        string? data = _dataRoot;
        var askedPaths = ask.Select(i => i.Path).ToHashSet();   // the Yes covers only the files the player saw
        List<string> lines;
        _repairing = true;
        UpdatePlay(true);
        try
        {
            await _io.WaitAsync();   // Repair writes: never while a preset is being written
            try { lines = await Task.Run(() => CleanState.Repair(game!, data, yes, null, askedPaths)); }
            finally { _io.Release(); }
        }
        catch (Exception ex) { Log("Repair failed: " + ex.Message, "Bad"); _cleanBusy = false; CleanCheck.IsEnabled = CleanRepair.IsEnabled = true; return; }
        finally { _repairing = false; UpdatePlay(GameLocator.IsGameDir(_settings.GamePath)); }
        _cleanBusy = false;
        CleanCheck.IsEnabled = CleanRepair.IsEnabled = true;
        foreach (var l in lines) Log("  " + l.Replace('\t', ' '));
        bool refused = lines.Count == 1 && lines[0] == CleanState.RefusedLine;
        if (lines.Any(l => !l.StartsWith("skipped", StringComparison.Ordinal) && l != CleanState.RefusedLine)) Log("Repair done", "Ok");   // the History names it
        if (refused) { Log("Repair: close the game first. Nothing was changed.", "Warn"); }
        var summary = refused ? "Close the game first. Nothing was changed."
            : string.Join("\n", lines.Take(6).Select(l => l.Replace('\t', ' '))) + (lines.Count > 6 ? $"\nand {lines.Count - 6} more (see the activity log)" : "");
        _ = RefreshScriptLoaderAsync(); _ = RefreshModsAsync();
        await RunCleanCheckAsync(false, summary.Length == 0 ? null : summary);
        if (_clean is { IsClean: true }) ShowToast(refused ? "Close the game first." : "Repair done. All files are right.", refused ? "Warn" : "Ok");
    }
}
