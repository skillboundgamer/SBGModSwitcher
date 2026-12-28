using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace ModSwitcher2;

/// <summary>The Kratos loadout: glyphs, stat glyphs, runic attacks, relic. On the Valhalla tab it is a stone card like
/// the other mods (here); "Edit loadout" opens the editor, a page of its own (LoadoutEditor.cs).</summary>
public partial class MainWindow
{
    List<LoadoutItem> _loItems = new();
    LoadoutState _loSaved = new();
    bool _loOnNow;
    readonly List<string> _loGlyphs = new(), _loStats = new();
    readonly Dictionary<string, string> _loSlots = new();
    string _loKind = "";            // "" = all kinds
    bool _loFilling;                // true while the controls are filled from the file (no "changed" events)

    ItemsControl _loList = null!;   // virtualized: only the rows in view are laid out (LoNewList, LoadoutRows.cs)
    Panel _loKinds = null!;
    WrapPanel _loChosen = null!;
    TextBlock _loCount = null!, _loHint = null!;
    StackPanel _loVer = null!;      // the plug-in version line on the card
    LoadoutCode? _loCode;
    string? _loCodeSkip, _loCodeErr; // the stale state the player dropped from the Apply list; the last read error logged
    bool LoCodeDiffers => _loCode is { AppExists: true, Game: not null, Same: false };
    /// <summary>The game has another copy of the plug-in than the app (e.g. the old Switcher put v0.3a back): Apply fixes it.</summary>
    bool LoCodeStale => LoCodeDiffers && LoCodeKey != _loCodeSkip;
    string LoCodeKey => $"{_loCode?.Game}|{_loCode?.App}";

    /// <summary>Trash / Discard: drop the unsaved picks, and a plug-in update too (until the app restarts or the game copy changes).</summary>
    void LoDropEdits()
    {
        if (LoCodeStale) _loCodeSkip = LoCodeKey;
        if (GameLocator.IsGameDir(_settings.GamePath)) { LoadLoadoutFromDisk(); return; }
        if (_loList == null) return;
        LoShowSaved();          // no game folder: back to what the card last showed
        LoUpdateState();
    }
    TextBox _loSearch = null!;
    CheckBox _loSwitch = null!;     // the card's switch; the editor's own one is bound to it
    readonly Dictionary<string, ComboBox> _loCombos = new();
    ResourceDictionary _loLook = null!;   // LoadoutStyles.xaml: the controls of the editor and of the Tweaks panels

    ResourceDictionary LoLook() => _loLook ??= new ResourceDictionary { Source = new Uri("pack://application:,,,/LoadoutStyles.xaml") };

    void BuildLoadoutCard()
    {
        if (_dataRoot == null) return;
        _loItems = CurrentItems();   // may be empty on a first start: the list is built in the background (8b)

        var tile = BuildLoadoutTile();
        BuildLoadoutEditor();        // LoadoutEditor.cs

        _loadoutRoot = tile;   // packs hide it when the last loadout pack goes (PacksView.cs)
        ViewValhalla.Children.Add(tile);
        FillLoKinds();
        LoShowCounts();
        LoadLoadoutFromDisk();
    }

