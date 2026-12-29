using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ModSwitcher2;

public enum MotionLevel { Full, Lite, Still }

/// <summary>
/// The one owner of every animation in the app. Endless motion runs on one shared beat of 30 a second, and only while the
/// window is in front, visible and not minimised, the monitor is awake and no game runs. Otherwise nothing is left alive:
/// no thread, no clock, no timer. All members belong to the UI thread.
/// </summary>
public static class Motion
{
    public const int Fps = 30;

    static Window? _w;
    static MotionLevel _level = WindowsDefault;
    static bool _game, _dark, _open;
    static Pulse? _pulse;
    static readonly Stopwatch Since = new();
    static readonly List<Action<double>> Running = new();
#if SBG_DEV
    /// <summary>For measuring: the window counts as in front, so nobody at the PC loses the focus.</summary>
    internal static bool AsFront { get => _asFront; set { _asFront = value; Check(); } }
    static bool _asFront = Environment.GetEnvironmentVariable("SBG_MOTION_FRONT") == "1";
#else
    const bool AsFront = false;
#endif

    /// <summary>Full (the player reads "Living"): all. Lite: the picture stands and nothing is endless,
    /// short ones stay. Still: nothing; no button for it, it is what Windows' own switch asks for.</summary>
    public static MotionLevel Level { get => _level; set { if (_level != value) { _level = value; Check(true); } } }
    /// <summary>Short moves that end by themselves: a card under the mouse, a page that fades in.</summary>
    internal static bool ShortOnes => _level == MotionLevel.Full || (_level == MotionLevel.Lite && WindowsDefault == MotionLevel.Full);
    /// <summary>What Windows' own switch "Animation effects" says.</summary>
    public static MotionLevel WindowsDefault => SystemParameters.ClientAreaAnimation ? MotionLevel.Full : MotionLevel.Still;
    /// <summary>The gate opened or closed, or the level is another one.</summary>
    public static event Action? Changed;
    public static bool GameRuns { get => _game; set { if (_game != value) { _game = value; Check(); } } }
    /// <summary>Endless motion may run now.</summary>
    public static bool Open => _open;
    /// <summary>How many endless things run (the picture + each spinner). 0 whenever Open is false.</summary>
    public static int Live => Running.Count;

    /// <summary>Why nothing moves; null = it may.</summary>
    internal static string? Why =>
        _level == MotionLevel.Still ? "motion is off" : _game ? "the game runs" : _w == null ? "no window" : _dark ? "the screen is asleep"
        : _w.WindowState == WindowState.Minimized ? "minimised" : !_w.IsVisible ? "hidden" : !_w.IsActive && !AsFront ? "not in front" : null;

    public static void Attach(Window w)
    {
        if (_w != null) return;                                       // one window; a dialog on top of it closes the gate by itself
        _w = w;
        EventHandler look = (_, _) => Check();
        w.Activated += look;
        w.Deactivated += look;
        w.StateChanged += look;
        w.IsVisibleChanged += (_, _) => Check();
        w.Closed += (_, _) => { if (_w == w) { _w = null; Check(); } };
        if (new WindowInteropHelper(w).Handle != IntPtr.Zero) WatchScreen(w); else w.SourceInitialized += (_, _) => WatchScreen(w);
        Check();
    }

    static void Check(bool tell = false)
    {
        bool open = Why == null;
        if (open == _open && !tell) return;
        _open = open;
        foreach (var t in Turning.ToArray()) t.Update();
        Changed?.Invoke();
    }

    // ---- the monitor: a window can be "in front" while the screen is off ----

    [DllImport("user32")] static extern IntPtr RegisterPowerSettingNotification(IntPtr h, in Guid what, uint flags);
    [DllImport("user32")] static extern bool UnregisterPowerSettingNotification(IntPtr h);
    static readonly Guid DisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");

