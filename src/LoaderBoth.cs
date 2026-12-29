using System.IO;

namespace ModSwitcher2;

/// <summary>Not a failure: another mod's own Kratos script (or core.color) is in the game, and ours would take its place. Nothing was written.
/// The window asks the player; "Use ours" goes on.</summary>
public sealed class ScriptsAskException() : InvalidOperationException(LoaderBoth.Question);

/// <summary>
/// One click puts in both: our mod loader (LoaderInstall.cs), then the script files that let the game run Lua mods (Loader.cs). The script
/// files come out of the app itself, so no mod has to be installed. The loader stays when the scripts fail; a failed try leaves the
/// script files as they were. Another mod's script is never replaced without a yes. Off the UI thread, game closed.
/// </summary>
public static class LoaderBoth
{
    public const string Title = "Another mod changes Kratos' script";
    public const string Question = "Another mod changes Kratos' script. Use ours? Theirs is saved and comes back when you remove the loader.";

    /// <param name="Wrote">something in the game changed</param>
    /// <param name="Asks">the loader is in; the scripts wait for the player's answer</param>
    /// <param name="Failed">the loader is in; why the scripts are not</param>
    public sealed record Done(List<string> Lines, bool Wrote, bool Asks, string? Failed);

    /// <summary>Throws when our loader itself cannot go in (then nothing was changed, as LoaderInstall.Install says).</summary>
    /// <param name="data">a mod folder with its own copy of the script files; null = those of the app</param>
    public static Done Put(string game, string? data, bool useOurs)
    {
        var lines = LoaderInstall.Install(game);
        bool wrote = !lines.All(l => l.EndsWith("nothing to do", StringComparison.Ordinal));
        if (!SbgLoader.Runs(game)) return new(lines, wrote, false, null);   // a developer's build that is switched off
        try
        {
            lines.AddRange(Loadout.OffWithoutCard(game, data));
            var did = Loader.InstallWhole(game, data ?? AppContext.BaseDirectory, useOurs);
            lines.AddRange(did);
            wrote |= did.Any(l => l.Contains(" <- "));
            return new(lines, wrote, false, null);
        }
        catch (ScriptsAskException) { return new(lines, wrote, true, null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            return new(lines, wrote, false, ex.Message);
        }
    }

    /// <summary>Stops an Apply before its first write when another mod's script is in the place of ours.</summary>
    public static void AskFirst(string game) { if (Loader.Foreign(game).Count > 0) throw new ScriptsAskException(); }
}

public static partial class Loader
{
    /// <summary>The script files in the place of ours that belong to somebody else: not our bytes of any version, no mark of ours in them.</summary>
    public static List<string> Foreign(string gameRoot)
    {
        var recs = Records();
        var root = RootKey(gameRoot);
        var res = new List<string>();
        foreach (var f in FilesFor(gameRoot))
        {
            var path = Path.Combine(gameRoot, f.Game);
            if (!File.Exists(path)) continue;
            var have = File.ReadAllBytes(path);
            if (System.Text.Encoding.UTF8.GetString(have).Contains(f.Ours, StringComparison.Ordinal) || Shipped(f, have)
                || recs.Any(r => r.Root == root && r.Game.Equals(f.Game, StringComparison.OrdinalIgnoreCase) && r.Matches(Sha(have)))) continue;
            res.Add(f.Game);
        }
        return res;
    }

    /// <summary><see cref="Install"/>, all of it or nothing: after a failure the script files and our list of them are as before.</summary>
    internal static List<string> InstallWhole(string gameRoot, string dataRoot, bool useOurs)
    {
        static byte[]? Bytes(string p) => File.Exists(p) ? File.ReadAllBytes(p) : null;
        var was = Files.Select(f => (f.Game, Bytes: Bytes(Path.Combine(gameRoot, f.Game)))).ToList();
        var list = Bytes(StatePath);
        try { return Install(gameRoot, dataRoot, useOurs); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            bool back = true;
            foreach (var (rel, bytes) in was)
                try
                {
                    var p = Path.Combine(gameRoot, rel);
                    if (Bytes(p) is var now && (now == null ? bytes == null : bytes != null && now.AsSpan().SequenceEqual(bytes))) continue;
                    if (bytes == null) File.Delete(p); else LoaderInstall.Put(p, bytes, true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { back = false; }
            // with a file that could not be put back, the list of what is ours must stay as it is now, else nobody could take it out
            if (back)
            {
                if (list != null) File.WriteAllBytes(StatePath, list); else if (File.Exists(StatePath)) File.Delete(StatePath);
                Wrote.RemoveEmptyDirs(gameRoot, Array.Empty<string>());
            }
            throw;
        }
    }
}
