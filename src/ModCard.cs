using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ModSwitcher2;

/// <summary>
/// What a mod card shows. One button per preset is kept for the life of the card and only its place and look change:
/// the switch holds "off" (and the only "on" of a two-way mod), a short row or a list holds the other choices, and the
/// round medals hold the people of a companion mod that is alone on its tab. A click still only marks an edit.
/// </summary>
public partial class MainWindow
{
    // the short name cut into the stone, per group of our packs; any other group shows its own name
    static readonly Dictionary<string, (string Pack, string Plate)> Plates = new()
    {
        ["kings"] = ("twohrolfs", "Two Hrólfs"), ["gna"] = ("twogna", "Two Gná"), ["gnaking"] = ("gnaking", "Gná + Hrólf"),
        ["gnasigrun"] = ("gnasigrun", "Gná + Sigrún"), ["msprush"] = ("msprush", "Boss Rush"), ["anycompanion"] = ("anycompanion", "Companion"),
        ["valdoor"] = ("tyr", "To Týr"), ["tyrweapons"] = ("tyr", "Weapons"), ["axehide"] = ("axehide", "Hide the Axe"),
        ["waistguard"] = ("waistguard", "Waist Guard"), ["thorcape"] = ("thortweaks", "Thor's Cape"), ["backblades"] = ("backblades", "Back Blades"),
    };

    // a second switch of a mod: it stands as a line under the card of the first one
    static readonly Dictionary<string, (string Pack, string Parent, string Label)> Seconds = new()
    {
        ["kingvoice"] = ("twohrolfs", "kings", "Own voices"), ["thorback"] = ("thortweaks", "thorcape", "Off his back"),
    };

    readonly Dictionary<string, int> _lastPick = new();   // group id -> the choice it had when it was last on

    string? ParentOf(ModGroup g) =>
        Seconds.TryGetValue(g.Id, out var s) && (g.PackId.Length == 0 || g.PackId == s.Pack)
        && _catalog?.Groups.Any(p => p.Id == s.Parent && p.Tab == g.Tab) == true ? s.Parent : null;

    static string PlateOf(ModGroup g) => Plates.TryGetValue(g.Id, out var p) && p.Pack == g.PackId ? p.Plate : g.Name;

    /// <summary>The mod's name as people know it: the pack's title when the pack is this one card, else the group's.</summary>
    string TitleOf(ModGroup g)
    {
        var pack = _packs.FirstOrDefault(x => x.Info.Id == g.PackId);
        return pack != null && _catalog!.Groups.Where(o => o.PackId == g.PackId).All(o => o == g || ParentOf(o) == g.Id) ? pack.Info.Title : g.Name;
    }

    int DiskOf(ModGroup g) => _active.TryGetValue(g.Id, out var a) ? a : int.MinValue;
    int WantOf(ModGroup g) => _pending.TryGetValue(g.Id, out var p) ? p : DiskOf(g);
    static bool WantsOn(ModGroup g, int want) => want != g.Vanilla && want != int.MinValue;
    static bool FreyaBack(ModPreset p) => p.Label.Contains("<-", StringComparison.Ordinal);
    static List<int> Choices(ModGroup g) => Enumerable.Range(0, g.Presets.Count).Where(i => i != g.Vanilla).ToList();
    static bool HasPeople(ModGroup g) => g.Tab == "companions" && Choices(g).Count(i => !FreyaBack(g.Presets[i])) > 3;
    IEnumerable<Card> SecondsOf(Card c) => _cards.Values.Where(x => x.Under == c.Group.Id);

    static bool Usable(Card c, int i) =>
        i >= 0 && i < c.Group.Presets.Count && i != c.Group.Vanilla && !c.Group.Presets[i].Disabled && !c.Missing.ContainsKey(i);

