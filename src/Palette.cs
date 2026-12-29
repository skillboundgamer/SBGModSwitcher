using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;

namespace ModSwitcher2;

/// <summary>
/// Every colour of the app, in one object. The brushes in Theme.xaml bind their Color to this indexer, so a new theme is one
/// change event and nothing is built again. A bound brush is also the only kind WPF does not freeze: with a plain value a
/// theme change would do nothing.
/// The 13 tokens per theme are the approved ones; every other shade is computed from them here.
/// </summary>
public sealed class Palette : INotifyPropertyChanged
{
    public static readonly string[] Themes = { "sky", "night", "fire" };
    public static readonly string[] Tokens = { "bg", "panel", "solid", "line", "ink", "soft", "acc", "acc2", "on-acc", "lit", "ok", "bad", "warn" };

    static readonly Dictionary<string, uint[]> Values = new()
    {
        ["sky"] = new uint[] { 0xFF0C0F14, 0xE012161D, 0xFF141922, 0x1CFFFFFF, 0xFFF3F1EE, 0xFFC3C6CF, 0xFFF2AB88, 0xFFD9795C, 0xFF25100A, 0xFFFFE0CD, 0xFF86D9A4, 0xFFFF8F86, 0xFFFFD27A },
        ["night"] = new uint[] { 0xFF070B14, 0xE00B1322, 0xFF0D1728, 0x22A9CFFF, 0xFFEEF5FF, 0xFFB4C4DC, 0xFF8FD0FF, 0xFF3F8FD6, 0xFF04152A, 0xFFDEF1FF, 0xFF86E0C8, 0xFFFF949C, 0xFFFFDB8F },
        ["fire"] = new uint[] { 0xFF0D0807, 0xE0170E0A, 0xFF1B110C, 0x20FFC89A, 0xFFFBF1E6, 0xFFD3BFAE, 0xFFFFAB4D, 0xFFE2571A, 0xFF2A0D02, 0xFFFFE2B0, 0xFFA5D97C, 0xFFFF8A78, 0xFFFFE08A },
    };

    public static Palette Now { get; } = new();   // below Values: static fields are made from top to bottom

    string _theme = "sky";
    Dictionary<string, Color> _now;

    public event PropertyChangedEventHandler? PropertyChanged;

    Palette() => _now = Make(_theme);

    /// <summary>"sky", "night" or "fire"; anything else is "sky".</summary>
    public string Theme
    {
        get => _theme;
        set
        {
            var t = Array.IndexOf(Themes, value) < 0 ? "sky" : value;
            if (t == _theme) return;
            _theme = t;
            _now = Make(t);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
        }
    }

    public Color this[string key] => _now[key];

    public static Color Token(string theme, string token) => Argb(Values[theme][Array.IndexOf(Tokens, token)]);

    /// <summary>A brush for code that needs its own one (a gradient, a brush that is animated): it follows the theme like the others.</summary>
    public static SolidColorBrush Brush(string key)
    {
        var b = new SolidColorBrush();
        BindingOperations.SetBinding(b, SolidColorBrush.ColorProperty, new Binding($"[{key}]") { Source = Now, Mode = BindingMode.OneWay });
        return b;
    }

    static Dictionary<string, Color> Make(string theme)
    {
        Color T(string token) => Token(theme, token);
        Color bg = T("bg"), solid = T("solid"), line = T("line"), ink = T("ink"), soft = T("soft"), acc = T("acc"), warn = T("warn");
        var white = Argb(0xFFFFFFFF);
        var black = Argb(0xFF000000);
        var chip = Mix(black, bg, 0.80);
        return new()
        {
            // grounds. Card lies on the photo and lets a little of it through; Panel is under text of a dialog and does not
            ["Bg"] = bg, ["Card"] = T("panel"), ["Card2"] = Mix(solid, ink, 0.09), ["Panel"] = solid, ["Popup"] = solid,
            ["Tip"] = Mix(bg, black, 0.15), ["Well"] = Alpha(black, 0.50), ["IcoBg"] = Alpha(acc, 0.12),
            ["Hover"] = Alpha(white, 0.08), ["Hover2"] = Alpha(white, 0.14), ["Track"] = Alpha(white, 0.16), ["Knob"] = Mix(ink, solid, 0.06),
            ["Scrim"] = Alpha(black, 0.69), ["Veil"] = Alpha(bg, 0.82), ["Shadow"] = black,
            // lines and text
            ["Line"] = line, ["LineHi"] = Alpha(line, Math.Min(1, line.A / 255.0 * 2.4)), ["Txt"] = ink, ["Dim"] = soft, ["Faint"] = Mix(soft, bg, 0.32),
            // accent. Acc2 = a filled ground under light text (a picked choice); AccLow = the dark end of the big button
            ["Acc"] = acc, ["AccBg"] = Alpha(acc, 0.12), ["Acc2"] = Mix(solid, acc, 0.34), ["AccLow"] = T("acc2"), ["OnAcc"] = T("on-acc"), ["Lit"] = T("lit"),
            ["OnAccLine"] = Alpha(T("on-acc"), 0.32), ["BigRim"] = Alpha(white, 0.20), ["BigGlint"] = Alpha(white, 0.60), ["White"] = white,
            ["BigOff"] = Alpha(Mix(bg, white, 0.02), 0.90),
            // states: the grounds are filled, so text on them stays readable over the photo
            ["Ok"] = T("ok"), ["OkBg"] = Mix(solid, T("ok"), 0.14), ["Warn"] = warn, ["WarnBg"] = Mix(solid, warn, 0.14), ["WarnLine"] = Alpha(warn, 0.30),
            ["Bad"] = T("bad"), ["BadBg"] = Mix(solid, T("bad"), 0.14),
            // sidebar, title bar and the chips on Home: black glass over the photo
            ["SideFrom"] = Alpha(black, 0.72), ["SideTo"] = Alpha(black, 0.52), ["SideNow"] = Alpha(black, 0.30), ["HeadFrom"] = Alpha(black, 0.60), ["Clear"] = Alpha(black, 0),
            ["Chip"] = chip, ["ChipGlass"] = Alpha(chip, 0.80), ["ChipClear"] = Alpha(chip, 0),
            // the name cut into the plate of a stone card: part of the picture, the same in every theme
            ["Stone"] = Argb(0xFFECD8A8),
        };
    }

    static Color Argb(uint v) => Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    static Color Alpha(Color c, double a) => Color.FromArgb((byte)Math.Round(a * 255), c.R, c.G, c.B);
    static Color Mix(Color a, Color b, double part)
    {
        byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * part);
        return Color.FromArgb(255, M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
    }

    /// <summary>--palette: "theme TAB key TAB #AARRGGBB" for every token and shade (the test compares the tokens with the approved list).</summary>
    public static int Cli(System.IO.TextWriter o)
    {
        foreach (var t in Themes)
        {
            foreach (var k in Tokens) o.WriteLine($"{t}\ttoken\t{k}\t{Token(t, k)}");
            foreach (var (k, c) in Make(t)) o.WriteLine($"{t}\tshade\t{k}\t{c}");
        }
        return 0;
    }
}

/// <summary>The name people read. The exe, the app data folder and the mutex keep their old names, so an update finds everything.</summary>
public static class Brand
{
    public const string Name = "BoundRealms";
    public const string Line = "Mods for God of War Ragnarök";
#if SBG_DEV
    public const string Title = Name + " DEV";   // our own build: never mixed up with the public one
#else
    public const string Title = Name;
#endif
}
