using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace ModSwitcher2;

/// <summary>
/// The green card after an Apply: how many changes are in the game and what comes next. It goes by itself after
/// <see cref="ResultSeconds"/>; the time stands still while the player has the mouse on it. A change that failed is another card,
/// which stays until it is closed (ProblemCard.cs), and "Restart the game" stays in the line on top until it is done (TopProblem).
/// </summary>
public partial class MainWindow
{
    internal const double ResultSeconds = 15;
    double _resultFor = ResultSeconds, _resultLeft;   // the first is another only in a hidden test mode
    bool _resultRuns;
    Point _resultMouse;
    readonly Stopwatch _resultClock = new();
    readonly DispatcherTimer _resultTimer = new();

    void InitResult()
    {
        _resultTimer.Tick += (_, _) => { _resultTimer.Stop(); _resultRuns = false; if (_applied != null && !_applying) HideResult(); };
        // the mouse still lies where Apply was pressed: only a mouse that moves holds the card
        ApplyBar.MouseMove += (_, e) => ResultMouse(e.GetPosition(this));
        ApplyBar.MouseLeave += (_, _) => ResultTime(true);
        Deactivated += (_, _) => ResultTime(true);   // another window is in front: nobody holds the card
    }

    void ShowResult(int count, string reload)
    {
        _applied = (count, reload);
        _resultLeft = _resultFor;
        _resultRuns = false;
        _resultMouse = Mouse.GetPosition(this);
        ResultTime(true);
    }

    void ResultMouse(Point at)
    {
        if (_applied == null || (at - _resultMouse).Length < 2) return;
        ResultTime(false);
    }

    /// <summary>The card's time goes on, or stands still.</summary>
    void ResultTime(bool on)
    {
        if (_applied == null || on == _resultRuns) return;
        _resultRuns = on;
        _resultTimer.Stop();
        if (!on) { _resultLeft = Math.Max(_resultFor / 5, _resultLeft - _resultClock.Elapsed.TotalSeconds); return; }   // never gone at once when the mouse leaves
        _resultTimer.Interval = TimeSpan.FromSeconds(_resultLeft);
        _resultClock.Restart();
        _resultTimer.Start();
    }

    void HideResult()
    {
        _applied = null;
        ShowApplyBar(CurrentWarnings());
        UpdateModTabs();   // the room under the cards
    }

    /// <summary>The card's words. Again when the game starts or ends and when the mod loader was read: it never says "Ready to play"
    /// while mods do not load.</summary>
    void PaintResult()
    {
        if (_applied is not { } a || _applying) return;
        var loader = LoaderNow();
        bool ok = _loaderState is { Ok: true } && loader is not ({ Soft: false } or { Id: "scripts" or "scriptsout" });
        bool before = loader?.Id == "asbefore";   // after a full reset: nothing is missing, and it is not "ready to play" with mods
        ApplyResultText.Text = before ? LoaderCards.All["asbefore"].Title + "." : a.Count == 1 ? "1 change is in the game." : $"{a.Count} changes are in the game.";
        ApplyResultSub.Text = before ? "" : _gameRunning == true ? a.Reload switch
            {
                "full" => "Close the game and start it again.",
                "menu" => "In the game: go to the main menu, then Continue.",
                "checkpoint" => "In the game: load a checkpoint.",
                _ => "The game picks it up at once.",
            }
            : ok ? "Ready to play."
            : _loaderState == null ? (_loaderReading ? "Checking the mod loader…" : "")
            : loader?.Id is "scripts" or "scriptsout" ? "Home says what is missing."
            : loader?.Id == "noloader" ? "Mods need the mod loader. Add it first."
            : "Mods do not load yet. Home says what to do.";
        ApplyResultSub.Visibility = Show(ApplyResultSub.Text.Length > 0);
        // as the Play button on Home: not while the game runs, not while Repair writes, not without the loader it needs
        ApplyPlay.Visibility = Show(_gameRunning != true && !_repairing && _loaderState is { } st && st is not { Ok: false, Button: not null }
                                    && loader is not { Soft: false, Main: not null });
    }
}
