using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace ModSwitcher2;

/// <summary>
/// Edit first, apply on purpose: a click on a preset only marks an edit. The Apply bar (every tab) holds one line per
/// edit, each with its reload sign and an x that drops it; "Apply" writes the game files at once. The list opens by
/// itself when a line has something to say (one mod takes another's files, the game must be closed).
/// The Kratos loadout joins the same list as one line while it has unsaved picks.
/// </summary>
public partial class MainWindow
{
    readonly Dictionary<string, int> _pending = new(); // group id -> preset index the player picked, not applied yet

    /// <summary>An edit that is not a preset (the Game Tweaks): its row text, how to write it, how to undo it on screen.</summary>
    sealed record ExtraEdit(string Tab, string Icon, string Name, string Change, string Reload, Func<Task<bool>> Write, Action Revert);
    readonly Dictionary<string, ExtraEdit> _extra = new();

    bool _applying;                        // Apply is writing: the window is locked and the bar says which mod
    bool _listOpen;                        // the player opened the list
    (int Count, string Reload)? _applied;  // the result line: stays until it is closed or a new edit waits

    int PendingCount => _pending.Count + _extra.Count + (LoadoutEdited ? 1 : 0);
    // Picks changed while the loadout stays Off are kept on the page (LoDirty still protects them) but are nothing to
    // apply: they count once it is switched On. An old plug-in copy in the game is one row too.
    bool LoadoutEdited => _loList != null && ((LoDirty && (_loOnNow || _loSaved.On)) || LoCodeStale);

    // ---------- edits ----------

    /// <param name="restore">the app puts an earlier pick back after an update: it waits in the list even while the loader
    /// blocks (Apply says why), so it is not lost.</param>
    void StageEdit(Card c, int index, bool restore = false)
    {
        var g = c.Group;
        if (g.Presets[index].Disabled) return;
        bool isOnDisk = _active.TryGetValue(g.Id, out var cur) && cur == index;
        if (!restore && !isOnDisk && LoaderHoldsPick(g, index)) return;   // the loader blocks: the card says why (LoaderScreens.cs)
        // a King's Grave preset and the Lab figures write the same script: the newer edit wins
        if (g.Id == "kings" && _extra.TryGetValue("figures", out var fig)) fig.Revert();
        // the app turned it off and the player picks Off too: it stays Off, and it is his own line now
        if (_turnedOff.Remove(g.Id) && _pending.TryGetValue(g.Id, out var mine) && mine == index) { RenderCard(c); UpdatePendingUi(); return; }
        if (isOnDisk || (_pending.TryGetValue(g.Id, out var p) && p == index)) _pending.Remove(g.Id); // back to what the disk has
        else _pending[g.Id] = index;
        RenderCard(c);
        if (_pending.ContainsKey(g.Id) && index != g.Vanilla) TurnOffClashing(g, g.Presets[index]);
        UpdatePendingUi();
    }

    /// <summary>Lines in the list that the app added: the mod turned off -> the mod whose turning on did it,
    /// and the edit that waited for the turned off mod before (null = none).</summary>
    readonly Dictionary<string, (ModGroup By, int? Before)> _turnedOff = new();

    /// <summary>Two mods of different packs that use the same game files cannot both be on: the other one goes Off
    /// in the same list, where the player sees it and can drop both (PackClash.Takes).</summary>
    void TurnOffClashing(ModGroup on, ModPreset picked)
    {
        if (_catalog == null || on.PackId.Length == 0) return;
        foreach (var h in _catalog.Groups)
        {
            if (h.PackId.Length == 0 || h.PackId == on.PackId) continue;
            int? before = _pending.TryGetValue(h.Id, out var p) ? p : null;
            int now = before ?? (_active.TryGetValue(h.Id, out var a) ? a : -1);
            if (now < 0 || now == h.Vanilla || PackClash.Takes(picked, h.Presets[now]).Count == 0) continue;
            // only waiting to go on: the edit is just dropped; on in the game: it goes Off first
            if (_active.TryGetValue(h.Id, out var disk) && disk == h.Vanilla) _pending.Remove(h.Id);
            else _pending[h.Id] = h.Vanilla;
            _turnedOff[h.Id] = (on, before);
            if (_cards.TryGetValue(h.Id, out var card)) RenderCard(card);
        }
    }

