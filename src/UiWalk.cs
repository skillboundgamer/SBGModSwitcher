#if SBG_DEV
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;
using ShapePath = System.Windows.Shapes.Path;

namespace ModSwitcher2;

public partial class App
{
    /// <summary>--ui-walk OUT APPDATA GAME: the click-everything walk of the window (dev build only). OUT is the report file
    /// (JSON). GAME must be a sandbox game folder (sbg_sandbox.txt), else exit code 2 (StartDevRun, PlayerCheck.cs).
    /// Exit code 0 = every control passed, 1 = at least one failure, 3 = VOID (nothing was checked).</summary>
    void StartUiWalk(string outPath, string appData, string game)
    {
        UiWalkGuard.Attach(this);   // before the window exists: binding errors and exceptions of the start count too
        StartDevRun("--ui-walk", outPath, appData, game, w => w.RunUiWalkAsync(outPath));
    }
}

public partial class MainWindow
{
    internal Task<int> RunUiWalkAsync(string outPath) => new UiWalker(this, outPath).RunAsync();
}

/// <summary>What went wrong while the walk ran, and the guard that keeps native dialogs off the screen.</summary>
static class UiWalkGuard
{
    public sealed class Problem { public string Kind { get; set; } = ""; public string Text { get; set; } = ""; public string During { get; set; } = ""; }
    public static readonly List<Problem> Problems = new();
    public static readonly List<string> Dialogs = new();
    public static volatile string During = "start";

    /// <summary>Messages the unchanged app already gives, with why each is harmless. Anything else fails the walk.</summary>
    static readonly (string Kind, string[] Parts, string Why)[] Known =
    {
        ("binding", new[] { "ComboBoxItem", "AncestorType='System.Windows.Controls.ItemsControl'", "ContentAlignment" },
         "WPF's own combo box style, when a list is emptied and filled again"),
    };
    public static readonly SortedDictionary<string, int> KnownSeen = new();

    public static void Add(string kind, string text)
    {
        lock (Problems)
        {
            if (Known.FirstOrDefault(k => k.Kind == kind && k.Parts.All(text.Contains)) is { Why: { } why })
            {
                KnownSeen[why] = KnownSeen.GetValueOrDefault(why) + 1;
                return;
            }
            if (Problems.Count >= 200) return;
            text = text.Length > 900 ? text[..900] : text;
            if (Problems.Any(p => p.Kind == kind && p.Text == text && p.During == During)) return;
            Problems.Add(new Problem { Kind = kind, Text = text, During = During });
            Console.Error.WriteLine($"ui-walk problem [{kind}] during {During}: {text.Replace('\n', ' ')}");
        }
    }

    sealed class Listener(string kind) : TraceListener
    {
        readonly StringBuilder _b = new();
        public override void Write(string? message) => _b.Append(message);
        public override void WriteLine(string? message) { _b.Append(message); Add(kind, _b.ToString()); _b.Clear(); }
    }

    public static void Attach(Application app)
    {
        PresentationTraceSources.Refresh();
        foreach (var (source, kind) in new[] { (PresentationTraceSources.DataBindingSource, "binding"), (PresentationTraceSources.ResourceDictionarySource, "resource") })
        {
            source.Listeners.Add(new Listener(kind));
            source.Switch.Level = SourceLevels.Warning;
        }
        app.DispatcherUnhandledException += (_, e) => { Add("exception", e.Exception.ToString()); e.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, e) => { Add("exception", "unobserved: " + e.Exception); e.SetObserved(); };
        StartDialogGuard();
        // the in-window dialog: recorded, and answered "no" like a message box by the guard
        MainWindow.DialogAnswer = (title, text) => { lock (Dialogs) Dialogs.Add($"{title} :: {text.Replace('\n', ' ')}"); return false; };
    }

    // ---------- native dialogs of this process: off the screen, never activated, recorded, closed ----------

    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    delegate bool EnumProc(IntPtr h, IntPtr p);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr h, int id);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);

    static HookProc? _hook;   // kept alive while the hook lives

    static string Class(IntPtr h) { var s = new StringBuilder(64); GetClassName(h, s, 64); return s.ToString(); }
    static string Title(IntPtr h) { var s = new StringBuilder(1024); GetWindowText(h, s, 1024); return s.ToString(); }

    static void StartDialogGuard()
    {
        // WH_CBT on the UI thread: a dialog is moved off screen and made transparent, and it never takes the focus
        _hook = (code, w, l) =>
        {
            if (code == 5 /* HCBT_ACTIVATE */ && Class(w) == "#32770")
            {
                SetWindowLong(w, -20 /* GWL_EXSTYLE */, GetWindowLong(w, -20) | 0x80000 /* WS_EX_LAYERED */);
                SetLayeredWindowAttributes(w, 0, 0, 2 /* LWA_ALPHA */);
                SetWindowPos(w, IntPtr.Zero, -30000, 0, 0, 0, 0x0001 | 0x0004 | 0x0010 /* NOSIZE NOZORDER NOACTIVATE */);
                return (IntPtr)1;   // do not activate
            }
            return CallNextHookEx(IntPtr.Zero, code, w, l);
        };
        SetWindowsHookEx(5 /* WH_CBT */, _hook, IntPtr.Zero, GetCurrentThreadId());
        var pid = Environment.ProcessId;
        new Thread(() =>
        {
            var seen = new HashSet<IntPtr>();
            while (true)
            {
                Thread.Sleep(150);
                var found = new List<IntPtr>();
                EnumWindows((h, _) => { GetWindowThreadProcessId(h, out var p); if (p == pid && Class(h) == "#32770") found.Add(h); return true; }, IntPtr.Zero);
                foreach (var h in found)
                {
                    if (seen.Add(h))
                    {
                        var parts = new List<string>();
                        bool files = false;
                        EnumChildWindows(h, (c, _) =>
                        {
                            if (Class(c) == "DUIViewWndClassName") files = true;
                            if (Class(c) is "Static" or "Button" && Title(c) is { Length: > 0 } t) parts.Add(t.Replace('\n', ' '));
                            return true;
                        }, IntPtr.Zero);
                        lock (Dialogs) Dialogs.Add($"{Title(h)} :: {string.Join(" | ", parts)}");
                        if (files) Add("walk", "a file dialog opened although the code check let the click through: " + Title(h));
                        Thread.Sleep(100);
                    }
                    // the safest answer: Cancel, else No, else OK
                    int id = GetDlgItem(h, 2) != IntPtr.Zero ? 2 : GetDlgItem(h, 7) != IntPtr.Zero ? 7 : 1;
                    PostMessage(h, 0x0111 /* WM_COMMAND */, id, GetDlgItem(h, id));
                }
                seen.RemoveWhere(h => !found.Contains(h));
            }
        }) { IsBackground = true, Name = "ui-walk dialog guard" }.Start();
    }
}

/// <summary>
/// What a click can reach, read from the compiled code (IL) of its handlers: a click that would open a browser, Explorer,
/// a file dialog, write the clipboard, close the app or search for the real game is not made. It does not depend on the
/// button's words or name, so a new or renamed button is judged the same way.
/// </summary>
static class UiWalkReach
{
    static readonly Dictionary<short, OpCode> Ops =
        typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => o.Value);

    static IEnumerable<(OpCode Op, int Token)> Read(MethodBase m)
    {
        var il = m.GetMethodBody()?.GetILAsByteArray();
        if (il == null) yield break;
        for (int i = 0; i < il.Length;)
        {
            short v = il[i++];
            if (v == 0xFE) v = unchecked((short)(0xFE00 | il[i++]));
            var op = Ops[v];
            int size = op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, i),
                _ => 4,
            };
            yield return (op, size == 4 ? BitConverter.ToInt32(il, i) : 0);
            i += size;
        }
    }

    static MethodBase? Method(MethodBase inside, int token)
    {
        try
        {
            return inside.Module.ResolveMethod(token, inside.DeclaringType?.GetGenericArguments(),
                                               inside is MethodInfo { IsGenericMethod: true } mi ? mi.GetGenericArguments() : null);
        }
        catch (Exception) { return null; }
    }

    static string? Danger(MethodBase m)
    {
        var t = m.DeclaringType;
        if (t == typeof(Process) && m.Name == "Start") return "opens a web page or Explorer";
        if (t == typeof(Clipboard) && m.Name.StartsWith("Set")) return "writes the clipboard";
        if (t?.Namespace == "Microsoft.Win32" && m.Name == "ShowDialog") return "opens a file dialog";
        if (t?.Name == "GameLocator" && m.Name == "Detect") return "searches this PC for the real game";
        if (t == typeof(Application) && m.Name == "Shutdown") return "closes the app";
        if (t == typeof(Window) && m.Name is "Close" or "set_WindowState") return "closes or hides the window";
        return null;
    }

    /// <summary>Does the next call after a delegate was made run it (Task.Run, Invoke, LINQ)? A delegate that is only
    /// stored (a button made by the clicked code) is not reached by this click.</summary>
    static bool RunsDelegate(MethodBase callee) => callee.Name is "Run" or "Invoke" or "InvokeAsync" or "BeginInvoke" or "StartNew"
        or "Select" or "Where" or "Any" or "All" or "ForEach" or "FirstOrDefault" or "Count";

    /// <summary>The reasons why a click that runs these handlers must not be made (empty = it may).</summary>
    public static List<string> Scan(IEnumerable<Delegate> handlers, object window)
    {
        var ours = typeof(MainWindow).Assembly;
        var queue = new Queue<(MethodBase Method, int Depth)>();
        var seen = new HashSet<MethodBase>();
        var found = new SortedSet<string>();

        void AddMethod(MethodBase m, int depth)
        {
            if (Danger(m) is { } why)
            {
                // a file dialog far down a long chain is a question the app asks only in some cases: the dialog guard handles it
                if (depth <= 3 || why != "opens a file dialog") found.Add(why);
                return;
            }
            if (m.Module.Assembly != ours || depth > 7) return;
            if (m.GetCustomAttribute<AsyncStateMachineAttribute>() is { } a
                && a.StateMachineType.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) is { } move) m = move;
            if (seen.Add(m)) queue.Enqueue((m, depth));
        }

        void AddDelegate(Delegate d, int depth)
        {
            foreach (var one in d.GetInvocationList())
            {
                AddMethod(one.Method, depth);
                // a closure that holds another delegate (a button helper): that one runs too
                if (one.Target is { } t && t != window && t.GetType().IsDefined(typeof(CompilerGeneratedAttribute)))
                    foreach (var f in t.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                        if (f.GetValue(t) is Delegate inner && depth < 6) AddDelegate(inner, depth + 1);
            }
        }

        foreach (var h in handlers) AddDelegate(h, 0);
        while (queue.Count > 0)
        {
            var (method, depth) = queue.Dequeue();
            MethodBase? made = null;   // the delegate target loaded last, waiting to see who takes it
            foreach (var (op, token) in Read(method))
            {
                if (op == OpCodes.Ldftn || op == OpCodes.Ldvirtftn) { made = Method(method, token); continue; }
                if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj)
                {
                    if (Method(method, token) is not { } callee) continue;
                    if (op == OpCodes.Newobj && typeof(Delegate).IsAssignableFrom(callee.DeclaringType)) continue;   // making the delegate
                    if (made != null && RunsDelegate(callee)) AddMethod(made, depth + 1);
                    made = null;
                    AddMethod(callee, depth + 1);
                }
                else if (op == OpCodes.Ldfld)
                {
                    try
                    {
                        var f = method.Module.ResolveField(token);
                        if (f != null && f.DeclaringType == typeof(MainWindow) && typeof(Delegate).IsAssignableFrom(f.FieldType)
                            && f.GetValue(window) is Delegate now && depth < 6) AddDelegate(now, depth + 1);
                    }
                    catch (Exception) { }
                }
            }
        }
        return found.ToList();
    }
}

