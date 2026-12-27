using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace ModSwitcher2;

/// <summary>
/// "More" about one mod: a sheet from the right with the big card, what the mod does, every choice with its words, what to
/// do in the game after Apply, where it comes from and Remove. It holds no state of its own: it is filled again from the
/// card's state, and its buttons mark the same edits as the card.
/// </summary>
public partial class MainWindow
{
    Card? _sheetCard;
    readonly Dictionary<string, string> _packSize = new();   // pack id -> "42 KB", read once, off the UI thread

    void OpenSheet(Card c)
    {
        _sheetCard = c;
        ModSheetHead.Children.Clear();
        var stone = StoneOf(c.Group);
        stone.Width = Math.Clamp(ActualHeight * .25, 150, 230);
        stone.HorizontalAlignment = HorizontalAlignment.Center;
        ModSheetHead.Children.Add(stone);
        FillSheet();
        ModSheetScroll.ScrollToTop();
        ModSheetLayer.Visibility = Visibility.Visible;
        Motion.Fade(ModSheetLayer, 0, 1, 120);
        Motion.Move(ModSheetShift, 40, 0, 160);
        ModSheetClose.Focus();
    }

    void CloseSheet()
    {
        if (_sheetCard == null) return;
        var back = _sheetCard.More;
        _sheetCard = null;
        ModSheetLayer.Visibility = Visibility.Collapsed;
        ModSheetBody.Children.Clear();
        ModSheetHead.Children.Clear();
        if (back?.IsVisible == true) back.Focus();
    }

    void ModSheetClose_Click(object sender, RoutedEventArgs e) => CloseSheet();
    void ModSheetLayer_MouseDown(object sender, MouseButtonEventArgs e) { if (e.OriginalSource == ModSheetLayer) CloseSheet(); }

    /// <summary>The open sheet again when its mod changed (null = any change).</summary>
    void RefreshSheet(Card? changed)
    {
        if (_sheetCard == null) return;
        if (!_cards.ContainsValue(_sheetCard)) { CloseSheet(); return; }   // its pack was removed
        if (changed != null && changed != _sheetCard && changed.Under != _sheetCard.Group.Id) return;
        var held = Keyboard.FocusedElement is FrameworkElement f && ModSheetBody.IsAncestorOf(f)
            ? System.Windows.Automation.AutomationProperties.GetAutomationId(f) : "";
        FillSheet();
        if (held.Length > 0) FindAll<ButtonBase>(ModSheetBody).FirstOrDefault(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == held)?.Focus();
    }

    TextBlock SheetText(string text, string tone = "Dim", double size = 14) =>
        new() { Text = text, Foreground = Brush(tone), FontSize = size, TextWrapping = TextWrapping.Wrap };