    /// <summary>The line that turned another mod off was dropped, or its pick no longer uses the same files: the other one is
    /// as it was. Unless a third waiting mod uses them too: then it stays Off because of that one.</summary>
    void UndoClashOffs()
    {
        foreach (var (id, t) in _turnedOff.ToList())
        {
            if (!_turnedOff.ContainsKey(id)) continue;
            var h = _catalog?.Groups.FirstOrDefault(x => x.Id == id);
            int now = t.Before ?? (_active.TryGetValue(id, out var a) ? a : -1);
            bool on = h != null && now >= 0 && now != h.Vanilla;
            if (on && Clashes(t.By, h!.Presets[now])) continue;
            _turnedOff.Remove(id);
            if (h == null) continue;
            if (on && _catalog!.Groups.FirstOrDefault(o => o.PackId.Length > 0 && o.PackId != h.PackId && Clashes(o, h.Presets[now])) is { } other)
                _turnedOff[id] = (other, t.Before);
            else if (t.Before is { } b) _pending[id] = b;
            else _pending.Remove(id);
            if (_cards.TryGetValue(id, out var card)) RenderCard(card);
            // it waits to go on again: what uses the same files goes Off, as when it was picked
            if (!_turnedOff.ContainsKey(id) && t.Before is { } again && again != h.Vanilla) TurnOffClashing(h, h.Presets[again]);
        }
    }

    /// <summary>The mod waits to go on with a pick that uses files of <paramref name="mine"/>.</summary>
    bool Clashes(ModGroup other, ModPreset mine) =>
        _pending.TryGetValue(other.Id, out var p) && p != other.Vanilla && PackClash.Takes(other.Presets[p], mine).Count > 0;

    void UpdatePendingUi()
    {
        UndoClashOffs();
        if (PendingCount > 0) _applied = null; else _listOpen = false;
        var warnings = CurrentWarnings();
        ShowApplyBar(warnings);
        bool Tab(string t) => _catalog?.Groups.Any(g => g.Tab == t && _pending.ContainsKey(g.Id)) == true;
        DotBoss.Visibility = Show(Tab("boss"));
        DotCompanions.Visibility = Show(Tab("companions"));
        DotValhalla.Visibility = Show(Tab("valhalla") || LoadoutEdited || _extra.Values.Any(x => x.Tab == "valhalla"));
        DotTweaks.Visibility = Show(Tab("tweaks") || _extra.Values.Any(x => x.Tab == "tweaks"));
        ShowRuleWarnings(warnings);
        UpdateModTabs();      // ModCard.cs
        RefreshSheet(null);   // ModSheet.cs: an open "More" shows the same warnings
    }

    void DiscardAll_Click(object sender, RoutedEventArgs e)
    {
        _pending.Clear();
        _turnedOff.Clear();
        foreach (var c in _cards.Values) RenderCard(c);
        if (LoadoutEdited) LoDropEdits();
        foreach (var x in _extra.Values.ToList()) x.Revert();
        UpdatePendingUi();
        TurnPageChanged();
        ShowToast("Edits discarded: nothing was changed", "Acc");
    }

    // ---------- Restore all: fills the list, the player looks at it and applies ----------

    async void RestoreAll_Click(object sender, RoutedEventArgs e)
    {
        if (_catalog == null || _restoring || PacksAreBusy()) return;
        _restoring = true;
        try { await RestoreAllAsync(); } finally { _restoring = false; }
    }
    bool _restoring;   // a double click while the ini check runs counts once

    /// <summary>Mods are being added or removed, or Apply writes: nothing else may change the list or the game then
    /// (Ctrl+S, the search and the problem card stay reachable while the add page works).</summary>
    bool PacksAreBusy()
    {
        if (!_packBusy && !_applying) return false;
        if (_packBusy) ShowToast("Wait until the mods are added or removed, then try again", "Warn");
        return true;
    }

