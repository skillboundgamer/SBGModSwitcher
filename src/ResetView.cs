using System.IO;
using System.Windows;

namespace ModSwitcher2;

/// <summary>
/// "Turn everything off" on Help = the full reset (GameReset.cs): the click fills the Apply list (every mod Off, then one line for all the
/// rest), the player reads it and presses Apply. Grey while there is nothing to put back. Afterwards one calm line, and one click puts the
/// loader in again. Speed: a click and a paint set texts only, the game folder is read off the UI thread.
/// </summary>
public partial class MainWindow
{
    bool _wasReset;                 // the game was reset, and nothing of ours went in since
    readonly HashSet<string> _offNow = new();   // the mods that this Apply turned off
    GameReset.Seen? _resetSeen;     // what is there of ours besides the mods; null = not read yet

    string ShoreMark(string game) => Path.Combine(AppSettings.Dir, "loader", $"shore-{LoaderSwitch.Key(game)}");
    bool _shoreLeft;                // the mods went off with the reset, the loadout's last step is in the game

    /// <summary>Another mod's Kratos script is in the game. True = use ours, theirs is saved.</summary>
    bool AskScripts() => Ask(LoaderBoth.Title, "Use ours? Theirs is saved and comes back when you remove the loader.", "Use ours", "Leave it");

    /// <summary>The button on Help and the line below it.</summary>
    void PaintReset()
    {
        bool folder = GameLocator.IsGameDir(_settings.GamePath), running = _gameRunning == true;
        bool mods = _catalog?.Groups.Any(g => _active.TryGetValue(g.Id, out var i) && i != g.Vanilla) == true || _loSaved.On;
        bool any = folder && (mods || _resetSeen is not { Names.Count: 0 });
        HelpAllOff.IsEnabled = any && !running;
        var note = !folder ? "" : any && running ? LoaderCards.CloseGame + "." : !any ? "Your game is as it was."
            : _shoreLeft && !_loSaved.On ? "One step is left: visit the Valhalla shore once, then press this again." : "";
        HelpAllOffNote.Text = note;
        HelpAllOffNote.Visibility = Show(note.Length > 0);
    }

