namespace ModSwitcher2;

/// <summary>The few words the Overview's Script loader card shows for a Loader.Problem text ("Off · MIO's Lua dump is off").
/// The full text, with what to do, stays in the card's tooltip. A text this list does not know reads "cannot run".</summary>
public static class LoaderWhy
{
    static readonly (string Part, string Short)[] Known =
    {
        ("set lua=1 under [dump]", "MIO's Lua dump is off"),
        ("set lua=1 under [replace]", "MIO's Lua replace is off"),
        ("set replace_lua=1 under [scripts]", "replace_lua is off"),
        ("Kratos' script is missing", "Kratos' script is missing"),
        ("Kratos' saved script is not the kind", "unknown Kratos script"),
        ("core.color is missing", "a game script is missing"),
        ("Another mod loader in your game uses the file", "another mod uses our file"),
    };

    public static string Short(string problem)
    {
        foreach (var (part, text) in Known)
            if (problem.Contains(part, StringComparison.Ordinal)) return text;
        return "cannot run";
    }
}
