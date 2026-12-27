using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace ModSwitcher2;

/// <summary>
/// The living photo behind the whole window. A pixel shader moves parts of one photo (shaders/*.hlsl) and darkens the side
/// where the text stands. Standing still for a moment is the same shader with Power 0 and no beat.
/// Lite or no graphics card = the plain photo with dark gradients (without the shader the app needs less memory). No picture files = a drawn background. Both without a word.
/// </summary>
public sealed class LivingArt : Grid
{
    readonly Border _photo = new() { IsHitTestVisible = false };
    readonly Grid _shades = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    ImageBrush? _brush;
    LivingEffect? _fx;
    Look? _look;
    string _want = "";
    int _turn, _width, _grew;                                         // number of the newest Load; how wide the photo was read; number of the newest Sharper
    bool _playing, _dim, _live, _refused, _fresh;                     // _fresh: the ice of this theme has not grown yet
    Rect _text = Rect.Empty;
    double _time = 20, _grow = 1, _power, _mx, _my;
    string? _broken;

    public LivingArt()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        Children.Add(_photo);
        Children.Add(_shades);
        SizeChanged += (_, _) => { Place(); _ = Sharper(); };
        Motion.Changed += Update;
        PixelShader.InvalidPixelShaderEncountered += (_, _) => Dispatcher.BeginInvoke(() => { _refused = true; Update(); });
        RenderCapability.TierChanged += (_, _) => { _refused = false; Update(); };
    }

    /// <summary>true only while Home is shown.</summary>
    public bool Playing { get => _playing; set { if (_playing != value) { _playing = value; Update(); } } }

    /// <summary>Other pages: the still picture, 84 % dark.</summary>
    public bool Dim { get => _dim; set { if (_dim != value) { _dim = value; Place(); Update(); } } }

    /// <summary>
    /// Title + status block in DIPs of this element; a soft dark oval lies behind it. As in the approved page: left and top
    /// of the title, right and bottom of the status block (the longest status line, not the wider title). Empty = no oval.
    /// </summary>
    public Rect TextArea { get => _text; set { if (_text != value) { _text = value; Place(); } } }

    /// <summary>"live" / "still: why" / "drawn: why", for tests.</summary>
    public string State { get; private set; } = "drawn: nothing asked yet";

#if SBG_DEV
    /// <summary>Tests (research probe) only: one exact moment, as if there were no graphics card, and a call on every beat.</summary>
    internal void Moment(double time, double grow, double power) { if (_fx != null) (_fx.Time, _fx.Grow, _fx.Power) = (time, grow, power); }
    internal (double Time, double Grow, double Power) Now => _fx == null ? default : (_fx.Time, _fx.Grow, _fx.Power);
    internal bool NoShader { set { _refused = value; Update(); } }
    internal static Action? Stepped;