    async Task RestoreAllAsync()
    {
        int n = 0;
        foreach (var g in _catalog.Groups)
            if (_active.TryGetValue(g.Id, out var i) && i != g.Vanilla) { _pending[g.Id] = g.Vanilla; n++; }
        // memory slots back to their original size too (the old app's Restore EVERYTHING did this)
        foreach (var s in Lab.Slots)
            if (_slotSize.TryGetValue(s.Wad, out var sz) && sz.Now != sz.Orig) { _slotTarget[s.Wad] = sz.Orig; SlotEdited(s); n++; }
        if (_extra.TryGetValue("figures", out var figEdit)) figEdit.Revert(); // King's Grave goes to Vanilla instead
        // our loader (its row takes the loader files out too), else only the loader files this app put in; both only while the loadout is Off
        if (StageDllRemove(quiet: true) || (_loList != null && StageLoaderRemove(quiet: true))) n++;
        if (await StageIniRestoreAsync()) n++;                                         // the player's first GOWR_MIO.ini (Setup card Fix it)
        _turnedOff.Clear();   // every Off in the list is now the player's own
        foreach (var c in _cards.Values) RenderCard(c);
        _listOpen = true;
        UpdatePendingUi();
        if (n == 0 && PendingCount == 0) ShowToast("Nothing to restore: the game is vanilla", "Acc");
    }

    // ---------- the Apply bar ----------

    /// <summary>One line of the list: exactly one thing Apply will write. Drop = leave it out.</summary>
    sealed record PendingLine(string Key, string Icon, string Name, string Change, string Reload, IList<string> Marks, Action Drop);

    /// <summary>The lines on screen, by key. A click changes, adds or removes its own line only.</summary>
    readonly Dictionary<string, (FrameworkElement View, string Text)> _lineViews = new();

    List<PendingLine> PendingLines(Dictionary<string, List<string>> warnings)
    {
        var lines = new List<PendingLine>();
        if (_catalog != null)
            foreach (var g in _catalog.Groups)
            {
                if (!_pending.TryGetValue(g.Id, out var to)) continue;
                int from = _active.TryGetValue(g.Id, out var a) ? a : -1;
                var gid = g.Id;
                var marks = RowMarks(warnings, gid, g.Presets[to], g.Reload, g.Root);
                if (_turnedOff.TryGetValue(gid, out var why)) marks.Insert(0, $"Off because {why.By.Name} uses the same game files");
                lines.Add(new("mod:" + gid, g.Icon, g.Name, $"{(from < 0 ? "Custom" : g.Presets[from].Label)}  →  {g.Presets[to].Label}", g.Reload,
                    marks,
                    () => { _pending.Remove(gid); _turnedOff.Remove(gid); if (_cards.TryGetValue(gid, out var card)) RenderCard(card); }));
            }
        foreach (var (key, x) in _extra)
        {
            var id = key;
            lines.Add(new("x:" + id, x.Icon, x.Name, x.Change, x.Reload, RowMarks(warnings, id, null, x.Reload),
                () => { if (_extra.TryGetValue(id, out var now)) now.Revert(); }));
        }
        if (LoadoutEdited)
            lines.Add(new("loadout", "IcShield", "Kratos loadout",
                $"{(_loSaved.On ? "On" : "Off")} → {(_loOnNow ? "On" : "Off")} · glyphs {_loSaved.Glyphs.Count} → {_loGlyphs.Count} · "
                + $"stat {_loSaved.Stats.Count} → {_loStats.Count} · slots {_loSaved.Slots.Count} → {_loSlots.Count}"
                + (_loSaved.Burdens.Count > 0 || _loBurdens.Count > 0 ? $" · burden {_loSaved.Burdens.Count} → {_loBurdens.Count}" : "")
                + (LoBreachingOn != _loSaved.Breaching ? $" · breaching {(_loSaved.Breaching ? "on" : "off")} → {(LoBreachingOn ? "on" : "off")}" : "")
                + (LoCodeStale ? $" · plug-in v{_loCode!.Game} → v{_loCode.App}" : ""), "hot", Array.Empty<string>(), LoDropEdits));
        return lines;
    }

