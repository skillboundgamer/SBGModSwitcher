using System.Windows;
using System.Windows.Media;

namespace ModSwitcher2;

public enum MotionLevel { Full, Calm, Still }

/// <summary>The one owner of every animation in the app.</summary>
public static class Motion
{
    static MotionLevel _level = WindowsDefault;
    static bool _game;

    /// <summary>Full: all. Calm: only the picture on Home. Still: nothing.</summary>
    public static MotionLevel Level { get => _level; set { if (_level != value) { _level = value; Changed?.Invoke(); } } }
    public static MotionLevel WindowsDefault => SystemParameters.ClientAreaAnimation ? MotionLevel.Full : MotionLevel.Still;
    public static event Action? Changed;
    public static bool GameRuns { get => _game; set { if (_game != value) { _game = value; Changed?.Invoke(); } } }
    public static bool Open => false;
    public static int Live => 0;

    public static void Attach(Window w) { }
    public static void Fade(UIElement e, double from, double to, int ms, Action? done = null) { e.Opacity = to; done?.Invoke(); }
    public static void Move(TranslateTransform t, double fromX, double fromY, int ms) { t.X = 0; t.Y = 0; }
    public static void Zoom(ScaleTransform s, double to, int ms) { s.ScaleX = to; s.ScaleY = to; }
    public static void Spin(FrameworkElement e, bool on) { }
}
