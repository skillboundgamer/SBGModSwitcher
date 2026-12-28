using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ModSwitcher2;

/// <summary>
/// The loadout editor, a page of its own inside the Valhalla tab: back and switch on top, the glyph list on the left, the
/// build on the right. It lies beside the card page (not inside it), so opening it only hides that page; it is as high as
/// the window, and only its two lists scroll.
/// </summary>
public partial class MainWindow
{
    Grid _loEditor = null!;
    StoneCard _loStone = null!;
    Button _loBack = null!, _loEditButton = null!, _loClear = null!;
    TextBlock _loState = null!, _loStateTop = null!, _loSum = null!, _loStatText = null!, _loSlotText = null!;
    ColumnDefinition _loGap = null!;
    readonly Rectangle[] _loPips = new Rectangle[Loadout.MaxGlyphs];
    bool _loFullG, _loFullS;        // no room for another glyph / stat glyph: the other rows are dimmed (LoSetRow)

    void BuildLoadoutEditor()
    {
        var look = LoLook();
        // 12: the page keeps less room at the right than at the left, for the scroll bar
        _loEditor = new Grid { Visibility = Visibility.Collapsed, MaxWidth = 1320, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        _loEditor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _loEditor.RowDefinitions.Add(new RowDefinition());

        _loEditor.Children.Add(BuildLoadoutHead(look));

        var cols = new Grid();
        cols.ColumnDefinitions.Add(new ColumnDefinition());
        _loGap = new ColumnDefinition { Width = new GridLength(32) };
        cols.ColumnDefinitions.Add(_loGap);
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.08, GridUnitType.Star) });
        Grid.SetRow(cols, 1);
        _loEditor.Children.Add(cols);
        cols.Children.Add(BuildLoadoutLeft());
        var right = BuildLoadoutRight(look);
        Grid.SetColumn(right, 2);
        cols.Children.Add(right);

        ((Panel)ViewValhalla.Parent).Children.Add(_loEditor);
        WireLoadoutPage();
    }

    DockPanel BuildLoadoutHead(ResourceDictionary look)
    {
        var head = new DockPanel { MinHeight = 44, Margin = new Thickness(0, 0, 0, 12) };
        var words = new StackPanel { Orientation = Orientation.Horizontal };
        var chevron = new Path { Style = (Style)FindResource("Icon"), Data = (Geometry)look["LoIcLeft"], Stroke = Brush("Dim"), Margin = new Thickness(0, -4, 4, -4),
                                 LayoutTransform = new ScaleTransform(0.75, 0.75), VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(chevron);
        words.Children.Add(new TextBlock { Text = "Valhalla", VerticalAlignment = VerticalAlignment.Center });
        _loBack = new Button { Style = (Style)look["LoFlat"], Content = words, Padding = new Thickness(8, 8, 14, 8), Margin = new Thickness(-8, 0, 12, 0),
                               VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetAutomationId(_loBack, "loadout.back");
        System.Windows.Automation.AutomationProperties.SetName(_loBack, "Back to Valhalla");
        _loBack.Click += (_, _) => { LoCloseEditor(); _loEditButton.Focus(); };
        head.Children.Add(_loBack);

        var on = new CheckBox { Style = (Style)FindResource("Switch"), VerticalAlignment = VerticalAlignment.Center };
        on.SetBinding(ToggleButton.IsCheckedProperty, new Binding("IsChecked") { Source = _loSwitch, Mode = BindingMode.TwoWay });
        on.SetBinding(IsEnabledProperty, new Binding("IsEnabled") { Source = _loSwitch });
        on.SetBinding(OpacityProperty, new Binding("Opacity") { Source = _loSwitch });
        on.SetBinding(ToolTipProperty, new Binding("ToolTip") { Source = _loSwitch });
        System.Windows.Automation.AutomationProperties.SetAutomationId(on, "loadout.editor.switch");
        System.Windows.Automation.AutomationProperties.SetName(on, "Kratos loadout");
        DockPanel.SetDock(on, Dock.Right);
        head.Children.Add(on);
        _loStateTop = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        DockPanel.SetDock(_loStateTop, Dock.Right);
        head.Children.Add(_loStateTop);
        var title = new TextBlock { Text = "Kratos loadout", FontSize = 24, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "ThTitleFont");
        head.Children.Add(title);
        return head;
    }

    /// <summary>Search box, kind filter, glyph list.</summary>
    Grid BuildLoadoutLeft()
    {
        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition());

        var searchGrid = new Grid();
        // the shared TextBox style applies its padding twice (box and text host): half of 36 left and 10 above / below
        _loSearch = new TextBox { ToolTip = "Search by name or effect", Padding = new Thickness(18, 5, 4, 5) };
        _loHint = new TextBlock { Text = "Search glyphs", Foreground = Brush("Dim"), Margin = new Thickness(39, 0, 0, 0), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
        var glass = IconPath("IcSearch", "Dim", 0.7);
        glass.HorizontalAlignment = HorizontalAlignment.Left;
        glass.Margin = new Thickness(11, 0, 0, 0);
        glass.IsHitTestVisible = false;
        _loSearch.TextChanged += (_, _) => { _loHint.Visibility = _loSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; LoFilter(); };
        searchGrid.Children.Add(_loSearch);
        searchGrid.Children.Add(glass);
        searchGrid.Children.Add(_loHint);
        left.Children.Add(searchGrid);

        _loKinds = new SpreadPanel();
        foreach (var k in new[] { "" }.Concat(Loadout.GlyphKinds))
        {
            var label = new TextBlock { Text = k == "" ? "All" : k, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center };
            var pill = new Border { Child = label, Tag = k, CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 6, 6, 6) };
            var b = new Button { Style = (Style)FindResource("Bare"), Content = pill, ToolTip = k == "" ? "Every glyph" : k + " glyphs" };
            b.Click += (_, _) => { _loKind = k; FillLoKinds(); LoFilter(); };
            _loKinds.Children.Add(b);
        }
        var kinds = new Border { Background = Brush("Well"), BorderBrush = Brush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
                                 Padding = new Thickness(2), Margin = new Thickness(0, 10, 0, 8), Child = _loKinds };
        Grid.SetRow(kinds, 1);
        left.Children.Add(kinds);

        var listArea = new Grid();
        _loList = LoNewList();
        _loList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) => LoFitRows(e.ViewportWidth)));
        listArea.Children.Add(_loList);
        _loClear = new Button { Style = (Style)FindResource("Btn"), Content = "Show all glyphs", HorizontalAlignment = HorizontalAlignment.Center,
                                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 64, 0, 0), Visibility = Visibility.Collapsed };
        System.Windows.Automation.AutomationProperties.SetAutomationId(_loClear, "loadout.search.clear");
        _loClear.Click += (_, _) => { _loKind = ""; FillLoKinds(); if (_loSearch.Text.Length > 0) _loSearch.Text = ""; else LoFilter(); _loSearch.Focus(); };
        listArea.Children.Add(_loClear);
        Grid.SetRow(listArea, 2);
        left.Children.Add(listArea);
        return left;
    }

    /// <summary>Counter, diamonds, Penalty of Breaching, and under them the build: chips, weapon sockets, burdens.</summary>
    Grid BuildLoadoutRight(ResourceDictionary look)
    {
        var right = new Grid();
        for (int i = 0; i < 3; i++) right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition());

        var count = new WrapPanel();
        _loCount = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Bottom };
        _loCount.SetResourceReference(TextBlock.FontFamilyProperty, "ThTitleFont");
        count.Children.Add(_loCount);
        _loStatText = new TextBlock { FontSize = 13, Margin = new Thickness(0, 0, 18, 3), VerticalAlignment = VerticalAlignment.Bottom };
        count.Children.Add(_loStatText);
        _loSlotText = new TextBlock { FontSize = 13, Margin = new Thickness(0, 0, 0, 3), Foreground = Brush("Dim"), VerticalAlignment = VerticalAlignment.Bottom };
        count.Children.Add(_loSlotText);
        right.Children.Add(count);

        var pips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(3, 9, 0, 10) };
        for (int i = 0; i < _loPips.Length; i++)
        {
            _loPips[i] = new Rectangle { Width = 11, Height = 11, Margin = new Thickness(0, 0, 12, 0), RenderTransformOrigin = new Point(.5, .5), StrokeThickness = 1,
                                         RenderTransform = new RotateTransform(45) };
            pips.Children.Add(_loPips[i]);
        }
        Grid.SetRow(pips, 1);
        right.Children.Add(pips);

        var breach = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        BuildBreachingBox(breach);   // LoadoutBreaching.cs
        Grid.SetRow(breach, 2);
        right.Children.Add(breach);

        var build = new StackPanel { Margin = new Thickness(0, 0, 10, 8) };
        _loChosen = new WrapPanel { MinHeight = 30, Margin = new Thickness(0, 0, 0, 6) };
        build.Children.Add(_loChosen);
        BuildSlotRows(build, look);
        BuildBurdenBox(build);       // LoadoutBurdens.cs
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                                        Content = build, Focusable = false };
        System.Windows.Automation.AutomationProperties.SetAutomationId(scroll, "loadout.build.scroll");
        Grid.SetRow(scroll, 3);
        right.Children.Add(scroll);
        return right;
    }

    /// <summary>One row per weapon (its two runic attacks) and one for the relic, each behind a round sign.</summary>
    void BuildSlotRows(Panel build, ResourceDictionary look)
    {
        var rows = new (string Icon, (string Slot, string Head)[] Slots)[]
        {
            ("LoIcAxe", new[] { ("WeaponSpecial_AxeLight", "Axe light"), ("WeaponSpecial_AxeHeavy", "Axe heavy") }),
            ("LoIcBlades", new[] { ("WeaponSpecial_BladesLight", "Blades light"), ("WeaponSpecial_BladesHeavy", "Blades heavy") }),
            ("LoIcWind", new[] { ("WeaponSpecial_SpearLight", "Spear light"), ("WeaponSpecial_SpearHeavy", "Spear heavy") }),
            ("IcRune", new[] { ("SwordHilt", "Relic") }),
        };
        foreach (var (icon, slots) in rows)
        {
            var sign = new Grid { Width = 50, Height = 50, VerticalAlignment = VerticalAlignment.Center };
            sign.Children.Add(new Ellipse { Fill = Brush("Card2"), Stroke = Brush("LineHi"), StrokeThickness = 2 });
            sign.Children.Add(new Path { Style = (Style)FindResource("Icon"), Data = (Geometry)(look.Contains(icon) ? look[icon] : FindResource(icon)),
                                         Stroke = Palette.Brush("Stone"), StrokeThickness = 1.3, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            var line = SocketRow(slots.Length, sign);
            for (int i = 0; i < slots.Length; i++)
            {
                var (slot, head) = slots[i];
                var cb = new ComboBox { Style = (Style)look["LoSocket"], Tag = head };
                System.Windows.Automation.AutomationProperties.SetName(cb, Loadout.Slots.First(s => s.Slot == slot).Label);
                FillSlotCombo(cb, slot);
                cb.SetBinding(ToolTipProperty, new Binding("SelectedItem.ToolTip") { Source = cb });
                cb.SelectionChanged += (_, _) =>
                {
                    if (_loFilling || cb.SelectedItem is not ComboBoxItem sel) return;
                    var v = (string)sel.Tag;
                    if (v.Length == 0) _loSlots.Remove(slot); else _loSlots[slot] = v;
                    LoChanged();
                };
                Grid.SetColumn(cb, 2 + i * 2);
                line.Children.Add(cb);
                _loCombos[slot] = cb;
            }
            build.Children.Add(line);
        }
    }

    /// <summary>A row of sockets with a thin line behind it; first column = the round sign (null = none).</summary>
    Grid SocketRow(int sockets, FrameworkElement? sign)
    {
        var line = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        var rule = new Border { Height = 1, Background = Brush("LineHi"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(sign == null ? 12 : 46, 0, 12, 0) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(sign == null ? 0 : 10) });
        for (int i = 0; i < sockets; i++)
        {
            if (i > 0) line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            line.ColumnDefinitions.Add(new ColumnDefinition());
        }
        Grid.SetColumnSpan(rule, line.ColumnDefinitions.Count);
        line.Children.Add(rule);
        if (sign != null) line.Children.Add(sign);
        return line;
    }

    // ---------- open, close, size ----------

    void WireLoadoutPage()
    {
        TabValhalla.Unchecked += (_, _) => LoCloseEditor();
        NavMods.Click += (_, _) => LoCloseEditor();
        // something else wants to show a card of this tab (a jump from a search or a link): the card page comes back first
        ViewValhalla.AddHandler(RequestBringIntoViewEvent, new RequestBringIntoViewEventHandler((_, e) =>
        {
            if (_loEditor.Visibility != Visibility.Visible || e.TargetObject is not FrameworkElement target) return;
            LoCloseEditor();
            Dispatcher.InvokeAsync(() => target.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
        }));
        PageScroll.SizeChanged += (_, _) => LoSizePage();
        ApplyBar.SizeChanged += (_, _) => LoSizePage();
        ApplyBar.IsVisibleChanged += (_, _) => LoSizePage();
#if SBG_DEV
        // for the hidden picture and timing modes, which open a tab but click nothing: the editor comes with the tab
        // (not "SBG_...": the test sandbox drops every such variable)
        if (Environment.GetEnvironmentVariable("BR_LOADOUT_OPEN") == "1") TabValhalla.Checked += (_, _) => LoOpenEditor();
#endif
    }

    void LoOpenEditor()
    {
        if (_loEditor == null || _loEditor.Visibility == Visibility.Visible || _loadoutRoot is { Visibility: not Visibility.Visible }) return;
        if (TabValhalla.IsChecked != true) TabValhalla.IsChecked = true;
        ViewValhalla.Visibility = Visibility.Collapsed;
        PageHead.Visibility = Visibility.Collapsed;
        _loEditor.Visibility = Visibility.Visible;
        NavNote();
        PageScroll.ScrollToTop();
        LoSizePage();
        if (IsLoaded) Motion.Fade(_loEditor, 0, 1, 120);
        Dispatcher.InvokeAsync(() => { if (_loEditor.Visibility == Visibility.Visible) _loBack.Focus(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    void LoCloseEditor()
    {
        if (_loEditor == null || _loEditor.Visibility != Visibility.Visible) return;
        _loEditor.Visibility = Visibility.Collapsed;
        PageHead.Visibility = Visibility.Visible;
        ViewValhalla.Visibility = Show(TabValhalla.IsChecked == true);
        if (TabValhalla.IsChecked == true) NavNote();   // back to the cards of this tab; another tab notes itself
    }

    /// <summary>The editor is as high as the window, less the page's margins and the Apply bar: only its lists scroll.</summary>
    void LoSizePage()
    {
        double width = PageScroll.ActualWidth, height = PageScroll.ActualHeight;
        if (_loEditor.Visibility != Visibility.Visible || width <= 0 || height <= 0) return;
        // the Apply bar lies over the foot of the page: the editor ends above it
        double bar = ApplyBar.Visibility == Visibility.Visible ? Math.Max(0, ApplyBar.ActualHeight + ApplyBar.Margin.Bottom - PageBody.Margin.Bottom) + 8 : 0;
        double h = Math.Max(400, height - PageBody.Margin.Top - PageBody.Margin.Bottom - bar);
        if (double.IsNaN(_loEditor.Height) || Math.Abs(_loEditor.Height - h) > .5) _loEditor.Height = h;
        _loGap.Width = new GridLength(Math.Clamp(width * .04, 24, 60));
    }

    // ---------- the counters ----------

    /// <summary>Counter, diamonds, the card's summary and both state words. A pick changes only these; the other rows of
    /// the list are touched only when "no room left" starts or ends.</summary>
    void LoShowCounts()
    {
        int n = _loGlyphs.Count, top = LoMaxGlyphs;
        bool over = n > top;   // e.g. 15 glyphs + Penalty of Breaching from the file
        _loCount.Text = $"{n} of {top} glyphs";
        _loCount.Foreground = Brush(over ? "Warn" : "Txt");
        _loStatText.Text = over ? $"Take {(n - top == 1 ? "one" : (n - top).ToString())} out" : $"{_loStats.Count} of {Loadout.MaxStats} stat glyphs";
        _loStatText.Foreground = Brush(over ? "Warn" : "Dim");
        _loSlotText.Text = over ? "" : $"{_loSlots.Count} of {Loadout.Slots.Length} slots";
        for (int i = 0; i < _loPips.Length; i++)
        {
            var pip = _loPips[i];
            bool shut = i >= top, lit = !shut && i < n;
            pip.Fill = lit ? Brush(over ? "Warn" : "Acc") : shut ? Brushes.Transparent : Brush("Well");
            pip.Stroke = lit ? Brushes.Transparent : Brush(shut ? "Line" : "LineHi");
            pip.Width = pip.Height = shut ? 7 : 11;
        }
        _loSum.Text = over ? $"{n} of {top} glyphs: take one out" : $"{n} of {top} glyphs";
        _loSum.Foreground = Brush(over ? "Warn" : "Dim");
        var (state, tone) = LoadoutEdited ? ("Waits for Apply", "Warn") : _loOnNow ? ("On", "Ok") : ("Off", "Dim");   // the words of the mods' cards
        foreach (var t in new[] { _loState, _loStateTop }) { t.Text = state; t.Foreground = Brush(tone); }
        _loStone.Opacity = _loOnNow ? 1 : .55;

        bool fullG = n >= top, fullS = _loStats.Count >= Loadout.MaxStats;
        if (fullG == _loFullG && fullS == _loFullS) return;
        _loFullG = fullG; _loFullS = fullS;
        if (LoRowsBuilt) LoUpdateAllRows();
    }
}

/// <summary>What a socket says for one choice: the words, and what goes behind its heading ("(level 2)" of the game's
/// name becomes ", level 2" there).</summary>
public sealed record LoShown(string Value, string Extra)
{
    public static LoShown Of(string label)
    {
        const string two = " (level 2)";
        return label.EndsWith(two, StringComparison.Ordinal) ? new LoShown(label[..^two.Length], ", level 2") : new LoShown(label, "");
    }
}

/// <summary>Buttons side by side over the whole width: each as wide as its words, the room that is left shared equally.</summary>
public sealed class SpreadPanel : Panel
{
    protected override Size MeasureOverride(Size size)
    {
        double sum = 0, high = 0;
        foreach (UIElement c in InternalChildren)
        {
            c.Measure(new Size(double.PositiveInfinity, size.Height));
            sum += c.DesiredSize.Width;
            high = Math.Max(high, c.DesiredSize.Height);
        }
        return new Size(double.IsInfinity(size.Width) ? sum : size.Width, high);
    }

    protected override Size ArrangeOverride(Size size)
    {
        double sum = InternalChildren.Cast<UIElement>().Sum(c => c.DesiredSize.Width), x = 0;
        int n = Math.Max(1, InternalChildren.Count);
        foreach (UIElement c in InternalChildren)
        {
            double w = size.Width >= sum ? c.DesiredSize.Width + (size.Width - sum) / n : c.DesiredSize.Width * size.Width / sum;
            c.Arrange(new Rect(x, 0, w, size.Height));
            x += w;
        }
        return size;
    }
}

/// <summary>A status line "sign + words" whose words wrap beside the sign. A StackPanel, because LoaderView fills its
/// line as one; in a plain horizontal one the words would run out of the card.</summary>
public sealed class IconLine : StackPanel
{
    protected override Size MeasureOverride(Size size)
    {
        double used = 0, high = 0;
        foreach (UIElement c in InternalChildren)
        {
            c.Measure(new Size(double.IsInfinity(size.Width) ? size.Width : Math.Max(0, size.Width - used), double.PositiveInfinity));
            used += c.DesiredSize.Width;
            high = Math.Max(high, c.DesiredSize.Height);
        }
        return new Size(used, high);
    }

    protected override Size ArrangeOverride(Size size)
    {
        double x = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var c = InternalChildren[i];
            double w = i == InternalChildren.Count - 1 ? Math.Max(0, size.Width - x) : c.DesiredSize.Width;
            c.Arrange(new Rect(x, 0, w, size.Height));
            x += w;
        }
        return size;
    }
}