    /// <summary>The bar is one of: the waiting edits, "writing", the result line, or gone.</summary>
    void ShowApplyBar(Dictionary<string, List<string>> warnings)
    {
        if (_applying) { ApplyBar.Visibility = Visibility.Visible; return; }   // Writing() owns it until the end
        int n = PendingCount;
        var lines = n > 0 ? PendingLines(warnings) : new List<PendingLine>();
        ShowPendingLines(lines);
        bool waiting = n > 0, done = !waiting && _applied != null;
        bool open = waiting && (_listOpen || lines.Any(l => l.Marks.Count > 0));
        ApplyFoot.Visibility = Show(waiting);
        ApplyBusy.Visibility = Visibility.Collapsed;
        ApplyDone.Visibility = Show(done);
        ApplyListBox.Visibility = Show(open);
        if (waiting)
        {
            ApplyBarText.Text = n == 1 ? "1 change" : $"{n} changes";
            bool close = lines.Any(l => l.Marks.Any(m => m.StartsWith(CloseFirst, StringComparison.Ordinal)));
            bool full = lines.Any(l => l.Reload == "full");
            ApplySub.Text = close ? CloseFirst
                : full ? "Needs a game restart" + (open ? "" : " · Show")
                : open ? "Nothing is written before Apply" : "Show";
            if (open) ApplyScroll.MaxHeight = Math.Clamp(Root.ActualHeight * .4, 120, 300);
        }
        if (done)
        {
            var (count, reload) = _applied!.Value;
            ApplyResultText.Text = count == 1 ? "1 change is in the game." : $"{count} changes are in the game.";
            ApplyResultSub.Text = _gameRunning != true ? "Ready to play." : reload switch
            {
                "full" => "Close the game and start it again.",
                "menu" => "In the game: go to the main menu, then Continue.",
                "checkpoint" => "In the game: load a checkpoint.",
                _ => "The game picks it up at once.",
            };
            // as the Play button on Home: not while the game runs, not while Repair writes, not without the loader it needs
            ApplyPlay.Visibility = Show(_gameRunning != true && !_repairing && _loaderState is not { Ok: false, Button: not null });
        }
        ApplyBar.BorderBrush = Brush(waiting ? "Warn" : "Line");
        ApplyBar.Visibility = Show(waiting || done);
    }

    void ShowPendingLines(List<PendingLine> lines)
    {
        foreach (var key in _lineViews.Keys.Where(k => lines.All(l => l.Key != k)).ToList())
        {
            ApplyList.Children.Remove(_lineViews[key].View);
            _lineViews.Remove(key);
        }
        for (int i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            var text = string.Join("\n", l.Marks.Prepend(l.Reload).Prepend(l.Change).Prepend(l.Name));
            if (!_lineViews.TryGetValue(l.Key, out var v) || v.Text != text)
            {
                if (v.View != null) ApplyList.Children.Remove(v.View);
                _lineViews[l.Key] = v = (LineView(l), text);
            }
            if (i < ApplyList.Children.Count && ApplyList.Children[i] == v.View) continue;
            ApplyList.Children.Remove(v.View);
            ApplyList.Children.Insert(i, v.View);
        }
    }