    async Task RestoreAllAsync()
    {
        if (!GameLocator.IsGameDir(_settings.GamePath)) { ShowToast("Set the game folder first", "Warn"); return; }
        if (_gameRunning == true) { ShowToast(LoaderCards.CloseGame, "Warn"); return; }
        var game = _settings.GamePath!;
        GameReset.Seen seen;
        await _io.WaitAsync();   // never read while a file is being written
        try { seen = await Task.Run(() => GameReset.Look(game)); }
        catch (Exception ex) { Log("Reset: could not read the game folder: " + ex.Message, "Bad"); ShowToast("Could not read the game folder: " + ex.Message, "Bad"); return; }
        finally { _io.Release(); }

        _extra.Remove("reset");        // the rows of an earlier press: the answers below count
        _extra.Remove("originals");

        // the player's own items come back only in the game, and for that the loader has to stay a little longer
        // (a loadout that is on in the game without its card can only be taken out)
        bool loadout = _loSaved.On, rest = true, anyway = loadout || seen.Loadout && _loList == null;
        if (loadout)
            rest = Ask("One step is left in the game", "Your Kratos loadout is on. Your own items come back only in the game: press Apply, visit the Valhalla shore once, "
                       + "then press \"Turn everything off\" again.\n\n\"Go on anyway\" takes everything out now. The items of the loadout then stay in your save.", "Go on anyway", "First the shore");
        if (loadout && !rest)
            try { Directory.CreateDirectory(Path.GetDirectoryName(ShoreMark(game))!); File.WriteAllText(ShoreMark(game), "1"); _shoreLeft = true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // only the reminder is missing then

        bool originals = false;
        if (rest && seen.Changed.Count > 0)
        {
            int c = seen.Changed.Count;
            var names = string.Join("\n", seen.Changed.Take(8).Select(f => "•  " + Path.GetFileName(f))) + (c > 8 ? $"\n   and {c - 8} more" : "");
            originals = Ask(c == 1 ? "1 file was changed by something else after us" : $"{c} files were changed by something else after us",
                            names + "\n\nThey are not ours, so they stay. Or put the game's original back from our copy?", "Put the original back", "Leave it");
        }

        int n = StageModsOff();
        _extra.Remove("loaderdll");
        if (rest && (n > 0 || seen.Names.Count > 0))
        {
            var back = seen.Names.Where(x => x.EndsWith("comes back", StringComparison.Ordinal)).ToList();
            var goes = seen.Names.Except(back).ToList();
            _extra["reset"] = new ExtraEdit("overview", "IcUndo", $"Everything else of {Brand.Name}",
                (goes.Count > 0 ? "Goes out: " + string.Join(", ", goes) + "." : "What the mods leave goes out.") + string.Concat(back.Select(b => " " + b + ".")),
                "full", () => ResetAsync(game, anyway), () => _extra.Remove("reset"));
        }
        if (originals)
            _extra["originals"] = new ExtraEdit("overview", "IcFile", "The game's original files", string.Join(", ", seen.Changed.Select(Path.GetFileName)) + " → original",
                "full", () => OriginalsBackAsync(game, seen.Changed), () => _extra.Remove("originals"));
        ShowRestoreList();
        if (PendingCount == 0) ShowToast("Nothing to put back: your game is as it was", "Acc");
    }

    async Task<bool> ResetAsync(string game, bool anyway)
    {
        // a mod that could not go off is still in the list: its files need what the rest would take out
        if (_catalog?.Groups.Where(g => _pending.ContainsKey(g.Id)).Select(g => g.Name).ToList() is { Count: > 0 } still)
        {
            Log($"Reset: waits, {string.Join(", ", still)} could not be turned off", "Warn");
            return false;
        }
        // its line was taken out of the list: it is still on, so the loader and the rest stay for it
        if (_catalog?.Groups.Where(g => _active.TryGetValue(g.Id, out var i) && i != g.Vanilla && !_offNow.Contains(g.Id)).Select(g => g.Name).ToList() is { Count: > 0 } on)
        {
            Log($"Reset: waits, {string.Join(", ", on)} is still on", "Warn");
            _applyNotes.Add($"Everything else stays for now: {string.Join(", ", on)} is still on. Turn it off, too, then press \"Turn everything off\" again.");
            return false;
        }
        await _io.WaitAsync();
        GameReset.Done? done = null;
        try
        {
            done = await Task.Run(() => GameReset.Run(game, anyway));
            foreach (var l in done.Lines) Log("  " + l);
            foreach (var l in done.Left) Log("  " + l, "Warn");
            _applyNotes.AddRange(done.Left);
            if (!done.Whole) { Log("Reset: a part is still there, press Apply again", "Bad"); return false; }
            Log("Game reset", "Ok");   // the History knows these words
            _extra.Remove("reset");
            if (_gameRunning != true) _restartPending.Clear();   // the next start loads a game without us
            _shoreLeft = false;
            if (File.Exists(ShoreMark(game))) File.Delete(ShoreMark(game));
            return true;
        }
        catch (Exception ex)
        {
            Log("Reset FAILED: " + ex.Message, "Bad");
            _applyNotes.Add(ex.Message);
            return false;
        }
        finally
        {
            _io.Release();
            _loaderFail = null;
            _wasReset = done is { Whole: true };
            if (_loList != null) LoadLoadoutFromDisk();
            await LoaderRereadAsync();
        }
    }

    async Task<bool> OriginalsBackAsync(string game, List<string> files)
    {
        await _io.WaitAsync();
        try
        {
            foreach (var l in await Task.Run(() => GameReset.OriginalsBack(game, files))) Log("  " + l);
            Log("Repair done", "Ok");   // the History names it "Original game files put back"
            _extra.Remove("originals");
            return true;
        }
        catch (Exception ex) { Log("Repair failed: " + ex.Message, "Bad"); return false; }
        finally { _io.Release(); _ = RefreshModsAsync(); }
    }
}
