using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace ModSwitcher2;

/// <summary>
/// What this app wrote into one game folder, so that Off and the full reset can tell our file from one that somebody changed after us:
///  - Files: game file -> the sha256 of what we wrote last (gone again when the original is back or our file is out);
///  - Dirs: the folders below mod\ that we made; Empty: those that were there before us, empty (they stay);
///  - Room: another mod's file under mod\ that we made room for -> our saved copy of it. It comes back when our mod goes off.
/// A file written by an older version of the app is not in here: PackClash.Changed then asks the installed mods what they make.
/// The book lies in the app's settings folder, one per game folder. Off the UI thread.
/// </summary>
public static class Wrote
{
    sealed class Book
    {
        public Dictionary<string, string> Files { get; set; } = new();
        public List<string> Dirs { get; set; } = new();
        public List<string> Empty { get; set; } = new();
        public Dictionary<string, string> Room { get; set; } = new();
    }

    static readonly object Gate = new();

    static string BookPath(string game) => Path.Combine(AppSettings.Dir, "loader", $"wrote-{LoaderSwitch.Key(game)}.json");
    static string RoomDir(string game) => Path.Combine(AppSettings.Dir, "saved", "room-" + LoaderSwitch.Key(game));
    static string Norm(string rel) => rel.Replace('/', '\\').TrimStart('\\').ToLowerInvariant();

    static Book Load(string game)
    {
        // a broken book: the one of the write before counts. Without any, nothing is known to be ours from here, the mods are asked instead
        foreach (var p in new[] { BookPath(game), BookPath(game) + ".bak" })
            try { if (File.Exists(p) && JsonSerializer.Deserialize<Book>(File.ReadAllText(p)) is { } b) return b; }
            catch (JsonException) { }
        return new();
    }

    static bool Reads(string path)
    {
        try { return File.Exists(path) && JsonSerializer.Deserialize<Book>(File.ReadAllText(path)) != null; }
        catch (JsonException) { return false; }
    }