    /// <summary>What "on" picks when the player only throws the switch: the last choice, else the first one that can be
    /// used. Nothing can be used = the Off preset, so nothing greyed is ever marked.</summary>
    int OnChoice(Card c)
    {
        if (_lastPick.TryGetValue(c.Group.Id, out var last) && Usable(c, last)) return last;
        foreach (var i in Choices(c.Group)) if (Usable(c, i) && !FreyaBack(c.Group.Presets[i])) return i;
        return c.Group.Vanilla;
    }

    // ---------- the parts ----------

    /// <summary>The button of one preset. Its tooltip, its greyed state and its reason are the same wherever it stands.</summary>
    Button PresetButton(Card card, int index)
    {
        var g = card.Group;
        var p = g.Presets[index];
        var label = new TextBlock { Text = p.Label, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var tip = p.Disabled ? $"{p.Name}\n{p.DisabledWhy ?? "Coming soon"}" : p.Warn == null ? p.Name : $"{p.Name}\n⚠ {p.Warn}";
        var box = new Border { BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Background = Brushes.Transparent };
        if (card.Missing.TryGetValue(index, out var miss))
        {
            // the release leaves out what cannot ship (the probe's main.lua is a game script: notes/16 3.3)
            tip = DataRoot.IsRelease(g.Root) ? $"{p.Name}\nNot in this version" : $"{p.Name}\n⚠ file missing: {miss}";
        }
        if (p.Disabled || card.Missing.ContainsKey(index)) box.Opacity = 0.35;
        var btn = new Button { Style = (Style)FindResource("Bare"), Content = box, ToolTip = tip, IsEnabled = !p.Disabled && !card.Missing.ContainsKey(index) };
        ToolTipService.SetShowOnDisabled(btn, true);
        System.Windows.Automation.AutomationProperties.SetAutomationId(btn, $"mod.{g.Id}.preset.{index}");
        System.Windows.Automation.AutomationProperties.SetName(btn, $"{g.Name}: {p.Name}");
        btn.MouseEnter += (_, _) => box.BorderBrush = Brush("LineHi");
        btn.MouseLeave += (_, _) => box.BorderBrush = box.Tag as Brush ?? Brushes.Transparent;
        btn.Click += (_, _) => StageEdit(card, index);
        card.Presets.Add((box, label));
        return btn;
    }

    static Button ButtonOf(Card c, int index) => (Button)c.Presets[index].Box.Parent;

    /// <summary>Buttons that share one place: only the live one is seen, clicked and reached by the keyboard.</summary>
    static void Live(Button? b, bool live)
    {
        if (b == null) return;
        b.Opacity = live ? 1 : 0;
        b.IsHitTestVisible = live;
        b.Focusable = live;
        b.IsTabStop = live;
    }

    static Size SwitchSize(bool mini) => mini ? new Size(36, 20) : new Size(44, 24);

    /// <summary>The picture of a switch, on or off; it is the content of a button.</summary>
    void DressSwitch(Border box, bool on, bool mini)
    {
        var size = SwitchSize(mini);
        double knob = size.Height - 6;
        box.Width = size.Width;
        box.Height = size.Height;
        box.CornerRadius = new CornerRadius(size.Height / 2);
        box.Background = Brush(on ? "Acc" : "Track");
        box.Child = new Ellipse
        {
            Width = knob, Height = knob, Fill = Brush(on ? "OnAcc" : "Knob"), Margin = new Thickness(2, 0, 2, 0),
            HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    Path Chevron() => new()
    {
        Data = Geometry.Parse("M7 10l5 5 5-5"), Stroke = Brush("Dim"), StrokeThickness = 1.6, Width = 24, Height = 24,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>The switch of a card (and of a second-switch line): "on" face = the Off preset, "off" face = turn it on.</summary>
    Grid BuildSwitch(Card card, bool mini)
    {
        var g = card.Group;
        var cell = new Grid { VerticalAlignment = VerticalAlignment.Center };
        var turnOff = ButtonOf(card, g.Vanilla);
        DressSwitch(card.Presets[g.Vanilla].Box, true, mini);
        turnOff.HorizontalAlignment = HorizontalAlignment.Right;
        Button turnOn;
        var choices = Choices(g);
        if (choices.Count == 1) { turnOn = ButtonOf(card, choices[0]); DressSwitch(card.Presets[choices[0]].Box, false, mini); }
        else
        {
            var box = new Border { BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent };
            DressSwitch(box, false, mini);
            turnOn = new Button { Style = (Style)FindResource("Bare"), Content = box, ToolTip = "Turn it on", IsEnabled = choices.Any(i => Usable(card, i)) };
            System.Windows.Automation.AutomationProperties.SetAutomationId(turnOn, $"mod.{g.Id}.on");
            System.Windows.Automation.AutomationProperties.SetName(turnOn, g.Name);
            turnOn.Click += (_, _) => StageEdit(card, OnChoice(card));
        }
        turnOn.HorizontalAlignment = HorizontalAlignment.Right;
        cell.Children.Add(turnOn);
        cell.Children.Add(turnOff);
        card.TurnOn = turnOn;
        return cell;
    }

    /// <summary>Two or three short names stand side by side; more, or longer ones, in a list under one button.</summary>
    static bool ShortChoices(ModGroup g)
    {
        var c = Choices(g);
        return c.Count is 2 or 3 && c.All(i => g.Presets[i].Label.Length <= 11);
    }

    FrameworkElement BuildSegments(Card card)
    {
        var row = new UniformGrid { Rows = 1 };
        foreach (var i in Choices(card.Group))
        {
            var (box, text) = card.Presets[i];
            box.Child = text;
            box.CornerRadius = new CornerRadius(4);
            box.BorderThickness = new Thickness(0, 0, 0, 2);
            box.Padding = new Thickness(0, 5, 0, 4);
            text.FontSize = 12.5;
            var b = ButtonOf(card, i);
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            row.Children.Add(b);
        }
        card.Segments = row;
        return new Border
        {
            Background = Brush("Well"), BorderBrush = Brush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2), Child = row, Height = 34,
        };
    }

    FrameworkElement BuildDrop(Card card)
    {
        var g = card.Group;
        var shadow = new Grid();   // the preset buttons wait behind the list button, for scripts and for the medals
        foreach (var i in Choices(g))
        {
            var (box, text) = card.Presets[i];
            box.Child = text;
            var b = ButtonOf(card, i);
            Live(b, false);
            shadow.Children.Add(b);
        }
        var chevron = Chevron();
        DockPanel.SetDock(chevron, Dock.Right);
        var label = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 4, 0) };
        var dock = new DockPanel();
        dock.Children.Add(chevron);
        dock.Children.Add(label);
        var face = new Border
        {
            Height = 34, CornerRadius = new CornerRadius(6), Background = Brush("Well"), BorderBrush = Brush("Line"), BorderThickness = new Thickness(1), Child = dock,
        };
        var drop = new Button { Style = (Style)FindResource("Bare"), Content = face, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        System.Windows.Automation.AutomationProperties.SetAutomationId(drop, $"mod.{g.Id}.list");
        System.Windows.Automation.AutomationProperties.SetName(drop, $"{g.Name}: choices");
        drop.Click += (_, _) => OpenChoices(card, drop, Choices(g));
        card.Drop = drop;
        card.DropText = label;
        card.Shadow = shadow;
        var cell = new Grid();
        cell.Children.Add(shadow);
        cell.Children.Add(drop);
        return cell;
    }

    /// <summary>The list under a button: one row per preset, the picked one marked.</summary>
    void OpenChoices(Card card, FrameworkElement anchor, IEnumerable<int> choices) =>
        OpenModMenu(anchor, choices.Select(i =>
        {
            var p = card.Group.Presets[i];
            bool usable = !p.Disabled && !card.Missing.ContainsKey(i);
            return new ModMenuItem(p.Name, ButtonOf(card, i).ToolTip as string, WantOf(card.Group) == i, usable, () => StageEdit(card, i));
        }).ToList());

    // ---------- the medals of a companion mod ----------

    sealed class MedalLook
    {
        public required Border Ring;
        public required TextBlock Letter;
        public required TextBlock Name;
        public required string Who;
    }

    sealed class Medals
    {
        public required StackPanel Root;
        public required UniformGrid Grid;
        public required Grid Freya;
        public required TextBlock Tell;
        public required Button Choose, Unpick;
        public readonly List<MedalLook> Looks = new();
        public readonly Dictionary<int, MedalLook> ByPreset = new();
        public readonly Dictionary<Button, MedalLook> ByButton = new();
        public double Size = 90;
    }

    MedalLook MakeMedal(Medals m, string who, out FrameworkElement view)
    {
        var letter = new TextBlock { Text = who[..1], Foreground = Brush("Acc"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        letter.SetResourceReference(TextBlock.FontFamilyProperty, "ThTitleFont");
        var inner = new Grid();
        inner.Children.Add(letter);
        var ring = new Border { BorderThickness = new Thickness(3), Background = Brush("Panel"), HorizontalAlignment = HorizontalAlignment.Center, Child = inner, Margin = new Thickness(0, 4, 0, 10) };
        var name = new TextBlock { Text = who, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(ring);
        panel.Children.Add(name);
        view = panel;
        var look = new MedalLook { Ring = ring, Letter = letter, Name = name, Who = who };
        m.Looks.Add(look);
        SizeMedal(look, m.Size);
        if (who == "Thor" && Pics.Thumb("anycompanion", "anycompanion") is { } thumb) _ = FillMedalAsync(inner, letter, thumb);
        return look;
    }

    static async Task FillMedalAsync(Grid inner, TextBlock letter, string picture)
    {
        var art = await Pics.GetAsync(picture, 220);
        if (art == null) return;
        inner.Children.Add(new Ellipse { Fill = new ImageBrush(art) { Stretch = Stretch.UniformToFill }, Margin = new Thickness(1) });
        letter.Visibility = Visibility.Hidden;
    }

    static void SizeMedal(MedalLook m, double size)
    {
        m.Ring.Width = m.Ring.Height = size;
        m.Ring.CornerRadius = new CornerRadius(size / 2);
        m.Letter.FontSize = size * .38;
    }

    Medals BuildMedals(Card card)
    {
        var g = card.Group;
        var grid = new UniformGrid { Columns = 4 };
        var freya = new Grid();
        var title = new TextBlock { Text = "Who fights beside you", FontWeight = FontWeights.SemiBold, FontSize = 22, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 22) };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "ThTitleFont");
        var tell = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left, MinHeight = 42, Margin = new Thickness(0, 14, 0, 0) };
        var root = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        root.Children.Add(title);
        root.Children.Add(grid);
        root.Children.Add(tell);
        var choose = new Button { Style = (Style)FindResource("Bare"), ToolTip = "Brings Freya back. Do this once before you turn the mod off." };
        var unpick = new Button { Style = (Style)FindResource("Bare"), ToolTip = "Freya stays: nothing to change" };
        var m = new Medals { Root = root, Grid = grid, Freya = freya, Tell = tell, Choose = choose, Unpick = unpick };
        foreach (var (b, id) in new[] { (choose, "choose"), (unpick, "keep") })
        {
            var look = MakeMedal(m, "Freya", out var view);
            b.Content = view;
            System.Windows.Automation.AutomationProperties.SetAutomationId(b, $"mod.{g.Id}.freya.{id}");
            System.Windows.Automation.AutomationProperties.SetName(b, "Freya");
            m.ByButton[b] = look;
            freya.Children.Add(b);
        }
        choose.Click += (_, _) => OpenChoices(card, choose, Choices(g).Where(i => FreyaBack(g.Presets[i])));
        unpick.Click += (_, _) => StageEdit(card, g.Vanilla);
        return m;
    }

    /// <summary>The preset buttons move between the list (the card stands among others) and the medals (it is alone).</summary>
    void SetWide(Card card, bool wide)
    {
        if (card.Medals is not { } m || card.Shadow == null || card.IsWide == wide) return;
        card.IsWide = wide;
        var g = card.Group;
        m.Root.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        if (card.Drop?.Parent is FrameworkElement list) list.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
        foreach (var i in Choices(g))
        {
            var b = ButtonOf(card, i);
            (b.Parent as Panel)?.Children.Remove(b);
            var (box, text) = card.Presets[i];
            box.BorderThickness = new Thickness(0);
            if (!wide) { box.Child = text; Live(b, false); card.Shadow.Children.Add(b); continue; }
            var who = FreyaBack(g.Presets[i]) ? "Freya" : g.Presets[i].Label;
            if (!m.ByPreset.TryGetValue(i, out var look)) { look = MakeMedal(m, who, out var view); m.ByPreset[i] = look; box.Child = view; }
            else box.Child = (FrameworkElement)look.Ring.Parent;
            Live(b, true);
            if (FreyaBack(g.Presets[i])) m.Freya.Children.Add(b); else m.Grid.Children.Add(b);
        }
        m.Freya.Visibility = Choices(g).Any(i => FreyaBack(g.Presets[i])) ? Visibility.Visible : Visibility.Collapsed;
        if (wide)
        {
            (m.Freya.Parent as Panel)?.Children.Remove(m.Freya);
            m.Grid.Children.Add(m.Freya);
        }
    }

    void PaintMedals(Card card)
    {
        if (card.Medals is not { } m || !card.IsWide) return;
        var g = card.Group;
        int disk = DiskOf(g), want = WantOf(g);
        bool on = WantsOn(g, want);
        bool Back(int i) => i >= 0 && i < g.Presets.Count && i != g.Vanilla && FreyaBack(g.Presets[i]);
        bool Person(int i) => i >= 0 && i < g.Presets.Count && i != g.Vanilla && !FreyaBack(g.Presets[i]);

        // which "Freya" a click means: the one that brings her back from who the save has now
        Button live = m.Choose;
        if (Back(disk)) live = ButtonOf(card, disk);
        else if (Person(disk))
            live = Choices(g).Where(i => Back(i) && g.Presets[i].Label.EndsWith(g.Presets[disk].Label, StringComparison.Ordinal))
                             .Select(i => ButtonOf(card, i)).FirstOrDefault() ?? m.Choose;
        else if (disk == g.Vanilla && Person(want)) live = m.Unpick;
        foreach (Button b in m.Freya.Children) Live(b, b == live);

        bool freyaLit = Back(want);
        void Paint(MedalLook l, bool lit)
        {
            l.Ring.BorderBrush = Brush(lit ? "Acc" : "LineHi");
            l.Name.Foreground = Brush(lit ? "Txt" : "Dim");
            l.Name.FontWeight = lit ? FontWeights.SemiBold : FontWeights.Normal;
        }
        foreach (var (i, l) in m.ByPreset) Paint(l, FreyaBack(g.Presets[i]) ? freyaLit : want == i);
        foreach (var l in m.ByButton.Values) Paint(l, freyaLit);
        m.Root.Opacity = on ? 1 : .8;
        bool stay = want == g.Vanilla && Person(disk);
        m.Tell.Text = stay ? $"The save still has {g.Presets[disk].Label}. Pick Freya once first, then turn the mod off."
                           : "The save keeps your companion. Pick Freya once before you turn the mod off.";
        m.Tell.Foreground = Brush(stay ? "Warn" : "Dim");
    }

    /// <summary>A companion mod with many people, alone on its tab, gets the medals beside its card.</summary>
    void ArrangeCompanions()
    {
        var here = _cards.Values.Where(c => c.Under == null && ViewCompanions.Children.Contains(c.Root)).ToList();
        bool others = ViewCompanions.Children.Count > ViewCompanions.Children.OfType<Border>().Count(b => _cards.Values.Any(c => c.Root == b));
        foreach (var c in here.Where(c => c.Medals != null).ToList())
        {
            bool wide = here.Count == 1 && !others;
            if (wide == c.IsWide) continue;
            SetWide(c, wide);
            PaintCard(c);
            ViewCompanions.InvalidateMeasure();
        }
    }

    /// <summary>The width rules of a card that has medals: the card's column, then the medals beside it.</summary>
    sealed class WideCard(Card card) : ModGrid.IWideCard
    {
        public bool IsWide => card.IsWide;

        public void Size(double width, double gap, double beside, double windowWidth)
        {
            var cols = card.Layout!.ColumnDefinitions;
            cols[0].Width = new GridLength(width);
            cols[1].Width = new GridLength(card.IsWide ? gap : 0);
            cols[2].Width = new GridLength(card.IsWide ? beside : 0);
            if (card.Medals is not { } m || !card.IsWide) return;
            double size = Math.Clamp(windowWidth * .08, 74, 104);
            if (Math.Abs(size - m.Size) < .5) return;
            m.Size = size;
            foreach (var look in m.Looks) SizeMedal(look, size);
        }
    }

    // ---------- painting ----------

    /// <summary>One card again after its state or its edit changed. Nothing else is built.</summary>
    void RenderCard(Card c)
    {
        PaintCard(c);
        UpdateModTabs();
        RefreshSheet(c);
    }

    void PaintCard(Card c)
    {
        var g = c.Group;
        int disk = DiskOf(g), want = WantOf(g);
        bool edited = _pending.ContainsKey(g.Id), on = WantsOn(g, want);
        if (on && want >= 0 && want < g.Presets.Count && !FreyaBack(g.Presets[want])) _lastPick[g.Id] = want;   // "Freya back" is a way out, not a choice to repeat

        var turnOff = ButtonOf(c, g.Vanilla);
        Live(turnOff, on);
        Live(c.TurnOn, !on);

        if (c.Segments != null)
            foreach (var i in Choices(g))
            {
                var (box, text) = c.Presets[i];
                bool lit = i == want, picked = lit && edited, old = !lit && i == disk && edited;
                box.Background = lit ? Brush("Card2") : Brushes.Transparent;
                box.Tag = picked ? Brush("Warn") : lit ? Brush("Acc") : null;
                box.BorderBrush = (Brush?)box.Tag ?? Brushes.Transparent;
                if (!g.Presets[i].Disabled && !c.Missing.ContainsKey(i)) box.Opacity = old ? .7 : 1;
                text.Foreground = Brush(lit ? "Txt" : "Dim");
                text.FontWeight = lit ? FontWeights.SemiBold : FontWeights.Normal;
            }
        if (c.DropText != null)
        {
            int shown = on && want >= 0 ? want : OnChoice(c);
            if (shown == g.Vanilla) shown = Choices(g)[0];
            c.DropText.Text = g.Presets[shown].Label;
            c.DropText.Foreground = Brush(on ? "Txt" : "Dim");
            c.Drop!.ToolTip = g.Presets[shown].Name;
        }
        PaintMedals(c);

        c.CustomPill.Visibility = disk == -1 ? Visibility.Visible : Visibility.Collapsed;
        c.CustomPill.ToolTip = _lostTo.TryGetValue(g.Id, out var others) ? others + " now uses some files of this mod" : CustomTip;
        if (c.Under == null) PaintState(c);
        else
        {
            c.UnderLabel!.Foreground = Brush(edited ? "Warn" : "Dim");
            if (_cards.TryGetValue(c.Under, out var parent)) PaintState(parent);
        }
    }

    /// <summary>The word under the picture (Off / On / Waits for Apply / Restart the game) and how bright the card is.</summary>
    void PaintState(Card c)
    {
        var g = c.Group;
        int disk = DiskOf(g);
        bool on = WantsOn(g, WantOf(g));
        var all = SecondsOf(c).Prepend(c).ToList();
        bool waits = all.Any(x => _pending.ContainsKey(x.Group.Id));
        bool restart = all.Any(x => _restartPending.Contains(x.Group.Name));
        c.EditedTag.Visibility = waits ? Visibility.Visible : Visibility.Collapsed;
        if (c.State == null) return;
        c.State.Visibility = waits || disk == -1 ? Visibility.Collapsed : Visibility.Visible;
        bool fresh = !on && !restart && IsNew(c);
        c.State.Text = disk == int.MinValue ? "" : restart ? "Restart the game" : on ? "On" : fresh ? "New, off" : "Off";
        c.State.Foreground = Brush(restart ? "Warn" : on ? "Ok" : fresh ? "Acc" : "Dim");
        if (c.Art != null) c.Art.Opacity = on ? 1 : c.Art.IsMouseOver || c.Art.IsKeyboardFocused ? .8 : .55;
    }

    /// <summary>A state can change with no check behind it (the game was restarted): only the words are painted again.</summary>
    void PaintStates()
    {
        foreach (var c in _cards.Values) if (c.Under == null) PaintState(c);
    }

    /// <summary>"N on" on the picture tabs, room for the Apply bar, and the companion layout.</summary>
    void UpdateModTabs()
    {
        foreach (var (tab, count) in new[] { ("boss", CountBoss), ("companions", CountCompanions), ("valhalla", CountValhalla), ("tweaks", CountTweaks) })
        {
            int n = _cards.Values.Count(c => c.Group.Tab == tab && c.Under == null && WantsOn(c.Group, WantOf(c.Group)));
            if (tab == "valhalla" && _loList != null && _loOnNow && _loadoutRoot is { Visibility: Visibility.Visible }) n++;
            int news = _newMods.Count == 0 ? 0 : _cards.Values.Count(c => c.Group.Tab == tab && c.Under == null && IsNew(c));
            count.Text = news > 0 ? $"{news} new" : n > 0 ? $"{n} on" : "";
            if (news > 0) { count.Foreground = Brush("Acc"); count.Background = Brush("Card"); count.Padding = new Thickness(5, 0, 5, 1); }   // readable over a bright picture
            else { count.ClearValue(TextBlock.ForegroundProperty); count.ClearValue(TextBlock.BackgroundProperty); count.ClearValue(TextBlock.PaddingProperty); }
        }
        // the Kratos loadout's card (LoadoutView.cs) has four lines under its picture, more than a mod's card
        if (_loadoutRoot != null) ModGrid.SetLines(_loadoutRoot, 4);
        ModRoom();
        ArrangeCompanions();
        ShowModEmpty();
    }

    /// <summary>The Apply bar lies over the foot of the page and is as high as its list: the page can scroll that much further.</summary>
    void ModRoom()
    {
        double room = ApplyBar.Visibility == Visibility.Visible ? Math.Max(0, ApplyBar.ActualHeight + ApplyBar.Margin.Bottom - PageBody.Margin.Bottom) + 8 : 0;
        foreach (var grid in new[] { ViewBoss, ViewCompanions, ViewValhalla, ViewTweaks }) grid.BottomRoom = room;
    }

    /// <summary>The page of a tab with no card at all (the last pack was removed while it was open).</summary>
    void ShowModEmpty()
    {
        bool none = new[] { ViewBoss, ViewCompanions, ViewValhalla, ViewTweaks }
            .Any(v => v.Visibility == Visibility.Visible && v.Children.Cast<UIElement>().All(x => x.Visibility == Visibility.Collapsed))
            && SearchText.Text.Length == 0 && _catalog != null;
        ModEmpty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
    }

    void ModEmpty_Click(object sender, RoutedEventArgs e)
    {
        if (TabAdd.Visibility == Visibility.Visible) TabAdd.IsChecked = true;
    }
}
