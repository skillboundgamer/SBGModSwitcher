using System.Windows;
using System.Windows.Controls;

namespace ModSwitcher2;

/// <summary>Game Tweaks tab (phase 5): walk speed reset, boss bar names, on-screen messages. Edits go to the Apply list.
/// The camera FOV card was removed on 2026-12-21 (research/own-loader/fov_remove_plan.md): the app reads and writes no FOV line.</summary>
public partial class MainWindow
{
    // what the files hold now / what the controls show
    string? _namesSaved;  string _namesNow = "";
    bool? _msgsSaved;     bool _msgsNow;
    bool _twFilling, _twBuilt, _twLoaded; // _twLoaded: the cards hold real values (no edits before the first read)

    CheckBox _msgsSwitch = null!;
    TextBlock _namesPreview = null!, _namesNeed = null!, _msgsNeed = null!, _msgsWarn = null!;
    ComboBox _namesMode = null!;
    TextBox _namesText = null!;
    Border _namesEdited = null!, _msgsEdited = null!, _speedEdited = null!;
    int? _speedSaved;     bool _speedReset;   // _speedSaved: the custom hero_speed in the ini (null = the game's own); _speedReset: reset waits in the Apply list
    TextBlock _speedState = null!, _speedNote = null!;
    Button _speedBtn = null!;