    FrameworkElement LineView(PendingLine l)
    {
        var row = new DockPanel { Margin = new Thickness(14, 8, 10, 8) };
        var drop = new Button
        {
            Style = (Style)FindResource("Btn"), Padding = new Thickness(9), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Leave this out (nothing is written)",
            Content = new Path { Data = Geometry.Parse("M0 0l8 8M8 0L0 8"), Stroke = Brush("Dim"), StrokeThickness = 1.4 },
        };
        AutomationProperties.SetAutomationId(drop, "apply.drop." + l.Key);
        AutomationProperties.SetName(drop, "Leave out " + l.Name);
        drop.Click += (_, _) => DropLine(l);
        DockPanel.SetDock(drop, Dock.Right);
        row.Children.Add(drop);

        var (icon, tone, tip) = ReloadBadge(l.Reload);
        var word = l.Reload switch { "hot" => "At once", "checkpoint" => "Checkpoint", "full" => "Restart", _ => "Main menu" };
        var sign = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Background = Brushes.Transparent, ToolTip = tip };
        sign.Children.Add(IconPath(icon, tone, 0.6));
        sign.Children.Add(new TextBlock { Text = word, Foreground = Brush("Dim"), FontSize = 12, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(sign, Dock.Right);
        row.Children.Add(sign);

        row.Children.Add(new Border { Style = (Style)FindResource("IcoBox"), Width = 34, Height = 34, VerticalAlignment = VerticalAlignment.Center, Child = IconPath(l.Icon, "Acc", 0.8) });
        var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = l.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock { Text = l.Change, Foreground = Brush("Dim"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        foreach (var m in l.Marks)
            text.Children.Add(new TextBlock { Text = "⚠ " + m, Foreground = Brush("Warn"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        row.Children.Add(text);
        return new Border { Child = row, BorderBrush = Brush("Line"), BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    void DropLine(PendingLine l)
    {
        l.Drop();
        UpdatePendingUi();
        TurnPageChanged();
        if (PendingCount == 0) ShowToast("No edits left: nothing was changed", "Acc");
    }

    void ApplyListToggle_Click(object sender, RoutedEventArgs e)
    {
        _listOpen = !_listOpen;
        ShowApplyBar(CurrentWarnings());
    }

    void ApplyResultClose_Click(object sender, RoutedEventArgs e)
    {
        _applied = null;
        ShowApplyBar(CurrentWarnings());
        UpdateModTabs();   // the room under the cards
    }

    void ApplyPlay_Click(object sender, RoutedEventArgs e) => PlayGame();

    // ---------- apply ----------

    async void ApplyGo_Click(object sender, RoutedEventArgs e) => await ApplyNowAsync();

    async Task ApplyNowAsync()
    {
        if (PendingCount == 0 || PacksAreBusy()) return;
        // Apply exactly what the list shows, with the window locked until it is done: an edit made while
        // writing could otherwise be written without ever being seen.
        var reviewed = new Dictionary<string, int>(_pending);
        var extras = _extra.Values.ToList();
        bool loadout = LoadoutEdited;
        CloseSheet();
        _applying = true;
        MainArea.IsEnabled = Rail.IsEnabled = false;
        ApplyFoot.Visibility = ApplyDone.Visibility = ApplyListBox.Visibility = Visibility.Collapsed;
        ApplyBusy.Visibility = Visibility.Visible;
        try { await ApplyPendingAsync(reviewed, extras, loadout); }
        finally
        {
            _applying = false;
            MainArea.IsEnabled = Rail.IsEnabled = true;
            _startFile.Clear();
            UpdatePendingUi();
        }
    }

    void Writing(string name, int at, int of)
    {
        ApplyBusyName.Text = name;
        ApplyBusySub.Text = $"Writing {at} of {of}. Do not start the game.";
    }

    async Task ApplyPendingAsync(Dictionary<string, int> reviewed, List<ExtraEdit> extras, bool loadout)
    {
        if (_catalog == null || !GameLocator.IsGameDir(_settings.GamePath))
        {
            ShowToast("Nothing applied: set the game folder first (Settings)", "Bad");
            return;
        }
        int ok = 0, failed = 0, at = 0, of = reviewed.Count + extras.Count + (loadout ? 1 : 0);
        // what the player has to do in the game: the strongest of the changes that went in
        string reload = "hot";
        static int Rank(string r) => r switch { "hot" => 0, "checkpoint" => 1, "full" => 3, _ => 2 };
        void Went(string r) { ok++; if (Rank(r) > Rank(reload)) reload = r; }
        _otherLoaderAsk = null;
        _turnedOff.Clear();
        // all Off first, then On: an Off after an On could take a file away the new mod just wrote (PackClash.cs)
        foreach (var g in _catalog.Groups.Where(g => reviewed.ContainsKey(g.Id)).OrderBy(g => reviewed[g.Id] == g.Vanilla ? 0 : 1).ToList())
        {
            int to = reviewed[g.Id];
            Writing(g.Name, ++at, of);
            var r = await ApplyAsync(g, g.Presets[to]);
            if (r == null) failed++; // the edit stays in the list, so the player can retry
            else { Went(r.Value ? "full" : g.Reload == "full" ? "hot" : g.Reload); _pending.Remove(g.Id); RenderCard(_cards[g.Id]); }
        }
        foreach (var x in extras)
        {
            Writing(x.Name, ++at, of);
            if (await x.Write()) Went(x.Reload); else failed++; // a failed one stays edited
        }
        if (loadout && LoadoutEdited)
        {
            Writing("Kratos loadout", ++at, of);
            if (await WriteLoadoutAsync()) Went("hot"); else failed++;
        }
        if (failed == 0 && ok > 0) _applied = (ok, reload);
        UpdatePendingUi();
        TurnPageChanged();
        if (extras.Count > 0) _ = RefreshModsAsync(); // the figures / slots change what the preset cards match
        if (ProcessLook.OldSwitcherOpen()) Log("note: the old Mod Switcher is open; its window now shows an old state", "Warn");
        if (failed == 1 && _otherLoaderAsk is { } ask) { ShowToast((ok > 0 ? $"Applied {ok}. " : "") + ask, "Warn"); return; }   // a question, not a failure
        if (failed > 0) ShowToast($"Applied {ok}, {failed} failed (still listed; see Activity)", "Bad");
        if (_applying && _applyNotes.Count > 0) ApplyBar.Visibility = Visibility.Collapsed;   // the note waits: nothing is being written any more
        ShowApplyNotes();
    }
}