#endif

    static bool Shaders => RenderCapability.Tier >> 16 > 0 && RenderCapability.IsPixelShaderVersionSupported(3, 0);

    // ---- loading ----

    /// <summary>"sky", "night" or "fire". The old picture stays until the new one is read. Reads off the UI thread.</summary>
    public async Task ShowAsync(string theme)
    {
        if (_want == theme && (_look?.Name == theme || _broken != null)) return;
        _want = theme;
        await Load(theme, true);
    }

    async Task Load(string theme, bool fresh)
    {
        int turn = ++_turn, width = Wanted(theme);
        var look = Look.Get(theme);
        ArtFiles? files = null;
        string? broken = null;
        try { files = await Task.Run(() => look.Read(Pics.Root, width)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or COMException or OverflowException or InvalidOperationException)
        {
            broken = e is FileNotFoundException or DirectoryNotFoundException ? "the picture files are missing" : "a picture file cannot be read";
        }
        if (turn != _turn) return;                                    // another theme was picked meanwhile
        (_look, _broken, _width) = (look, broken, width);
        Background = look.Drawn();
        _shades.Children.Clear();
        if (files == null)
        {
            _brush = null;
            _fx = null;
        }
        else
        {
            _brush = new ImageBrush(files.Photo) { Stretch = Stretch.Fill };
            _fx = files.Effect();
            _fresh = look.Ice && (fresh || _fresh);
            if (fresh || !_live) (_grow, _power) = (1, 0);
            (_fx.Time, _fx.Grow, _fx.Power, _fx.Mouse) = (_time, _grow, _power, new(_mx, _my, 0, 0));
        }
        _photo.Background = _brush;
        Place();
        _live = false;                                                // a new effect: Update starts it as if nothing had moved before
        Motion.Leave(Beat);
        Update();
        if (files != null) _ = CleanUp();
    }

    /// <summary>The decoded originals are far bigger than what is kept, and Windows only gets them back when they are collected.
    /// In the background: a full stop of the app would be felt in the click after a theme change.</summary>
    static async Task CleanUp()
    {
        await Task.Delay(1500);
        await Task.Run(() => { GC.Collect(2, GCCollectionMode.Forced, false); GC.WaitForPendingFinalizers(); });
    }

    /// <summary>Photo pixels across that the window can show; never more than the photo has.</summary>
    int Wanted(string theme)
    {
        if (ActualWidth < 1 || ActualHeight < 1) return Look.Native;
        double need = ActualWidth * VisualTreeHelper.GetDpi(this).DpiScaleX / Look.Get(theme).Crop(ActualWidth / ActualHeight).Z;
        return need > Look.Native * .92 ? Look.Native : Math.Max(960, (int)Math.Ceiling(need / 64) * 64);
    }

    /// <summary>The window grew a lot (or moved to a sharper screen): read the photo again, bigger.</summary>
    async Task Sharper()
    {
        if (_brush == null || _look == null || _width >= Look.Native) return;
        int mine = ++_grew, turn = _turn;
        await Task.Delay(400);
        if (mine != _grew || turn != _turn) return;                   // the edge is still being dragged, or a theme picked meanwhile is read for this size
        if (_width < Look.Native && Wanted(_want) > _width * 1.15) await Load(_want, false);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Kept.RemoveAll(w => !w.TryGetTarget(out _));
        foreach (var w in Kept) if (w.TryGetTarget(out var e)) e.CacheMode = Picture(newDpi.DpiScaleX);
        OwnPicture(_photo.Effect != null);
        _ = Sharper();
    }

    // ---- what lies on top of the moving photo ----

    static readonly List<WeakReference<UIElement>> Kept = new();
    static BitmapCache Picture(double scale) => new(scale) { SnapsToDevicePixels = true };

    /// <summary>
    /// For a part of the page that lies on the moving photo (title block, sidebar, chips): WPF keeps it as one ready picture.
    /// Without this it draws every letter and icon again in each of the 30 frames, which costs as much as the photo itself.
    /// Give it blocks that seldom change and are not much bigger than what is in them.
    /// </summary>
    public static void Keep(UIElement e)
    {
        Kept.Add(new(e));
        e.CacheMode = Picture(VisualTreeHelper.GetDpi(e).DpiScaleX);
    }

    /// <summary>
    /// The moving photo is drawn once in a picture of its own, at most as wide as the photo file, and that is stretched to the
    /// window. On an enlarged 4K screen the graphics driver still keeps up to 15 pictures as big as the window while it moves
    /// (about 380 MB): that is why the player can pick Lite, and why Lite comes first there (LivingCost in SettingsLook.cs).
    /// </summary>
    void OwnPicture(bool shader)
    {
        if (!shader || ActualWidth < 1) { if (_photo.CacheMode != null) _photo.CacheMode = null; return; }
        double scale = Math.Min(VisualTreeHelper.GetDpi(this).DpiScaleX, Look.Native / ActualWidth);
        if (_photo.CacheMode is BitmapCache c) { if (Math.Abs(c.RenderAtScale - scale) > .001) c.RenderAtScale = scale; }
        else _photo.CacheMode = new BitmapCache(scale);
    }

    // ---- where the picture and the dark parts lie ----

    /// <summary>x, y = middle, z, w = half width and height, in parts of this element; far outside = none.</summary>
    Point4D Pool()
    {
        if (_dim || _text.IsEmpty || _text.Width <= 0) return new(-9, -9, 1, 1);
        double w = ActualWidth, h = ActualHeight;
        return new((_text.Left + _text.Right) / 2 / w, ((_text.Top + _text.Bottom) / 2 + 10) / h, _text.Width / 2 * 1.9 / w, _text.Height / 2 * 4.2 / h);
    }

    void Place()
    {
        if (_look == null || ActualWidth < 1 || ActualHeight < 1) return;
        var c = _look.Crop(ActualWidth / ActualHeight);
        if (_brush != null) _brush.Viewbox = new Rect(c.X, c.Y, c.Z, c.W);
        if (_fx != null)
        {
            _fx.Crop = c;
            _fx.Shade = new(Look.Left, Look.LeftEnd, Look.Below, _dim ? Look.DimAll : 0);
            _fx.Pool = Pool();
        }
        if (_shades.Visibility == Visibility.Visible) Shades();
        OwnPicture(_photo.Effect != null);
    }

    /// <summary>The dark side when no shader does it.</summary>
    void Shades()
    {
        _shades.Children.Clear();
        void Add(Brush b) { b.Freeze(); _shades.Children.Add(new Rectangle { Fill = b }); }
        if (_dim) { Add(new SolidColorBrush(_look!.Dark(Look.DimAll))); return; }
        LinearGradientBrush Side(Point from, Point to, double most)   // smoothstep in 5 steps
        {
            var b = new LinearGradientBrush { StartPoint = from, EndPoint = to };
            for (int i = 0; i <= 4; i++) { double t = 1 - i / 4.0; b.GradientStops.Add(new GradientStop(_look!.Dark(most * t * t * (3 - 2 * t)), i / 4.0)); }
            return b;
        }
        Add(Side(new(0, 0), new(Look.LeftEnd, 0), Look.Left));
        Add(Side(new(0, .98), new(0, .68), Look.Below));
        Add(Side(new(0, 0), new(0, .12), .45));
        var p = Pool();
        if (p.X < -1) return;
        var o = new RadialGradientBrush { Center = new(p.X, p.Y), GradientOrigin = new(p.X, p.Y), RadiusX = p.Z, RadiusY = p.W };
        for (int i = 0; i <= 5; i++) { double d = i / 5.0, t = Math.Clamp((1 - d) / .85, 0, 1); o.GradientStops.Add(new GradientStop(_look!.Dark(.60 * t * t * (3 - 2 * t)), d)); }
        Add(o);
    }

    // ---- moving or not ----

    void Update()
    {
        bool card = Shaders && !_refused, shader = _fx != null && card && Motion.Level is MotionLevel.Full or MotionLevel.Calm;
        _photo.Effect = shader ? _fx : null;
        OwnPicture(shader);
        var shades = _brush != null && !shader ? Visibility.Visible : Visibility.Collapsed;
        if (_shades.Visibility != shades) { _shades.Visibility = shades; if (_look != null && shades == Visibility.Visible) Place(); }
        string? why = _brush == null ? null : !card ? "no graphics card for it" : _dim || !_playing ? "not on Home" : Motion.Level == MotionLevel.Lite ? "Lite is picked" : Motion.Why;
        bool live = _brush != null && why == null;
        State = _brush == null ? "drawn: " + (_broken ?? "nothing read yet") : live ? "live" : "still: " + why;
        if (live == _live)
        {
            if (!live && _fx != null) Rest();
            return;
        }
        _live = live;
        if (live)
        {
            if (_fresh) { _fresh = false; _fx!.Grow = _grow = .12; }      // also when the theme was picked on another page: it grows on Home
            Motion.Join(Beat);
        }
        else { Motion.Leave(Beat); if (_fx != null) Rest(); }
    }

    void Rest() { _fx!.Power = _power = 0; _fx.Grow = _grow = 1; }

    [DllImport("user32")] static extern bool GetCursorPos(out POINT p);
    struct POINT { public int X, Y; }

    /// <summary>One beat sets every moving value; a second animation beside it would double the cost.</summary>
    void Beat(double dt)
    {
        if (_fx == null || _look == null) return;
        _time = (_time + dt) % Look.Loop;
        _fx.Time = _time;
#if SBG_DEV
        Stepped?.Invoke();
#endif
        if (_power < 1) { _power = Math.Min(1, _power + dt / .6); _fx.Power = _power; }     // comes alive softly instead of with a jump
        if (_look.Ice && _grow < 1) { _grow = Math.Min(1, _grow + dt / 7); _fx.Grow = _grow; }
        if (Motion.Level != MotionLevel.Full || !GetCursorPos(out var at)) return;
        var p = PointFromScreen(new Point(at.X, at.Y));
        double x = p.X / ActualWidth * 2 - 1, y = p.Y / ActualHeight * 2 - 1;
        if (Math.Abs(x) > 1 || Math.Abs(y) > 1) return;               // outside: it stays as it was
        double k = 1 - Math.Exp(-dt * 7);
        double nx = _mx + (x - _mx) * k, ny = _my + (y - _my) * k;
        if (Math.Abs(nx - _mx) + Math.Abs(ny - _my) < .0005) return;
        (_mx, _my) = (nx, ny);
        _fx.Mouse = new(_mx, _my, 0, 0);
    }
}

