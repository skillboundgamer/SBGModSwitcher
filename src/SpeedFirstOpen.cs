using System.IO;
using System.Windows;

namespace ModSwitcher2;

/// <summary>
/// First open: a custom walk speed (hero_speed 10..20) in mod\GOWR_MIO.ini is put back to the game's own value (a ';' in
/// front, the value stays), and one dialog says what was reset. MIO's sample inis (GOWR_MIO.tweeks.ini, GOWR_MIO.full.ini)
/// have it on, so a player who copies one runs too fast. It runs once per install (AppSettings.SpeedChecked). Later, the
/// Game Tweaks tab has the same reset. The camera FOV is not touched any more (removed 2026-12-21,
/// research/own-loader/fov_remove_plan.md): MIO's fov_angle stays MIO's own setting, the app reads and writes no FOV line.
/// </summary>
public partial class MainWindow
{
    async Task FirstOpenSpeedAsync()
    {
        if (_settings.SpeedChecked || !GameLocator.IsGameDir(_settings.GamePath)) return;
        var game = _settings.GamePath!;
        // no ini yet (MIO not installed) or the game runs: not checked, so the next open tries again
        if (!File.Exists(Path.Combine(game, Tweaks.MioIni)) || _gameRunning == true) return;
        int? speedWas;
        await _io.WaitAsync();
        try
        {
            speedWas = await Task.Run(() =>
            {
                var s = Tweaks.SpeedGet(game);
                if (s != null) Tweaks.SpeedReset(game, () => GameLocator.IsGameRunningIn(game));
                return s;
            });
        }
        catch (Exception ex) { Log("Walk speed check failed (nothing more was changed): " + ex.Message, "Warn"); return; }
        finally { _io.Release(); }

        _settings.SpeedChecked = true;
        TrySave();
        if (speedWas == null) return;
        Log($"Kratos walk speed was {speedWas} in GOWR_MIO.ini: set back to the game's own (old file: GOWR_MIO.ini.sbg_original)", "Ok");
        LoadTweaksFromDisk();

        bool hasTweaks = TabTweaks.Visibility == Visibility.Visible;
        string text = FirstOpenText(speedWas.Value, hasTweaks);
        MessageBox.Show(this, text, "Kratos speed set to default", MessageBoxButton.OK, MessageBoxImage.Information);
        if (hasTweaks) TabTweaks.IsChecked = true;
    }

    /// <summary>The text of the first-open dialog: what was reset, and how to turn it back on.</summary>
    internal static string FirstOpenText(int speedWas, bool hasTweaks)
    {
        var sb = new System.Text.StringBuilder("Your GOWR_MIO.ini had a setting that changes the game (MIO's sample files do this). We set it back to the game's own:\n\n");
        sb.Append($"  - Kratos speed was {speedWas}: he ran faster than the game normally lets him.\n");
        sb.Append("\nRestart the game for it to take effect. Your old file is saved as GOWR_MIO.ini.sbg_original.\n\n");
        if (hasTweaks)
        {
            sb.Append("To turn back on:\n");
            sb.Append("  - Kratos speed: this app never makes Kratos faster. Remove the ; in front of hero_speed in mod\\GOWR_MIO.ini.\n");
            sb.Append("\nThe Game Tweaks tab opens when you press OK.");
        }
        else sb.Append("To turn back on, open mod\\GOWR_MIO.ini and remove the ; in front of the hero_speed line.");
        return sb.ToString();
    }
}
