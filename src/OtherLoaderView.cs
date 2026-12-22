using System.Windows;
using System.Windows.Controls;

namespace ModSwitcher2;

/// <summary>
/// Another mod loader on the Overview (plan 2026-11-17, batch C; design B 2026-11-18; revamp batch B 2026-11-19;
/// no card since 2026-12-22): a one-line note banner, shown only when one is found (full text in its tooltip). The scan and
/// the repair run off the UI thread, once per game folder (RefreshStatus calls it, the answer is kept), never on a click. The UI work is a
/// few texts and one button visibility. "Turn off our Kratos hook" removes only our own files (the other loader keeps every byte).
/// </summary>
public partial class MainWindow
{
    string? _otherLoaderScanned;   // the game folder already scanned (case-insensitive); null = none yet
    bool _otherLoaderBusy;
    string? _otherLoaderLine;      // the note's text for the diagnostic info; null = no other loader

    async Task RefreshOtherLoaderAsync()
    {
        var game = _settings.GamePath;
        if (!GameLocator.IsGameDir(game)) { ShowOtherLoader(null, false); _otherLoaderScanned = null; return; }
        if (_otherLoaderBusy || string.Equals(_otherLoaderScanned, game, StringComparison.OrdinalIgnoreCase)) return;   // once per folder
        _otherLoaderBusy = true;
        try
        {
            string? data = _dataRoot;
            (OtherLoaderResult, List<string>, bool) res;
            await _io.WaitAsync();   // Repair may write: never while a preset is being written
            try
            {
                res = await Task.Run(() =>
                {
                    var rep = OtherLoader.Repair(game!, data);   // reads; writes only when our hook went missing (never a file of the other loader)
                    return (OtherLoader.Check(game!, data), rep, Loader.Mine(game!).Count > 0);
                });
            }
            finally { _io.Release(); }
            var (r, repair, mine) = res;
            _otherLoaderScanned = game;
            foreach (var l in repair) Log(l, "Warn");
            ShowOtherLoader(r.Text(), r.Info != null && mine);
        }
        catch (Exception ex) { Log("Other mod loader check failed: " + ex.Message, "Warn"); }
        finally { _otherLoaderBusy = false; }
    }

    string? _otherLoaderTxt; bool _kratosHookOffOk;   // last ShowOtherLoader input (the clean check redraws the note)

    /// <summary>Texts only: the note banner (null = hidden).</summary>
    void ShowOtherLoader(string? text, bool canTurnOff)
    {
        _otherLoaderTxt = text; _kratosHookOffOk = canTurnOff;
        _otherLoaderLine = text;
        // the other loader's backup folder left without its receipt: one short line (from the clean-state report, no second scan)
        bool leftovers = text == null && _clean?.OtherLoader.Leftovers == true;
        text ??= leftovers ? "Backup files of another mod loader are still in the mod folder, but it is not installed. They were not changed." : null;
        if (leftovers) canTurnOff = false;
        OtherLoaderBanner.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        if (text == null) return;
        OtherLoaderText.Text = text;      // wraps: the whole text shows (2.0.5 test: a cut "…" hid the button name it asks for)
        OtherLoaderText.ToolTip = text;
        KratosHookOff.Visibility = canTurnOff ? Visibility.Visible : Visibility.Collapsed;
    }

    async void KratosHookOff_Click(object sender, RoutedEventArgs e) => await TurnOffKratosHookAsync();

    async Task TurnOffKratosHookAsync()
    {
        var game = _settings.GamePath;
        if (!GameLocator.IsGameDir(game)) return;
        KratosHookOff.IsEnabled = false;
        try
        {
            List<string> removed;
            await _io.WaitAsync();   // never remove while a preset is being written
            try { removed = await Task.Run(() => Loader.Remove(game!)); }
            finally { _io.Release(); }
            foreach (var l in removed) Log("  " + l);
            Log("Our Kratos hook is off. The other mod's files were not changed.", "Ok");
            _otherLoaderScanned = null;   // scan again
            await RefreshOtherLoaderAsync();
            _ = RefreshScriptLoaderAsync();
            _ = RefreshModsAsync();
        }
        catch (Exception ex) { Log("Turn off failed: " + ex.Message, "Bad"); }
        finally { KratosHookOff.IsEnabled = true; }
    }
}