/// <summary>What is different from theme to theme. The numbers are those of the approved page (mock/art/js/gl.js).</summary>
sealed record Look(string Name, double Focus, bool Ice, double[] To, byte[] Glow)
{
    public const double Loop = 1280, Left = .80, LeftEnd = .62, Below = .90, DimAll = .84;      // Loop: same as in common.hlsli
    public const int Native = 1920;

    public static Look Get(string name) => name switch
    {
        "night" => new(name, .80, true, [.012, .020, .042], [0x3F, 0x8F, 0xD6]),
        "fire" => new(name, .90, false, [.030, .018, .014], [0xE2, 0x57, 0x1A]),
        _ => new("sky", .80, false, [.026, .032, .044], [0xD9, 0x79, 0x5C]),
    };

    /// <summary>The part of the 16:9 photo a window of this shape shows: x, y, width, height from 0 to 1.</summary>
    public Point4D Crop(double shape)
    {
        double a = shape / (16.0 / 9);
        return a < 1 ? new((1 - a) * Focus, 0, a, 1) : new(0, (1 - 1 / a) * .35, 1, 1 / a);
    }

    public Color Dark(double strength) => Color.FromArgb((byte)(strength * 255), (byte)(To[0] * 255), (byte)(To[1] * 255), (byte)(To[2] * 255));

