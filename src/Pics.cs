using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ModSwitcher2;

/// <summary>
/// The pictures beside the exe. A missing folder or a broken file is no error: the answer is null and the caller draws
/// something else. Each picture is read once, in the size it is shown in. UI thread only (the reading itself is not).
/// </summary>
public static class Pics
{
    public static string Root { get; } = Path.Combine(AppContext.BaseDirectory, "pictures");

    static readonly Dictionary<string, (int Width, Task<ImageSource?> Read)> Known = new();

    /// <summary>null = not read yet, or missing.</summary>
    public static ImageSource? Cached(string name) => Known.TryGetValue(name, out var k) && k.Read.IsCompletedSuccessfully ? k.Read.Result : null;

    /// <summary>name = path inside the folder with "/", for example "chips/hrolf.jpg" or "sky/still.jpg". decodeWidth in pixels, 0 = as it is.</summary>
    public static Task<ImageSource?> GetAsync(string name, int decodeWidth = 0)
    {
        if (Known.TryGetValue(name, out var k) && (k.Width == 0 || decodeWidth > 0 && k.Width >= decodeWidth)) return k.Read;
        var read = Task.Run(() => Read(Path.Combine(Root, name), decodeWidth));
        Known[name] = (decodeWidth, read);
        return read;
    }

    static ImageSource? Read(string file, int width)
    {
        try
        {
            using var f = File.OpenRead(file);
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;                 // the file is free again at once
            if (width > 0) b.DecodePixelWidth = width;
            b.StreamSource = f;
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or COMException or OverflowException or InvalidOperationException)
        {
            return null;
        }
    }

    // which mod has which small picture; mods that are not listed get a drawn sign
    static readonly Dictionary<string, (string Pack, string Pic)> Chips = new()
    {
        ["kings"] = ("twohrolfs", "hrolf"), ["kingvoice"] = ("twohrolfs", "hrolf"), ["gna"] = ("twogna", "gna"),
        ["gnaking"] = ("gnaking", "gnaking"), ["gnasigrun"] = ("gnasigrun", "gnasigrun"), ["msprush"] = ("msprush", "rush"),
        ["anycompanion"] = ("anycompanion", "thor"), ["valdoor"] = ("tyr", "door"), ["tyrweapons"] = ("tyr", "tyr"), ["loadout"] = ("tyr", "kratos"),
        ["axehide"] = ("axehide", "axehide"), ["waistguard"] = ("waistguard", "waistguard"),
    };

    /// <summary>"chips/hrolf.jpg", or null = draw a sign. packId "" = the app's own list; the Kratos loadout is the group "loadout".</summary>
    public static string? Chip(string packId, string groupId) =>
        Chips.TryGetValue(groupId, out var c) && (packId == "" || packId == c.Pack) ? $"chips/{c.Pic}.jpg" : null;

    /// <summary>"thumbs/hrolf.jpg", the small square picture, or null = draw a sign.</summary>
    public static string? Thumb(string packId, string groupId) =>
        Chips.TryGetValue(groupId, out var c) && (packId == "" || packId == c.Pack) ? $"thumbs/{c.Pic}.jpg" : null;

    /// <summary>The stone card of a mod (480x600, see-through around the stone). A mod without its own picture gets the empty
    /// frame of its tab; the caller draws a sign into it (ownPicture false).</summary>
    public static string Card(string packId, string groupId, string tab, out bool ownPicture)
    {
        ownPicture = Chips.TryGetValue(groupId, out var c) && (packId == "" || packId == c.Pack);
        return ownPicture ? $"cards/{c.Pic}.png" : $"cards/frame_{(tab is "companions" or "valhalla" or "tweaks" ? tab : "boss")}.png";
    }
}
