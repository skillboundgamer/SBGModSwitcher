using System.Windows;
using System.Windows.Controls;

namespace ModSwitcher2;

/// <summary>
/// VOTG on the Overview (plan 2026-11-17, batch C; design B 2026-11-18; revamp batch B 2026-11-19): the VOTG status card
/// (version, or "Not installed") and a one-line note banner (full text in its tooltip). The scan and the repair run off
/// the UI thread, once per game folder (RefreshStatus calls it, the answer is kept), never on a click. The UI work is a
/// few texts and one button visibility. "Turn off our Kratos hook" removes only our own files (VOTG keeps every byte).
/// </summary>
public partial class MainWindow
{
    string? _otherLoaderScanned;   // the game folder already scanned (case-insensitive); null = none yet
    bool _otherLoaderBusy;
    string? _otherLoaderLine;      // "VOTG mod 2.0.0 found ..." for the diagnostic info; null = no VOTG

    async Task RefreshOtherLoaderAsync()
    {
        var game = _settings.GamePath;
        if (!GameLocator.IsGameDir(game)) { ShowOtherLoader(null, null, false); _otherLoaderScanned = null; return; }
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
                    var rep = OtherLoader.Repair(game!, data);   // reads; writes only when our hook went missing (never a VOTG file)
                    return (OtherLoader.Check(game!, data), rep, Loader.Mine(game!).Count > 0);
                });
            }
            finally { _io.Release(); }
            var (r, repair, mine) = res;
            _otherLoaderScanned = game;
            foreach (var l in repair) Log(l, "Warn");
            ShowOtherLoader(r, r.Text(), r.Info != null && mine);
        }
        catch (Exception ex) { Log("VOTG check failed: " + ex.Message, "Warn"); }
        finally { _otherLoaderBusy = false; }
    }

    /// <summary>Texts only: the status card and the note banner (short first sentence; the whole text in the tooltip).</summary>
    OtherLoaderResult? _otherLoaderRes; string? _otherLoaderTxt; bool _kratosHookOffOk;   // last ShowOtherLoader input (the clean check redraws the row)

    void ShowOtherLoader(OtherLoaderResult? r, string? text, bool canTurnOff)
    {
        _otherLoaderRes = r; _otherLoaderTxt = text; _kratosHookOffOk = canTurnOff;
        _otherLoaderLine = text;
        // VOTG backup folder left without its receipt: one short line (from the clean-state report, no second scan)
        bool leftovers = text == null && _clean?.OtherLoader.Leftovers == true;
        if (leftovers)
        {
            var left = "VOTG backup files are still in the mod folder, but VOTG is not installed. They were not changed.";
            OtherLoaderBanner.Visibility = Visibility.Visible;
            OtherLoaderText.Text = left; OtherLoaderText.ToolTip = left;
            KratosHookOff.Visibility = Visibility.Collapsed;
        }
        bool found = r?.Found == true;
        OtherLoaderValue.Text = r == null ? "—" : !found ? "Not installed"
            : (r.Info?.ModVersion is { Length: > 0 } v ? "Mod v" + v : "Found") + (r.Clash.Count > 0 ? " · clash" : " · beside ours");
        OtherLoaderStatCard.ToolTip = text ?? "VOTG mod loader: not found in this game folder";
        OvTone(OtherLoaderIco, OtherLoaderIcon, !found ? "ThAccent" : r!.Clash.Count > 0 || r.Info is { Tested: false } ? "ThWarn" : "ThOk");
        if (text == null) { if (!leftovers) OtherLoaderBanner.Visibility = Visibility.Collapsed; return; }
        OtherLoaderBanner.Visibility = Visibility.Visible;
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
            Log("Our Kratos hook is off. VOTG was not changed.", "Ok");
            _otherLoaderScanned = null;   // scan again
            await RefreshOtherLoaderAsync();
            _ = RefreshScriptLoaderAsync();
            _ = RefreshModsAsync();
        }
        catch (Exception ex) { Log("Turn off failed: " + ex.Message, "Bad"); }
        finally { KratosHookOff.IsEnabled = true; }
    }
}