    /// <summary>The background without any picture: dark, with a glow of the theme at the upper right.</summary>
    public Brush Drawn()
    {
        Color Mix(double k) => Color.FromRgb((byte)(To[0] * 255 * (1 - k) + Glow[0] * k), (byte)(To[1] * 255 * (1 - k) + Glow[1] * k), (byte)(To[2] * 255 * (1 - k) + Glow[2] * k));
        var b = new RadialGradientBrush { Center = new(.85, .25), GradientOrigin = new(.85, .25), RadiusX = .8, RadiusY = .9 };
        foreach (var (at, k) in new[] { (0.0, .34), (.35, .16), (1.0, .03) }) b.GradientStops.Add(new GradientStop(Mix(k), at));
        b.Freeze();
        return b;
    }

    /// <summary>Everything of this theme from the disk. Any thread.</summary>
    public ArtFiles Read(string root, int photoWidth)
    {
        string P(string f) => Path.Combine(root, Name, f);
        var parts = new List<BitmapSource> { Load(P("mask.png")), Load(Path.Combine(root, "noise.png")), Load(P("plate.jpg")), Load(P("layer.png")) };
        if (Ice) parts.Add(Load(Path.Combine(root, "frost.png")));
        var s = Application.GetResourceStream(new Uri($"shaders/{Name}.ps", UriKind.Relative)) ?? throw new IOException("no shader " + Name);
        using var code = new MemoryStream();
        using (s.Stream) s.Stream.CopyTo(code);
        return new(Load(P("still.jpg"), photoWidth < Native ? photoWidth : 0), Sheet.Of(parts), code.ToArray());
    }

    static BitmapSource Load(string file, int width = 0)
    {
        using var f = File.OpenRead(file);
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;     // masks are data, not colours
        if (width > 0) b.DecodePixelWidth = width;
        b.StreamSource = f;
        b.EndInit();
        b.Freeze();
        return b;
    }
}

/// <summary>
/// Several pictures in one, 2 px apart: each extra picture a shader reads costs processor time in every frame.
/// At = (first pixel centre, distance to the last) in parts of the sheet. No alpha: WPF would multiply it into the data.
/// </summary>
sealed record Sheet(BitmapSource Picture, Point4D[] At)
{
    [DllImport("kernel32")] static extern void RtlMoveMemory(IntPtr to, IntPtr from, nint bytes);

    public static Sheet Of(List<BitmapSource> parts)
    {
        // shelves: the highest first, each picture on the first shelf that still has room; the width that wastes least
        const int gap = 2;
        var order = Enumerable.Range(0, parts.Count).OrderByDescending(i => parts[i].PixelHeight).ThenByDescending(i => parts[i].PixelWidth).ToArray();
        int widest = parts.Max(p => p.PixelWidth);
        var at = Array.Empty<Int32Rect>();
        long best = long.MaxValue;
        for (int full = widest; full <= Math.Min(4096, widest * 3); full += 32)
        {
            var place = new Int32Rect[parts.Count];
            var shelves = new List<(int X, int Y, int H)>();
            foreach (int i in order)
            {
                int w = parts[i].PixelWidth, h = parts[i].PixelHeight, s = shelves.FindIndex(r => r.X + w <= full);
                if (s < 0) { s = shelves.Count; shelves.Add((0, s == 0 ? 0 : shelves[^1].Y + shelves[^1].H + gap, h)); }
                place[i] = new(shelves[s].X, shelves[s].Y, w, h);
                shelves[s] = (shelves[s].X + w + gap, shelves[s].Y, shelves[s].H);
            }
            long area = (long)place.Max(r => r.X + r.Width) * place.Max(r => r.Y + r.Height);
            if (area < best) (best, at) = (area, place);
        }
        int width = at.Max(r => r.X + r.Width), height = at.Max(r => r.Y + r.Height);
        int row4 = width * 4, size = row4 * height;
        var px = Marshal.AllocHGlobal(size);                          // not a managed array: that would stay in the heap for minutes
        BitmapSource b;
        try
        {
            Marshal.Copy(new byte[row4], 0, px, row4);
            for (int y1 = 1; y1 < height; y1++) RtlMoveMemory(px + y1 * row4, px, row4);      // the gaps are black
            for (int i = 0; i < parts.Count; i++)
            {
                int from = at[i].Y * row4 + at[i].X * 4;
                new FormatConvertedBitmap(parts[i], PixelFormats.Bgr32, null, 0).CopyPixels(Int32Rect.Empty, px + from, size - from, row4);
            }
            b = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, px, size, row4);
        }
        finally { Marshal.FreeHGlobal(px); }
        b.Freeze();
        return new(b, at.Select(r => new Point4D((r.X + .5) / width, (r.Y + .5) / height, (r.Width - 1.0) / width, (r.Height - 1.0) / height)).ToArray());
    }
}