    static void Save(string game, Book b)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(BookPath(game))!);
        var tmp = BookPath(game) + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(b, new JsonSerializerOptions { WriteIndented = true }));
        if (Reads(BookPath(game))) File.Copy(BookPath(game), BookPath(game) + ".bak", overwrite: true);
        File.Move(tmp, BookPath(game), overwrite: true);
    }

    static T Read<T>(string game, Func<Book, T> f) { lock (Gate) return f(Load(game)); }
    static void Change(string game, Action<Book> f) { lock (Gate) { var b = Load(game); f(b); Save(game, b); } }

    /// <summary>sha256 of a file as it is now (never from a cache: a copied file can keep size and time of the one before).</summary>
    public static string Sha(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    // ---------- files ----------

    /// <summary>The game file is now as we want it: remember it.</summary>
    public static void Note(string game, string rel) { var sha = Sha(Path.Combine(game, rel)); Change(game, b => b.Files[Norm(rel)] = sha); }

    /// <summary>These bytes go in next: written down BEFORE the file changes, beside the ones that are there now, so a break in between never
    /// makes our file somebody else's.</summary>
    public static void Expect(string game, string rel, string sha) =>
        Change(game, b => b.Files[Norm(rel)] = b.Files.TryGetValue(Norm(rel), out var was) ? sha + "|" + was.Split('|')[0] : sha);

    /// <summary>Every game file the book has (lower case).</summary>
    public static List<string> Known(string game) => Read(game, b => b.Files.Keys.ToList());

    /// <summary>The original is back, or our file is out.</summary>
    public static void Drop(string game, string rel) { if (Read(game, b => b.Files.ContainsKey(Norm(rel)))) Change(game, b => b.Files.Remove(Norm(rel))); }

    /// <summary>The game file is byte for byte what we wrote last.</summary>
    public static bool Is(string game, string rel)
    {
        var path = Path.Combine(game, rel);
        return File.Exists(path) && Read(game, b => b.Files.TryGetValue(Norm(rel), out var s) ? s : null) is { } sha && sha.Split('|').Contains(Sha(path));
    }

    // ---------- another mod's file in our way (mod\ only) ----------

    /// <summary>The places we made room in.</summary>
    public static List<string> Rooms(string game) => Read(game, b => b.Room.Keys.ToList());

    /// <summary>Saves the file that is there, before ours goes in. The caller knows that it is somebody else's, so the newest one counts (he may
    /// have updated his mod since the last time); an older copy stays in the folder.</summary>
    /// <returns>false = this very file is saved already</returns>
    public static bool SaveRoom(string game, string rel)
    {
        if (Read(game, b => b.Room.TryGetValue(Norm(rel), out var at) ? Path.Combine(RoomDir(game), at) : null) is { } had && File.Exists(had)
            && Sha(had) == Sha(Path.Combine(game, rel))) return false;
        var name = $"{Path.GetFileName(rel)}.{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}";
        var to = Path.Combine(RoomDir(game), name);
        Directory.CreateDirectory(RoomDir(game));
        File.Copy(Path.Combine(game, rel), to);
        if (Sha(to) != Sha(Path.Combine(game, rel))) throw new IOException($"{Path.GetFileName(rel)}: the saved copy is not the same (is the disk full?). Nothing was changed.");
        Change(game, b => b.Room[Norm(rel)] = name);
        return true;
    }

    /// <summary>His newer file lies in the place now, so our saved copy of the older one never comes back by itself. The copy stays in our folder.</summary>
    public static void ForgetRoom(string game, string rel) { if (Read(game, b => b.Room.ContainsKey(Norm(rel)))) Change(game, b => b.Room.Remove(Norm(rel))); }

    /// <summary>Puts the saved file back when its place is empty.</summary>
    public static bool RoomBack(string game, string rel)
    {
        var to = Path.Combine(game, rel);
        if (File.Exists(to) || Read(game, b => b.Room.TryGetValue(Norm(rel), out var at) ? at : null) is not { } name) return false;
        var from = Path.Combine(RoomDir(game), name);
        if (!File.Exists(from)) { Change(game, b => b.Room.Remove(Norm(rel))); return false; }
        MakeDir(game, Path.GetDirectoryName(to)!);
        LoaderInstall.Put(to, File.ReadAllBytes(from), false);
        Change(game, b => b.Room.Remove(Norm(rel)));   // the copy itself stays in our settings folder
        return true;
    }

    // ---------- folders ----------

    /// <summary>Directory.CreateDirectory that remembers which folders below mod\ are ours, and which were there before us and empty.</summary>
    public static void MakeDir(string game, string dir)
    {
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any()) return;   // in use: nothing to learn
        var root = Path.GetFullPath(game).TrimEnd('\\', '/');
        var made = new List<string>();
        var empty = new List<string>();
        for (var d = Path.GetFullPath(dir); d.Length > root.Length && d.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase); d = Path.GetDirectoryName(d)!)
        {
            var rel = Norm(Path.GetRelativePath(root, d));
            if (!Directory.Exists(d)) made.Add(rel);
            else { if (!Directory.EnumerateFileSystemEntries(d).Any()) empty.Add(rel); break; }
        }
        if (made.Count + empty.Count > 0)
            Change(game, b =>
            {
                b.Dirs = b.Dirs.Union(made).ToList();
                b.Empty = b.Empty.Union(empty.Except(b.Dirs)).ToList();   // one that we made and that is empty now is still ours
            });
        Directory.CreateDirectory(dir);
    }

    /// <summary>The empty folders of ours, the deepest first. <paramref name="files"/> = game files of ours of any version: their folders
    /// count too, because an older version of the app wrote down none.</summary>
    static List<string> OurDirs(string game, IEnumerable<string> files)
    {
        var (dirs, stay) = Read(game, b => (b.Dirs.ToHashSet(), b.Empty.ToHashSet()));
        foreach (var f in files)
            for (var d = Path.GetDirectoryName(Norm(f)); !string.IsNullOrEmpty(d) && (d == "mod" || d.StartsWith(@"mod\", StringComparison.Ordinal)); d = Path.GetDirectoryName(d)) dirs.Add(d);
        return dirs.Where(d => !stay.Contains(d)).OrderByDescending(d => d.Length).ToList();
    }

    public static bool AnyEmptyDir(string game, IEnumerable<string> files) =>
        OurDirs(game, files).Any(d => Path.Combine(game, d) is var p && Directory.Exists(p) && !Directory.EnumerateFileSystemEntries(p).Any());

    /// <summary>Takes out the folders of ours that are empty now. Returns how many.</summary>
    public static int RemoveEmptyDirs(string game, IEnumerable<string> files)
    {
        int n = 0;
        foreach (var d in OurDirs(game, files))
        {
            var p = Path.Combine(game, d);
            if (!Directory.Exists(p) || Directory.EnumerateFileSystemEntries(p).Any()) continue;
            Directory.Delete(p);   // only ever an empty one
            n++;
        }
        if (n > 0) Change(game, b => b.Dirs.RemoveAll(d => !Directory.Exists(Path.Combine(game, d))));
        return n;
    }
}