    static void WatchScreen(Window w)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (HwndSource.FromHwnd(h) is not { } src) return;
        src.AddHook((IntPtr _, int msg, IntPtr wp, IntPtr lp, ref bool _) =>
        {
            if (msg == 0x218 && wp == 0x8013 && Marshal.PtrToStructure<Guid>(lp) == DisplayState)      // WM_POWERBROADCAST, PBT_POWERSETTINGCHANGE
            {
                bool dark = Marshal.ReadInt32(lp, 20) == 0;           // 0 off, 1 on, 2 dimmed
                if (dark != _dark) { _dark = dark; Check(); }
            }
            return IntPtr.Zero;
        });
        var ticket = RegisterPowerSettingNotification(h, DisplayState, 0);      // answers at once with the state of now
        w.Closed += (_, _) => { if (ticket != IntPtr.Zero) UnregisterPowerSettingNotification(ticket); };
    }

    /// <summary>A progress line that fills while something works; with no short moves it just stands there, filled.</summary>
    internal static void Fill(ScaleTransform line, bool on)
    {
        if (on && !ShortOnes) line.ScaleX = 0.9;
        line.BeginAnimation(ScaleTransform.ScaleXProperty, on && ShortOnes ? new DoubleAnimation(0.05, 0.9, TimeSpan.FromSeconds(1.5)) : null);
    }

    // ---- the beat ----

    /// <summary>Puts one endless thing on the shared beat; it gets the seconds since the last beat. The caller asks Open first.</summary>
    internal static void Join(Action<double> step)
    {
        if (Running.Contains(step)) return;
        Running.Add(step);
        if (_pulse != null) return;
        Since.Restart();
        _pulse = new Pulse(Dispatcher.CurrentDispatcher, Fps, Beat);
    }

    internal static void Leave(Action<double> step)
    {
        if (!Running.Remove(step) || Running.Count > 0) return;
        _pulse?.Dispose();
        _pulse = null;
    }

    static void Beat()
    {
        double dt = Math.Min(Since.Elapsed.TotalSeconds, .1);         // after a busy moment it goes on where it was, no jump
        Since.Restart();
        for (int i = Running.Count - 1; i >= 0; i--) if (i < Running.Count) Running[i](dt);
    }

    // ---- endless things of single elements ----

    static readonly HashSet<Turner> Turning = new();                  // only visible ones, so a removed card is not held in memory
    static readonly DependencyProperty TurnerProperty = DependencyProperty.RegisterAttached("Turner", typeof(Turner), typeof(Motion));

    /// <summary>An endless turn, one round in 1.1 seconds. It is alive only while on, Open, visible and at level Full.</summary>
    public static void Spin(FrameworkElement e, bool on)
    {
        if (on && e.RenderTransform is not RotateTransform { IsFrozen: false })
        {
            e.RenderTransform = new RotateTransform();
            e.RenderTransformOrigin = new Point(.5, .5);
        }
        Endless(e, on, dt => { if (e.RenderTransform is RotateTransform { IsFrozen: false } r) r.Angle = (r.Angle + dt * 360 / 1.1) % 360; });
    }

    /// <summary>The same rules for any other endless motion: step gets the seconds since the last beat.</summary>
    public static void Endless(FrameworkElement e, bool on, Action<double> step)
    {
        var t = (Turner?)e.GetValue(TurnerProperty);
        if (t != null && on) return;
        t?.End();
        e.SetValue(TurnerProperty, on ? new Turner(e, step) : null);
    }

    sealed class Turner
    {
        readonly FrameworkElement _e;
        readonly Action<double> _step;
        bool _on = true;

        public Turner(FrameworkElement e, Action<double> step)
        {
            (_e, _step) = (e, step);
            e.IsVisibleChanged += OnVisible;
            Update();
        }

        void OnVisible(object s, DependencyPropertyChangedEventArgs a) => Update();

        public void Update()
        {
            bool seen = _on && _e.IsVisible;
            if (seen) Turning.Add(this); else Turning.Remove(this);
            if (seen && _open && _level == MotionLevel.Full) Join(_step); else Leave(_step);
        }

        public void End() { _on = false; _e.IsVisibleChanged -= OnVisible; Update(); }
    }

    // ---- short ones: WPF's own animations, they end by themselves ----

    static readonly DependencyProperty FadeProperty = DependencyProperty.RegisterAttached("Fade", typeof(object), typeof(Motion));

    static DoubleAnimation Short(double? from, double to, int ms) =>
        new() { From = from, To = to, Duration = TimeSpan.FromMilliseconds(ms), EasingFunction = Ease, FillBehavior = FillBehavior.Stop };

    static readonly IEasingFunction Ease = FrozenEase();
    static IEasingFunction FrozenEase() { var e = new CubicEase { EasingMode = EasingMode.EaseOut }; e.Freeze(); return e; }

    static void Run(DependencyObject o, IAnimatable a, DependencyProperty p, double? from, double to, int ms)
    {
        if (o is Freezable { IsFrozen: true }) return;
        if (!ShortOnes || ms <= 0) { a.BeginAnimation(p, null); o.SetValue(p, to); return; }
        double now = (double)o.GetValue(p);                           // with a running animation this is where it stands
        o.SetValue(p, to);                                            // the lasting value; the animation only covers it for a moment
        a.BeginAnimation(p, Short(from ?? now, to, ms));
    }

    /// <summary>No short ones = the value at once; done is called in both cases. A newer Fade of the same element takes over: the older done is dropped.</summary>
    public static void Fade(UIElement e, double from, double to, int ms, Action? done = null)
    {
        if (!ShortOnes || ms <= 0)
        {
            e.ClearValue(FadeProperty);
            e.BeginAnimation(UIElement.OpacityProperty, null);
            e.Opacity = to;
            done?.Invoke();
            return;
        }
        var mine = new object();
        e.SetValue(FadeProperty, mine);
        var a = Short(from, to, ms);
        a.Completed += (_, _) =>
        {
            if (e.GetValue(FadeProperty) != mine) return;
            e.ClearValue(FadeProperty);
            done?.Invoke();
        };
        e.Opacity = to;
        e.BeginAnimation(UIElement.OpacityProperty, a);
    }

    /// <summary>Slides to its own place (0, 0).</summary>
    public static void Move(TranslateTransform t, double fromX, double fromY, int ms)
    {
        Run(t, t, TranslateTransform.XProperty, fromX, 0, ms);
        Run(t, t, TranslateTransform.YProperty, fromY, 0, ms);
    }

    /// <summary>Grows or shrinks from where it is.</summary>
    public static void Zoom(ScaleTransform s, double to, int ms)
    {
        Run(s, s, ScaleTransform.ScaleXProperty, null, to, ms);
        Run(s, s, ScaleTransform.ScaleYProperty, null, to, ms);
    }
}