    FrameworkElement SheetFact(string icon, FrameworkElement words)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var path = IconPath(icon, "Acc", .7);
        path.VerticalAlignment = VerticalAlignment.Top;
        path.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(path, Dock.Left);
        row.Children.Add(path);
        row.Children.Add(words);
        return row;
    }

    Button SheetSwitch(Card c, string id, bool mini)
    {
        var g = c.Group;
        bool on = WantsOn(g, WantOf(g));
        var box = new Border();
        DressSwitch(box, on, mini);
        bool can = on || Choices(g).Any(i => Usable(c, i));
        if (!can) box.Opacity = .35;
        var b = new Button { Style = (Style)FindResource("Bare"), Content = box, IsEnabled = can, VerticalAlignment = VerticalAlignment.Center, ToolTip = on ? "Turn it off" : "Turn it on" };
        System.Windows.Automation.AutomationProperties.SetAutomationId(b, id);
        System.Windows.Automation.AutomationProperties.SetName(b, g.Name);
        b.Click += (_, _) => StageEdit(c, WantsOn(g, WantOf(g)) ? g.Vanilla : OnChoice(c));
        return b;
    }

    static string AfterApply(string reload) => reload switch
    {
        "hot" => "Applies at once.",
        "checkpoint" => "In the game: load a checkpoint.",
        "menu" => "In the game: go to the main menu, then Continue.",
        _ => "Close the game and start it again.",
    };

    void FillSheet()
    {
        var c = _sheetCard!;
        var g = c.Group;
        var body = ModSheetBody;
        body.Children.Clear();

        var title = SheetText(TitleOf(g), "Txt", 24);
        title.SetResourceReference(TextBlock.FontFamilyProperty, "ThTitleFont");
        title.FontWeight = FontWeights.SemiBold;
        title.Margin = new Thickness(0, 12, 0, 6);
        body.Children.Add(title);
        if (g.Note is { Length: > 0 }) body.Children.Add(SheetText(g.Note));

        // state + switch
        var main = new DockPanel { Margin = new Thickness(0, 16, 0, 4) };
        var sw = SheetSwitch(c, "mods.panel.switch", false);
        DockPanel.SetDock(sw, Dock.Right);
        main.Children.Add(sw);
        bool waits = SecondsOf(c).Prepend(c).Any(x => _pending.ContainsKey(x.Group.Id));
        int disk = DiskOf(g);
        bool on = WantsOn(g, WantOf(g));
        var word = waits ? "Waits for Apply" : disk == -1 ? "Custom" : disk == int.MinValue ? "" : on ? "On" : "Off";
        var state = SheetText(word, waits || disk == -1 ? "Warn" : on ? "Ok" : "Dim", 15);
        state.VerticalAlignment = VerticalAlignment.Center;
        if (disk == -1) state.ToolTip = c.CustomPill.ToolTip;
        main.Children.Add(state);
        body.Children.Add(main);

        // every choice, with its words
        if (Choices(g).Count > 1)
            foreach (var i in Choices(g))
            {
                var p = g.Presets[i];
                bool picked = WantOf(g) == i, usable = !p.Disabled && !c.Missing.ContainsKey(i);
                var dot = new Border
                {
                    Width = 16, Height = 16, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(picked ? 5 : 2),
                    BorderBrush = Brush(picked ? "Acc" : "LineHi"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0),
                };
                var words = new StackPanel();
                var name = SheetText(p.Name, "Txt");
                name.FontWeight = picked ? FontWeights.SemiBold : FontWeights.Normal;
                words.Children.Add(name);
                var hint = p.Disabled ? p.DisabledWhy ?? "Coming soon" : p.Warn;
                if (hint != null) words.Children.Add(SheetText(hint, "Dim", 12));
                var row = new DockPanel { Background = Brushes.Transparent };
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(words);
                var option = new Button
                {
                    Style = (Style)FindResource("Bare"), Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(0), Margin = new Thickness(0, 8, 0, 0), IsEnabled = usable, Opacity = usable ? 1 : .45,
                };
                System.Windows.Automation.AutomationProperties.SetAutomationId(option, $"mods.panel.option.{i}");
                System.Windows.Automation.AutomationProperties.SetName(option, p.Name);
                int index = i;
                option.Click += (_, _) => StageEdit(c, index);
                body.Children.Add(option);
            }

        var seconds = SecondsOf(c).ToList();
        foreach (var x in seconds)
        {
            var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            var b = SheetSwitch(x, "mods.panel.second." + x.Group.Id, true);
            DockPanel.SetDock(b, Dock.Right);
            row.Children.Add(b);
            var words = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            words.Children.Add(SheetText(x.UnderLabel!.Text, _pending.ContainsKey(x.Group.Id) ? "Warn" : "Txt"));
            if (x.Group.Note is { Length: > 0 }) words.Children.Add(SheetText(x.Group.Note, "Dim", 12));
            row.Children.Add(words);
            body.Children.Add(row);
        }

        // after Apply, and what the app warns about
        body.Children.Add(new Border { Height = 1, Background = Brush("Line"), Margin = new Thickness(0, 20, 0, 18) });
        var after = new StackPanel();
        var head = SheetText("After Apply", "Txt");
        head.FontWeight = FontWeights.SemiBold;
        after.Children.Add(head);
        after.Children.Add(SheetText(AfterApply(g.Reload)));
        foreach (var x in seconds.Where(x => x.Group.Reload != g.Reload))
        {
            var text = AfterApply(x.Group.Reload);
            after.Children.Add(SheetText($"{x.UnderLabel!.Text}: {char.ToLowerInvariant(text[0])}{text[1..]}"));
        }
        body.Children.Add(SheetFact(ReloadBadge(g.Reload).Icon, after));
        foreach (var x in seconds.Prepend(c))
            if (x.WarnLine.Visibility == Visibility.Visible)
                body.Children.Add(SheetFact("IcWarn", SheetText(x.WarnLine.Text.Replace("⚠ ", ""), "Warn")));

        FillSheetEnd(c, body);
    }

    void FillSheetEnd(Card c, StackPanel body)
    {
        var g = c.Group;
        var pack = _packs.FirstOrDefault(x => x.Info.Id == g.PackId);
        if (pack != null)
        {
            bool part = _catalog!.Groups.Count(o => o.PackId == g.PackId && ParentOf(o) == null) > 1;
            if (!_packSize.TryGetValue(pack.Info.Id, out var size)) { size = ""; _ = ReadPackSizeAsync(pack); }
            body.Children.Add(SheetText($"{(part ? $"Part of {pack.Info.Title}. " : "")}Version {pack.Info.Version}{(size.Length > 0 ? ", " + size : "")}", "Dim", 13));
        }
        var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (text, url, id) in new[]
                 {
                     ("Nexus page", pack?.Info.Nexus ?? _edition?.Nexus ?? "", "mods.panel.nexus"),
                     ("Discord", pack?.Info.Discord ?? _edition?.Discord ?? "", "mods.panel.discord"),
                 })
        {
            if (url.Length == 0) continue;
            var link = new Button { Style = (Style)FindResource("ThLink"), Content = text, Tag = url, Margin = new Thickness(0, 0, 18, 0) };
            System.Windows.Automation.AutomationProperties.SetAutomationId(link, id);
            link.Click += Community_Click;
            links.Children.Add(link);
        }
        if (links.Children.Count > 0) body.Children.Add(links);
        if (pack == null) return;
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new Path
        {
            Style = (Style)FindResource("IconFg"), Data = (Geometry)FindResource("IcTrash"), Margin = new Thickness(0, -4, 6, -4), LayoutTransform = new ScaleTransform(0.75, 0.75),
        });
        content.Children.Add(new TextBlock { Text = "Remove" });
        var remove = new Button
        {
            Style = (Style)FindResource("Btn"), Content = content, Foreground = Brush("Bad"), HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 16, 0, 0), ToolTip = "Turn its mods off, then delete it",
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(remove, "mods.panel.remove");
        remove.Click += (_, _) => { CloseSheet(); _ = RemovePackAsync(pack.Info.Id); };
        body.Children.Add(remove);
    }

    async Task ReadPackSizeAsync(InstalledPack pack)
    {
        _packSize[pack.Info.Id] = "";
        var bytes = await Task.Run(() =>
        {
            try { return Directory.EnumerateFiles(pack.Root, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0L; }
        });
        if (bytes <= 0) return;
        _packSize[pack.Info.Id] = bytes >= 1024 * 1024 ? $"{bytes / 1048576.0:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";
        RefreshSheet(null);
    }

    // ---------- the list under a button ----------

    sealed record ModMenuItem(string Text, string? Tip, bool Picked, bool Usable, Action Pick);

    Popup? _modMenu;

    void OpenModMenu(FrameworkElement anchor, IReadOnlyList<ModMenuItem> items)
    {
        if (_modMenu != null) _modMenu.IsOpen = false;
        var list = new StackPanel();
        var popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        void Close() { popup.IsOpen = false; if (anchor.IsVisible) anchor.Focus(); }
        int n = 0;
        foreach (var item in items)
        {
            var text = new TextBlock { Text = item.Text, FontWeight = item.Picked ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Brush(item.Picked ? "Acc" : "Txt") };
            var face = new Border { Padding = new Thickness(12, 7, 16, 7), CornerRadius = new CornerRadius(5), Background = Brushes.Transparent, Child = text };
            var b = new Button { Style = (Style)FindResource("Bare"), Content = face, ToolTip = item.Tip, IsEnabled = item.Usable, Opacity = item.Usable ? 1 : .45, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            ToolTipService.SetShowOnDisabled(b, true);
            System.Windows.Automation.AutomationProperties.SetAutomationId(b, "mods.menu." + n++);
            System.Windows.Automation.AutomationProperties.SetName(b, item.Text);
            b.MouseEnter += (_, _) => face.Background = Brush("Hover");
            b.MouseLeave += (_, _) => face.Background = Brushes.Transparent;
            var pick = item.Pick;
            b.Click += (_, _) => { Close(); pick(); };
            list.Children.Add(b);
        }
        var box = new Border
        {
            Background = Brush("Popup"), BorderBrush = Brush("LineHi"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(4),
            MinWidth = anchor.ActualWidth, Child = new ScrollViewer { MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list },
        };
        TextElement.SetForeground(box, Brush("Txt"));
        TextElement.SetFontFamily(box, FontFamily);
        TextElement.SetFontSize(box, 14);
        box.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        popup.Child = box;
        _modMenu = popup;
        popup.IsOpen = true;
        (list.Children.OfType<Button>().FirstOrDefault(b => b.IsEnabled))?.Focus();
    }
}
