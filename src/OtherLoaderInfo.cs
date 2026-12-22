using System.IO;
using System.Text.Json;

namespace ModSwitcher2;

/// <summary>What the other loader's receipt says (OtherLoaderMarks.Receipt). READ ONLY: this app never writes it.</summary>
public sealed record OtherLoaderInfo(string ModVersion, string Payload, string LoaderSha, bool OwnsColor)
{
    /// <summary>The one version our hook was tried with (2026-11-18): it is not asked about at the first install.</summary>
    public bool Tested => Payload.StartsWith(OtherLoaderMarks.KnownPayload, StringComparison.OrdinalIgnoreCase)
                          && LoaderSha.StartsWith(OtherLoaderMarks.KnownLoader, StringComparison.OrdinalIgnoreCase);

    /// <summary>The Overview row text. Plain words, with the version number of the receipt.</summary>
    public string Text(bool hookInPlace)
    {
        if (OwnsColor) return "Another mod loader in your game uses the file our Kratos mods need. They stay off while it is installed.";
        var found = $"Files of another mod loader{(ModVersion == "" ? "" : $" (version {ModVersion})")} are in your game.";
        if (Tested) return found + (hookInPlace ? "" : " Press Apply to turn our Kratos mods on.");
        return found + " This is not tested with our mods." + (hookInPlace ? " If you see a problem, press Turn off our Kratos hook." : "");
    }
}

public static class OtherLoaderReceipt
{
    const string Color = "libraries/core/color.lua";

    /// <summary>Reads the receipt of the game folder; null = no receipt (one this app cannot read counts as an unknown version, never as absent when the file exists, see <see cref="Exists"/>).</summary>
    public static OtherLoaderInfo? Read(string gameRoot)
    {
        var p = Path.Combine(gameRoot, OtherLoaderMarks.Receipt);
        if (!File.Exists(p)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(p));
            var r = doc.RootElement;
            string Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            string loader = "";
            if (r.TryGetProperty("loader", out var l) && l.ValueKind == JsonValueKind.Object && l.TryGetProperty("files", out var lf) && lf.ValueKind == JsonValueKind.Object)
                foreach (var f in lf.EnumerateObject()) if (f.Name.Equals("winmm.dll", StringComparison.OrdinalIgnoreCase) && f.Value.ValueKind == JsonValueKind.String) loader = f.Value.GetString() ?? "";
            bool owns = false;
            if (r.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Object)
                foreach (var f in files.EnumerateObject()) if (f.Name.Replace('\\', '/').EndsWith(Color, StringComparison.OrdinalIgnoreCase)) owns = true;
            return new(Str(r, "mod_version"), Str(r, "payload"), loader, owns);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new("", "", "", false);   // unreadable receipt: it is there, version unknown (untested text)
        }
    }

    /// <summary>The game paths the receipt lists (its files and backups); null = no receipt.</summary>
    public static List<string>? Files(string gameRoot)
    {
        var p = Path.Combine(gameRoot, OtherLoaderMarks.Receipt);
        if (!File.Exists(p)) return null;
        var list = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(p));
            foreach (var key in new[] { "files", "backups" })
                if (doc.RootElement.TryGetProperty(key, out var o) && o.ValueKind == JsonValueKind.Object)
                    foreach (var f in o.EnumerateObject()) list.Add(f.Name);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        return list;
    }

    public static bool Exists(string gameRoot) => File.Exists(Path.Combine(gameRoot, OtherLoaderMarks.Receipt));

    // ---- our own state file: what this app told the player about a version of the other loader ----
    sealed class State { public List<string> Asked { get; set; } = new(); }
    static string StatePath => Path.Combine(AppSettings.Dir, "loader", "otherloader.json");
    static State Load() { try { return File.Exists(StatePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) ?? new() : new(); } catch (JsonException) { return new(); } }

    /// <summary>The first install beside an untested version asks once: the first call returns false (and remembers), the next true.</summary>
    public static bool AskedAlready(string payloadKey)
    {
        var s = Load();
        if (s.Asked.Contains(payloadKey)) return true;
        s.Asked.Add(payloadKey);
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        var tmp = StatePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s));
        File.Move(tmp, StatePath, overwrite: true);
        return false;
    }
}