    /// <summary>The stone card: picture, state and switch, "Edit loadout", one line about the build and the two lines
    /// about the plug-in and the script loader.</summary>
    Border BuildLoadoutTile()
    {
        var col = new StackPanel();
        _loStone = new StoneCard(Pics.Card("tyr", "loadout", "valhalla", out _), "Loadout", null)
        {
            ToolTip = "Valhalla: Kratos' glyphs, runic attacks and relic\nNo restart: picked up in ~2 s",
            Background = Brushes.Transparent,   // the tooltip works on the whole card
        };
        col.Children.Add(_loStone);

        var foot = new StackPanel { Margin = new Thickness(8, 10, 8, 0) };
        var main = new DockPanel { MinHeight = 34 };
        _loSwitch = new CheckBox { Style = (Style)FindResource("Switch"), VerticalAlignment = VerticalAlignment.Center,
                                   ToolTip = "On: this loadout. Off: the game's own loadout (glyphs given here are taken out again)" };
        _loSwitch.Checked += (_, _) => LoChanged();
        _loSwitch.Unchecked += (_, _) => LoChanged();
        // the shared switch style has no greyed look, so it is dimmed here while the game cannot run the loadout
        _loSwitch.IsEnabledChanged += (_, _) => _loSwitch.Opacity = _loSwitch.IsEnabled ? 1 : .45;
        System.Windows.Automation.AutomationProperties.SetName(_loSwitch, "Kratos loadout");
        DockPanel.SetDock(_loSwitch, Dock.Right);
        main.Children.Add(_loSwitch);
        _loState = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        main.Children.Add(_loState);
        foot.Children.Add(main);

        var words = new StackPanel { Orientation = Orientation.Horizontal };
        var pen = IconPath("IcPen", "Txt", 0.65);
        pen.Margin = new Thickness(0, -4, 8, -4);
        words.Children.Add(pen);
        words.Children.Add(new TextBlock { Text = "Edit loadout", VerticalAlignment = VerticalAlignment.Center });
        var edit = new Button { Style = (Style)FindResource("Btn"), Content = words, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 2, 0, 6) };
        System.Windows.Automation.AutomationProperties.SetAutomationId(edit, "loadout.edit");
        System.Windows.Automation.AutomationProperties.SetName(edit, "Edit loadout");
        edit.Click += (_, _) => LoOpenEditor();
        foot.Children.Add(edit);
        _loEditButton = edit;

        _loSum = new TextBlock { FontSize = 12.5, Foreground = Brush("Dim"), TextWrapping = TextWrapping.Wrap };
        foot.Children.Add(_loSum);
        _loVer = new IconLine { Margin = new Thickness(0, 6, 0, 0), Background = Brushes.Transparent };
        foot.Children.Add(_loVer);
        _loLoader = new IconLine { Margin = new Thickness(0, 4, 0, 0), Background = Brushes.Transparent };
        foot.Children.Add(_loLoader);
        col.Children.Add(foot);
        // the search of the title bar finds a card by its heading (TopSearch.FindCard); the stone's plate says only "Loadout"
        col.Children.Add(new TextBlock { Text = "Kratos loadout", Visibility = Visibility.Collapsed });

