using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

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
        var applier = new ModApplier(_settings.GamePath!, g.Root, ModApplier.DefaultRecycle, m);
        await _io.WaitAsync();
        try
        {
            if (p == g.Presets[g.Vanilla])
            {
                (p, var left) = await Task.Run(() => clash.ForOff(g, packGoes));
                foreach (var line in left) Log("  " + line);
            }
            await Ask2018Async(p, m);
            ApplyResult r;
            try { r = await Task.Run(() => applier.Apply(p)); }
            catch (OtherLoaderClashException vc)   // B2: nothing was written; ask once (UI thread, after the await)
            {
                var names = string.Join("\n", vc.Files.Select(f => "  " + Path.GetFileName(f)));
                var ask = MessageBox.Show($"Another mod also changed these files:\n{names}\n\nApplying '{g.Name} -> {p.Label}' can break that mod, and its uninstall would put the old files back.\n\nApply anyway?",
                    "File clash", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (ask != MessageBoxResult.Yes) throw new InvalidOperationException("Cancelled: " + vc.Message);
                applier.AllowOtherLoaderClash = true;
                r = await Task.Run(() => applier.Apply(p));
            }
            foreach (var line in r.Log) Log($"  {line}");
            foreach (var note in r.Notes) Log($"  {note}");
            _applyNotes.AddRange(r.Notes);
            bool full = r.FullRestart || (!r.NoChange && g.Reload == "full");
            Log($"{g.Name} -> {p.Label}: " + (r.NoChange ? "no change" : full ? "done, full game restart needed" : "done, " + ReloadBadge(g.Reload).Tip), "Ok");
            if (full) AddRestartPending(g.Name);
            return full;
        }
        catch (Exception ex)
        {
            Log($"{g.Name} -> {p.Label}: FAILED: {ex.Message}", "Bad");
            ShowToast($"{g.Name}: {ex.Message}", "Bad");
            return null;
        }
        finally
        {
            // read the card's state back while still holding the lock, so a queued apply cannot write under it
            // and the cards of the mods that share a file with it: one of them may have lost it, or got its place back
            var written = p;
            var states = await Task.Run(() =>
            {
                clash.Forget(written);
                return clash.Sharers(g).Prepend(g).Select(x => (x, clash.Read(x))).ToList();
            });
            _io.Release();
            foreach (var (x, st) in states) ShowState(x, st);
            UpdateActiveChips();
            _ = RefreshSetupAsync();
        }
    }

    /// <summary>The old PowerShell Switcher writes the same files; it is spotted by its window title.</summary>
    static bool OldSwitcherOpen()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName("powershell"))
                using (p) if (p.MainWindowTitle.StartsWith("GoWR Mod Switcher")) return true;
        }
        catch (Exception) { }
        return false;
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

    void ShowToast(string text, string tone)
    {
#if SBG_DEV
        PlayerCheckToasts?.Add(text);   // --player-check collects every toast (PlayerCheck.cs)
#endif
        ToastText.Text = text;
        ToastText.Foreground = Brush(tone);
        ToastIcon.Stroke = Brush(tone);
        ToastIcon.Data = (Geometry)FindResource(tone == "Bad" ? "IcWarn" : tone == "Ok" ? "IcCheck" : "IcInfo");
        Toast.Background = Brush(tone + "Bg");
        Toast.BorderBrush = Brush(tone);
        Toast.Visibility = Visibility.Visible;
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(tone == "Bad" ? 7 : 4))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(tone == "Bad" ? 7.6 : 4.6))));
        Toast.BeginAnimation(OpacityProperty, fade);
    }

    void Log(string text, string tone = "Dim")
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {text}";
        _activity.AppendLine(line);
        ActivityText.Text = _activity.ToString().TrimEnd();
        ActivityScroll.ScrollToEnd();
        ActivityLast.Text = text.Trim();
        ActivityDot.Fill = Brush(tone);
        try
        {
            Directory.CreateDirectory(AppSettings.Dir);
            File.AppendAllText(Path.Combine(AppSettings.Dir, "activity.log"), $"{DateTime.Now:yyyy-MM-dd} {line}{Environment.NewLine}");
        }
        catch (Exception) { /* the on-screen log still has it */ }
    }

    void ActivityToggle_Click(object sender, RoutedEventArgs e)
    {
        bool open = ActivityList.Visibility != Visibility.Visible;
        ActivityList.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ActivityArrow.Text = open ? "Activity ▾" : "Activity ▴";
        if (open) ActivityScroll.ScrollToEnd();
    }

    /// <summary>Report a problem (2026-11-13): builds the report off the UI thread, copies it, opens the Discord invite.</summary>
    async void ReportProblem_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string ver = _edition != null && !_packMode ? _edition.Version : AppVersionText();
            string activity = _activity.ToString(), game = _settings.GamePath ?? "";
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), name = Environment.UserName;
            var settings = _settings;
            // v2 (2.0.5 B2): versions, loader state, owner map, crash section; undo = the ReportText.Build line below
            var text = await Task.Run(() => ReportV2.Build(new ReportV2.Input(ver, activity, game, DataRoot.Find(), user, name, settings)));
            // var text = await Task.Run(() => ReportText.Build(ver, activity, ReportText.ReadMioTail(game), game, user, name));
            Clipboard.SetText(text);
            ShowToast(ReportText.Hint, "Acc");
            Log(ReportText.Hint);
            Process.Start(new ProcessStartInfo(Edition.SafeUrl(ReportText.DiscordInvite)) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) { ShowToast("Could not make the report: " + ex.Message, "Bad"); }
    }

    // the old Copy-log button (whole activity log, no scrub); kept as a second button, undo = remove Report a problem
    void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(_activity.Length == 0 ? "(empty)" : _activity.ToString()); ShowToast("Activity log copied", "Acc"); }
        catch (Exception ex) { ShowToast("Could not copy: " + ex.Message, "Bad"); }
    }
}
