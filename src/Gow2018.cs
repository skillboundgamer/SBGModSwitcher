using System.IO;

namespace ModSwitcher2;

/// <summary>Can a recipe that needs God of War (2018) be built on this PC?</summary>
public enum Gow2018State { Ready, NotFound, OtherFile }

/// <summary>
/// The player's own God of War (2018), for "recipe2018" steps (no 2018 data ships with a pack). Looked for in the
/// folder the player chose (settings), then in the Steam libraries. A folder counts when the file the recipe needs is
/// in it. Test switch: env SBG_STEAM_LIBS = ';'-separated library folders used instead of the real Steam ones.
/// </summary>
public static class Gow2018
{
    const string SteamRel = @"steamapps\common\GodOfWar";   // Steam app 1593500
    public const string Title = "God of War (2018)";

    /// <summary>The game folder that holds <paramref name="file"/>, or null.</summary>
    public static string? Find(string file)
    {
        var chosen = AppSettings.Load().Gow2018Path;
        if (Holds(chosen, file)) return chosen;
        try
        {
            var fake = Environment.GetEnvironmentVariable("SBG_STEAM_LIBS");
            var libs = fake != null ? fake.Split(';', StringSplitOptions.RemoveEmptyEntries) : GameLocator.SteamLibraries();
            foreach (var lib in libs)
            {
                var d = Path.Combine(lib, SteamRel);
                if (Holds(d, file)) return d;
            }
        }
        catch (Exception) { /* registry or vdf unreadable: not found, the player can choose the folder */ }
        return null;
    }

    public static bool Holds(string? dir, string file) => !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, file));
}