        // no width of its own: the card grid sizes it like the mods' cards beside it (ModGrid)
        return new Border { Child = col, VerticalAlignment = VerticalAlignment.Top, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(10) };
    }

    void FillSlotCombo(ComboBox cb, string slot)
    {
        cb.Items.Clear();
        cb.Items.Add(new ComboBoxItem { Content = "None", Tag = "", DataContext = new LoShown("Empty", "") });
        foreach (var it in _loItems.Where(i => i.Kind == slot))
            cb.Items.Add(new ComboBoxItem { Content = it.Label, Tag = it.Name, ToolTip = it.Desc.Length > 0 ? it.Desc : null, DataContext = LoShown.Of(it.Label) });
    }

    /// <summary>A new item list (built on this PC, or another language): refill the picker, keep the choices.</summary>
    void ReloadItems()
    {
        if (_loList == null) return;
        _loItems = CurrentItems();
        _loFilling = true;
        foreach (var (slot, cb) in _loCombos)
        {
            FillSlotCombo(cb, slot);
            _loSlots.TryGetValue(slot, out var v);
            cb.SelectedItem = cb.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == (v ?? "")) ?? cb.Items[0];
        }
        _loFilling = false;
        FillBurdenCombos();
        FillLoList();
        FillLoChosen();
    }

    /// <summary>Fill the card from mod\sbg_loadout_cfg.lua (start-up, after Apply, or Refresh when nothing is unsaved).</summary>
    void LoadLoadoutFromDisk()
    {
        if (_loList == null || !GameLocator.IsGameDir(_settings.GamePath)) return;
        try { _loSaved = Loadout.Read(_settings.GamePath!); }
        catch (Exception ex) { Log("loadout file could not be read: " + ex.Message, "Bad"); _loSaved = new LoadoutState(); }
        if (!(LoRowsBuilt && LoShowsSaved())) LoShowSaved();   // else the card already shows the file (re-activate, after Apply)
        LoCheckCode();
        LoUpdateState();
    }

    /// <summary>The card and the editor show the saved picks.</summary>
    void LoShowSaved()
    {
        bool rowsOk = LoRowsBuilt;   // the rows were built from this item list
        _loFilling = true;
        _loOnNow = _loSaved.On;
        _loSwitch.IsChecked = _loSaved.On;
        _loBreaching.IsChecked = _loSaved.Breaching;
        _loGlyphs.Clear(); _loGlyphs.AddRange(_loSaved.Glyphs);
        _loStats.Clear(); _loStats.AddRange(_loSaved.Stats);
        for (int i = 0; i < _loBurdenBox.Length; i++) _loBurdenBox[i] = i < _loSaved.Burdens.Count ? _loSaved.Burdens[i] : "";
        _loSlots.Clear();
        foreach (var kv in _loSaved.Slots) _loSlots[kv.Key] = kv.Value;
        foreach (var (slot, cb) in _loCombos)
        {
            _loSlots.TryGetValue(slot, out var v);
            cb.SelectedItem = cb.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == (v ?? "")) ?? cb.Items[0];
        }
        _loFilling = false;
        if (rowsOk) { LoBurdenSync(); LoUpdateAllRows(); LoChosenSync(); }   // same item list: only the items / rows / chips that changed
        else { FillBurdenCombos(); FillLoList(); FillLoChosen(); }
    }

    /// <summary>The version line: is mod\sbg_loadout.lua the app's copy? Read only; an old copy makes the loadout a pending row.</summary>
    void LoCheckCode()
    {
        if (_dataRoot == null) return;
        string icon, tone, text, tip;
        try { _loCode = Loadout.Code(_settings.GamePath!, _dataRoot); _loCodeErr = null; }
        catch (Exception ex)
        {
            _loCode = null;
            if (ex.Message != _loCodeErr) Log("loadout plug-in could not be read: " + ex.Message, "Bad"); // once, not every refresh
            _loCodeErr = ex.Message;
        }
        var c = _loCode;
        if (c == null) { icon = "IcWarn"; tone = "Bad"; text = "Plug-in: could not read it"; tip = "See Activity for the reason"; }
        else if (!c.AppExists) { icon = "IcWarn"; tone = "Bad"; text = "App copy of the plug-in is missing"; tip = "Missing: " + Loadout.CodeSrc; }
        else if (c.Game == null)
        {
            icon = "IcInfo"; tone = "Dim"; text = "Plug-in not installed";
            tip = $"Pick something and Apply: the app installs plug-in v{c.App}";
        }
        else if (c.Same)
        {
            icon = "IcCheck"; tone = "Ok"; text = $"Plug-in v{c.App} · up to date";
            tip = $"{Loadout.CodeGame} is the same file as this app's copy ({Loadout.CodeSrc})";
        }
        else
        {
            icon = "IcWarn"; tone = "Warn";
            text = c.Game == c.App ? $"Game has another v{c.Game}: Apply updates it" : $"Game has v{c.Game}: Apply updates it";
            tip = $"{Loadout.CodeGame} is not this app's copy (the old Mod Switcher may have put it back).\n"
                  + $"Apply puts plug-in v{c.App} in. No restart."
                  + (LoCodeStale ? "" : "\nDropped from the Apply list: change a pick, or reopen the app, to get it back.");
        }
        _loVer.Children.Clear();
        _loVer.Children.Add(IconPath(icon, tone, 0.5));
        _loVer.Children.Add(new TextBlock { Text = text, Foreground = Brush(tone), FontSize = 12, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        _loVer.ToolTip = tip;
        LoCheckLoader();
    }

    bool LoDirty =>
        _loOnNow != _loSaved.On || LoBreachingOn != _loSaved.Breaching
        || !_loGlyphs.SequenceEqual(_loSaved.Glyphs) || !_loStats.SequenceEqual(_loSaved.Stats)
        || !_loBurdens.SequenceEqual(_loSaved.Burdens)
        || _loSlots.Count != _loSaved.Slots.Count || _loSlots.Any(kv => !_loSaved.Slots.TryGetValue(kv.Key, out var v) || v != kv.Value);

    void LoChanged()
    {
        if (_loFilling) return;
        _loOnNow = _loSwitch.IsChecked == true;
        if (_loOnNow) { _extra.Remove("reset"); _extra.Remove("loaderdll"); }   // On needs the loader: a row that takes it out is dropped
        LoUpdateState();
    }

    void LoUpdateState()
    {
        LoShowCounts();   // LoadoutEditor.cs
        ShowModsOn();
        UpdatePendingUi();
    }

    void FillLoKinds()
    {
        foreach (Button b in _loKinds.Children)
        {
            var pill = (Border)b.Content;
            bool on = (string)pill.Tag == _loKind;
            pill.Background = on ? Brush("Acc2") : Brushes.Transparent;
            ((TextBlock)pill.Child).Foreground = on ? Brush("Txt") : Brush("Dim");
        }
    }

    /// <summary>Build every glyph row (item list or file (re)loaded); the search box and the kind pills only hide rows (LoFilter).</summary>
    void FillLoList()
    {
        var list = new List<UIElement>();
        _loRows.Clear();
        _loRowsItems = _loItems;
        foreach (var it in _loItems)
        {
            if (!Loadout.GlyphKinds.Contains(it.Kind)) continue;
            // children in this order: kind (right), mark (left), name (top), what it does (the rest); the timing modes read them by place
            var row = new DockPanel();
            var kind = new TextBlock { Text = it.Kind, Foreground = Brush("Dim"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(kind, Dock.Right);
            row.Children.Add(kind);
            var mark = IconPath("IcPlus", "Dim", 0.65);   // mark, weight, dimming and tooltip: LoSetRow (LoadoutRows.cs)
            mark.Margin = new Thickness(0, 0, 14, 0);
            DockPanel.SetDock(mark, Dock.Left);
            row.Children.Add(mark);
            var label = new TextBlock { Text = it.Label, Foreground = Brush("Txt"), Margin = new Thickness(0, 0, 10, 0), TextWrapping = TextWrapping.Wrap };
            DockPanel.SetDock(label, Dock.Top);
            row.Children.Add(label);
            var desc = new TextBlock { Text = it.Desc, FontSize = 12.5, Foreground = Brush("Dim"), Margin = new Thickness(0, 0, 10, 0), TextWrapping = TextWrapping.Wrap };
            row.Children.Add(desc);
            var box = new Border { Child = row, CornerRadius = new CornerRadius(5), Background = Brushes.Transparent, MinHeight = 50, Padding = new Thickness(8, 5, 8, 5) };
            var b = new Button { Style = (Style)FindResource("Bare"), Content = box };
            b.MouseEnter += (_, _) => box.Background = Brush("Hover");
            b.MouseLeave += (_, _) => box.Background = Brushes.Transparent;
            b.Click += (_, _) => ToggleGlyph(it);
            LoAddRow(new LoRow(it, b, mark, label, desc, kind));
            list.Add(b);
        }
        _loEmpty = new TextBlock { Margin = new Thickness(12, 24, 12, 0), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };   // shown when no row is visible
        list.Add(_loEmpty);
        foreach (FrameworkElement e in list) LoFitRow(e);
        _loList.ItemsSource = list;
        LoFilter();
    }

    void FillLoChosen()
    {
        _loChosen.Children.Clear();
        foreach (var name in _loGlyphs.Concat(_loStats)) _loChosen.Children.Add(LoChip(name));
        if (_loChosen.Children.Count == 0)
            _loChosen.Children.Add(new TextBlock { Text = "No glyphs yet. Pick them from the list.", Foreground = Brush("Dim"), TextWrapping = TextWrapping.Wrap });
    }

    /// <summary>One chip of the chosen list (Tag = the glyph name, for LoChosenSync).</summary>
    Button LoChip(string name)
    {
        var it = _loItems.FirstOrDefault(i => i.Name == name);
        var chip = new Button { Style = (Style)LoLook()["LoChip"], Content = $"{it?.Label ?? name}  ✕", Tag = name,
                                ToolTip = (it?.Desc.Length > 0 ? it.Desc + "\n" : "") + "Click to take it out" };
        if (it?.Kind == "Stat") chip.Foreground = Brush("Dim");
        chip.Click += (_, _) => { if (it != null) ToggleGlyph(it); else { _loGlyphs.Remove(name); _loStats.Remove(name); LoGlyphChanged(name); } };
        return chip;
    }

    void ToggleGlyph(LoadoutItem it)
    {
        var list = it.Kind == "Stat" ? _loStats : _loGlyphs;
        int max = it.Kind == "Stat" ? Loadout.MaxStats : LoMaxGlyphs;
        bool burdenBoxes = it.Kind != "Stat";   // Stat glyphs are not in the burden boxes: no refill
        if (list.Remove(it.Name)) { LoGlyphChanged(it.Name, burdenBoxes); return; }
        if (_loBurdenBox.Contains(it.Name)) { ShowToast($"{it.Label} is a burden glyph: set that box to None first", "Warn"); return; }
        if (list.Count >= max) { ShowToast($"At most {max} {(it.Kind == "Stat" ? "stat glyphs" : "glyphs")} fit: take one out first", "Warn"); return; }
        list.Add(it.Name);
        LoGlyphChanged(it.Name, burdenBoxes);   // only this row + chips + counter (LoadoutRows.cs)
    }

    /// <summary>Writes the loadout (from the Apply list). False when it failed: the picks stay, so it can be retried.</summary>
    async Task<bool> WriteLoadoutAsync()
    {
        if (_dataRoot == null || !GameLocator.IsGameDir(_settings.GamePath)) return false;
        bool on = _loOnNow;
        var glyphs = _loGlyphs.ToList(); var stats = _loStats.ToList(); var slots = new Dictionary<string, string>(_loSlots);
        var burdens = _loBurdens;
        bool breaching = LoBreachingOn;
        string game = _settings.GamePath!, data = _dataRoot;
        await _io.WaitAsync();
        try
        {
            List<string> log;
            try { log = await Task.Run(() => Loadout.Write(game, data, on, glyphs, stats, slots, burdens, breaching)); }
            catch (ScriptsAskException)   // another mod's Kratos script: nothing was written
            {
                if (!AskScripts()) throw new InvalidOperationException("The other mod's script stays, so the loadout was not turned on.");
                log = await Task.Run(() => Loadout.Write(game, data, on, glyphs, stats, slots, burdens, breaching, useOurs: true));
            }
            foreach (var l in log) Log("  " + l);
            Log("Kratos loadout: written, the game picks it up in ~2 s (no restart)", "Ok");
            LoadLoadoutFromDisk(); // only on success: a failed write keeps the picks so the player can retry
            return true;
        }
        catch (Exception ex)
        {
            Log("Kratos loadout: FAILED: " + ex.Message, "Bad");
            return false;
        }
        finally { _io.Release(); }
    }
}
