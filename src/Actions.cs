using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace ModSwitcher2;

/// <summary>Apply one preset (called from the review list in Pending.cs), the restart banner, the toast and the activity log.</summary>
public partial class MainWindow
{
    readonly List<string> _restartPending = new(); // groups changed in a way that needs a full game restart
    bool _restartSeenStop;                           // the game was closed after the change (so its next start loads it)
    readonly StringBuilder _activity = new();

    /// <summary>The matcher of one data root (a pack folder or the app's own); null = the app's data root. One per root, kept
    /// while the game folder stays the same, so its hash cache lives on.</summary>
    ModMatcher Matcher(string? root = null)
    {
        root ??= _dataRoot!;
        if (_matcherGame != _settings.GamePath) { _matchers.Clear(); _matcherGame = _settings.GamePath; }
        if (!_matchers.TryGetValue(root, out var m)) _matchers[root] = m = new ModMatcher(_settings.GamePath!, root);
        return m;
    }

    // ---------- apply ----------

    /// <summary>Applies one preset with its card busy. Returns null on failure, else whether a full restart is needed.
    /// Off leaves a file alone that a mod of another pack uses now (PackClash.cs); packGoes = Off for an update or a remove.</summary>
    async Task<bool?> ApplyAsync(ModGroup g, ModPreset p, bool packGoes = false)
    {
        _cards[g.Id].Spinner.Visibility = Visibility.Visible;
        var m = Matcher(g.Root);
        var clash = Clash();
        var applier = new ModApplier(_settings.GamePath!, g.Root, ModApplier.DefaultRecycle, m) { Group = g, TurningOff = p == g.Presets[g.Vanilla], Clash = clash };
        // for the card of a failed change (ProblemCard.cs): what was asked, and the Activity lines from here on
        int asked = g.Presets.IndexOf(p), logFrom = _activity.Length;
        bool turningOn = asked != g.Vanilla && _active.TryGetValue(g.Id, out var was) && was == g.Vanilla;
        bool cancelled = false;   // the player's own No is not a failure: no card for it
        List<string> stays = new();   // files somebody changed after us: they stay, and the player reads it
        await _io.WaitAsync();
        try
        {
            if (p == g.Presets[g.Vanilla])
            {
                (p, var left, stays) = await Task.Run(() => clash.ForOff(g, packGoes));
                foreach (var line in left) Log("  " + line);
            }
            await Ask2018Async(p, m);
            ApplyResult r;
            try
            {
                try { r = await Task.Run(() => applier.Apply(p)); }
                catch (ScriptsAskException)   // another mod's Kratos script: nothing was written; ask, never in silence
                {
                    if (!AskScripts()) { cancelled = true; throw new InvalidOperationException("The other mod's script stays, so this mod was not turned on."); }
                    applier.UseOurScripts = true;
                    r = await Task.Run(() => applier.Apply(p));
                }
            }
            catch (OtherLoaderClashException vc)   // B2: nothing was written; ask once (UI thread, after the await)
            {
                var names = string.Join("\n", vc.Files.Select(f => "  " + Path.GetFileName(f)));
                if (!Ask("Another mod changed these files", $"{names}\n\nApplying '{g.Name} -> {p.Label}' can break that mod, and its uninstall would put the old files back.",
                         "Apply anyway")) { cancelled = true; throw new InvalidOperationException("Cancelled: " + vc.Message); }
                applier.AllowOtherLoaderClash = true;
                r = await Task.Run(() => applier.Apply(p));
            }
            foreach (var line in r.Log) Log($"  {line}");
            foreach (var note in stays.Concat(r.Notes)) Log($"  {note}");
            _applyNotes.AddRange(stays.Concat(r.Notes).Where(n => !_applyNotes.Contains(n)));
            bool full = r.FullRestart || (!r.NoChange && g.Reload == "full");
            Log($"{g.Name} -> {p.Label}: " + (r.NoChange ? "no change" : full ? "done, full game restart needed" : "done, " + ReloadBadge(g.Reload).Tip), "Ok");
            if (full) AddRestartPending(g.Name);
            ClearProblem(g.Name);
            if (asked != g.Vanilla) _wasReset = false; else _offNow.Add(g.Id);
            return full;
        }
        catch (Exception ex)
        {
            Log($"{g.Name} -> {p.Label}: FAILED: {ex.Message}", "Bad");
            ShowToast($"{g.Name}: {ex.Message}", "Bad");
            // an update or a remove of a pack says it in its own panel: a card with "Try again" would only turn the mod off
            if (!cancelled && !packGoes)
                ShowProblem(g.Name, turningOn, ex, _activity.ToString(logFrom, _activity.Length - logFrom).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.TrimEnd('\r')).ToList(), () => TryAgainAsync(g.Id, asked));
            return null;
        }
        finally
        {
            // read the card's state back while still holding the lock, so a queued apply cannot write under it
            // and the cards of the mods that share a file with it: one of them may have lost it, or got its place back
            var written = p;
            List<(ModGroup x, PackClash.State)> states = new();
            try
            {
                states = await Task.Run(() =>
                {
                    clash.Forget(written);
                    return clash.Sharers(g).Prepend(g).Select(x => (x, clash.Read(x))).ToList();
                });
            }
            catch (Exception ex) { Log("  could not read what is on now: " + ex.Message, "Warn"); }
            finally { _io.Release(); }   // whatever happens: a lock that stays shut would stop every later Apply
            foreach (var (x, st) in states) ShowState(x, st);
            UpdateActiveChips();
            _ = RefreshSetupAsync();
        }
    }

    /// <summary>The problem card's "Try again": the failed change waits for Apply again, then the list is written as the
    /// Apply button does. When the line was dropped, or another pick of the mod waits, it is put back with the rules of a
    /// click on the card. When that also changes another line (a mod that uses the same files goes Off), nothing is
    /// written: the list opens, and the player reads it before Apply.</summary>
    async Task TryAgainAsync(string id, int asked)
    {
        if (PacksAreBusy() || !_cards.TryGetValue(id, out var card)) return;
        if (!_pending.TryGetValue(id, out var waits) || waits != asked)
        {
            if (_active.TryGetValue(id, out var now) && now == asked) { ClearProblem(card.Group.Name); return; }   // it is in the game already
            string OtherLines() => string.Join("|", _pending.Where(x => x.Key != id).OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value}")) + "+" + _extra.Count;
            var before = OtherLines();
            StageEdit(card, asked);
            if (!_pending.TryGetValue(id, out waits) || waits != asked) return;   // not possible now (the card of the mod says why)
            if (OtherLines() != before)
            {
                ShowProblemDetails(false);   // a short card: the list below it is what to read now
                _listOpen = true;
                ShowApplyBar(CurrentWarnings());
                ShowToast("This also changes another mod. Look at the list, then press Apply.", "Warn");
                return;
            }
        }
        await ApplyNowAsync();
    }

    // ---------- restart banner ----------

    void AddRestartPending(string groupName)
    {
        if (!_restartPending.Contains(groupName)) _restartPending.Add(groupName);
        _restartSeenStop = _gameRunning != true; // game closed now: its next start loads the change
        UpdateBanner();
    }

    /// <summary>Called on every game start / stop seen by the watcher.</summary>
    void RestartWatch(bool running)
    {
        if (_restartPending.Count == 0) return;
        if (!running) _restartSeenStop = true;
        else if (_restartSeenStop) { Log("game restarted: pending changes are now loaded"); _restartPending.Clear(); }
    }

    // ---------- toast + activity ----------

    System.Windows.Threading.DispatcherTimer? _toastTimer;

    void ShowToast(string text, string tone)
    {
#if SBG_DEV
        PlayerCheckToasts?.Add(text);   // --player-check collects every toast (PlayerCheck.cs)
#endif
        ToastText.Text = text;
        ToastText.Foreground = Brush(tone);
        ToastIcon.Stroke = Brush(tone);
        ToastIcon.Data = (Geometry)FindResource(tone == "Bad" ? "IcWarn" : tone == "Ok" ? "IcCheck" : "IcInfo");
        Toast.Background = Brush("Popup");
        Toast.BorderBrush = Brush(tone);
        Toast.Visibility = Visibility.Visible;
        Motion.Fade(Toast, 1, 1, 0);   // also ends a fade of the last message
        if (_toastTimer == null)
        {
            _toastTimer = new System.Windows.Threading.DispatcherTimer();
            _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Motion.Fade(Toast, 1, 0, 500, () => { Toast.Visibility = Visibility.Collapsed; Toast.Opacity = 1; }); };
        }
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(tone == "Bad" ? 7 : 4);
        _toastTimer.Start();
    }

    void Log(string text, string tone = "Dim")
    {
        // the same in every Windows language (some write 18.05.00): the History and the report read these times again
        var now = DateTime.Now;
        var line = now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + text;
        _activity.AppendLine(line);
        ActivityText.Text = _activity.ToString().TrimEnd();
        ActivityScroll.ScrollToEnd();
        ActivityLast.Text = text.Trim();
        ActivityDot.Fill = Brush(tone);
        try
        {
            Directory.CreateDirectory(AppSettings.Dir);
            File.AppendAllText(Path.Combine(AppSettings.Dir, "activity.log"), now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + line + Environment.NewLine);
        }
        catch (Exception) { /* the on-screen log still has it */ }
        HistoryChanged();
    }

    bool _historyDue;

    /// <summary>A new log line while the Help page is open: the History reads the log again, once for many lines.</summary>
    void HistoryChanged()
    {
        if (_historyDue || !ViewHelp.IsVisible) return;
        _historyDue = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => { _historyDue = false; _ = RefreshHistoryAsync(); });
    }

    void ActivityToggle_Click(object sender, RoutedEventArgs e)
    {
        bool open = ActivityList.Visibility != Visibility.Visible;
        ActivityList.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ActivityArrow.Text = open ? "Hide ▴" : "Details ▾";
        if (open) ActivityScroll.ScrollToEnd();
    }

    /// <summary>Help's "Report a problem": opens the report panel (HelpView.cs), where the text is read before it is copied.</summary>
    void ReportProblem_Click(object sender, RoutedEventArgs e) => OpenReport();

    /// <summary>The whole Activity log of this run, cleaned as the report is (no folders, no names).</summary>
    async void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string text = _activity.ToString(), user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), name = Environment.UserName;
            var (game, settings) = (_settings.GamePath, _settings);
            var clean = text.Length == 0 ? "(empty)" : await Task.Run(() => ReportV2.CleanText(text, game, user, name, settings));
            Clipboard.SetText(clean);
            ShowToast("Activity log copied", "Acc");
        }
        catch (Exception ex) { ShowToast("Could not copy: " + ex.Message, "Bad"); }
    }
}
