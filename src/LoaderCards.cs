using System.IO;

namespace ModSwitcher2;

/// <summary>One state of the mod loader as the player reads it. Title / Text / Button / Second: the card. Blocks = no mod that needs the
/// loader can be turned on. First = what a mod's switch says then. Line = one line after a game start (LoaderProof.cs). Did = after the button.</summary>
public sealed record LoaderCard(string Title, string Text, string Button = "-", string Second = "-", bool Blocks = false,
                                string? First = null, string? Line = null, string? Did = null, string? File = null)
{
    public string Why => First ?? Title;
}

/// <summary>A button of the loader could not finish; <see cref="Card"/> = the card that says why (LoaderCards.All).</summary>
public sealed class LoaderCardException(string card, string message, Exception? inner = null) : IOException(message, inner)
{
    public string Card { get; } = card;
}

/// <summary>Every word about the mod loader, in one place: the first start, Home, Settings, a mod's switch and the line after a game start
/// all read them here. The ids are those of the approved mock.</summary>
public static class LoaderCards
{
    public const string Ok = "ok";
    public const string CloseGame = "Close the game first";
    /// <summary>How to let the app write into the game folder (card "noaccess").</summary>
    public static readonly string[] Allow =
    {
        "Close the game and Steam.", "Windows Security, Ransomware protection: allow this app.", "Still no? Start this app once as administrator.",
    };
    /// <summary>What the game loses with GoWR MIO ("What changes?").</summary>
    public const string MioGone = "View angle, camera distance, Kratos speed, inventory editor, changed menu texts, controller warning, its console and log.";

    const string Repair = "The mod loader needs a repair", Fix = "Fix it", Folder = "Open the folder", Again = "Check again", InWay = "A file is in the way";

    static readonly LoaderCard Mio = new("Switch the mod loader",
        "GoWR MIO is in your game. Our mods need our own loader. MIO is moved to a safe place. Your other mods stay.",
        "Switch", "What changes?", true, "Switch the mod loader first");

    public static readonly IReadOnlyDictionary<string, LoaderCard> All = new Dictionary<string, LoaderCard>
    {
        [Ok] = new("The mod loader is on", "It loads the mods into the game."),
        ["noloader"] = new("Mod loader", $"It lets the game load mods. {Brand.Name} brings its own.", "Add the mod loader", Blocks: true,
                           First: "Add the mod loader first", Line: "The mod loader is not in the game yet"),
        ["mio"] = Mio,
        ["mioextras"] = Mio,
        // after the full reset: nothing is wrong, and the way back is one click (LoaderScreens.cs)
        ["asbefore"] = new($"Your game is as it was before {Brand.Name}", "All mods are off. To use mods again, add the mod loader.", "Add the mod loader"),
        ["scripts"] = new("The mod loader is on, but one part is missing", "Mods without scripts work.", "Try again"),
        ["scriptsout"] = new("1 mod does not run yet", "", "Turn it on"),
        ["half"] = new("The switch did not finish", "Nothing is lost.", "Finish", "Put GoWR MIO back", true, "Finish the switch first"),
        ["oldloader"] = new("A newer mod loader is ready", "The one in the game still works.", "Update"),
        ["inimissing"] = new(Repair, "Its settings are missing.", Fix, Blocks: true, Did: "The settings file is back"),
        ["inioff"] = new(Repair, "It is switched off.", Fix, Blocks: true, Did: "The mod loader is switched on again"),
        ["winmm"] = new(InWay, "winmm.dll in your game folder is not ours and not a GoWR MIO we know. Move it out, then press Check again.", Folder, Again, true, File: "winmm.dll"),
        ["otherloader"] = new("Another mod loader is in the game", "Our mods cannot run beside it. Take it out with its own uninstall.", Folder, Again, true, File: "winmm.dll"),
        ["otherversion"] = new(InWay, "version.dll in your game folder is not ours. Move it out, then press Check again.", Folder, Again, true, File: SbgLoader.Dll),
        ["noaccess"] = new("Windows does not let us write here", "Nothing was changed. How to allow it:", "Try again", Folder, true),
        ["gone"] = new("Something took the loader out again", "Most likely your antivirus. Allow the file, then add it again.", "Add it again", "What to allow", true),
        // after a game start (LoaderProof.cs)
        ["norun"] = new("The mod loader is on", "It loads the mods into the game.", Line: "No game start seen since the last change. Start the game once."),
        ["early"] = new("The mod loader is on", "It loads the mods into the game."),
        ["pmio"] = Mio with { Line = "GoWR MIO is back in the game" },
        ["pwinmm"] = new("winmm.dll is in the way", "The loader stood still in the last game start. Move the file out, then press Check again.", Folder, Again, true, File: "winmm.dll"),
        ["poff"] = new("The loader is switched off in its settings", "The last game start had no mods.", Fix, Blocks: true, Did: "The mod loader is switched on again"),
        ["pnewgame"] = new("The game has a new version", "The loader waits for an update.", "Check for an update"),
        ["ppart"] = new("Exact turns are off", "A mod that is on needs them.", Fix, Did: "Exact turns are on again"),
        ["pnolog"] = new("The game started without the loader", "The last start left no line from it.", "Add it again", Blocks: true),
        ["pscript"] = new("A script of ours was changed", "Your mods may not start.", Fix, Did: "Our script is back"),
        ["pmod"] = new("{mod} did not start", "The loader ran, the other mods are fine.", "Report"),
        ["pcrash"] = new("The game closed very early", "The loader ran, then nothing more came.", "Report"),
    };

    /// <summary>The cards whose button writes into the game: it waits while the game runs.</summary>
    public static bool Writes(string card) => card is "noloader" or "mio" or "mioextras" or "half" or "oldloader" or "inimissing" or "inioff" or "gone" or "asbefore" or "scripts" or "scriptsout";
}