/// <summary>
/// The walk (switcher revamp batch A, hidden --ui-walk, dev build, sandbox only). It crawls the real window: every page of
/// the sidebar, then every control it sees. A click that shows new controls (a panel, a step, a sub tab) queues them, with
/// the clicks that lead there. Each control gets one inventory row (stable key, type, text, tooltip, enabled, size) and is
/// clicked once; what changed is recorded; then edits, panels, settings and sandbox files are put back.
/// Members of the window are read by name (reflection, FindName), so a rewritten page does not stop the build.
/// </summary>
sealed class UiWalker
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    const int MaxPath = 7;
    /// <summary>Families of rows that only differ by their data: only the first few are clicked.</summary>
    static readonly (string Prefix, int Max)[] Families = { ("loadout.chip.", 2), ("home.active.chip.", 3) };

    sealed class Row
    {
        public string Key { get; set; } = "";
        public string Id { get; set; } = "";
        public string View { get; set; } = "";
        public string Type { get; set; } = "";
        public string Text { get; set; } = "";
        public string Tooltip { get; set; } = "";
        public bool Enabled { get; set; }
        public string Size { get; set; } = "";
        public string Status { get; set; } = "seen";   // clicked | not clicked | disabled | seen | lost | not reached
        public string Why { get; set; } = "";
        public bool Ok { get; set; } = true;
        public List<string> Effects { get; set; } = new();
        public List<string> Path { get; set; } = new();
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? Options { get; set; }
    }
    sealed class Found { public required FrameworkElement El; public required string Key, View, Type; }
    sealed record Job(string Key, List<string> Path, string Page, string Suffix = "");
    sealed class SearchRow
    {
        public string Title { get; set; } = ""; public string Target { get; set; } = ""; public string Tab { get; set; } = "";
        public bool Ok { get; set; } = true; public string Note { get; set; } = "";
    }
    sealed class KeyRow { public string Key { get; set; } = ""; public bool Ok { get; set; } = true; public string Note { get; set; } = ""; }
    sealed class Snap
    {
        public string Pending = "", Page = "", Panels = "", Activity = "", Focus = "", Settings = "";
        public int Toasts, Dialogs;
        public Dictionary<string, (long, long)> Files = new();
        public List<string> Screen = new();
    }

    readonly MainWindow W;
    readonly string _out, _snapDir, _game, _appData;
    readonly List<Row> _rows = new();
    readonly Dictionary<string, Row> _byKey = new();
    readonly HashSet<string> _walked = new(), _queued = new();
    readonly Queue<Job> _jobs = new();
    readonly List<Job> _later = new();               // clicks that change what is installed: after everything else
    readonly List<SearchRow> _search = new();
    readonly List<KeyRow> _keys = new();
    readonly Dictionary<string, List<string>> _tabOrder = new();
    readonly List<string> _notes = new();
    readonly Dictionary<object, object?> _parent = new(ReferenceEqualityComparer.Instance);
    Dictionary<string, (long, long)> _files0 = new();
    string _settings0 = "", _pending0 = "";
    bool _loOn0, _loBreaching0;
    readonly Stopwatch _clock = Stopwatch.StartNew();

    public UiWalker(MainWindow w, string outPath)
    {
        W = w;
        _out = Path.GetFullPath(outPath);
        _snapDir = _out + ".snap";
        _appData = Path.GetFullPath(AppSettings.Dir);
        _game = Path.GetFullPath(Settings.GamePath!);
    }

    // ---------- the window, by name ----------

    object? F(string name) => typeof(MainWindow).GetField(name, Any)?.GetValue(W);
    void SetF(string name, object? value) => typeof(MainWindow).GetField(name, Any)?.SetValue(W, value);
    bool Flag(string name) => F(name) is true;
    static object? Prop(object o, string name) =>
        o.GetType().GetProperty(name, Any) is { } p ? p.GetValue(o) : o.GetType().GetField(name, Any)?.GetValue(o);
    AppSettings Settings => (AppSettings)typeof(MainWindow).GetField("_settings", Any)!.GetValue(W)!;
    T? El<T>(string name) where T : class => W.FindName(name) as T;
    bool Shown(string name) => W.FindName(name) is UIElement u && u.Visibility == Visibility.Visible;

    void Call(string name, params object?[] args)
    {
        var m = typeof(MainWindow).GetMethods(Any).FirstOrDefault(x => x.Name == name && x.GetParameters().Length == args.Length);
        if (m == null) { UiWalkGuard.Add("walk", $"the window has no method {name} ({args.Length} arguments)"); return; }
        try { m.Invoke(W, args); }
        catch (TargetInvocationException e) { UiWalkGuard.Add("exception", name + ": " + e.InnerException); }
    }

    static RoutedEventArgs Ev() => new();

    // ---------- waiting ----------

    /// <summary>Until the dispatcher is idle, at most 1 s: an endless animation must not hang the walk.</summary>
    async Task Idle() => await Task.WhenAny(W.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task, Task.Delay(1000));

    bool Busy() => Flag("_modChecking") || Flag("_otherLoaderBusy") || Flag("_itemsBuilding") || Flag("_loaderBusy") || Flag("_restoring")
                   || Flag("_cleanBusy") || Flag("_setupBusy") || Flag("_applying") || Flag("_proofReading");

    async Task Settle(int ms = 60)
    {
        await Idle();
        for (int i = 0; i < 1500 && Busy(); i++) await Task.Delay(20);
        if (Busy()) UiWalkGuard.Add("timeout", "the window was still busy after 30 s");
        await Task.Delay(ms);
        for (int i = 0; i < 500 && Busy(); i++) await Task.Delay(20);
        await Idle();
        W.UpdateLayout();
    }

    // ---------- finding controls ----------

    static readonly RoutedEvent[] MouseEvents =
    {
        UIElement.MouseLeftButtonDownEvent, UIElement.MouseLeftButtonUpEvent, UIElement.PreviewMouseLeftButtonDownEvent,
        UIElement.PreviewMouseLeftButtonUpEvent, UIElement.MouseDownEvent, UIElement.MouseUpEvent,
    };

    static List<Delegate> Handlers(UIElement el, RoutedEvent ev)
    {
        var store = typeof(UIElement).GetProperty("EventHandlersStore", Any)!.GetValue(el);
        if (store == null) return new();
        var get = store.GetType().GetMethod("GetRoutedEventHandlers", Any)!;
        return (get.Invoke(store, new object[] { ev }) as RoutedEventHandlerInfo[])?.Select(i => i.Handler).ToList() ?? new();
    }

    static List<Delegate> ClickHandlers(FrameworkElement el)
    {
        RoutedEvent[] events = el switch
        {
            ButtonBase => new[] { ButtonBase.ClickEvent, ToggleButton.CheckedEvent, ToggleButton.UncheckedEvent },
            ComboBox => new[] { Selector.SelectionChangedEvent },
            TextBox => new[] { TextBoxBase.TextChangedEvent },
            _ => MouseEvents,
        };
        return events.SelectMany(e => Handlers(el, e)).ToList();
    }

    static bool IsControl(FrameworkElement el) =>
        el is ButtonBase or ComboBox or TextBox
        || el is not (Window or ScrollViewer) && MouseEvents.Any(e => Handlers(el, e).Count > 0);

    static IEnumerable<object> Children(DependencyObject d)
    {
        if (d is not ItemsControl { ItemsSource: not null } list || d is ComboBox) return LogicalTreeHelper.GetChildren(d).Cast<object>();
        var items = list.Items.Cast<object>().ToList();
        // rows made from data (the Add mods list): the ones on screen, as their view elements
        return items.FirstOrDefault() is not MainWindow.AddRow ? items
            : items.Select(i => RowView(list.ItemContainerGenerator.ContainerFromItem(i))).OfType<object>();
    }

    static DependencyObject? RowView(DependencyObject? d)
    {
        if (d is null or MainWindow.AddRowView) return d;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (RowView(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    /// <summary>The controls a player can reach under this root now (logical tree, so also list rows that are scrolled away).</summary>
    void Collect(DependencyObject root, List<FrameworkElement> into)
    {
        if (root is UIElement u && u.Visibility != Visibility.Visible) return;
        if (root is FrameworkElement fe && IsControl(fe))
        {
            into.Add(fe);
            if (fe is ButtonBase or ComboBox or TextBox) return;
        }
        foreach (var child in Children(root).OfType<DependencyObject>())
        {
            _parent[child] = root;
            Collect(child, into);
        }
    }

    /// <summary>An open panel on top of the page, or null: only its controls can be clicked then.</summary>
    FrameworkElement? TopOverlay() =>
        F("_report") as FrameworkElement   // the report panel is built in code, it has no name
        ?? new[] { "Disclaimer", "PackOverlay", "GuideOverlay", "ModSheetLayer" }.Where(Shown).Select(n => El<FrameworkElement>(n)).FirstOrDefault();

    IEnumerable<DependencyObject> Ancestors(object el)
    {
        object? d = el;
        for (int i = 0; i < 60 && d != null; i++)
        {
            if (d is DependencyObject o) yield return o;
            d = _parent.TryGetValue(d, out var p) && p != null ? p
                : d is DependencyObject x ? LogicalTreeHelper.GetParent(x) ?? (x is Visual v ? VisualTreeHelper.GetParent(v) : null) : null;
        }
    }

    static string TabName(RadioButton t) =>
        AutomationProperties.GetAutomationId(t) is { Length: > 0 } id ? id.Split('.').Last() : t.Name;

    List<RadioButton> PageTabs()
    {
        var found = new List<FrameworkElement>();
        // the sidebar, with the four mod tabs (a strip on the Mods page, hidden on the others) where its Mods button is
        foreach (var n in new[] { "TabOverview", "TabBoss", "TabCompanions", "TabValhalla", "TabTweaks", "TabAdd", "TabHelp", "TabSettings" })
            if (El<RadioButton>(n) is { Visibility: Visibility.Visible } t) found.Add(t);
        return found.OfType<RadioButton>().ToList();
    }

    string PageId()
    {
        var tab = PageTabs().FirstOrDefault(t => t.IsChecked == true);
        return tab == null ? "page" : TabName(tab);
    }

    string ViewOf(FrameworkElement el)
    {
        foreach (var a in Ancestors(el))
        {
            if (a is not FrameworkElement f) continue;
            if (ReferenceEquals(f, F("_report"))) return "report";
            switch (f.Name)
            {
                case "Rail" or "ModTabs": return "rail";
                case "Header" or "WinButtons": return "top";
                case "Disclaimer": return "disclaimer";
                case "PackOverlay": return "pack";
                case "GuideOverlay": return "guide" + (F("_guideStep") is int s ? s : 0);
                case "SearchPanel": return "search";
                case "ModSheetLayer": return "sheet";
                case "ApplyBar": return "applybar";
                case "ActivityList": return "activity";
                case "Banner": return "banner";
                case "PageScroll" or "SearchBox" or "ViewOverview": return PageId();
            }
            if (AutomationProperties.GetAutomationId(f).StartsWith("top.")) return "top";
        }
        return "shell";
    }

    static string TextOf(TextBlock t)
    {
        var s = t.Text;
        if (s.Length == 0) s = new TextRange(t.ContentStart, t.ContentEnd).Text;
        return s.Replace("\r", "").Replace('\n', ' ');
    }

    static string TextIn(object? o) => o switch
    {
        null => "",
        string s => s.Replace("\r", "").Replace('\n', ' '),
        TextBlock t => TextOf(t),
        ComboBoxItem c => TextIn(c.Content),
        DependencyObject d => string.Join(" ", LogicalTreeHelper.GetChildren(d).Cast<object>().Select(TextIn).Where(x => x.Length > 0)),
        _ => "",
    };

    static string Caption(FrameworkElement el)
    {
        var text = el switch
        {
            TextBox => "",
            ComboBox c => TextIn(c.SelectedItem),
            ContentControl c => TextIn(c.Content),
            _ => TextIn(el),
        };
        if (text.Length == 0) text = AutomationProperties.GetName(el);
        return text.Length > 120 ? text[..120] : text;
    }

    static TextBlock? FirstHeading(object o)
    {
        if (o is TextBlock t) return t.FontWeight.ToOpenTypeWeight() >= 600 && TextOf(t).Length > 1 ? t : null;
        if (o is ButtonBase) return null;
        if (o is DependencyObject d)
            foreach (var c in LogicalTreeHelper.GetChildren(d).Cast<object>())
                if (FirstHeading(c) is { } hit) return hit;
        return null;
    }

    /// <summary>The heading a control sits under (its card or panel), for controls without an id of their own.</summary>
    string Heading(FrameworkElement el)
    {
        int up = 0;
        foreach (var a in Ancestors(el).Skip(1))
        {
            if (++up > 5) break;
            if (a is FrameworkElement { Name: "PageScroll" or "ViewOverview" or "PackOverlay" or "GuideOverlay" }) break;
            if (a is Border && FirstHeading(a) is { } h) return TextOf(h);
        }
        return "";
    }

    /// <summary>Keys for controls the code builds at run time (they carry no automation id): by their data.</summary>
    Dictionary<object, string> KnownKeys()
    {
        var map = new Dictionary<object, string>(ReferenceEqualityComparer.Instance);
        void Put(object? el, string key) { if (el != null) map[el] = key; }
        var names = new Dictionary<string, string>();
        if (F("_cards") is IDictionary cards)
            foreach (DictionaryEntry e in cards)
            {
                if (Prop(e.Value!, "Group") is { } g && Prop(g, "Name") is string n) names[n] = (string)e.Key;
                if (Prop(e.Value!, "Presets") is IEnumerable presets)
                {
                    int i = 0;
                    foreach (var p in presets) Put((p is ITuple t ? t[0] as FrameworkElement : Prop(p, "Box") as FrameworkElement)?.Parent, $"mod.{e.Key}.preset.{i++}");
                }
            }
        if (F("_loRows") is IDictionary glyphs)
            foreach (DictionaryEntry e in glyphs)
                foreach (var row in (IEnumerable)e.Value!) Put(Prop(row, "Button"), $"loadout.glyph.{e.Key}");
        if (F("_loKinds") is Panel kinds)
            foreach (var b in kinds.Children.OfType<Button>())
                if (b.Content is Border { Tag: string tag }) Put(b, "loadout.kind." + (tag.Length == 0 ? "all" : tag));
        if (F("_loChosen") is Panel chosen)
            foreach (var b in chosen.Children.OfType<Button>())
                if (b.Tag is string name) Put(b, "loadout.chip." + name);
        if (F("_loCombos") is IDictionary slots)
            foreach (DictionaryEntry e in slots) Put(e.Value, $"loadout.slot.{e.Key}");
        if (F("_loBurdenCombos") is Array burdens)
            for (int i = 0; i < burdens.Length; i++) Put(burdens.GetValue(i), $"loadout.burden.{i + 1}");
        foreach (var (field, key) in new[]
                 {
                     ("_loSearch", "loadout.search"), ("_loSwitch", "loadout.switch"), ("_loBreaching", "loadout.breaching"),
                     ("_namesMode", "tweaks.names.mode"), ("_namesText", "tweaks.names.text"), ("_msgsSwitch", "tweaks.msgs"),
                     ("_speedBtn", "tweaks.speed.reset"), ("_langBox", "settings.items.language"), ("_updSwitch", "settings.updates"),
                 })
            Put(F(field), key);
        if (El<Panel>("ActiveChips") is { } chips)
            foreach (var b in chips.Children.OfType<ButtonBase>())
                if (b.Content is Panel p && p.Children.OfType<TextBlock>().FirstOrDefault() is { } t)
                    Put(b, "home.active.chip." + (names.TryGetValue(TextOf(t), out var gid) ? gid : TextOf(t)));
        if (F("_guideDots") is IEnumerable dots)
        {
            int i = 0;
            foreach (var d in dots) Put(d is ITuple t ? t[0] : null, $"guide.dot.{i++}");
        }
        return map;
    }

    string TypeOf(FrameworkElement el, string key, string view) => el switch
    {
        RadioButton => view == "rail" ? "tab" : "radio",
        CheckBox => "checkbox",
        ToggleButton => "toggle",
        ButtonBase b when key.Contains(".preset.") => b.Content is Border { Child: StackPanel { Width: 72 } } ? "tile" : "preset",
        ButtonBase when key.StartsWith("home.active.chip.") => "chip",
        ButtonBase b when ReferenceEquals(b.Style, W.TryFindResource("Chip")) => "chip",
        ButtonBase b when ReferenceEquals(b.Style, W.TryFindResource("ThLink")) => "link",
        ButtonBase b when b.Content is Border => "pill",
        ButtonBase => "button",
        ComboBox => "combo",
        TextBox => "textbox",
        _ => "clickable",
    };

    /// <summary>Every control a player can reach now, with its stable key.</summary>
    List<Found> Discover()
    {
        W.UpdateLayout();
        _parent.Clear();
        var list = new List<FrameworkElement>();
        var top = TopOverlay();
        Collect(top ?? (DependencyObject)W.Content, list);
        var known = KnownKeys();
        var counts = new Dictionary<string, int>();
        var res = new List<Found>();
        foreach (var el in list)
        {
            // the search results and the layer behind them are walked by the search part
            if (el.Name == "SearchScrim" || Ancestors(el).Any(a => a is FrameworkElement { Name: "SearchPanel" })) continue;
            if (!el.IsVisible && !Ancestors(el).Any(a => a is ItemsControl { ItemsSource: not null, IsVisible: true })) continue;
            var view = ViewOf(el);
            string key;
            var id = AutomationProperties.GetAutomationId(el);
            if (id.Length > 0) key = id;
            else if (known.TryGetValue(el, out var k)) key = k;
            else
            {
                var type = TypeOf(el, "", view);
                var cap = Caption(el);
                if (cap.Length == 0 && el is TextBox or ComboBox) cap = el.ToolTip as string ?? "";
                if (view.StartsWith("guide") && el is not (ButtonBase or ComboBox or TextBox)) cap = "zone";
                key = view == "pack" || view.StartsWith("guide") ? $"{view}|{type}|{cap}" : $"{view}|{type}|{Heading(el)}|{cap}";
            }
            int n = counts.GetValueOrDefault(key);
            counts[key] = n + 1;
            if (n > 0) key += $"#{n + 1}";
            res.Add(new Found { El = el, Key = key, View = view, Type = TypeOf(el, key, view) });
        }
        return res;
    }

    Row RowFor(Found f, string suffix, List<string> path)
    {
        var key = f.Key + suffix;
        if (!_byKey.TryGetValue(key, out var row))
        {
            row = new Row { Key = key, Id = AutomationProperties.GetAutomationId(f.El), View = f.View, Type = f.Type, Path = path.ToList() };
            _byKey[key] = row;
            _rows.Add(row);
            Describe(row, f.El);
        }
        else if (row.Status == "disabled" && f.El.IsEnabled) { Describe(row, f.El); row.Status = "seen"; row.Path = path.ToList(); }
        return row;
    }

    static void Describe(Row row, FrameworkElement el)
    {
        row.Text = el is TextBox t ? t.Text : Caption(el);
        row.Tooltip = el.ToolTip is string s ? s.Replace("\r", "").Replace('\n', ' ') : TextIn(el.ToolTip);
        row.Enabled = el.IsEnabled;
        row.Size = el.IsVisible && el.ActualHeight > 0 ? $"{el.ActualWidth:0}x{el.ActualHeight:0}" : "scrolled away";
        if (el is ComboBox c)
        {
            var all = c.Items.Cast<object>().Select(TextIn).ToList();
            row.Options = all.Count > 40 ? all.Take(40).Append($"... {all.Count - 40} more").ToList() : all;
        }
    }

    /// <summary>Record every control in view and queue the ones not clicked yet.</summary>
    void Queue(List<Found> found, List<string> path, string page)
    {
        foreach (var f in found)
        {
            // many equal rows that only differ by their data: the first ones stand for all, the rest are not listed
            var family = Families.FirstOrDefault(x => f.Key.StartsWith(x.Prefix));
            if (family.Prefix != null && !_queued.Contains(f.Key) && _queued.Count(k => k.StartsWith(family.Prefix)) >= family.Max) continue;
            var row = RowFor(f, "", path);
            if (!f.El.IsEnabled) { if (row.Status == "seen" && !_queued.Contains(f.Key)) row.Status = "disabled"; continue; }
            if (_walked.Contains(f.Key) || _queued.Contains(f.Key) || path.Count >= MaxPath) continue;
            _queued.Add(f.Key);
            _jobs.Enqueue(new Job(f.Key, path.ToList(), page));
        }
    }

    // ---------- snapshots ----------

    static string Col(Brush? b) => b switch
    {
        null => "-",
        SolidColorBrush s => s.HasAnimatedProperties ? "~" : s.Color.ToString(),
        _ => "brush",
    };

    static void Screen(DependencyObject d, double x, double y, List<string> into)
    {
        if (d is UIElement u && u.Visibility != Visibility.Visible) return;
        if (d is FrameworkElement { Name: "Toast" or "ActivityList" or "ActivityLast" }) return;
        if (d is Visual v) { var o = VisualTreeHelper.GetOffset(v); x += o.X; y += o.Y; }
        string? line = d switch
        {
            TextBlock t => $"text '{TextOf(t)}' {Col(t.Foreground)} {t.FontWeight}",
            Border b => $"box {Col(b.Background)} {Col(b.BorderBrush)} {b.BorderThickness.Left}",
            ShapePath p => $"icon {Col(p.Stroke)} {Col(p.Fill)} {p.Data?.Bounds}",
            Shape s => $"shape {Col(s.Fill)} {Col(s.Stroke)}",
            ToggleButton t => $"check {t.IsChecked} {t.IsEnabled}",
            ButtonBase b => $"button {b.IsEnabled}",
            ComboBox c => $"combo {c.SelectedIndex} {c.IsEnabled} {c.Items.Count} '{TextIn(c.SelectedItem)}'",
            TextBox t => $"input '{t.Text}' {t.IsEnabled}",
            _ => null,
        };
        if (line != null)
        {
            if (d is UIElement { Opacity: < 1 } dim && !dim.HasAnimatedProperties) line += $" dim {dim.Opacity:0.00}";
            into.Add($"{x:0},{y:0} {line}");
        }
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(d); i < n; i++) Screen(VisualTreeHelper.GetChild(d, i), x, y, into);
    }

    Dictionary<string, (long, long)> Stat()
    {
        var res = new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { _game, _appData })
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories))
                if (f.Name != "activity.log") res[f.FullName] = (f.Length, f.LastWriteTimeUtc.Ticks);
        return res;
    }

    static List<string> FileDiff(Dictionary<string, (long, long)> a, Dictionary<string, (long, long)> b) =>
        a.Keys.Union(b.Keys, StringComparer.OrdinalIgnoreCase)
         .Where(k => !a.TryGetValue(k, out var x) || !b.TryGetValue(k, out var y) || x != y).OrderBy(k => k).ToList();

    string Backup(string file)
    {
        bool game = file.StartsWith(_game + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        return Path.Combine(_snapDir, game ? "game" : "appdata", Path.GetRelativePath(game ? _game : _appData, file));
    }

    string PendingText()
    {
        var parts = new List<string>();
        if (F("_pending") is IDictionary p) foreach (DictionaryEntry e in p) parts.Add($"{e.Key}={e.Value}");
        if (F("_extra") is IDictionary x) foreach (DictionaryEntry e in x) parts.Add((string)e.Key);
        if (typeof(MainWindow).GetProperty("LoadoutEdited", Any)?.GetValue(W) is true) parts.Add("loadout");
        parts.Sort(StringComparer.Ordinal);
        return string.Join(",", parts);
    }

    string FocusText(List<Found>? found = null)
    {
        var el = (Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(W)) as FrameworkElement;
        if (el == null || ReferenceEquals(el, W)) return "-";
        return found?.FirstOrDefault(f => f.El == el)?.Key
               ?? (AutomationProperties.GetAutomationId(el) is { Length: > 0 } id ? id : el.Name.Length > 0 ? el.Name : $"{el.GetType().Name} {Caption(el)}");
    }

    Snap Take()
    {
        W.UpdateLayout();
        var s = new Snap
        {
            Pending = PendingText(),
            Page = PageId() + " " + (El<TextBlock>("PageTitle")?.Text ?? ""),
            Panels = string.Join(",", new[] { "ApplyListBox", "ApplyDone", "GuideOverlay","PackOverlay", "Disclaimer", "SearchPanel", "ActivityList", "DropGlow", "ModSheetLayer" }.Where(Shown))
                     + (F("_report") != null ? ",Report" : "")
                     + (Shown("GuideOverlay") && F("_guideStep") is int g ? $" step {g}" : "")
                     // a card's drop-down list is a window of its own, the screen lines below never hold it
                     + (F("_modMenu") is Popup { IsOpen: true, Child: Border { Child: ScrollViewer { Content: Panel rows } } }
                        ? " menu: " + string.Join(" | ", rows.Children.OfType<Button>().Select(AutomationProperties.GetName)) : ""),
            Activity = El<TextBlock>("ActivityLast")?.Text ?? "",
            Focus = FocusText(),
            Settings = JsonSerializer.Serialize(Settings),
            Toasts = MainWindow.PlayerCheckToasts?.Count ?? 0,
            Files = Stat(),
        };
        lock (UiWalkGuard.Dialogs) s.Dialogs = UiWalkGuard.Dialogs.Count;
        Screen((DependencyObject)W.Content, 0, 0, s.Screen);
        return s;
    }

    static List<string> LineDiff(List<string> a, List<string> b)
    {
        var count = new Dictionary<string, int>();
        foreach (var l in b) count[l] = count.GetValueOrDefault(l) + 1;
        foreach (var l in a) count[l] = count.GetValueOrDefault(l) - 1;
        return count.Where(kv => kv.Value != 0).Select(kv => (kv.Value > 0 ? "+ " : "- ") + kv.Key).ToList();
    }

    /// <summary>What changed from a to b, one line per kind. noise = screen lines that change by themselves.</summary>
    static List<string> Diff(Snap a, Snap b, HashSet<string> noise)
    {
        var res = new List<string>();
        if (a.Pending != b.Pending) res.Add("edits: " + (b.Pending.Length == 0 ? "none" : b.Pending));
        if (a.Page != b.Page) res.Add("page: " + b.Page);
        if (a.Panels != b.Panels) res.Add("panel: " + (b.Panels.Length == 0 ? "closed" : b.Panels));
        for (int i = a.Toasts; i < b.Toasts; i++) res.Add("toast: " + MainWindow.PlayerCheckToasts![i]);
        lock (UiWalkGuard.Dialogs) for (int i = a.Dialogs; i < b.Dialogs; i++) res.Add("dialog: " + UiWalkGuard.Dialogs[i]);
        if (a.Activity != b.Activity) res.Add("log: " + (b.Activity.Length > 160 ? b.Activity[..160] : b.Activity));
        if (a.Focus != b.Focus) res.Add("focus: " + b.Focus);
        var files = FileDiff(a.Files, b.Files);
        if (files.Count > 0) res.Add("files: " + string.Join(", ", files.Take(6).Select(f => Path.GetFileName(f))) + (files.Count > 6 ? $" +{files.Count - 6}" : ""));
        if (a.Settings != b.Settings) res.Add("settings changed");
        var screen = LineDiff(a.Screen, b.Screen).Where(l => !noise.Contains(l)).ToList();
        if (screen.Count > 0)
        {
            var shown = string.Join(" / ", screen.OrderBy(l => l.Contains(" text ") ? 0 : 1).Take(3));
            res.Add($"screen: {screen.Count} lines: " + (shown.Length > 240 ? shown[..240] : shown));
        }
        return res;
    }

    // ---------- putting things back ----------

    async Task CloseAll()
    {
        Call("CloseReport");  // the report panel (nothing happens when it is closed)
        if (Flag("_historyAll"))   // Help's History as at the start, else a replayed "Show all" closes it again
        {
            SetF("_historyAll", false);
            Call("ShowHistory");
        }
        Call("CloseSheet");   // the "More" panel of a mod card (nothing happens when it is closed)
        if (F("_modMenu") is Popup menu) menu.IsOpen = false;
        if (F("_openFolds") is HashSet<string> { Count: > 0 } folds)   // the Add mods page: its folds are closed as at the start,
        {                                                              // else a replayed click on a fold closes it again
            folds.Clear();
            Call("FillRows");
            Call("RenderAdd");
        }
        if (Flag("_listOpen") || F("_applied") != null)   // the Apply bar as at the start: list closed, no result line
        {
            SetF("_listOpen", false);
            SetF("_applied", null);
            Call("UpdatePendingUi");
        }
        if (Shown("PackOverlay") || Flag("_packBusy"))
        {
            if (El<Panel>("PackOverlay") is { } pack)
            {
                var found = new List<FrameworkElement>();
                Collect(pack, found);
                // a waiting question is answered with its Cancel / Close button, so no install stays half open
                var answer = found.OfType<Button>().FirstOrDefault(b => b.IsCancel && b.IsVisible)
                             ?? found.OfType<Button>().FirstOrDefault(b => b.IsVisible && TextIn(b.Content) is "Done" or "Close" or "Keep it");
                if (answer != null) SafeClick(answer);
                await Settle(40);
                await PackGone();
                pack.BeginAnimation(UIElement.OpacityProperty, null);
                pack.Visibility = Visibility.Collapsed;
                pack.Children.Clear();
            }
            SetF("_packBusy", false);
        }
        if (Shown("GuideOverlay") && El<Panel>("GuideOverlay") is { } guide)
        {
            guide.BeginAnimation(UIElement.OpacityProperty, null);
            guide.Visibility = Visibility.Collapsed;
            guide.Children.Clear();
        }
        if (El<UIElement>("Disclaimer") is { } disc) disc.Visibility = Visibility.Collapsed;
        foreach (var n in new[] { "MainArea", "Rail" })
            if (El<UIElement>(n) is { } e) e.IsEnabled = true;
        if (El<TextBox>("TopSearch") is { } top) top.Text = "";
        Call("SearchClose");
        FocusManager.SetFocusedElement(W, null);
        Keyboard.ClearFocus();
        if (Shown("ActivityList")) Call("ActivityToggle_Click", W, Ev());
        if (El<UIElement>("DropGlow") is { } glow) { glow.BeginAnimation(UIElement.OpacityProperty, null); glow.Visibility = Visibility.Collapsed; }
        HideToast();
    }

    /// <summary>After a panel was answered: the install has ended and the fade is over (at most 3 s). A walk is faster
    /// than a hand: a panel opened inside the old one's fade could be closed by it.</summary>
    async Task PackGone()
    {
        for (int i = 0; i < 150 && (Flag("_packBusy") || Shown("PackOverlay")); i++) await Task.Delay(20);
    }

    void HideToast()
    {
        if (El<UIElement>("Toast") is not { } t) return;
        t.BeginAnimation(UIElement.OpacityProperty, null);
        t.Visibility = Visibility.Collapsed;
    }

    void RestoreFiles()
    {
        foreach (var file in FileDiff(_files0, Stat()))
        {
            try
            {
                if (!_files0.ContainsKey(file)) { File.SetAttributes(file, FileAttributes.Normal); File.Delete(file); continue; }
                var copy = Backup(file);
                if (!File.Exists(copy)) { UiWalkGuard.Add("walk", "a big file changed and cannot be put back: " + file); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                if (File.Exists(file)) File.SetAttributes(file, FileAttributes.Normal);
                File.Copy(copy, file, true);
            }
            catch (Exception e) { UiWalkGuard.Add("walk", $"could not put back {file}: {e.Message}"); }
        }
    }

    async Task Reset()
    {
        UiWalkGuard.During = "reset";
        await CloseAll();
        Call("LoCloseEditor");   // a path may have left the loadout editor open
        // picks kept while the loadout is Off are no edit for Apply: they are put back too, else they pile up over the paths
        if (typeof(MainWindow).GetProperty("LoDirty", Any)?.GetValue(W) is true) Call("LoadLoadoutFromDisk");
        await Settle(10);
        if (PendingText() != _pending0)
        {
            Call("DiscardAll_Click", W, Ev());
            await Settle(20);
            if (PendingText() != _pending0)
            {
                // no game folder: the app cannot read the file, so Discard keeps the loadout picks
                if (F("_loSwitch") is CheckBox on) on.IsChecked = _loOn0;
                if (F("_loBreaching") is CheckBox breaching) breaching.IsChecked = _loBreaching0;
                await Settle(20);
                if (PendingText() != _pending0) UiWalkGuard.Add("walk", "an edit could not be dropped: " + PendingText());
            }
            HideToast();
        }
        if (FileDiff(_files0, Stat()).Count > 0 || JsonSerializer.Serialize(Settings) != _settings0)
        {
            RestoreFiles();
            var saved = JsonSerializer.Deserialize<AppSettings>(_settings0)!;
            foreach (var p in typeof(AppSettings).GetProperties().Where(p => p.CanWrite && p.GetSetMethod() is { IsStatic: false }))
                p.SetValue(Settings, p.GetValue(saved));
            (F("_restartPending") as IList)?.Clear();
            (F("_applyNotes") as IList)?.Clear();
            Call("RefreshStatus");
            await Settle(120);
            Call("LoadLoadoutFromDisk");
            Call("LoadTweaksFromDisk");
            Call("UpdateBanner");
            await Settle(40);
        }
        if (F("_restartPending") is IList { Count: > 0 } pend) { pend.Clear(); Call("UpdateBanner"); }
        SetF("_loCodeSkip", null);
        if (El<TextBox>("SearchText") is { Text.Length: > 0 } filter) filter.Text = "";
        if (F("_loSearch") is TextBox { Text.Length: > 0 } lo) lo.Text = "";
        if (F("_loKind") is string { Length: > 0 } && F("_loKinds") is Panel kinds
            && kinds.Children.OfType<Button>().FirstOrDefault(b => b.Content is Border { Tag: "" }) is { } all) SafeClick(all);
        El<ScrollViewer>("PageScroll")?.ScrollToTop();
        await Idle();
        W.UpdateLayout();
    }

    // ---------- clicking ----------

    /// <summary>What a mouse click does: a button's own OnClick (toggle, Click, command), else its mouse events.</summary>
    static void Click(FrameworkElement el)
    {
        switch (el)
        {
            case ButtonBase b:
                typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(b, null);
                break;
            case ComboBox c:
                for (int step = 1; step <= c.Items.Count; step++)
                {
                    int i = (Math.Max(c.SelectedIndex, 0) + step) % c.Items.Count;
                    if (i != c.SelectedIndex && c.Items[i] is not UIElement { IsEnabled: false }) { c.SelectedIndex = i; break; }
                }
                break;
            case TextBox t:
                t.Focus();
                if (!t.IsReadOnly) t.Text = t.Text == "s" ? "a" : "s";
                break;
            default:
                foreach (var ev in MouseEvents)
                    if (Handlers(el, ev).Count > 0)
                        el.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = ev, Source = el });
                break;
        }
    }

    void SafeClick(FrameworkElement el)
    {
        try { Click(el); }
        catch (TargetInvocationException e) { UiWalkGuard.Add("exception", e.InnerException?.ToString() ?? e.ToString()); }
        catch (Exception e) { UiWalkGuard.Add("exception", e.ToString()); }
    }

    async Task GoPage(string page)
    {
        if (PageTabs().FirstOrDefault(t => TabName(t) == page) is { IsChecked: not true } tab) tab.IsChecked = true;
        await Idle();
        W.UpdateLayout();
    }

    /// <summary>The page, then the clicks that lead to the control. "@..." = what only a drag or a file can start.</summary>
    async Task<bool> Go(string page, List<string> path)
    {
        await GoPage(page);
        foreach (var step in path)
        {
            UiWalkGuard.During = "path " + step;
            if (step.StartsWith('@')) { await Seed(step); continue; }
            var f = Discover().FirstOrDefault(x => x.Key == step);
            if (f == null || !f.El.IsEnabled) return false;
            SafeClick(f.El);
            await Settle(30);
        }
        return true;
    }

    string Zip(string name) => Path.Combine(_snapDir, name + ".zip");

    async Task Seed(string step)
    {
        switch (step)
        {
            case "@glow": Call("ShowDropGlow", true); break;
            case "@install": await Task.Delay(300); Call("InstallPackAsync", Zip("walk_pack")); await WaitPackButtons(); break;
            case "@badzip": await Task.Delay(300); Call("InstallPackAsync", Zip("walk_bad")); await WaitPackButtons(); break;
        }
        await Settle(60);
    }

    /// <summary>The install / remove panel waits for an answer: until it shows its buttons. <paramref name="mayClose"/>:
    /// a panel that closes instead ends the wait too.</summary>
    async Task WaitPackButtons(bool mayClose = false)
    {
        for (int i = 0; i < 1500; i++)
        {
            await Task.Delay(20);
            if (Shown("PackOverlay") && Discover().Any(f => f.View == "pack" && f.El is ButtonBase)) return;
            if (mayClose && !Shown("PackOverlay")) return;
        }
        UiWalkGuard.Add("timeout", $"the pack panel showed no button in 30 s (panel {(Shown("PackOverlay") ? "open" : "closed")}, "
                                   + $"busy {Flag("_packBusy")}, opacity {El<UIElement>("PackOverlay")?.Opacity:0.00})");
    }

    /// <summary>Why a control may show no effect (else that is a failure).</summary>
    string? Explained(Found f)
    {
        var el = f.El;
        if (el is RadioButton { IsChecked: true } && f.View == "rail") return "already on this page";
        if (f.Key.Split('.') is ["mod", var gid, "preset", var idx] && F("_active") is IDictionary active
            && active[gid] is int now && now == int.Parse(idx.Split('#')[0])) return "already the active choice";
        // the two faces of a card's switch lie on each other: while the mod is on, "turn it on" cannot be clicked
        if (f.Key.Split('.') is ["mod", var card, "on"] && el is UIElement { IsHitTestVisible: false }
            && F("_active") is IDictionary on && on[card] is int has && F("_cards") is IDictionary all && all[card] is { } c2
            && Prop(c2, "Group") is { } group && Prop(group, "Vanilla") is int off && has != off)
            return "the mod is on: this face of the switch is not there for a player";
        if (f.Key.StartsWith("loadout.kind.") && el is Button { Content: Border { Tag: string tag } } && F("_loKind") as string == tag)
            return "this filter is already chosen";
        if (F("_guideStep") is int step && f.Key == "guide.dot." + step) return "this step is already shown";
        if (el is ComboBox c && c.Items.Cast<object>().Count(i => i is not UIElement { IsEnabled: false }) < 2) return "the list has only one entry";
        if (f.Key == "home.refresh") return "reads the game files again: nothing new to show when nothing changed";
        if (f.View.StartsWith("guide") && f.Key.EndsWith("|Check again")) return "checks again: the same answer looks the same";
        return null;
    }

    /// <summary>One control: click it, record what changed, judge it.</summary>
    async Task Observe(Found f, Row row)
    {
        UiWalkGuard.During = row.Key;
        int problems = UiWalkGuard.Problems.Count;
        var first = Take();
        await Task.Delay(40);
        await Idle();
        var before = Take();
        var noise = LineDiff(first.Screen, before.Screen).ToHashSet();   // lines that move by themselves
        var explained = Explained(f);
        string themeBefore = Palette.Now.Theme, motionBefore = Motion.Level.ToString().ToLowerInvariant();
        string? textBefore = f.El is TextBox tb ? tb.Text : null;
        SafeClick(f.El);
        var effects = Diff(before, Take(), noise);
        await Settle();
        void More() { foreach (var e in Diff(before, Take(), noise)) if (!effects.Any(x => x.Split(':')[0] == e.Split(':')[0])) effects.Add(e); }
        More();
        if (effects.Count == 0) { await Task.Delay(500); await Settle(20); More(); }   // a panel that fades out
        if (row.Key == "settings.theme." + themeBefore || row.Key == "settings.motion." + motionBefore) explained ??= "the picked one already";
        if (row.Key == "top.searchBox") explained ??= "only there while the search is open, and then it has the focus";
        if (f.El is TextBox box && box.IsReadOnly && box.Text == textBefore) explained ??= "a read-only box";
        row.Status = "clicked";
        row.Effects = effects;
        if (!Alive()) { UiWalkGuard.Add("unsafe", "the game folder is no longer a sandbox"); throw new InvalidOperationException("left the sandbox"); }
        // files or settings alone are not something the player sees; a button that only takes the focus did nothing
        bool visible = effects.Any(e => !e.StartsWith("files:") && !e.StartsWith("settings")
                                        && (!e.StartsWith("focus:") || f.El is TextBox or ComboBox || f.Type == "clickable"));
        if (!visible)
        {
            if (explained != null) row.Why = explained;
            else { row.Ok = false; row.Why = "no visible effect"; }
        }
        var bad = UiWalkGuard.Problems.Skip(problems).FirstOrDefault(p => p.Kind is "exception" or "binding" or "resource" or "timeout" or "walk");
        if (bad != null) { row.Ok = false; row.Why = $"{bad.Kind}: {bad.Text.Split('\n')[0]}"; }
    }

    bool Alive() => W.DevInSandbox && Path.GetFullPath(Settings.GamePath!).Equals(_game, StringComparison.OrdinalIgnoreCase);

    static bool Deferred(Found f) => f.View == "pack" && f.El is Button { IsCancel: false };

    async Task Crawl()
    {
        while (_jobs.Count > 0)
        {
            var job = _jobs.Dequeue();
            var key = job.Key + job.Suffix;
            if (_walked.Contains(key)) continue;
            await Reset();
            bool there = await Go(job.Page, job.Path);
            var f = there ? Discover().FirstOrDefault(x => x.Key == job.Key) : null;
            if (f == null)
            {
                if (_byKey.TryGetValue(key, out var lost) && lost.Status == "seen")
                { lost.Status = "lost"; lost.Ok = false; lost.Why = "not found again after " + string.Join(" > ", job.Path.Prepend(job.Page)); }
                continue;
            }
            var row = RowFor(f, job.Suffix, job.Path);
            if (!f.El.IsEnabled) { row.Status = "disabled"; _queued.Remove(job.Key); continue; }
            var deny = UiWalkReach.Scan(ClickHandlers(f.El), W);
            if (deny.Count > 0) { _walked.Add(key); row.Status = "not clicked"; row.Why = "present, not clicked: " + string.Join(", ", deny); continue; }
            if (Deferred(f)) { _later.Add(job); continue; }
            _walked.Add(key);
            await Observe(f, row);
            if (_rows.Count % 50 == 0) Console.Error.WriteLine($"ui-walk: {_walked.Count} clicked, {_jobs.Count} waiting, {_clock.Elapsed.TotalSeconds:0} s");
            // what a click opened is queued with the page the path starts on, so the path replays from there
            if (f.View != "rail") Queue(Discover(), job.Path.Append(job.Key).ToList(), job.Page);
        }
    }

    /// <summary>Install and Remove change what the window holds: each runs once, and what it shows is clicked in place.</summary>
    async Task Destructive()
    {
        foreach (var job in _later.OrderBy(j => j.Path.FirstOrDefault() switch { "@install" => 0, "add.removeAll" => 2, _ => 1 }).ToList())   // after "Remove all" no mod is left to click
        {
            if (_walked.Contains(job.Key)) continue;
            await Reset();
            if (!await Go(job.Page, job.Path) || Discover().FirstOrDefault(x => x.Key == job.Key) is not { } f) continue;
            _walked.Add(job.Key);
            await Observe(f, RowFor(f, job.Suffix, job.Path));
            for (int i = 0; i < 4; i++)
            {
                await Settle(400);
                if (Shown("PackOverlay")) await WaitPackButtons(mayClose: true);
                var next = Discover().Where(x => x.View == "pack" && x.El is ButtonBase && x.El.IsEnabled && !_walked.Contains(x.Key)).ToList();
                if (next.Count == 0) break;
                var pick = next.FirstOrDefault(x => Caption(x.El) == "Show mods") ?? next[0];
                var r = RowFor(pick, "", job.Path.Append(job.Key).ToList());
                _walked.Add(pick.Key);
                await Observe(pick, r);
            }
        }
    }

    // ---------- search ----------

    async Task WalkSearch()
    {
        await Reset();
        if (PageTabs().FirstOrDefault() is { } first) await GoPage(TabName(first));
        var box = El<TextBox>("TopSearch");
        if (box == null) { _search.Add(new SearchRow { Title = "(top search box)", Ok = false, Note = "no TopSearch box in the window" }); return; }
        for (int i = 0; i < 60; i++)
        {
            if (F("_search") is { } s && Prop(s, "Count") is int n && n > 0) break;
            await Task.Delay(50);
        }
        var index = F("_search") is { } idx && Prop(idx, "Entries") is IEnumerable all ? all.Cast<object>().ToList() : new();
        foreach (var entry in index)
        {
            string title = (string)Prop(entry, "Title")!, target = (string)Prop(entry, "Target")!, tab = (string)Prop(entry, "Tab")!;
            var row = new SearchRow { Title = title, Target = target, Tab = tab };
            _search.Add(row);
            await Reset();
            UiWalkGuard.During = $"search '{title}'";
            int problems = UiWalkGuard.Problems.Count;
            if (Prop(entry, "Icon") is string icon && W.TryFindResource(icon) == null) { row.Ok = false; row.Note = "missing icon resource " + icon; }
            Call("FocusTopSearch");
            // by its title; when more entries share that title than the panel holds, by title + place, as a player would
            var where = ((string?)Prop(entry, "Where") ?? "").Replace("·", " ");
            int same = index.Count(e => (string)Prop(e, "Title")! == title), at = -1;
            foreach (var query in new[] { title, title + " " + where })
            {
                if (at >= 0 || query != title && same < 2) break;
                box.Text = query;
                await Idle();
                var hits = (F("_hits") as IEnumerable)?.Cast<object>().ToList() ?? new();
                at = hits.FindIndex(h => Prop(h, "Entry") is { } e && (string)Prop(e, "Title")! == title && (string)Prop(e, "Target")! == target);
                if (at >= 0 && query != title) row.Note = $"found by title and place ({same} entries share the title)";
            }
            if (at < 0) { row.Ok = false; row.Note = "not in the results for its own title"; continue; }
            if (target is "action:settingsdir" or "action:bugreport")
            {
                row.Note = "listed; not opened (" + (target.EndsWith("settingsdir") ? "opens Explorer" : "opens the report panel: the Help window check opens it") + ")";
                continue;
            }
            Call("SelectHit", at);
            int toasts = MainWindow.PlayerCheckToasts?.Count ?? 0;
            box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(W)!, Environment.TickCount, Key.Enter)
                           { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            await Settle(80);
            var toast = string.Join(" ", MainWindow.PlayerCheckToasts!.Skip(toasts));
            var (ok, note) = Landed(target, tab);
            if (toast.Length > 0) { ok &= target is "action:alloff" or "action:everythingoff"; note += " toast: " + toast; }   // any other hit must land without a message
            row.Ok &= ok;
            row.Note = (row.Note + " " + note).Trim();
            if (UiWalkGuard.Problems.Skip(problems).FirstOrDefault(p => p.Kind is "exception" or "binding" or "resource") is { } bad)
            { row.Ok = false; row.Note += " " + bad.Kind + ": " + bad.Text.Split('\n')[0]; }
        }
    }

    bool InView(FrameworkElement el)
    {
        if (!el.IsVisible) return false;
        FrameworkElement? page = Ancestors(el).OfType<FrameworkElement>().FirstOrDefault(a => a.Name is "PageScroll" or "ViewOverview") ?? El<ScrollViewer>("PageScroll");
        if (page == null || !page.IsAncestorOf(el) || el.ActualHeight <= 0) return false;
        var box = el.TransformToAncestor(page).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        return box.Bottom > 0 && box.Top < page.ActualHeight && box.Right > 0 && box.Left < page.ActualWidth;
    }

    static IEnumerable<TextBlock> Texts(DependencyObject d)
    {
        if (d is UIElement { Visibility: not Visibility.Visible }) yield break;
        if (d is TextBlock t) { yield return t; yield break; }
        foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
            foreach (var x in Texts(c)) yield return x;
    }

    (bool, string) Landed(string target, string tab)
    {
        var page = El<TextBlock>("PageTitle")?.Text ?? "";
        var wanted = SearchIndex.TabName(tab);
        if (target == "action:disclaimer") return (Shown("Disclaimer"), Shown("Disclaimer") ? "opened the disclaimer" : "no disclaimer shown");
        if (target == "action:activity") return (Shown("ActivityList"), Shown("ActivityList") ? "opened the activity log" : "no activity log shown");
        if (target.StartsWith("page:")) return (page == wanted, page == wanted ? $"opened {wanted}" : $"page '{page}' (wanted '{wanted}')");
        if (target is "action:alloff" or "action:everythingoff") return (Shown("ApplyListBox") || El<TextBlock>("ToastText")?.Text.StartsWith(target == "action:alloff" ? "No mod is on" : "Nothing to put back") == true, Shown("ApplyListBox") ? "filled the Apply list and opened it" : "said there is nothing to turn off");
        if (target.StartsWith("action:guide"))
        {
            int want = target.Split(':') is [_, _, var n] ? int.Parse(n) : 0;
            bool on = Shown("GuideOverlay") && F("_guideStep") is int s && s == want;
            return (on, on ? "opened guide step " + want : "guide step " + want + " not shown");
        }
        FrameworkElement? card = null;
        if (target.StartsWith("group:") && F("_cards") is IDictionary cards && cards[target[6..]] is { } c) card = Prop(c, "Root") as FrameworkElement;
        if (target.StartsWith("card:") && El<FrameworkElement>(tab == "overview" ? "ViewOverview" : "PageScroll") is { } scroll)
            card = Texts(scroll).FirstOrDefault(t => TextOf(t) == target[5..] || TextOf(t).StartsWith(target[5..] + " ·"));
        // a card may carry its name as a collapsed line (the loadout: its stone says a shorter word): then the card the app's
        // own search picks, and only when that card is on the screen
        if (card == null && target.StartsWith("card:") && El<Panel>("View" + char.ToUpperInvariant(tab[0]) + tab[1..]) is { } view
            && MainWindow.FindCard(view, target[5..]) is { IsVisible: true } found)
            card = found;
        if (card == null) return (false, $"page '{page}': the card is not there");
        bool onPage = page == wanted && InView(card);
        return (onPage, onPage ? $"landed on {wanted}" : $"page '{page}' (wanted '{wanted}'), card {(InView(card) ? "in view" : "not in view")}");
    }

    // ---------- keyboard ----------

    void Note(string key, bool ok, string note) => _keys.Add(new KeyRow { Key = key, Ok = ok, Note = note });

    KeyBinding? Binding(Key key) => W.InputBindings.OfType<KeyBinding>().FirstOrDefault(k => k.Key == key && k.Modifiers == ModifierKeys.Control);

    async Task<bool> RunBinding(Key key)
    {
        if (Binding(key) is not { Command: { } cmd }) return false;
        try { cmd.Execute(null); }
        catch (Exception e) { UiWalkGuard.Add("exception", $"Ctrl+{key}: {e}"); }
        await Settle(40);
        return true;
    }

    async Task<bool> Escape()
    {
        var source = PresentationSource.FromVisual(W)!;
        bool registered = AccessKeyManager.IsKeyRegistered(source, "\x1b");
        if (registered) AccessKeyManager.ProcessKey(source, "\x1b", false);
        await Settle(60);
        return registered;
    }

    void Press(TextBox box, Key key) =>
        box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(W)!, Environment.TickCount, key)
                       { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    async Task WalkKeyboard()
    {
        await Reset();
        UiWalkGuard.During = "keyboard";
        var tabs = PageTabs();
        var numbered = tabs.Where(t => TabName(t) is not ("settings" or "add" or "help")).ToList();
        // the window's own shortcuts (the KeyBinding is run: a real Ctrl press needs the window in front)
        for (int i = 1; i <= 6; i++)
        {
            var key = Key.D0 + i;
            var want = i <= numbered.Count ? numbered[i - 1] : null;
            await Reset();
            await GoPage("settings");
            if (!await RunBinding(key)) { Note($"Ctrl+{i}", want == null, want == null ? "no binding (no page number " + i + ")" : "no binding for page " + TabName(want)); continue; }
            Note($"Ctrl+{i}", want?.IsChecked == true, "page " + PageId());
        }
        await Reset();
        bool k = await RunBinding(Key.K);
        Note("Ctrl+K", k && FocusText() == "top.search", k ? "focus: " + FocusText() : "no binding");
        foreach (var t in tabs)
        {
            var page = TabName(t);
            await Reset();
            await GoPage(page);
            bool shown = Shown("SearchBox");
            bool f = await RunBinding(Key.F);
            Note($"Ctrl+F on {page}", f && (shown ? FocusText() == "page.filter" : FocusText() != "page.filter"),
                 shown ? "focus: " + FocusText() : "no filter box on this page, focus: " + FocusText());
        }
        await Reset();
        await RunBinding(Key.S);
        Note("Ctrl+S with no edit", !Shown("ApplyDone"), Shown("ApplyDone") ? "something was applied" : "nothing");
        var edit = _rows.FirstOrDefault(r => r.Status == "clicked" && r.Path.Count == 0 && r.Type is "preset" or "tile"
                                             && r.Effects.Any(e => e.StartsWith("edits: ") && e != "edits: none"));
        await Reset();
        if (edit != null && await Go(edit.View, new() { edit.Key }))
        {
            await RunBinding(Key.S);
            bool done = Shown("ApplyDone") && PendingText().Length == 0;
            // without a game folder Apply writes nothing: it says so and the edit waits
            bool noGame = !GameLocator.IsGameDir(Settings.GamePath) && PendingText().Length > 0
                          && El<TextBlock>("ToastText")?.Text.StartsWith("Nothing applied: set the game folder") == true;
            Note("Ctrl+S with an edit", done || noGame,
                 done ? "applied at once" : noGame ? "no game folder: said so, the edit waits" : "not applied, still waiting: " + PendingText());
        }
        else Note("Ctrl+S with an edit", true, "no mod card in this state: not tried");

        // Esc in the search box: the first press clears, the second leaves
        await Reset();
        if (El<TextBox>("TopSearch") is { } box)
        {
            Call("FocusTopSearch");
            box.Text = "a";
            await Settle(40);
            bool open = Shown("SearchPanel");
            int sel = F("_hitSel") is int s0 ? s0 : -1;
            Press(box, Key.Down);
            await Idle();
            Note("Down in the search results", open && F("_hitSel") is int now && (now > sel || (F("_hits") as ICollection)?.Count < 2), $"selected {F("_hitSel")}");
            Press(box, Key.Escape);
            await Settle(40);
            Note("Esc with text in the search box", box.Text.Length == 0 && !Shown("SearchPanel"), $"text '{box.Text}', panel {(Shown("SearchPanel") ? "open" : "closed")}");
            Press(box, Key.Escape);
            await Settle(40);
            Note("Esc in the empty search box", FocusText() != "top.search", "focus: " + FocusText());
            Call("FocusTopSearch");
            box.Text = "a";
            await Settle(40);
            if (El<FrameworkElement>("SearchScrim") is { } scrim && Shown("SearchScrim")) SafeClick(scrim);
            await Settle(40);
            Note("click beside the search results", !Shown("SearchPanel"), Shown("SearchPanel") ? "panel still open" : "panel closed");
        }
        // Tab order per page
        foreach (var t in tabs)
        {
            var page = TabName(t);
            await Reset();
            await GoPage(page);
            var found = Discover();
            var order = new List<string>();
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            if (El<TextBox>("TopSearch") is { } start)
            {
                start.Focus();
                for (int i = 0; i < 400; i++)
                {
                    if (Keyboard.FocusedElement is not UIElement now || !seen.Add(now)) break;
                    order.Add(FocusText(found));
                    if (!now.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next))) break;
                }
            }
            _tabOrder[page] = order;
            Note($"Tab order on {page}", order.Count != 1, order.Count == 0 ? "VOID: no keyboard focus in the off-screen window" : $"{order.Count} stops");
        }
    }

    // ---------- the run ----------

    void WriteZips()
    {
        Directory.CreateDirectory(_snapDir);
        using (var z = ZipFile.Open(Zip("walk_pack"), ZipArchiveMode.Create))
        {
            void Add(string name, string text) { using var s = new StreamWriter(z.CreateEntry(name).Open(), new UTF8Encoding(false)); s.Write(text); }
            Add("pack.json", "{\"id\":\"uiwalk\",\"title\":\"Walk test pack\",\"version\":\"1.0.0\",\"groups\":[\"uiwalk_mod\"],\"tabs\":[\"boss\"],\"needsSwitcher\":\"2.0\"}");
            Add("switcher2/mods.json", "{\"version\":1,\"groups\":[{\"id\":\"uiwalk_mod\",\"name\":\"Walk test mod\",\"tab\":\"boss\",\"reload\":\"hot\",\"note\":\"made by the UI walk\","
                + "\"presets\":[{\"name\":\"Off\",\"short\":\"Off\",\"steps\":[[\"rm\",\"mod\\\\sbg_uiwalk.lua\"]]},{\"name\":\"On\",\"short\":\"On\",\"steps\":[[\"put\",\"uiwalk.lua\",\"mod\\\\sbg_uiwalk.lua\"]]}]}]}");
            Add("uiwalk.lua", "-- ui walk\n");
        }
        File.WriteAllText(Zip("walk_bad"), "this is not a zip");
    }

    static DependencyObject? ById(DependencyObject root, string id)
    {
        if (AutomationProperties.GetAutomationId(root) == id) return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (ById(child, id) is { } hit) return hit;
        return null;
    }

    /// <summary>Fail closed: if the click handlers or their code cannot be read, the walk must not click anything.</summary>
    string? SelfCheck()
    {
        try
        {
            if (El<RadioButton>("TabSettings") is { } tab && Handlers(tab, ToggleButton.CheckedEvent).Count == 0) return "the click handlers cannot be read";
            foreach (var (method, why) in new[] { ("Browse_Click", "opens a file dialog"), ("OpenGameFolder_Click", "opens a web page or Explorer"),
                                                  ("Detect_Click", "searches this PC for the real game") })
                if (typeof(MainWindow).GetMethod(method, Any) is { } m
                    && !UiWalkReach.Scan(new[] { (Delegate)Delegate.CreateDelegate(typeof(RoutedEventHandler), W, m) }, W).Contains(why))
                    return $"the code check does not see that {method} {why}";
        }
        catch (Exception e) { return e.Message; }
        return null;
    }

    public async Task<int> RunAsync()
    {
        var state = "stopped";
        try
        {
            if (SelfCheck() is { } cannot) { UiWalkGuard.Add("walk", "VOID: " + cannot); return Write("void", 3); }
            await Settle(400);
            (F("_watch") as DispatcherTimer)?.Stop();
            // the loadout card builds its item list on a first start; when the list is still empty, read the status once
            // more (what the next start of the app does), so the glyph rows are walked, and note it in the report
            if (F("_loList") != null && GameLocator.IsGameDir(Settings.GamePath) && F("_loItems") is ICollection { Count: 0 })
            {
                Call("RefreshStatus");
                await Settle(400);
                _notes.Add($"the loadout item list was empty after the start; after one more status read it has {(F("_loItems") as ICollection)?.Count ?? 0} items");
            }
            WriteZips();
            _files0 = Stat();
            foreach (var file in _files0.Keys)
                if (_files0[file].Item1 <= 200_000_000)
                {
                    var copy = Backup(file);
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Copy(file, copy, true);
                    File.SetAttributes(copy, FileAttributes.Normal);
                }
            _settings0 = JsonSerializer.Serialize(Settings);
            _pending0 = PendingText();
            _loOn0 = F("_loSwitch") is CheckBox { IsChecked: true };
            _loBreaching0 = F("_loBreaching") is CheckBox { IsChecked: true };

            // for the walk's own proof: SBG_WALK_BREAK=id takes the click handlers of that button away (any page)
            if (Environment.GetEnvironmentVariable("SBG_WALK_BREAK") is { Length: > 0 } broken)
            {
                if (ById(W, broken) is ButtonBase target)
                    foreach (var h in Handlers(target, ButtonBase.ClickEvent)) target.Click -= (RoutedEventHandler)h;
                else UiWalkGuard.Add("walk", "SBG_WALK_BREAK: no button with the id " + broken);
            }

            var tabs = PageTabs();
            if (tabs.Count == 0) { UiWalkGuard.Add("walk", "VOID: no page tab found in the sidebar"); return Write("void", 3); }
            foreach (var t in tabs)
            {
                await Reset();
                await GoPage(TabName(t));
                Queue(Discover(), new(), TabName(t));
            }
            await Crawl();
            var home = TabName(tabs[0]);
            foreach (var seed in new[] { "@install", "@badzip", "@glow" })
            {
                await Reset();
                await Go(home, new() { seed });
                if (seed == "@glow")
                    _rows.Add(new Row { Key = "shell|overlay|drop glow", View = "shell", Type = "overlay", Status = "seen",
                                        Text = string.Join(" ", El<FrameworkElement>("DropGlow") is { } g ? Texts(g).Select(TextOf) : Array.Empty<string>()),
                                        Ok = Shown("DropGlow"), Why = Shown("DropGlow") ? "shown by a drag only: nothing to click" : "not shown" });
                else Queue(Discover(), new() { seed }, home);
                await Crawl();
            }
            await WithModOn(home);
            await Crawl();
            await ReviewKinds();
            await Crawl();
            await WalkSearch();
            await WalkKeyboard();
            await Destructive();
            await Reset();
            state = "done";
        }
        catch (Exception e) { UiWalkGuard.Add("exception", "the walk stopped: " + e); }
        return Write(state, null);
    }

    /// <summary>One mod switched on (Apply in the sandbox), so the chips of active mods and Restore all are walked too.</summary>
    async Task WithModOn(string home)
    {
        if (F("_cards") is not IDictionary cards) return;
        foreach (var row in _rows.Where(r => r.Type is "preset" or "tile" && r.Status == "clicked" && r.Path.Count == 0
                                             && r.Effects.Any(e => e.StartsWith("edits: ") && e != "edits: none")).ToList())
        {
            var parts = row.Key.Split('.');
            if (parts.Length != 4 || cards[parts[1]] is not { } card || Prop(card, "Group") is not { } g) continue;
            var presets = ((IEnumerable)Prop(g, "Presets")!).Cast<object>().ToList();
            var steps = ((IEnumerable)Prop(presets[int.Parse(parts[3])], "Steps")!).Cast<string[]>().ToList();
            if (Prop(g, "Reload") as string == "full" || steps.Any(s => s[0] != "put" && s[0] != "rm")) continue;
            var path = new List<string> { row.Key, "apply.go", "nav." + home };
            await Reset();
            if (!await Go(row.View, path)) continue;
            var found = Discover();
            Queue(found, path, row.View);
            if (found.Any(f => f.Key == "home.restoreAll")) _jobs.Enqueue(new Job("home.restoreAll", path, row.View, "@on"));
            return;
        }
    }

    /// <summary>The Apply list of each kind of edit (a preset, the loadout, a tweak, the loader): its lines differ.</summary>
    async Task ReviewKinds()
    {
        var kinds = new HashSet<string>();
        foreach (var row in _rows.Where(r => r.Status == "clicked" && r.Path.Count == 0).ToList())
        {
            var edits = row.Effects.FirstOrDefault(e => e.StartsWith("edits: ") && e != "edits: none");
            if (edits == null) continue;
            var fresh = edits[7..].Split(',').Select(x => x.Contains('=') ? "preset" : x).Where(k => kinds.Add(k)).ToList();
            if (fresh.Count == 0) continue;
            var page = row.View == "rail" ? "home" : row.View;
            var path = new List<string> { row.Key, "apply.list.toggle" };
            await Reset();
            if (await Go(page, path)) Queue(Discover(), path, page);
        }
    }

    int Write(string state, int? code)
    {
        foreach (var r in _rows.Where(r => r.Status == "seen" && r.Type != "overlay"))
        {
            r.Status = "not reached";
            r.Ok = false;
            r.Why = "the walk did not click it";
        }
        int clicked = _rows.Count(r => r.Status == "clicked");
        var failRows = _rows.Count(r => !r.Ok);
        var failSearch = _search.Count(r => !r.Ok);
        var failKeys = _keys.Count(r => !r.Ok);
        var problems = UiWalkGuard.Problems.ToList();
        int exit = code ?? (clicked == 0 ? 3 : failRows + failSearch + failKeys + problems.Count > 0 || state != "done" ? 1 : 0);
        var report = new
        {
            verdict = exit == 0 ? "PASS" : exit == 3 ? "VOID" : "FAIL",
            state,
            app = MainWindow.AppVersionText(),
            seconds = Math.Round(_clock.Elapsed.TotalSeconds, 1),
            summary = new
            {
                controls = _rows.Count, clicked, notClicked = _rows.Count(r => r.Status == "not clicked"),
                disabled = _rows.Count(r => r.Status == "disabled"), failed = failRows, searchEntries = _search.Count, searchFailed = failSearch,
                keyChecks = _keys.Count, keyFailed = failKeys, problems = problems.Count,
            },
            rows = _rows,
            search = _search,
            keyboard = _keys,
            tabOrder = _tabOrder,
            dialogs = UiWalkGuard.Dialogs.ToList(),
            problems,
            known = UiWalkGuard.KnownSeen.Select(kv => $"{kv.Value}x {kv.Key}").ToList(),
            notes = _notes,
        };
        File.WriteAllText(_out, JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }), new UTF8Encoding(false));
        try { if (Directory.Exists(_snapDir)) Directory.Delete(_snapDir, true); }
        catch (Exception e) { Console.Error.WriteLine("ui-walk: snapshot folder left: " + e.Message); }
        return exit;
    }
}
#endif