    void BuildTweakCards()
    {
        // ----- boss bar names -----
        var (namesCard, namesBody, namesEdited) = TweakCard("IcCrown", "Boss bar names", "hot", "Name over each boss health bar (mod\\live.lua, ~2 s)");
        _namesEdited = namesEdited;
        _namesMode = new ComboBox { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var (label, tag) in new[] { ("Game default", ""), ("BOSS 1 / 2 / 3", "BOSS #"), ("Custom…", "custom") })
            _namesMode.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
        namesBody.Children.Add(_namesMode);
        _namesText = new TextBox { MaxLength = Tweaks.NameMax, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8),
                                   ToolTip = "Your text; # = the boss number (HROLF # -> HROLF 1, HROLF 2)" };
        namesBody.Children.Add(_namesText);
        _namesPreview = new TextBlock { FontSize = 12, FontWeight = FontWeights.Bold, Margin = new Thickness(2, 6, 0, 3) };
        namesBody.Children.Add(_namesPreview);
        namesBody.Children.Add(new Border
        {
            Height = 12, CornerRadius = new CornerRadius(3), BorderBrush = Brush("LineHi"), BorderThickness = new Thickness(1),
            Background = Brush("Bad"),   // the boss health bar, in the theme's red
        });
        _namesNeed = new TextBlock { FontSize = 12, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
        namesBody.Children.Add(_namesNeed);
        _namesMode.SelectionChanged += (_, _) => TweakChanged();
        _namesText.TextChanged += (_, _) => TweakChanged();

        // ----- on-screen messages -----
        var (msgsCard, msgsBody, msgsEdited) = TweakCard("IcVoice", "On-screen messages", "hot", "The Kratos probe's messages in game (mode changes, start hint)");
        _msgsEdited = msgsEdited;
        var msgsRow = new DockPanel();
        _msgsSwitch = new CheckBox { Style = (Style)FindResource("Switch"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_msgsSwitch, Dock.Right);
        msgsRow.Children.Add(_msgsSwitch);
        msgsRow.Children.Add(new TextBlock { Text = "Show messages in game", VerticalAlignment = VerticalAlignment.Center });
        msgsBody.Children.Add(msgsRow);
        _msgsWarn = new TextBlock { Text = "⚠ Shows text in game. Off is recommended (they still go to the log).", Foreground = Brush("Warn"),
                                    FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        msgsBody.Children.Add(_msgsWarn);
        _msgsNeed = new TextBlock { FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        msgsBody.Children.Add(_msgsNeed);
        _msgsSwitch.Checked += (_, _) => TweakChanged();
        _msgsSwitch.Unchecked += (_, _) => TweakChanged();

        // ----- walk speed (reset only) -----
        var (speedCard, speedBody, speedEdited) = TweakCard("IcBolt", "Kratos walk speed", "full", "Kratos' speed (mod\\GOWR_MIO.ini hero_speed, read at game start)");
        _speedEdited = speedEdited;
        _speedState = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        speedBody.Children.Add(_speedState);
        _speedNote = new TextBlock { FontSize = 12, Foreground = Brush("Dim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
                                     Text = "Reset only: this app never makes Kratos faster. A speed set in the MIO ini (its sample files do this) is put back to the game's own." };
        speedBody.Children.Add(_speedNote);
        _speedBtn = new Button { Style = (Style)FindResource("Btn"), Content = "Reset to game default", Padding = new Thickness(12, 6, 12, 6),
                                 HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        _speedBtn.Click += (_, _) => { _speedReset = true; TweakChanged(); };
        speedBody.Children.Add(_speedBtn);

        ViewTweaks.Children.Add(speedCard);
        ViewTweaks.Children.Add(namesCard);
        ViewTweaks.Children.Add(msgsCard);
        _twBuilt = true;
        LoadTweaksFromDisk();
    }

    /// <summary>One panel of the Tweaks tab, under the mods' stone cards: sign, name in the title font, when it works, and
    /// "Waits for Apply" while it holds an edit. It has a width of its own, so the card grid gives it a row under the cards.</summary>
    (Border Card, StackPanel Body, Border Edited) TweakCard(string icon, string name, string reload, string note)
    {
        var body = new StackPanel();
        var root = new Border
        {
            Width = 320, Margin = new Thickness(0, 0, 16, 16), Padding = new Thickness(18, 14, 18, 18), CornerRadius = new CornerRadius(8),
            Background = Brush("Card"), BorderBrush = Brush("Line"), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top, Child = body,
        };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var (bIcon, bTone, bTip) = ReloadBadge(reload);
        var badge = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(8), ToolTip = bTip, Background = Brush(bTone + "Bg"),
                                 Child = IconPath(bIcon, bTone, 0.65), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(badge, Dock.Right);
        head.Children.Add(badge);
        var sign = IconPath(icon, "Acc", 0.9);
        sign.Margin = new Thickness(0, 0, 10, 0);
        sign.ToolTip = note;
        DockPanel.SetDock(sign, Dock.Left);
        head.Children.Add(sign);
        var title = new TextBlock { Text = name, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 0), TextWrapping = TextWrapping.Wrap,
                                    VerticalAlignment = VerticalAlignment.Center, ToolTip = note };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "ThTitleFont");
        head.Children.Add(title);
        body.Children.Add(head);
        var edited = new Border
        {
            Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8), ToolTip = "Edited, not applied yet: press Apply changes (or undo it here)",
            Child = new TextBlock { Text = "Waits for Apply", Foreground = Brush("Acc"), FontSize = 12.5 },
        };
        body.Children.Add(edited);
        return (root, body, edited);
    }

    // ---------- read ----------

    void LoadTweaksFromDisk()
    {
        if (!_twBuilt || !GameLocator.IsGameDir(_settings.GamePath)) return;
        var game = _settings.GamePath!;
        try { _speedSaved = Tweaks.SpeedGet(game); } catch (Exception ex) { Log("walk speed could not be read: " + ex.Message, "Bad"); _speedSaved = null; }
        _speedReset = false;
        try { _namesSaved = Tweaks.BarNamesGet(game); } catch (Exception ex) { Log("boss bar names could not be read: " + ex.Message, "Bad"); _namesSaved = null; }
        try { _msgsSaved = Tweaks.MsgsGet(game); } catch (Exception ex) { Log("on-screen messages could not be read: " + ex.Message, "Bad"); _msgsSaved = null; }
        _twFilling = true;
        _namesNow = _namesSaved ?? "";
        _namesMode.SelectedIndex = _namesNow == "" ? 0 : _namesNow == "BOSS #" ? 1 : 2;
        if (_namesMode.SelectedIndex == 2) _namesText.Text = _namesNow; else if (_namesText.Text.Length == 0) _namesText.Text = "HROLF #";
        _msgsNow = _msgsSaved == true;
        _msgsSwitch.IsChecked = _msgsNow;
        _twFilling = false;
        _twLoaded = true;
        TweakChanged();
    }

    // ---------- edits ----------

    void TweakChanged()
    {
        if (_twFilling || !_twBuilt || !_twLoaded || _namesMode.SelectedItem is not ComboBoxItem modeItem) return;
        var mode = (string)modeItem.Tag;
        _namesText.Visibility = mode == "custom" ? Visibility.Visible : Visibility.Collapsed;
        _namesNow = mode == "custom" ? _namesText.Text.Trim() : mode;
        _msgsNow = _msgsSwitch.IsChecked == true;

        // names: preview of boss 1's bar, requirements
        bool namesOk = _namesSaved != null;
        _namesMode.IsEnabled = _namesText.IsEnabled = namesOk;
        _namesPreview.Text = (_namesNow == "" ? "HRÓLF KRAKI" : _namesNow.Replace("#", "1")).ToUpperInvariant();
        SetNeed(_namesNeed, namesOk ? null : @"mod\live.lua has no BAR_NAMES line (needs live v22+)");

        bool msgsOk = _msgsSaved != null;
        _msgsSwitch.IsEnabled = msgsOk;
        _msgsWarn.Visibility = _msgsNow ? Visibility.Visible : Visibility.Collapsed;
        SetNeed(_msgsNeed, msgsOk ? null : @"mod\live.lua has no SHOW_MSGS line (needs live v25+)");

        // the Apply list
        var game = _settings.GamePath ?? "";
        // walk speed: only a reset (never a higher speed); the row of the Apply list undoes it
        bool speedCustom = _speedSaved != null;
        _speedState.Text = speedCustom ? (_speedReset ? $"Custom speed {_speedSaved}: reset waits in the Apply list" : $"Custom speed {_speedSaved} (Kratos runs faster than the game)")
                                       : "Game default ✓";
        _speedState.Foreground = Brush(speedCustom && !_speedReset ? "Warn" : "Ok");
        _speedBtn.IsEnabled = speedCustom && !_speedReset;
        _speedBtn.Visibility = speedCustom ? Visibility.Visible : Visibility.Collapsed;
        int? speedWas = _speedSaved;
        SetExtra("speed", _speedEdited, speedCustom && _speedReset, "IcBolt", "Kratos walk speed",
                 $"{speedWas} → game default", "full",
                 () => WriteTweakAsync("Kratos walk speed", () => Tweaks.SpeedReset(game, () => GameLocator.IsGameRunningIn(game)), LoadSpeed),
                 () => { _speedReset = false; TweakChanged(); });
        var names = _namesNow;
        SetExtra("names", _namesEdited, namesOk && names != (_namesSaved ?? "").Trim() && names.Length <= Tweaks.NameMax, "IcCrown", "Boss bar names",
                 $"{NamesText(_namesSaved ?? "")} → {NamesText(names)}", "hot",
                 () => WriteTweakAsync("Boss bar names", () => { Tweaks.BarNamesSet(game, names); return false; }, LoadNames),
                 () => { _twFilling = true; var s = _namesSaved ?? ""; _namesMode.SelectedIndex = s == "" ? 0 : s == "BOSS #" ? 1 : 2; if (_namesMode.SelectedIndex == 2) _namesText.Text = s; _twFilling = false; TweakChanged(); });
        var msgs = _msgsNow;
        SetExtra("msgs", _msgsEdited, msgsOk && msgs != _msgsSaved, "IcVoice", "On-screen messages",
                 $"{(_msgsSaved == true ? "On" : "Off")} → {(msgs ? "On" : "Off")}", "hot",
                 () => WriteTweakAsync("On-screen messages", () => { Tweaks.MsgsSet(game, msgs); return false; }, LoadMsgs),
                 () => { _twFilling = true; _msgsSwitch.IsChecked = _msgsSaved == true; _twFilling = false; TweakChanged(); });
        UpdatePendingUi();
    }

    static string NamesText(string s) => s == "" ? "game default" : $"\"{s}\"";

    void SetNeed(TextBlock t, string? missing)
    {
        bool probe = _active.TryGetValue("probe", out var p) && p == 1;
        if (missing != null) { t.Text = "⚠ " + missing; t.Foreground = Brush("Bad"); }
        else if (!probe && ProbeOnMissing()) { t.Text = "⚠ Needs the Kratos probe, which is not in this version yet"; t.Foreground = Brush("Warn"); }
        else if (!probe) { t.Text = "⚠ Needs the Kratos probe On (card on this tab)"; t.Foreground = Brush("Warn"); }
        else { t.Text = "Kratos probe is on ✓"; t.Foreground = Brush("Dim"); }
    }

    /// <summary>The probe's On preset cannot be applied here (its source is left out of the release: notes/16 3.3).</summary>
    bool ProbeOnMissing() => _cards.TryGetValue("probe", out var c) && c.Missing.Count > 0;

    void SetExtra(string key, Border edited, bool isEdit, string icon, string name, string change, string reload,
                  Func<Task<bool>> write, Action revert)
    {
        edited.Visibility = isEdit ? Visibility.Visible : Visibility.Collapsed;
        if (isEdit) _extra[key] = new ExtraEdit("tweaks", icon, name, change, reload, write, revert);
        else _extra.Remove(key);
    }

    // ---------- write (from the Apply list) ----------

    /// <summary>One tweak, under the disk lock. write() returns true when a full game restart is needed.</summary>
    async Task<bool> WriteTweakAsync(string name, Func<bool> write, Action reload)
    {
        await _io.WaitAsync();
        try
        {
            bool full = await Task.Run(write);
            Log($"{name}: done" + (full ? ", full game restart needed" : ", live in ~2 s (no reload)"), "Ok");
            if (full) AddRestartPending(name);
            // the write is done and verified; a read hiccup here must not report it as failed
            try { reload(); } catch (Exception ex) { Log($"{name}: written, but could not be read back for the card: {ex.Message}", "Warn"); }
            return true;
        }
        catch (Exception ex)
        {
            Log($"{name}: FAILED: {ex.Message}", "Bad");
            return false;
        }
        finally { _io.Release(); }
    }

    // reload one tweak only: the other tweaks may still hold unapplied edits
    void LoadSpeed() { _speedSaved = Tweaks.SpeedGet(_settings.GamePath!); _speedReset = false; TweakChanged(); }
    void LoadNames() { _namesSaved = Tweaks.BarNamesGet(_settings.GamePath!); TweakChanged(); }
    void LoadMsgs() { _msgsSaved = Tweaks.MsgsGet(_settings.GamePath!); TweakChanged(); }
}