sealed record ArtFiles(BitmapSource Photo, Sheet Sheet, byte[] Shader)
{
    public LivingEffect Effect()
    {
        var ps = new PixelShader { ShaderRenderMode = ShaderRenderMode.HardwareOnly };
        ps.SetStreamSource(new MemoryStream(Shader));
        return new(ps, Sheet);
    }
}

/// <summary>The WPF side of shaders/*.hlsl. One class for all themes; the registers are listed in common.hlsli.</summary>
sealed class LivingEffect : ShaderEffect
{
    static DependencyProperty Reg<T>(string name, int register, T start) =>
        DependencyProperty.Register(name, typeof(T), typeof(LivingEffect), new UIPropertyMetadata(start, PixelShaderConstantCallback(register)));

    static readonly Point4D None = new(0, 0, 0, 0);
    public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(LivingEffect), 0);
    public static readonly DependencyProperty SheetProperty = RegisterPixelShaderSamplerProperty("Sheet", typeof(LivingEffect), 1, SamplingMode.Bilinear);
    public static readonly DependencyProperty TimeProperty = Reg("Time", 0, 0.0);
    public static readonly DependencyProperty CropProperty = Reg("Crop", 1, new Point4D(0, 0, 1, 1));
    public static readonly DependencyProperty PowerProperty = Reg("Power", 2, 0.0);
    public static readonly DependencyProperty GrowProperty = Reg("Grow", 3, 1.0);
    // c4..c8: where mask, noise, plate, layer and ice lie in the sheet
    static readonly DependencyProperty[] AtProperties = new[] { "MaskAt", "NoiseAt", "PlateAt", "LayerAt", "IceAt" }.Select((n, i) => Reg(n, 4 + i, None)).ToArray();
    public static readonly DependencyProperty MouseProperty = Reg("Mouse", 9, None);
    public static readonly DependencyProperty ShadeProperty = Reg("Shade", 10, None);
    public static readonly DependencyProperty PoolProperty = Reg("Pool", 11, new Point4D(-9, -9, 1, 1));

    public LivingEffect(PixelShader ps, Sheet sheet)
    {
        PixelShader = ps;
        var b = new ImageBrush(sheet.Picture) { Stretch = Stretch.Fill };
        b.Freeze();
        SetValue(SheetProperty, b);
        for (int i = 0; i < sheet.At.Length; i++) SetValue(AtProperties[i], sheet.At[i]);
        foreach (var p in new[] { InputProperty, SheetProperty, TimeProperty, CropProperty, PowerProperty, GrowProperty, MouseProperty, ShadeProperty, PoolProperty }.Concat(AtProperties))
            UpdateShaderValue(p);
    }

    public double Time { get => (double)GetValue(TimeProperty); set => SetValue(TimeProperty, value); }
    public Point4D Crop { get => (Point4D)GetValue(CropProperty); set => SetValue(CropProperty, value); }
    public double Power { get => (double)GetValue(PowerProperty); set => SetValue(PowerProperty, value); }
    public double Grow { get => (double)GetValue(GrowProperty); set => SetValue(GrowProperty, value); }
    public Point4D Mouse { get => (Point4D)GetValue(MouseProperty); set => SetValue(MouseProperty, value); }
    public Point4D Shade { get => (Point4D)GetValue(ShadeProperty); set => SetValue(ShadeProperty, value); }
    public Point4D Pool { get => (Point4D)GetValue(PoolProperty); set => SetValue(PoolProperty, value); }
}
