using System.IO;
using System.Windows.Media;

namespace ModSwitcher2;

/// <summary>The pictures beside the exe. A missing folder or file is no error: the caller draws something else.</summary>
public static class Pics
{
    public static string Root { get; } = Path.Combine(AppContext.BaseDirectory, "pictures");
    public static ImageSource? Cached(string name) => null;
    public static Task<ImageSource?> GetAsync(string name, int decodeWidth = 0) => Task.FromResult<ImageSource?>(null);
    public static string? Chip(string packId, string groupId) => null;
}
