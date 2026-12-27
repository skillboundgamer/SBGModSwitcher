using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ModSwitcher2;

/// <summary>
/// The page Add mods: a folder of zips (or dropped files) as a list, one button that adds the ticked ones, and the page
/// that turns the new mods on (the Apply list; nothing is written to the game there). PackScan.cs reads, PackBatch.cs
/// installs; this file only shows. Speed: a tick redraws its row, the row on top and the bottom bar; the list is
/// virtualized; zips and pictures are read off the UI thread.
/// </summary>
public partial class MainWindow
{
    enum AddStep { List, Adding, Done }

    /// <summary>One line of the list. A change redraws this line only.</summary>
    internal sealed class AddRow : INotifyPropertyChanged
    {
        public required Func<AddRow, UIElement> Build;
        public string Kind = "pack";                 // pack, head, fold, note
        public ScanRow? Scan;
        public InstalledPack? Installed;             // the trash button
        public BatchItem? Item;                      // while adding
        public string Text = "", FoldKey = "", Block = "", SameAs = "";
        public bool Ticked;
        public ImageSource? Picture;
        public bool PictureAsked;
        public bool CanTick => Scan != null && Block.Length == 0 && SameAs.Length == 0 && PackBatch.CanAdd(Scan);
        public string Key => Scan?.Key ?? (Installed != null ? "installed|" + Installed.Info.Id : Kind + FoldKey);
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Redraw() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        public override string ToString() => Scan?.Name ?? Installed?.Info.Title ?? Text;   // screen readers
    }

    /// <summary>The visual of a line, reused by the virtualizing panel.</summary>
    internal sealed class AddRowView : ContentControl
    {
        AddRow? _row;
        public AddRowView()
        {
            Focusable = false;
            DataContextChanged += (_, e) => Bind(e.NewValue as AddRow);
            Unloaded += (_, _) => Bind(null);
            Loaded += (_, _) => Bind(DataContext as AddRow);
        }
        void Bind(AddRow? row)
        {
            if (_row != null) _row.PropertyChanged -= Changed;
            _row = row;
            if (row == null) return;
            row.PropertyChanged += Changed;
            Content = row.Build(row);
        }
        void Changed(object? s, PropertyChangedEventArgs e) { if (_row != null) Content = _row.Build(_row); }
    }

    PackScan? _scanner;
    ScanResult _scanned = new(Array.Empty<ScanRow>(), Array.Empty<string>(), "");
    AddStep _addStep = AddStep.List;
    StackPanel? _addRoot;
    ListBox? _addList;
    Border? _addBar;
    readonly List<AddRow> _addRows = new();
    readonly Dictionary<string, bool> _addTicks = new();   // row key -> what the player ticked
    readonly HashSet<string> _readCloud = new(StringComparer.OrdinalIgnoreCase), _openFolds = new();
    List<string>? _drop;
    int _scanTurn;
    List<BatchItem> _batch = new();
    string _batchId = "";
    bool _stopBatch;
    readonly Dictionary<string, int> _turnOption = new();   // Turn on page: group id -> picked preset

    // ---------- build ----------

