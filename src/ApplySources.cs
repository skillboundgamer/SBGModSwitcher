using System.IO;

namespace ModSwitcher2;

/// <summary>
/// The files a preset only READS: a script taken out of a big game file, blocks copied from one, a script the mod loader
/// dumped. Looked at before step 1, so a file another mod or tool changed never leaves the mod half in the game.
/// It asks for exactly what Recipe.Build asks for later: a mod that can be built is never refused here. A file a mod of
/// ours changed has a saved original, and that one is read (<see cref="OwnOriginal"/>).
/// </summary>
public sealed partial class ModApplier
{
    /// <summary>The player's own original of a game file: the saved one, or the file itself while no mod of ours changed it.</summary>
    string OwnOriginal(string rel) => File.Exists(Orig(rel)) ? Orig(rel) : Game(rel);

    /// <summary>The file a recipe starts from.</summary>
    string BasePath(Recipe rec, string rel)
    {
        var from = rec.Base.Length > 0 ? rec.Base : rel;
        return rec.Source == "dump" ? Game(Recipe.DumpPath(from)) : OwnOriginal(from);
    }

    string MissingBase(Recipe rec, string rel)
    {
        var from = rec.Base.Length > 0 ? rec.Base : rel;
        return rec.Source == "dump"
            ? $"the mod loader's dump of {Path.GetFileName(from)} is missing ({Recipe.DumpPath(from)}): {SbgLoader.DumpHow(_game)}"
            : "missing game file " + from;
    }

    /// <param name="dumps">false = game files; true = the loader's dumps, once DumpFill had its chance to fill a missing one.</param>
    void CheckSources(ModPreset p, bool dumps)
    {
        var made = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // by an earlier step: not there yet is fine
        foreach (var s in p.Steps)
        {
            if (s[0] is "recipe" or "reciperestart" && !_m.RecipeMatches(s[1], s[2]))
            {
                var rec = _m.RecipeOf(s[1]);
                // also a file CheckOriginals looked at: it says nothing when that is missing, or when the saved original is another version
                if ((rec.Source == "dump") == dumps) RequireBase(rec, s[2], made);
                if (!dumps)
                    foreach (var d in rec.Edits.Where(e => e.Op == "insert" && e.Donor != Recipe.Donor2018).Select(e => e.Donor).Distinct(StringComparer.OrdinalIgnoreCase))
                        RequireDonor(rec, d, made);
            }
            if (s[0] is "put" or "putrestart" or "recipe" or "reciperestart") made.Add(s[2]);
        }
    }

    void RequireBase(Recipe rec, string rel, HashSet<string> made)
    {
        var path = BasePath(rec, rel);
        if (!File.Exists(path))
        {
            if (made.Contains(Path.GetRelativePath(_game, path))) return;
            throw new FileNotFoundException(MissingBase(rec, rel) + (rec.Source == "dump" ? "" : ". " + Verify) + " (nothing was changed)");
        }
        if (_m.UnpackedSha(new FileInfo(path)) == rec.Orig) return;
        // a dump is the loader's copy: Steam does not know it, and a missing one is made again
        throw rec.Source != "dump" ? NotOriginal(path) : new InvalidOperationException(
            $"The mod loader's copy of {Path.GetFileName(path)} is not the game's original: another mod or tool changed it, or the game was updated. " +
            $"Turn the other mod off, or Steam -> Verify integrity of game files. Then delete {Path.GetRelativePath(_game, path)} and try again (nothing was changed).");
    }

    /// <summary>Only the copied blocks count: a donor changed somewhere else still builds the mod. The whole file is
    /// unpacked only when it is not known to be the game's own.</summary>
    void RequireDonor(Recipe rec, string donor, HashSet<string> made)
    {
        var path = OwnOriginal(donor);
        if (!File.Exists(path))
        {
            if (made.Contains(donor)) return;
            throw new FileNotFoundException($"missing game file {donor}. {Verify} (nothing was changed)");
        }
        if (_m.IsGameOriginal(donor, path) != true && !rec.DonorFits(donor, File.ReadAllBytes(path))) throw NotOriginal(path);
    }

    const string Verify = "Steam -> Verify integrity of game files, then try again";

    InvalidOperationException NotOriginal(string path) => new(Under(path, _game)
        ? $"{Path.GetFileName(path)} is not the game's original: another mod or tool changed it, or the game was updated. This mod is made from " +
          $"that file. Turn the other mod off, or {Verify} (nothing was changed)."
        : $"The app's saved original of {Path.GetFileName(path)} is from another game version than this mod. Look for an update of the mod (nothing was changed).");
}
