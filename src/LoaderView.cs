using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ModSwitcher2;

/// <summary>The loader line of the Kratos loadout card (Loader.cs): can this game run the loadout, is the loader in.
/// "Remove loader" in Settings is a row of the Apply list.</summary>
public partial class MainWindow
{
    StackPanel _loLoader = null!;   // the loader line (Loader.cs): can this game run the loadout, is the loader in
    string? _loProblem;             // Loader.Problem: why the loadout cannot run here (the switch stays off), null = it can

    /// <summary>The loader line: the player's MIO can run it (else the switch stays off and the line says why), and is it in.</summary>
    void LoCheckLoader()
    {
        string game = _settings.GamePath!;
        try { _loProblem = Loader.Problem(game); }
        catch (Exception ex) { _loProblem = "Could not read the mod loader files: " + ex.Message; }
        bool present = false;
        try { present = Loader.Present(game); } catch (System.IO.IOException) { }
        string icon, tone, text, tip;
        if (_loProblem != null)
        {
            bool sbg = false;   // our version.dll is the loader (SbgLoader.cs): its settings live in mod\sbg_loader.ini
            try { sbg = SbgLoader.Runs(game); } catch (Exception) { }
            bool mio = !sbg && GameLocator.HasModLoader(game);
            bool winmmOther = !sbg && !mio && Loader.OtherLoaderActive(game);   // another winmm.dll loader is in: never ask to install one over it
            string? ldr = sbg ? "the SBG loader" : mio ? "GoWR MIO" : winmmOther ? SbgLoader.Name(SbgLoader.OtherLoader) : null;
            icon = "IcWarn"; tone = "Bad"; text = "Loadout off: " + _loProblem;
            tip = present
                ? (ldr != null ? $"The loader is in the game, but {ldr} cannot run it now" : "The loader is in the game, but no mod loader runs it") + ": Kratos' script may not load.\n"
                  + (sbg || winmmOther ? "Fix what the line above says" : mio ? "Fix the GoWR MIO setting above" : "Install a mod loader (the SBG loader, or GoWR MIO)")
                  + ", or switch the loadout Off, Apply, and use Remove loader."
                : ldr != null ? $"The loadout cannot run with {ldr} now: fix what the line above says. Nothing was changed in your game."
                : "The loadout needs a mod loader (the SBG loader, or GoWR MIO) with Lua dump + replace on. Nothing was changed in your game.";
        }
        else if (present)
        {
            icon = "IcCheck"; tone = "Ok"; text = "Loader in place";
            tip = "Kratos' script loads the loadout plug-in (" + string.Join(", ", Loader.Files.Select(f => f.Game)) + ")";
        }
        else
        {
            icon = "IcInfo"; tone = "Dim"; text = "Loader: put in on the first Apply with On";
            tip = "Three small files of ours go into the game's mod folder; anything already there is backed up first.\n"
                  + "After that Apply: load a checkpoint (or restart the game) once.";
        }
        // the switch stays off while the game cannot run it (an On choice saved earlier can still be switched Off)
        _loSwitch.IsEnabled = _loProblem == null || _loSwitch.IsChecked == true;
        _loLoader.Children.Clear();
        _loLoader.Children.Add(IconPath(icon, tone, 0.5));
        _loLoader.Children.Add(new TextBlock { Text = text, Foreground = Brush(tone), FontSize = 12, Margin = new Thickness(5, 0, 0, 0),
                                               VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 });
        _loLoader.ToolTip = tip + "\nTurn the script loader on or off in Settings, card Mod loader.";
    }

    /// <summary>"Remove loader" (Settings): one row of the Apply list that takes out our version.dll and the script files this app put in.
    /// Only our player build, only while the loadout is Off, and never while a mod that is on (or waits to go on) needs it.</summary>
    bool StageDllRemove()
    {
        if (!GameLocator.IsGameDir(_settings.GamePath)) return false;
        string game = _settings.GamePath!;
        if (!LoaderInstall.State(game, askGame: false).Managed && _ldr is not { Mine: true }) return false;
        if (_loSaved.On || _loOnNow)
        {
            ShowToast("Loadout Off + Apply first, then visit the Valhalla shore once: your own items come back", "Warn");
            return false;
        }
        // a mod that goes off in the same list does not need it any more
        var need = _catalog?.Groups.Where(g => (_pending.TryGetValue(g.Id, out var i) || _active.TryGetValue(g.Id, out i)) && i != g.Vanilla && LoaderUse.NotRunning(true, g, i)).Select(g => g.Name).ToList() ?? new();
        if (need.Count > 0) { ShowToast($"Turn it off first: {string.Join(", ", need)}", "Warn"); return false; }
        _extra.Remove("reset");
        _extra["loaderdll"] = new ExtraEdit("overview", "IcPlug", "Mod loader", "In the game → removed. Mods do not run without it",
            "full", () => RemoveDllAsync(game), () => { _extra.Remove("loaderdll"); UpdateScriptLoaderCard(); });
        UpdatePendingUi();
        UpdateScriptLoaderCard();
        return true;
    }

    async Task<bool> RemoveDllAsync(string game)
    {
        if (_loSaved.On) { Log("SBG loader: not removed, the loadout is On (switch it Off and Apply first)", "Warn"); return false; }
        await _io.WaitAsync();
        var done = new List<string>();
        try
        {
            try { await Task.Run(() => LoaderInstall.RemoveAll(game, done)); }
            finally { foreach (var l in done) Log("  " + l); }   // also what was done before a failure
            Log("SBG loader removed: start the game again", "Ok");
            _extra.Remove("loaderdll");
            return true;
        }
        catch (Exception ex)
        {
            Log("SBG loader: remove FAILED: " + ex.Message, "Bad");
            return false;
        }
        finally
        {
            _io.Release();
            RefreshStatus();
            if (_loList != null) LoCheckLoader();
        }
    }
}