    void BuildBatchPage()
    {
        _scanner = new PackScan(PackManifest.AppVersion);
        _addRoot = new StackPanel { MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 0) };
        PacksSection.Children.Add(_addRoot);
        ViewAdd.IsVisibleChanged += (_, _) => { if (ViewAdd.IsVisible) { TurnPageChanged(); _ = RescanAsync(); } };
        Activated += (_, _) => { if (ViewAdd.IsVisible) _ = RescanAsync(onlyIfChanged: true); };
        PageScroll.SizeChanged += (_, _) => FitAddList();
        ApplyBar.IsVisibleChanged += (_, _) => Dispatcher.BeginInvoke(FitAddList, System.Windows.Threading.DispatcherPriority.Loaded);
        _addRoot.PreviewKeyDown += Add_Key;
        _ = RescanAsync();
    }

    /// <summary>The installed packs changed (a remove, the guide's install): the list reads them again.</summary>
    void BatchPacksChanged()
    {
        if (_addRoot != null && _addStep == AddStep.List) _ = RescanAsync();
    }

    /// <summary>The edits changed from outside the Turn on page: it is drawn again (a handful of cards).</summary>
    void TurnPageChanged()
    {
        if (_addRoot != null && _addStep == AddStep.Done && !_packBusy) RenderAdd();
    }

    ScanInstalled InstalledNow() => new(
        _packs.ToDictionary(p => p.Info.Id, p => p.Info.Version),
        (_catalog?.Groups.Where(g => g.PackId.Length > 0) ?? Enumerable.Empty<ModGroup>())
            .ToDictionary(g => g.Id, g => (g.PackId, _packs.FirstOrDefault(x => x.Info.Id == g.PackId)?.Info.Title ?? g.PackId)));

    string _scanShown = "";

    /// <summary>What the list is made from, as one text.</summary>
    string ScanText(ScanResult r, string? folder, List<string>? drop, ScanInstalled have) =>
        string.Join("\n", new[] { folder, r.FolderError, $"{_gameRunning}|{_settings.GamePath}" }
            .Concat(drop ?? new()).Concat(r.Others)
            .Concat(r.Rows.Select(s => $"{s.Key}|{s.Kind}|{s.Name}|{s.Version}|{s.From}|{s.UnpackedBytes}|{s.Size}|{s.Text}|{AnyModOn(s.Id)}"))
            .Concat(have.Versions.Select(p => p.Key + "@" + p.Value)));

    /// <param name="onlyIfChanged">The window got the focus: leave the list (and the click on its way) alone when nothing changed.</param>
    async Task RescanAsync(bool onlyIfChanged = false)
    {
        if (_scanner == null || _addStep != AddStep.List) return;
        int turn = ++_scanTurn;
        if (!onlyIfChanged) _scanShown = "";   // a focus read that overtakes this one has to draw
        var scanner = _scanner;
        var folder = _settings.ModsFolder;
        var drop = _drop?.ToList();
        var have = InstalledNow();
        var cloud = _readCloud.ToList();
        ScanResult result;
        try
        {
            result = string.IsNullOrEmpty(folder) && drop == null
                ? new ScanResult(Array.Empty<ScanRow>(), Array.Empty<string>(), "")
                : await Task.Run(() => scanner.Scan(folder, drop, have, cloud));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AggregateException or ArgumentException)
        {
            result = new ScanResult(Array.Empty<ScanRow>(), Array.Empty<string>(), "Folder not reachable");
            Log("Add mods: " + ex.Message, "Bad");
        }
        if (turn != _scanTurn || _addStep != AddStep.List) return;   // a newer read, or adding started
        var text = ScanText(result, folder, drop, have);
        if (onlyIfChanged && text == _scanShown) return;
        _scanShown = text;
        _scanned = result;
        FillRows();
        RenderAdd();
    }

    void FillRows()
    {
        var all = _scanned.Rows;
        bool running = _gameRunning == true;
        AddRow Pack(ScanRow s) => new()
        {
            Build = BuildAddRow, Scan = s,
            Block = PackBatch.Block(s, _settings.GamePath, running, AnyModOn),
            Installed = s.From.Length > 0 ? _packs.FirstOrDefault(p => p.Info.Id == s.Id) : null,
        };
        var rows = all.Select(Pack).ToList();
        foreach (var r in rows) r.Ticked = r.CanTick && (_addTicks.TryGetValue(r.Key, out var t) ? t : PackBatch.ByItself(r.Scan!));
        var open = rows.Where(r => PackBatch.CanAdd(r.Scan!)).ToList();
        var installed = rows.Where(r => r.Scan!.Kind == ScanKind.Installed).ToList();
        var cannot = rows.Where(r => !PackBatch.CanAdd(r.Scan!) && r.Scan!.Kind != ScanKind.Installed).ToList();
        var shown = all.Where(s => s.From.Length > 0).Select(s => s.Id).ToHashSet();
        installed.AddRange(_packs.Where(p => !shown.Contains(p.Info.Id))
            .Select(p => new AddRow { Build = BuildAddRow, Installed = p, Text = $"{p.Info.Groups.Count} mod{(p.Info.Groups.Count == 1 ? "" : "s")}" }));

        _addRows.Clear();
        if (open.Count(r => PackBatch.ByItself(r.Scan!)) > 1) _addRows.Add(new AddRow { Build = BuildAddRow, Kind = "head" });
        else if (open.Count == 0 && installed.Count > 0 && all.Count > 0)
            _addRows.Add(new AddRow { Build = BuildAddRow, Kind = "note", Text = "Nothing new here. You have them all." });
        _addRows.AddRange(open);
        _addRows.AddRange(Together(open).Select((t, i) => new AddRow { Build = BuildAddRow, Kind = "note", Text = t, FoldKey = "n" + i }));
        Fold("in", installed, installed.Count > 8, $"{installed.Count} already installed");
        Fold("bad", cannot, cannot.Count > 2 && _drop == null, $"{cannot.Count} that cannot be added");
        ApplySameAs();

        void Fold(string key, List<AddRow> list, bool fold, string text)
        {
            if (fold) _addRows.Add(new AddRow { Build = BuildAddRow, Kind = "fold", FoldKey = key, Text = text });
            if (!fold || _openFolds.Contains(key)) _addRows.AddRange(list);
        }
    }

    /// <summary>Is a mod of this installed pack on (as the cards say)?</summary>
    bool AnyModOn(string packId) =>
        _catalog?.Groups.Any(g => g.PackId == packId && _active.TryGetValue(g.Id, out var i) && i >= 0 && i != g.Vanilla) == true;

    /// <summary>One quiet line per set of new mods that take each other's files.</summary>
    static IEnumerable<string> Together(List<AddRow> open)
    {
        var sets = new List<HashSet<ScanRow>>();
        var rows = open.Select(r => r.Scan!).Where(PackBatch.ByItself).Take(40).ToList();
        for (int i = 0; i < rows.Count; i++)
            for (int j = i + 1; j < rows.Count; j++)
                if (Shares(rows[i].Groups, rows[j].Groups))
                {
                    var set = sets.FirstOrDefault(s => s.Contains(rows[i]) || s.Contains(rows[j]));
                    if (set == null) sets.Add(set = new());
                    set.Add(rows[i]);
                    set.Add(rows[j]);
                }
        return sets.Select(s => "Only one at a time: " + string.Join(", ", s.Select(r => r.Name)));
    }

    static bool Shares(IEnumerable<ModGroup> a, IEnumerable<ModGroup> b) =>
        a.SelectMany(g => g.Presets).Any(p => b.SelectMany(h => h.Presets).Any(q => PackClash.Takes(p, q).Count > 0));

    /// <summary>While one of two packs with the same mod is ticked, the other is greyed. Redraws the rows that changed.</summary>
    void ApplySameAs()
    {
        var ticked = _addRows.Where(r => r.Ticked && r.Scan != null).Select(r => r.Scan!).ToList();
        foreach (var r in _addRows.Where(r => r.Scan != null && PackBatch.CanAdd(r.Scan!)))
        {
            var same = r.Ticked ? "" : PackBatch.SameAs(r.Scan!, ticked) ?? "";
            if (same == r.SameAs) continue;
            r.SameAs = same;
            r.Redraw();
        }
    }

    // ---------- draw ----------

    void RenderAdd()
    {
        if (_addRoot == null) return;
        var focus = Keyboard.FocusedElement is FrameworkElement f && _addRoot.IsKeyboardFocusWithin ? f.Tag as string : null;
        if (_addList?.Parent is Panel old) old.Children.Remove(_addList);
        _addRoot.Children.Clear();
        _addBar = null;
#if SBG_DEV
        if (_addStep == AddStep.List) _batchScans++;   // PackBatchDev.cs waits for it
#endif
        if (_addStep == AddStep.Done) RenderDone();
        else if (_addStep == AddStep.Adding) RenderAdding();
        else RenderList();
        Dispatcher.BeginInvoke(() =>
        {
            FitAddList();
            if (focus != null) Find(_addRoot, focus)?.Focus();
        }, System.Windows.Threading.DispatcherPriority.Loaded);

        static FrameworkElement? Find(DependencyObject d, string tag)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is FrameworkElement e && e.Tag as string == tag) return e;
                if (Find(c, tag) is { } hit) return hit;
            }
            return null;
        }
    }

    void RenderList()
    {
        bool picked = !string.IsNullOrEmpty(_settings.ModsFolder) || _drop != null;
        if (!picked) _addRoot!.Children.Add(PickZone());
        else
        {
            var from = new DockPanel { Margin = new Thickness(2, 0, 0, 10) };
            if (_scanned.Others.Count > 0)
            {
                var n = _scanned.Others.Count;
                var others = Row(Dim($"{n} other zip{(n == 1 ? "" : "s")}"), Link("Show", "others", ShowOthers));
                DockPanel.SetDock(others, Dock.Right);
                from.Children.Add(others);
            }
            from.Children.Add(_drop != null
                ? Row(IconPath("IcFile", "Dim", 0.9), Dim($"{_drop.Count} dropped"), Link(string.IsNullOrEmpty(_settings.ModsFolder) ? "Choose a folder" : "Show the mods folder", "back", BackToFolder))
                : Row(IconPath("IcFolder", "Dim", 0.9), new TextBlock { Text = _settings.ModsFolder, ToolTip = _settings.ModsFolder, MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) },
                      Link("Change", "change", PickFolder), IconButton("IcRefresh", "Read the folder again", "refresh", () => _ = RescanAsync())));
            _addRoot!.Children.Add(from);
            if (_scanned.FolderError.Length > 0 || (_scanned.Rows.Count == 0 && _drop == null))
                _addRoot.Children.Add(new TextBlock
                {
                    Text = _scanned.FolderError.Length > 0 ? _scanned.FolderError : "No mods in this folder. Drop zips on this window, or choose another folder.",
                    Foreground = Brush(_scanned.FolderError.Length > 0 ? "Warn" : "Dim"), Margin = new Thickness(2, 6, 0, 12), TextWrapping = TextWrapping.Wrap,
                });
        }
        if (_addRows.Count > 0) _addRoot!.Children.Add(AddList());
        if (_addRows.Any(r => r.Scan != null && r.CanTick))
        {
            _addBar = BottomBar();
            _addRoot!.Children.Add(_addBar);
            FillBar();
        }
    }

    UIElement PickZone()
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 26, 0, 22) };
        sp.Children.Add(new Border { Style = (Style)FindResource("IcoBox"), Width = 72, Height = 72, CornerRadius = new CornerRadius(20), Background = Brush("AccBg"), Child = IconPath("IcAdd", "Acc", 1.6), HorizontalAlignment = HorizontalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = "Drop your mod zips here", FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 12) });
        var choose = Button("Choose a folder", "choose", true, PickFolder);
        choose.HorizontalAlignment = HorizontalAlignment.Center;
        sp.Children.Add(choose);
        var one = Link("Choose one zip", "onezip", PickOneZip);
        one.HorizontalAlignment = HorizontalAlignment.Center;
        one.Margin = new Thickness(0, 8, 0, 0);
        sp.Children.Add(one);
        sp.Children.Add(new TextBlock { Text = $"{Brand.Name} only reads the zips. Nothing in the game changes.", Foreground = Brush("Dim"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) });
        return sp;
    }

    ListBox AddList()
    {
        if (_addList == null)
        {
            _addList = new ListBox
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), IsTextSearchEnabled = false,
                Foreground = Brush("Txt"), // a ListBox has its own text colour (black): the rows' names would not show
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(AddRowView)) },
                ItemContainerStyle = (Style)XamlReader.Parse(
                    "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ListBoxItem'>" +
                    "<Setter Property='FocusVisualStyle' Value='{x:Null}'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>" +
                    "<Border x:Name='b' Background='Transparent' BorderBrush='Transparent' BorderThickness='1' CornerRadius='12' Margin='0,0,0,6'><ContentPresenter/></Border>" +
                    "<ControlTemplate.Triggers><Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource Acc}'/></Trigger></ControlTemplate.Triggers>" +
                    "</ControlTemplate></Setter.Value></Setter></Style>"),
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(_addList, "add.list");
            VirtualizingPanel.SetIsVirtualizing(_addList, true);
            VirtualizingPanel.SetVirtualizationMode(_addList, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(_addList, ScrollUnit.Pixel);
            ScrollViewer.SetHorizontalScrollBarVisibility(_addList, ScrollBarVisibility.Disabled);
        }
        _addList.ItemsSource = _addRows.ToList();
        return _addList;
    }

    /// <summary>The list takes the room the page has (virtualization needs a height); the page itself does not scroll then.</summary>
    void FitAddList()
    {
        if (_addList == null || !_addList.IsVisible || _addRoot == null) return;
        double top = _addList.TranslatePoint(new Point(0, 0), ViewAdd).Y;
        double bar = _addBar is { } b ? b.ActualHeight + b.Margin.Top : 0;
        double apply = ApplyBar.IsVisible ? ApplyBar.ActualHeight + 12 : 0;
        _addList.MaxHeight = Math.Max(180, PageScroll.ViewportHeight - top - bar - apply - 16);
    }

    // ---------- one line ----------

    UIElement BuildAddRow(AddRow r)
    {
        var card = new Border { Background = Brush("Card"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 10, 8) };
        if (r.Kind == "note") { card.Background = Brushes.Transparent; card.Child = Row(IconPath("IcInfo", "Dim", 0.8), Dim(r.Text)); return card; }
        if (r.Kind == "fold")
        {
            card.Child = Link((_openFolds.Contains(r.FoldKey) ? "▾  " : "▸  ") + r.Text, "fold" + r.FoldKey, () =>
            {
                if (!_openFolds.Remove(r.FoldKey)) _openFolds.Add(r.FoldKey);
                FillRows();
                RenderAdd();
            });
            return card;
        }
        if (r.Kind == "head")
        {
            var ready = _addRows.Where(x => x.CanTick && PackBatch.ByItself(x.Scan!)).ToList();
            int n = ready.Count(x => x.Ticked);
            var all = new CheckBox { IsChecked = n == 0 ? false : n == ready.Count ? true : null, Content = $"{ready.Count} ready to add", Focusable = false, VerticalAlignment = VerticalAlignment.Center, ToolTip = n == ready.Count ? "Tick none" : "Tick all" };
            all.Click += (_, _) => TickAll(n != ready.Count);
            card.Background = Brushes.Transparent;
            card.Child = all;
            return card;
        }

        var s = r.Scan;
        var grid = new Grid { MinHeight = 40 };
        foreach (var w in new[] { new GridLength(30), new GridLength(52), new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        void At(UIElement e, int col) { Grid.SetColumn(e, col); grid.Children.Add(e); }

        bool adding = r.Item != null;
        if (!adding && s != null && s.Kind != ScanKind.Installed)
        {
            var tick = new CheckBox { IsChecked = r.Ticked, IsEnabled = r.CanTick, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(tick, s.Name);
            tick.Click += (_, _) => Tick(r);
            At(tick, 0);
        }
        At(Picture(r), 1);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var name = s?.Name ?? r.Installed!.Info.Title;
        words.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = name });
        var line = r.Item is { Why.Length: > 0 } f ? f.Why
            : r.Block.Length > 0 ? (r.Block.StartsWith("Close") ? "It is on in the game right now." : "An update has to turn the old one off.")
            : r.SameAs.Length > 0 ? "Same mod as " + r.SameAs
            : s?.Text ?? r.Text;
        var sub = Dim(line);
        sub.TextTrimming = TextTrimming.CharacterEllipsis;
        sub.ToolTip = line;
        sub.Margin = new Thickness(0);
        words.Children.Add(sub);
        At(words, 2);

        var version = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var v = s == null ? r.Installed!.Info.Version : s.From.Length > 0 && s.From != s.Version ? $"{s.From} → {s.Version}" : s.Version;
        version.Children.Add(new TextBlock { Text = v, HorizontalAlignment = HorizontalAlignment.Right, FontSize = 12 });
        if (s is { Size: > 0 } && s.Kind != ScanKind.Installed)
        {
            var size = Dim(s.Size < 1048576 ? $"{(s.Size + 1023) / 1024} KB" : $"{s.Size / 1048576.0:0.0} MB");
            size.HorizontalAlignment = HorizontalAlignment.Right;
            version.Children.Add(size);
        }
        At(version, 3);

        var (word, tone) = Status(r);
        At(new TextBlock { Text = word, Foreground = Brush(tone), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, 4);

        FrameworkElement? extra = null;
        if (!adding && s?.Kind == ScanKind.Cloud) extra = Link("Read it", "cloud" + r.Key, () => { _readCloud.Add(s.Zip); _ = RescanAsync(); });
        else if (!adding && s?.Kind == ScanKind.InUse) extra = Link("Read it again", "again" + r.Key, () => _ = RescanAsync());
        else if (!adding && s?.Kind == ScanKind.Need) extra = Link("See the update", "update" + r.Key, () => TabSettings.IsChecked = true);
        else if (!adding && r.Installed is { } pack)
        {
            extra = IconButton("IcTrash", "Remove " + pack.Info.Title, "remove" + pack.Info.Id, () => _ = RemovePackAsync(pack.Info.Id));
            System.Windows.Automation.AutomationProperties.SetAutomationId(extra, $"pack.{pack.Info.Id}.remove");   // the click walk's name for it
        }
        if (extra != null) At(extra, 5);

        card.Child = grid;
        if (r.CanTick && !adding)
        {
            card.Cursor = Cursors.Hand;
            card.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is not ButtonBase) Tick(r); };
        }
        else if (s != null && s.Kind != ScanKind.Installed && !adding) card.Opacity = 0.75;
        return card;
    }

    (string, string) Status(AddRow r)
    {
        if (r.Item is { } i)
            return i.State switch
            {
                BatchState.Waiting => ("Waiting", "Dim"), BatchState.Working => ("Working", "Acc"),
                BatchState.Done => (r.Scan!.From.Length > 0 ? "Updated" : "Added", "Ok"),
                BatchState.Failed => ("Not added", "Bad"), _ => ("Stopped", "Dim"),
            };
        if (r.Block.Length > 0) return (r.Block, "Warn");
        return r.Scan?.Kind switch
        {
            ScanKind.New => ("New", "Acc"), ScanKind.Update => ("Update", "Acc"), ScanKind.Test => ("Test build", "Warn"),
            ScanKind.Older => ("Older than yours", "Dim"), ScanKind.Need => ($"Needs {Brand.Name} {r.Scan.Needs}", "Warn"),
            ScanKind.Taken => ("Same mod", "Warn"), ScanKind.InUse => ("Still downloading", "Warn"), ScanKind.Cloud => ("In the cloud", "Dim"),
            ScanKind.Bad => ("Not readable", "Bad"), ScanKind.Old => ("Old full program", "Dim"), _ => ("Installed", "Dim"),
        };
    }

    FrameworkElement Picture(AddRow r)
    {
        var box = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Background = Brush("IcoBg"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        if (r.Picture != null) { box.Background = new ImageBrush(r.Picture) { Stretch = Stretch.UniformToFill }; return box; }
        var groups = r.Scan?.Groups ?? _catalog?.Groups.Where(g => g.PackId == r.Installed?.Info.Id).ToList() ?? (IReadOnlyList<ModGroup>)Array.Empty<ModGroup>();
        var id = r.Scan?.Id ?? r.Installed?.Info.Id ?? "";
        box.Child = IconPath(groups.Count > 0 && TryFindResource(groups[0].Icon) is Geometry ? groups[0].Icon : "IcFile", "Acc", 0.9);
        if (!r.PictureAsked)
        {
            r.PictureAsked = true;
            var cover = r.Scan?.Cover;
            var chip = groups.Count > 0 ? Pics.Chip(id, groups[0].Id) : null;
            if (cover != null || chip != null) _ = LoadPicture(r, cover, chip);
        }
        return box;
    }

    async Task LoadPicture(AddRow r, byte[]? cover, string? chip)
    {
        ImageSource? pic = null;
        if (cover != null)
            pic = await Task.Run(() =>
            {
                try
                {
                    var b = new BitmapImage();
                    b.BeginInit();
                    b.CacheOption = BitmapCacheOption.OnLoad;
                    b.DecodePixelWidth = 88;
                    b.StreamSource = new MemoryStream(cover);
                    b.EndInit();
                    b.Freeze();
                    return (ImageSource?)b;
                }
                catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException or System.Runtime.InteropServices.COMException or InvalidOperationException) { return null; }
            });
        if (pic == null && chip != null) pic = await Pics.GetAsync(chip, 88);
        if (pic == null) return;
        r.Picture = pic;
        r.Redraw();
    }

    // ---------- ticks and the bottom bar ----------

    void Tick(AddRow r)
    {
        if (_addStep != AddStep.List || !r.CanTick) return;
        r.Ticked = !r.Ticked;
        _addTicks[r.Key] = r.Ticked;
        r.Redraw();
        AfterTick();
    }

    void TickAll(bool on)
    {
        foreach (var r in _addRows.Where(x => x.Scan != null && PackBatch.CanAdd(x.Scan) && x.Block.Length == 0))
        {
            var want = on && PackBatch.ByItself(r.Scan!) && r.SameAs.Length == 0;
            _addTicks[r.Key] = want;
            if (r.Ticked == want) continue;
            r.Ticked = want;
            r.Redraw();
        }
        AfterTick();
    }

    void AfterTick()
    {
        ApplySameAs();
        _addRows.FirstOrDefault(x => x.Kind == "head")?.Redraw();
        FillBar();
    }

    Border BottomBar() => new() { Background = Brush("Panel"), BorderBrush = Brush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 10, 10, 10), Margin = new Thickness(0, 8, 0, 0) };

    void FillBar()
    {
        if (_addBar == null || _addStep != AddStep.List) return;
        var t = _addRows.Where(r => r.Ticked && r.Scan != null).ToList();
        int Count(ScanKind k) => t.Count(r => r.Scan!.Kind == k);
        static string Of(int n, string w) => $"{n} {w}{(n == 1 ? "" : "s")}";
        var facts = new List<string>();
        if (Count(ScanKind.New) > 0) facts.Add($"{Count(ScanKind.New)} new");
        if (Count(ScanKind.Update) > 0) facts.Add(Of(Count(ScanKind.Update), "update"));
        if (Count(ScanKind.Test) > 0) facts.Add(Of(Count(ScanKind.Test), "test build"));
        if (Count(ScanKind.Older) > 0) facts.Add(Of(Count(ScanKind.Older), "older version"));
        int wait = _addRows.Count(r => r.Block.Length > 0);
        var more = (t.Any(r => r.Scan!.From.Length > 0 && AnyModOn(r.Scan.Id)) ? "Updates turn those mods off first. " : "") + (wait > 0 ? $"{Of(wait, "update")} must wait." : "");
        var dock = new DockPanel();
        var add = Button(t.Count > 0 ? $"Add {Of(t.Count, "mod")}" : "Add mods", "add", true, () => _ = AddTickedAsync());
        add.IsEnabled = t.Count > 0;
        DockPanel.SetDock(add, Dock.Right);
        dock.Children.Add(add);
        var text = Row(new TextBlock { Text = facts.Count > 0 ? string.Join(", ", facts) : "Nothing is ticked", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (more.Length > 0) text.Children.Add(Dim(more));
        dock.Children.Add(text);
        _addBar.Child = dock;
    }

    void Add_Key(object sender, KeyEventArgs e)
    {
        if (_addStep != AddStep.List) return;
        if (e.Key == Key.Space && e.OriginalSource is ListBoxItem { DataContext: AddRow row }) { Tick(row); e.Handled = true; }
        else if (e.Key == Key.Enter && e.OriginalSource is not ButtonBase) { _ = AddTickedAsync(); e.Handled = true; }
    }

    // ---------- folder, files, drop ----------

    void PickFolder()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Where are your mod zips?" };
        if (Directory.Exists(_settings.ModsFolder)) dlg.InitialDirectory = _settings.ModsFolder;
        if (dlg.ShowDialog(this) == true) UseFolder(dlg.FolderName);
    }

    /// <summary>Also the window tests (no folder dialog there).</summary>
    internal void UseFolder(string folder)
    {
        _settings.ModsFolder = folder;
        TrySave();
        _drop = null;
        _addTicks.Clear();
        _addStep = AddStep.List;
        _ = RescanAsync();
    }

    void PickOneZip()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Mod pack (*.zip)|*.zip", Title = "Add a mod" };
        if (dlg.ShowDialog(this) == true) BatchDropped(new[] { dlg.FileName });
    }

    void BackToFolder()
    {
        _drop = null;
        _addTicks.Clear();
        if (string.IsNullOrEmpty(_settings.ModsFolder)) PickFolder(); else _ = RescanAsync();
    }

    string[] _dragSeen = Array.Empty<string>();
    string[]? _dragMods;

    /// <summary>The zips and folders of a drag, or null when there is none. Asked on every drag-over: the disk is read once per drag.</summary>
    string[]? DroppedMods(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] f) return null;
        if (!f.SequenceEqual(_dragSeen))
        {
            var mods = f.Where(x => x.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || Directory.Exists(x)).ToArray();
            _dragSeen = f;
            _dragMods = mods.Length > 0 ? mods : null;
        }
        return _dragMods;
    }

    internal void BatchDropped(string[] paths)
    {
        if (_addStep == AddStep.Adding || _packBusy) { ShowToast("Wait until the mods are added, then drop them again", "Warn"); return; }
        _drop = paths.ToList();
        _addTicks.Clear();
        _addStep = AddStep.List;
        TabAdd.IsChecked = true;
        _ = RescanAsync();
    }

    void ShowOthers() => MessageBox.Show(this, string.Join("\n", _scanned.Others.Take(30)) + (_scanned.Others.Count > 30 ? $"\nand {_scanned.Others.Count - 30} more" : ""),
                                         $"No mods for {Brand.Name} in these", MessageBoxButton.OK, MessageBoxImage.Information);

    // ---------- adding ----------

    BatchHooks WindowHooks(HashSet<string> shown) => new()
    {
        Taken = () => InstalledNow().Taken,
        TurnOff = async pack =>
        {
            if (!await TurnPackOffAsync(pack)) { RefreshAfterPackChange(); return false; }
            RemovePackCards(pack.Info.Id, animate: false);
            return true;
        },
        Picks = pack => Task.FromResult<IReadOnlyList<(string, string)>>(
            (_catalog?.Groups.Where(g => g.PackId == pack.Info.Id) ?? Enumerable.Empty<ModGroup>())
                .Select(g => (g, At: _pending.TryGetValue(g.Id, out var p) ? p : _active.GetValueOrDefault(g.Id, g.Vanilla)))
                .Where(x => x.At >= 0 && x.At != x.g.Vanilla).Select(x => (x.g.Id, x.g.Presets[x.At].Name)).ToList()),
        Show = async (pack, _, item) =>
        {
            var cat = await Task.Run(() => LoadPackCatalog(pack));
            if (cat == null) throw new PackError(_startError ?? "mods.json could not be read");
            shown.Add(pack.Info.Id);
            AddInstalledPack(pack, cat, item.OldOff != null);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);   // one pack's cards per idle turn
        },
        Failed = async (item, inst) =>
        {
            var id = item.Row.Id;
            Log($"add {item.Row.Name} failed: {item.Why}", "Bad");
            if (shown.Remove(id) || (inst.UndoFailed && item.OldOff != null)) { RemovePackCards(id, animate: false); _packs.RemoveAll(x => x.Info.Id == id); }
            if (item.OldOff is { } old && !inst.UndoFailed && Directory.Exists(old.Root))
            {
                // the update failed after the old version was turned off: it is back in its folder, show its cards again
                if (!_packs.Any(x => x.Info.Id == id)) _packs.Add(old);
                var cat = await Task.Run(() => LoadPackCatalog(old));
                if (cat != null) AddGroupCards(AddPackGroups(old, cat));
                item.Why += $" The old version ({old.Info.Version}) is still installed, but its mods were turned off.";
            }
        },
        Changed = item =>
        {
            _addRows.FirstOrDefault(r => r.Item == item)?.Redraw();
            FillAdding();
        },
    };

    async Task AddTickedAsync()
    {
        var rows = _addRows.Where(r => r.Ticked && r.CanTick).ToList();
        if (_addStep != AddStep.List || rows.Count == 0 || _packBusy || _catalog == null) return;
        _packBusy = true;
        var full = await Task.Run(() => PackBatch.NoRoom(rows.Select(r => r.Scan!)));
        if (full.Length > 0) { _packBusy = false; Log(full, "Bad"); ShowToast(full, "Bad"); return; }
        _batch = rows.Select(r => new BatchItem { Row = r.Scan! }).ToList();
        foreach (var (r, item) in rows.Zip(_batch)) r.Item = item;
        _addRows.Clear();
        _addRows.AddRange(rows);
        _addStep = AddStep.Adding;
        _stopBatch = false;
        RenderAdd();
        await RunBatchAsync(_batch);
    }

    /// <summary>Install the items (the first run, and a Retry), then the Turn on page.</summary>
    async Task RunBatchAsync(List<BatchItem> items)
    {
        var shown = new HashSet<string>();
        try { _batchId = await PackBatch.RunAsync(items, WindowHooks(shown), PackManifest.AppVersion, () => _stopBatch); }
        catch (Exception ex)
        {
            Log("Add mods: " + ex.Message, "Bad");
            ShowToast(ex.Message, "Bad");
        }
        _packBusy = false;
        UpdateActiveChips();
        UpdatePendingUi();
        RebuildSearch();
        await RefreshModsAsync();
        StagePicks(items);
        _addTicks.Clear();
        _drop = null;
        _turnOption.Clear();
        if (_batch.All(i => i.State is BatchState.Stopped or BatchState.Waiting))
        {
            _addStep = AddStep.List;
            ShowToast("Nothing was added", "Acc");
            await RescanAsync();
            return;
        }
        _addStep = AddStep.Done;
        RenderAdd();
        if (!ViewAdd.IsVisible) ShowToast(DoneTitle(), "Ok");
        PageScroll.ScrollToTop();
    }

    /// <summary>An update: what was on in the old version waits in the Apply list again.</summary>
    void StagePicks(IEnumerable<BatchItem> items)
    {
        foreach (var item in items.Where(i => i.State == BatchState.Done))
        {
            Log($"added {item.Row.Name} {item.Row.Version}", "Ok");
            foreach (var (group, preset) in item.Picks)
                if (_cards.TryGetValue(group, out var card) && card.Group.Presets.FindIndex(p => p.Name == preset) is var i && i >= 0
                    && !(_active.TryGetValue(group, out var on) && on == i))
                    Stage(card, i);
        }
    }

    TextBlock? _addCount;
    FrameworkElement? _addFill;

    void RenderAdding()
    {
        _addRoot!.Children.Add(new TextBlock { Text = "Adding mods", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 8) });
        _addFill = new Border { Background = Brush("Acc"), CornerRadius = new CornerRadius(3), RenderTransformOrigin = new Point(0, 0.5), RenderTransform = new ScaleTransform(0, 1) };
        _addRoot.Children.Add(new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Brush("Track"), Margin = new Thickness(0, 0, 0, 12), Child = _addFill });
        _addRoot.Children.Add(AddList());
        _addBar = BottomBar();
        var dock = new DockPanel();
        var stop = Button("Stop", "stop", false, () => { _stopBatch = true; FillAdding(); });
        DockPanel.SetDock(stop, Dock.Right);
        dock.Children.Add(stop);
        _addCount = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_addCount, System.Windows.Automation.AutomationLiveSetting.Polite);
        dock.Children.Add(_addCount);
        _addBar.Child = dock;
        _addRoot.Children.Add(_addBar);
        FillAdding();
    }

    void FillAdding()
    {
        if (_addStep != AddStep.Adding || _addCount == null || _addFill == null || _batch.Count == 0) return;
        int over = _batch.Count(i => i.State is BatchState.Done or BatchState.Failed);
        var now = _batch.FirstOrDefault(i => i.State == BatchState.Working);
        ((ScaleTransform)_addFill.RenderTransform).ScaleX = over / (double)_batch.Count;
        _addCount.Text = $"{Math.Min(_batch.Count, over + (now != null ? 1 : 0))} of {_batch.Count}   " + (_stopBatch ? "Stops after this one." : now?.Row.Name ?? "");
    }

    // ---------- turn on ----------

    string DoneTitle()
    {
        var ok = _batch.Where(i => i.State == BatchState.Done).ToList();
        int news = ok.Count(i => i.Row.From.Length == 0), ups = ok.Count - news;
        static string Of(int n) => $"{n} mod{(n == 1 ? "" : "s")}";
        return news + ups == 0 ? "Nothing was added" : news == 0 ? $"{Of(ups)} updated" : $"{Of(news)} added" + (ups > 0 ? $", {ups} updated" : "");
    }

    bool IsOn(ModGroup g) => _pending.TryGetValue(g.Id, out var p) ? p != g.Vanilla : _active.TryGetValue(g.Id, out var a) && a >= 0 && a != g.Vanilla;

    void RenderDone()
    {
        var ok = _batch.Where(i => i.State == BatchState.Done).ToList();
        var ids = ok.Select(i => i.Row.Id).ToHashSet();
        var fresh = (_catalog?.Groups ?? new()).Where(g => ids.Contains(g.PackId)).ToList();
        _addRoot!.Children.Add(new TextBlock { Text = DoneTitle(), FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 2) });
        _turnFresh = fresh;
        _turnSay = Dim("");
        _turnSay.Margin = new Thickness(2, 0, 0, 12);
        _addRoot.Children.Add(_turnSay);
        FillTurnSay();
        _turnWrap = new WrapPanel();
        foreach (var g in fresh) _turnWrap.Children.Add(TurnCard(g));
        _addRoot.Children.Add(_turnWrap);
        foreach (var i in _batch.Where(x => x.State == BatchState.Failed || (x.State == BatchState.Done && x.Row.From.Length > 0)))
        {
            var dock = new DockPanel { Margin = new Thickness(2, 6, 0, 0) };
            if (i.State == BatchState.Failed)
            {
                var retry = Button("Retry", "retry" + i.Row.Key, false, () => _ = RetryAsync(i));
                DockPanel.SetDock(retry, Dock.Right);
                dock.Children.Add(retry);
            }
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            text.Inlines.Add(new System.Windows.Documents.Run(i.Row.Name + "   ") { FontWeight = FontWeights.SemiBold });
            text.Inlines.Add(new System.Windows.Documents.Run(i.State == BatchState.Failed ? "Not added: " + i.Why : $"{i.Row.From} → {i.Row.Version}") { Foreground = Brush(i.State == BatchState.Failed ? "Bad" : "Dim") });
            dock.Children.Add(text);
            _addRoot.Children.Add(dock);
        }
        int left = _batch.Count(i => i.State == BatchState.Stopped);
        if (left > 0) _addRoot.Children.Add(Dim($"You stopped before {left} more. Still in the list."));
        var ends = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        if (ok.Count > 0) ends.Children.Add(Button("Undo this", "undo", false, () => _ = UndoBatchAsync()));
        var more = Button("Add more", "more", false, () => { _addStep = AddStep.List; _ = RescanAsync(); });
        more.Margin = new Thickness(8, 0, 0, 0);
        ends.Children.Add(more);
        _addRoot.Children.Add(ends);
    }

    /// <summary>The mods that are on (or new) and would lose files to this one, or take them.</summary>
    List<string> Rivals(ModGroup g, List<ModGroup> fresh)
    {
        var names = new List<string>();
        foreach (var h in _catalog!.Groups.Where(h => h.PackId != g.PackId))
        {
            int at = _pending.TryGetValue(h.Id, out var p) ? p : _active.GetValueOrDefault(h.Id, h.Vanilla);
            bool clash = at >= 0 && at != h.Vanilla ? g.Presets.Any(x => PackClash.Takes(x, h.Presets[at]).Count > 0)
                : fresh.Contains(h) && Shares(new[] { g }, new[] { h });
            if (clash) names.Add(h.Name);
        }
        return names;
    }

    List<ModGroup> _turnFresh = new();
    WrapPanel? _turnWrap;
    TextBlock? _turnSay;

    void FillTurnSay()
    {
        var say = _turnFresh.Count == 0 ? "" : _turnFresh.Any(g => _pending.ContainsKey(g.Id)) ? "Press Apply to put them in the game."
            : _turnFresh.Any(IsOn) ? "Some of the new mods are on." : "Nothing new is on yet.";
        _turnSay!.Text = say;
        _turnSay.Visibility = say.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A switch or a pick on the Turn on page: stage it and draw again only the other cards it changes.</summary>
    void TurnStage(ModGroup g, Card card, int preset)
    {
        var was = _turnFresh.Select(IsOn).ToList();
        Stage(card, preset);
        for (int i = 0; i < _turnFresh.Count; i++)
        {
            var h = _turnFresh[i];
            if (h == g ? IsOn(g) || Rivals(g, _turnFresh).Count == 0 : IsOn(h) == was[i] && !Related(g, h)) continue;
            _turnWrap!.Children.RemoveAt(i);
            _turnWrap.Children.Insert(i, TurnCard(h));
        }
        FillTurnSay();
    }

    /// <summary>Can one of these two change what the other's card says?</summary>
    static bool Related(ModGroup g, ModGroup h) => h.PackId != g.PackId && (Shares(new[] { g }, new[] { h })
        || g.Presets.Any(a => h.Presets.Any(b => PackClash.Takes(a, b).Count > 0 || PackClash.Takes(b, a).Count > 0)));

    FrameworkElement TurnCard(ModGroup g)
    {
        var card = new Border { Width = 244, MinHeight = 118, Background = Brush("Card"), BorderBrush = Brush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 10, 10) };
        var sp = new StackPanel();
        card.Child = sp;
        sp.Children.Add(Row(IconPath(TryFindResource(g.Icon) is Geometry ? g.Icon : "IcFile", "Acc", 1),
                            new TextBlock { Text = g.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 180, ToolTip = g.Name, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }));
        var tabName = g.Tab switch { "companions" => "Companions", "valhalla" => "Valhalla", "tweaks" => "Game Tweaks", _ => "Boss Fights" };
        var rivals = IsOn(g) ? new List<string>() : Rivals(g, _turnFresh);
        bool loadout = _packs.Any(p => p.Info.Id == g.PackId && p.Info.Loadout) && g.Id == "loadout";
        if (rivals.Count > 0 || loadout || !_cards.TryGetValue(g.Id, out var modCard))
        {
            var why = loadout ? "Choose your glyphs and attacks first" : rivals.Count > 0 ? $"Not together with {rivals[0]}" + (rivals.Count > 1 ? $" and {rivals.Count - 1} more" : "") : "";
            var note = Dim(why);
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 8, 0, 8);
            note.ToolTip = string.Join(", ", rivals);
            sp.Children.Add(note);
            var open = Button("Open in " + tabName, "open" + g.Id, false, () => GoToCard(g));
            open.HorizontalAlignment = HorizontalAlignment.Left;
            sp.Children.Add(open);
            return card;
        }
        var options = Enumerable.Range(0, g.Presets.Count).Where(i => i != g.Vanilla && !g.Presets[i].Disabled).ToList();
        if (options.Count == 0) return card;
        int chosen = _pending.TryGetValue(g.Id, out var pend) && pend != g.Vanilla ? pend
            : _active.TryGetValue(g.Id, out var act) && options.Contains(act) ? act
            : _turnOption.TryGetValue(g.Id, out var o) ? o : options[0];
        var dock = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var sw = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = IsOn(g), Tag = "on" + g.Id, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(sw, g.Name);
        TextBlock? state = null;
        string StateText() => !IsOn(g) ? "Off" : _pending.ContainsKey(g.Id) ? "Waits for Apply" : "On";
        sw.Click += (_, _) =>
        {
            TurnStage(g, modCard, sw.IsChecked == true ? chosen : g.Vanilla);
            sw.IsChecked = IsOn(g);
            if (state != null) state.Text = StateText();
        };
        DockPanel.SetDock(sw, Dock.Right);
        dock.Children.Add(sw);
        if (options.Count > 1)
        {
            var box = new ComboBox { ItemsSource = options.Select(i => g.Presets[i].Label).ToList(), SelectedIndex = options.IndexOf(chosen), Tag = "option" + g.Id, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 140, MaxWidth = 160 };
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedIndex < 0) return;
                _turnOption[g.Id] = chosen = options[box.SelectedIndex];
                if (IsOn(g)) TurnStage(g, modCard, chosen);
            };
            dock.Children.Add(box);
        }
        else
        {
            state = Dim(StateText());
            state.VerticalAlignment = VerticalAlignment.Center;
            state.Margin = new Thickness(0);
            dock.Children.Add(state);
        }
        sp.Children.Add(dock);
        return card;
    }

    /// <summary>Make preset <paramref name="i"/> the choice for this mod (the Apply list; nothing is written).</summary>
    void Stage(Card c, int i)
    {
        if (_pending.TryGetValue(c.Group.Id, out var p) && p == i) return;
        StageEdit(c, i);
    }

    async Task RetryAsync(BatchItem failed)
    {
        if (_addStep != AddStep.Done || _packBusy) return;
        _packBusy = true;
        var item = new BatchItem { Row = failed.Row };
        var at = _batch.IndexOf(failed);
        _batch[at] = item;
        var shown = new HashSet<string>();
        try { _batchId = await PackBatch.RunAsync(new[] { item }, WindowHooks(shown), PackManifest.AppVersion, () => false, _batchId); }
        catch (Exception ex) { _batch[at] = failed; Log("Add mods: " + ex.Message, "Bad"); ShowToast(ex.Message, "Bad"); }
        _packBusy = false;
        UpdateActiveChips();
        RebuildSearch();
        await RefreshModsAsync();
        StagePicks(new[] { item });
        RenderAdd();
    }

    // ---------- undo ----------

    async Task UndoBatchAsync()
    {
        if (_addStep != AddStep.Done || _packBusy) return;
        _packBusy = true;
        var p = OpenPackPanel("Undo this?", "The new mods are turned off and removed, updates go back to the old version. Your zips stay where they are.", new[] { "Undo" });
        p.Track.Visibility = Visibility.Collapsed;
        p.Eta.Visibility = Visibility.Collapsed;
        var answer = new TaskCompletionSource<bool>();
        p.Buttons.Visibility = Visibility.Visible;
        var no = Button("Cancel", "undo-no", false, () => answer.TrySetResult(false));
        no.IsCancel = true;
        var yes = Button("Undo", "undo-yes", true, () => answer.TrySetResult(true));
        yes.Margin = new Thickness(8, 0, 0, 0);
        p.Buttons.Children.Add(no);
        p.Buttons.Children.Add(yes);
        if (!await answer.Task) { ClosePackPanel(); return; }
        p.Buttons.Visibility = Visibility.Collapsed;
        try
        {
            var hooks = WindowHooks(new());
            hooks.BeforeDelete = RemoveLoaderIfLastAsync;
            hooks.Undone = async (now, old) =>
            {
                _packs.RemoveAll(x => x.Info.Id == now.Info.Id);
                RemovePackCards(now.Info.Id, animate: false);
                PacksGone(now);
                if (old != null && await Task.Run(() => LoadPackCatalog(old)) is { } cat) AddInstalledPack(old, cat, true);
            };
            var lines = await PackBatch.UndoAsync(_batchId, hooks, _settings.GamePath, _gameRunning == true, AnyModOn);
            foreach (var (what, id, why) in lines) Log($"undo: {id} {what} {why}".TrimEnd(), what == "failed" ? "Bad" : "Ok");
            foreach (var x in lines.Where(x => x.What == "failed")) await ShowCardsAgainAsync(x.Id);
            UpdateActiveChips();
            UpdatePendingUi();
            RebuildSearch();
            await RefreshModsAsync();
            var bad = lines.FirstOrDefault(x => x.What == "failed");
            if (bad.What != null)
            {
                _batch.RemoveAll(i => i.State == BatchState.Done && lines.Any(x => x.What != "failed" && x.Id == i.Row.Id));
                RenderAdd();   // no cards, no count of the packs that are gone
                PackFinish(p, false, "Not everything was undone", $"{bad.Id}: {bad.Why}", ("Close", true, ClosePackPanel));
                return;
            }
            ClosePackPanel();
            _addStep = AddStep.List;
            ShowToast("Undone. The zips are still there.", "Ok");
            await RescanAsync();
        }
        catch (Exception ex) when (ex is PackError or IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            Log("undo failed: " + ex.Message, "Bad");
            PackFinish(p, false, "Not undone", ex.Message, ("Close", true, ClosePackPanel));
        }
    }

    /// <summary>A pack whose undo failed is still installed: its cards come back.</summary>
    async Task ShowCardsAgainAsync(string id)
    {
        if (_catalog == null || _packs.FirstOrDefault(x => x.Info.Id == id) is not { } pack || _catalog.Groups.Any(g => g.PackId == id)) return;
        if (await Task.Run(() => LoadPackCatalog(pack)) is { } cat) AddGroupCards(AddPackGroups(pack, cat));
    }

    /// <summary>After a pack is gone: the tabs, title links and the loadout card follow the packs left (as after a Remove).</summary>
    void PacksGone(InstalledPack gone)
    {
        if (_edition != null)
        {
            var merged = MergedPacksEdition();
            _edition.Groups = merged.Groups; _edition.Tabs = merged.Tabs; _edition.Discord = merged.Discord; _edition.Nexus = merged.Nexus;
            foreach (var (tab, key) in TabKeys)
                if (!_edition.ShowsTab(key)) tab.Visibility = Visibility.Collapsed;
            ShowCommunity();
        }
        if (gone.Info.Loadout && gone.Root == _dataRoot)
        {
            var other = _packs.FirstOrDefault(x => x.Info.Loadout);
            _dataRoot = other?.Root;
            if (other == null) ShowLoadoutCards(false);
        }
        HomeEmpty();
    }

    // ---------- small parts ----------

    static StackPanel Row(params UIElement[] parts)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var p in parts) sp.Children.Add(p);
        return sp;
    }

    TextBlock Dim(string text) => new() { Text = text, Foreground = Brush("Dim"), FontSize = 12, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

    Button Button(string text, string tag, bool primary, Action click)
    {
        var b = new Button { Style = (Style)FindResource(primary ? "BtnPri" : "Btn"), Content = text, Padding = new Thickness(16, 8, 16, 8), Tag = tag };
        System.Windows.Automation.AutomationProperties.SetAutomationId(b, "add." + tag);
        b.Click += (_, _) => click();
        return b;
    }

    Button Link(string text, string tag, Action click)
    {
        var b = Button(text, tag, false, click);
        b.Background = Brushes.Transparent;
        b.BorderThickness = new Thickness(0);
        b.Foreground = Brush("Acc");
        b.Padding = new Thickness(8, 4, 8, 4);
        return b;
    }

    Button IconButton(string icon, string tip, string tag, Action click)
    {
        var b = Link("", tag, click);
        b.Content = IconPath(icon, "Dim", 0.8);
        b.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        return b;
    }
}