/// <summary>
/// An exact beat without WPF's own animation clock: one sleeping thread with a high-resolution waitable timer posts one
/// operation per frame. A DispatcherTimer only knows steps of 15.6 ms (32 or 21 frames a second, never 30) and a
/// DoubleAnimation with DesiredFrameRate wakes the UI thread twice per frame. Never posts a second beat before the first one ran.
/// </summary>
sealed class Pulse : IDisposable
{
    [DllImport("kernel32", SetLastError = true)] static extern IntPtr CreateWaitableTimerExW(IntPtr sec, IntPtr name, uint flags, uint access);
    [DllImport("kernel32")] static extern bool SetWaitableTimerEx(IntPtr h, in long due, int period, IntPtr fn, IntPtr arg, IntPtr ctx, uint tolerance);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    volatile bool _stop;
    int _waiting;

    public Pulse(Dispatcher d, int fps, Action beat)
    {
        Action run = () => { Interlocked.Exchange(ref _waiting, 0); if (!_stop) beat(); };
        new Thread(() =>
        {
            IntPtr t = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 2, 0x1F0003);          // 2 = high resolution (Windows 10 1803+)
            if (t == IntPtr.Zero) t = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 0, 0x1F0003);
            long step = Stopwatch.Frequency / fps, next = Stopwatch.GetTimestamp();
            while (!_stop)
            {
                next += step;
                long now = Stopwatch.GetTimestamp();
                if (next < now) next = now + step;                    // the PC slept or was busy: do not catch up
                if (t == IntPtr.Zero) Thread.Sleep(1000 / fps);
                else
                {
                    SetWaitableTimerEx(t, -(next - now) * 10_000_000 / Stopwatch.Frequency, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0);
                    WaitForSingleObject(t, 1000);
                }
                if (_stop || Interlocked.Exchange(ref _waiting, 1) != 0) continue;
                d.BeginInvoke(DispatcherPriority.Render, run);
            }
            if (t != IntPtr.Zero) CloseHandle(t);
        }) { IsBackground = true, Name = "motion beat" }.Start();
    }

    public void Dispose() => _stop = true;                            // the thread ends at its next beat
}
