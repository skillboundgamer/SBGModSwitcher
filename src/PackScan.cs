using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace ModSwitcher2;

/// <summary>What the list says about one zip (the order is the order of the list).</summary>
public enum ScanKind { New, Update, Test, Older, Installed, Need, Taken, InUse, Cloud, Bad, Old }

/// <summary>One row of the Add mods list.</summary>
public sealed class ScanRow
{
    /// <summary>The zip path, or the zip path + "|" + the entry of a zip inside it.</summary>
    public required string Key { get; init; }
    public required string Zip { get; init; }
    public string Inner { get; init; } = "";
    public ScanKind Kind { get; init; }
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    /// <summary>The installed version of the same id; "" = not installed.</summary>
    public string From { get; init; } = "";
    public long Size { get; init; }
    public long UnpackedBytes { get; init; }
    /// <summary>The one line under the name.</summary>
    public string Text { get; init; } = "";
    /// <summary>Kind Need: the app version the pack needs.</summary>
    public string Needs { get; init; } = "";
    public bool Loadout { get; init; }
    /// <summary>The pack's mods (names, notes, tabs, presets). Shared with the cache: read only.</summary>
    public IReadOnlyList<ModGroup> Groups { get; init; } = Array.Empty<ModGroup>();
    /// <summary>The picture of cover.txt (JPEG bytes), or null.</summary>
    public byte[]? Cover { get; init; }
}

/// <summary>Rows, the zips that are no mods (names), and why the folder could not be read ("" = it could).</summary>
public sealed record ScanResult(IReadOnlyList<ScanRow> Rows, IReadOnlyList<string> Others, string FolderError);

/// <summary>What is installed now: id to version, and the group ids in use (PackCli.Taken, or the window's cards).</summary>
public sealed record ScanInstalled(IReadOnlyDictionary<string, string> Versions, IReadOnlyDictionary<string, (string PackId, string Title)> Taken);

/// <summary>
/// Reads a folder (or dropped files) for mod packs; writes nothing. What a file holds is kept in memory by path, size and
/// write time; what a row says is worked out again against the installed packs each time. All of it is file work: call it
/// off the UI thread.
/// </summary>
public sealed class PackScan
{
    public const int MaxFiles = 2000;
    const int Parallel = 4;
    const int ListLimitMs = 5000;
    const int MaxInnerZips = 200;
    const long MaxInnerTotal = 200L * 1024 * 1024;
    const int MaxCoverBytes = 100 * 1024;
    const int Offline = 0x1000, RecallOnDataAccess = 0x400000;   // a file that lives in the cloud: opening it downloads it

    const string Damaged = "The zip is damaged. Download it again.";

    /// <summary>One pack found in a file (Man = null: it cannot be installed, Needs or Error says why).</summary>
    sealed record PackFacts(string Inner, long Size, string Id, string Title, string Version, string Needs, PackManifest? Man, string Error, byte[]? Cover);
    /// <summary>What one zip file holds: a problem of the file, or packs, or neither (another zip).</summary>
    sealed record FileFacts(ScanKind ProblemKind, string Problem, IReadOnlyList<PackFacts> Packs);

    static readonly FileFacts OtherZip = new(ScanKind.Bad, "", Array.Empty<PackFacts>());

    readonly ConcurrentDictionary<string, (long Len, long Ticks, FileFacts Facts)> _cache = new(StringComparer.OrdinalIgnoreCase);
    readonly Version _app;

    public PackScan(Version app) => _app = app;

    /// <summary>The rows of a folder, or of dropped zips and folders (<paramref name="drop"/> wins over the folder).</summary>
    /// <param name="readCloud">Cloud files the player asked for: these are opened.</param>
    public ScanResult Scan(string? folder, IReadOnlyList<string>? drop, ScanInstalled have, ICollection<string>? readCloud = null, CancellationToken cancel = default)
    {
        var files = new List<string>();
        var folderError = "";
        if (drop is { Count: > 0 })
        {
            foreach (var d in drop)
                if (Directory.Exists(d))
                {
                    files.AddRange(ListFolder(d, out var error));
                    if (folderError.Length == 0) folderError = error;
                }
                else if (IsZip(d)) files.Add(d);
        }
        else if (!string.IsNullOrEmpty(folder)) files.AddRange(ListFolder(folder, out folderError));
        files = files.Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxFiles).ToList();

        var read = files.AsParallel().AsOrdered().WithDegreeOfParallelism(Parallel).WithCancellation(cancel)
            .Select(f => (File: f, Facts: Read(f, readCloud?.Contains(f) == true))).ToList();

        var rows = new List<ScanRow>();
        var test = new HashSet<ScanRow>();
        var others = new List<string>();
        foreach (var (file, facts) in read)
        {
            if (facts == null) continue;   // gone meanwhile
            var name = Path.GetFileName(file);
            if (facts.Problem.Length > 0)
                rows.Add(new ScanRow { Key = file, Zip = file, Kind = facts.ProblemKind, Name = name, Text = facts.Problem, Size = Length(file) });
            else if (facts.Packs.Count == 0) others.Add(name);
            else
                foreach (var p in facts.Packs)
                {
                    var row = Row(file, p, have);
                    rows.Add(row);
                    if (p.Man?.Channel == "test") test.Add(row);
                }
        }
        if (folderError.Length == 0 && drop is not { Count: > 0 } && !string.IsNullOrEmpty(folder) && !Directory.Exists(folder))
            folderError = "Folder not found";
        return new ScanResult(OnePerPack(rows, test), others, folderError);
    }

    // ---------- the list ----------

    static bool IsZip(string path) => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    static List<string> ListFolder(string folder, out string error)
    {
        var list = Task.Run(() => Directory.EnumerateFiles(folder).Where(IsZip).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Take(MaxFiles).ToList());
        try
        {
            if (list.Wait(ListLimitMs)) { error = ""; return list.Result; }
            error = "Folder not reachable";
        }
        catch (AggregateException ex)
        {
            error = ex.InnerException switch
            {
                DirectoryNotFoundException => "Folder not found",
                UnauthorizedAccessException => "Windows does not allow reading this folder.",
                _ => "Folder not reachable",
            };
        }
        return new();
    }

    static long Length(string file)
    {
        try { return new FileInfo(file).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    // ---------- one file ----------

    /// <summary>What the file holds; null = it is gone.</summary>
    FileFacts? Read(string path, bool cloudToo)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return null;
            if (!cloudToo && ((int)fi.Attributes & (Offline | RecallOnDataAccess)) != 0)
                return new(ScanKind.Cloud, "In the cloud: click to read it", Array.Empty<PackFacts>());
            long len = fi.Length, ticks = fi.LastWriteTimeUtc.Ticks;
            if (_cache.TryGetValue(path, out var c) && c.Len == len && c.Ticks == ticks) return c.Facts;
            FileFacts facts;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                facts = ReadZip(stream);
            }
            catch (InvalidDataException) { facts = new(ScanKind.Bad, Damaged, Array.Empty<PackFacts>()); }
            _cache[path] = (len, ticks, facts);
            return facts;
        }
        // these can change without a new size or time: never kept
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (UnauthorizedAccessException) { return new(ScanKind.Bad, "Windows does not allow reading it.", Array.Empty<PackFacts>()); }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33)   // sharing or lock violation
        {
            return new(ScanKind.InUse, "Another program still writes to this file.", Array.Empty<PackFacts>());
        }
        catch (Exception) { return new(ScanKind.Bad, Damaged, Array.Empty<PackFacts>()); }   // one bad file never stops the scan
    }

    FileFacts ReadZip(FileStream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.GetEntry(PackManifest.FileName) != null)
            return new(ScanKind.Bad, "", new[] { ReadPack(zip, stream, stream.Length, "") });

        var names = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).Where(n => n.Length > 0 && !n.EndsWith('/')).ToList();
        if (Wrapped(names))
            return new(ScanKind.Bad, "Zipped again with a folder around it: use the original download.", Array.Empty<PackFacts>());
        if (names.Any(n => Ends(n, "data/edition.json")) && names.Any(n => Ends(n, "SBGModSwitcher.exe")))
            return new(ScanKind.Old, "An old app of its own, not a mod.", Array.Empty<PackFacts>());

        // zips inside this one: one level only
        var packs = new List<PackFacts>();
        long total = 0;
        foreach (var e in zip.Entries.Where(e => IsZip(e.FullName) && e.Length <= PackManifest.MaxZipBytes).Take(MaxInnerZips))
        {
            total += e.Length;
            if (total > MaxInnerTotal) break;
            try
            {
                using var mem = ReadEntry(e, PackManifest.MaxZipBytes);
                using var inner = new ZipArchive(mem, ZipArchiveMode.Read, leaveOpen: true);
                if (inner.GetEntry(PackManifest.FileName) != null) packs.Add(ReadPack(inner, mem, mem.Length, e.FullName));
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or IOException or NotSupportedException or PackError) { }   // one bad inner file hides only itself
        }
        return packs.Count > 0 ? new(ScanKind.Bad, "", packs) : OtherZip;
    }

    static bool Ends(string name, string tail) =>
        name.Equals(tail, StringComparison.OrdinalIgnoreCase) || name.EndsWith("/" + tail, StringComparison.OrdinalIgnoreCase);

    /// <summary>Everything lies in one folder and that folder holds pack.json.</summary>
    static bool Wrapped(List<string> names)
    {
        if (names.Count == 0) return false;
        int slash = names[0].IndexOf('/');
        if (slash <= 0) return false;
        var top = names[0][..(slash + 1)];
        return names.All(n => n.StartsWith(top, StringComparison.Ordinal))
            && names.Any(n => n.Equals(top + PackManifest.FileName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A zip entry into memory, never more than <paramref name="max"/> (the size in the zip's list can lie).</summary>
    internal static MemoryStream ReadEntry(ZipArchiveEntry e, long max)
    {
        var mem = new MemoryStream();
        using (var s = e.Open())
        {
            var buffer = new byte[81920];
            for (int n; (n = s.Read(buffer, 0, buffer.Length)) > 0;)
            {
                mem.Write(buffer, 0, n);
                if (mem.Length > max) throw new InvalidDataException("A file in the zip is bigger than it says.");
            }
        }
        mem.Position = 0;
        return mem;
    }

    /// <summary>A zip with pack.json at the top. A pack for a newer app is not checked further: this app does not know its rules.</summary>
    PackFacts ReadPack(ZipArchive zip, Stream stream, long size, string inner)
    {
        var (id, title, version, needs) = Head(zip);
        var cover = Cover(zip);
        if (Version.TryParse(needs, out var need) && Norm(need) > Norm(_app))
            return new(inner, size, id, title, version, needs, null, "", cover);
        try
        {
            stream.Position = 0;
            var man = PackManifest.FromStream(stream, size, _app);
            return new(inner, size, man.Info.Id, man.Info.Title, man.Info.Version, "", man, "", cover);
        }
        catch (PackError ex) { return new(inner, size, id, title, version, "", null, ex.Message, cover); }
    }

    /// <summary>id, title, version and needsSwitcher of pack.json, "" where it cannot be read (the full check says why).</summary>
    static (string Id, string Title, string Version, string Needs) Head(ZipArchive zip)
    {
        string id = "", title = "", version = "", needs = "";
        try
        {
            using var mem = ReadEntry(zip.GetEntry(PackManifest.FileName)!, PackManifest.MaxJsonBytes);
            using var doc = JsonDocument.Parse(mem, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
            foreach (var f in doc.RootElement.EnumerateObject())
            {
                if (f.Value.ValueKind != JsonValueKind.String) continue;
                var v = f.Value.GetString() ?? "";
                if (f.Name.Equals("id", StringComparison.OrdinalIgnoreCase)) id = v;
                else if (f.Name.Equals("title", StringComparison.OrdinalIgnoreCase)) title = v;
                else if (f.Name.Equals("version", StringComparison.OrdinalIgnoreCase)) version = v;
                else if (f.Name.Equals("needsSwitcher", StringComparison.OrdinalIgnoreCase)) needs = v;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException) { }
        return (PackManifest.IdRx.IsMatch(id) ? id : "", title, version, needs);
    }

    /// <summary>cover.txt = a base64 JPEG (a .txt, so older versions of the app accept the pack). Broken = none.</summary>
    static byte[]? Cover(ZipArchive zip)
    {
        var e = zip.GetEntry("cover.txt");
        if (e == null || e.Length > MaxCoverBytes) return null;
        try
        {
            using var mem = ReadEntry(e, MaxCoverBytes);
            using var text = new StreamReader(mem);
            var bytes = Convert.FromBase64String(text.ReadToEnd().Trim());
            return bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF ? bytes : null;
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException) { return null; }
    }

    // ---------- the rows ----------

    static Version Norm(Version v) => new(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0));

    /// <summary>&gt; 0: a is newer than b.</summary>
    static int Compare(string a, string b) =>
        Version.TryParse(a, out var x) && Version.TryParse(b, out var y) ? Norm(x).CompareTo(Norm(y)) : string.CompareOrdinal(a, b);

    ScanRow Row(string file, PackFacts p, ScanInstalled have)
    {
        var from = p.Id.Length > 0 && have.Versions.TryGetValue(p.Id, out var v) ? v : "";
        var man = p.Man;
        ScanKind kind;
        string text;
        if (p.Needs.Length > 0) { kind = ScanKind.Need; text = $"You have {Brand.Name} {_app.ToString(3)}."; }
        else if (man == null) { kind = ScanKind.Bad; text = p.Error; }
        else
        {
            var groups = man.Catalog.Groups;
            text = man.Summary.Length > 0 ? man.Summary : groups.Count > 1 ? $"{groups.Count} mods in one zip." : groups.FirstOrDefault()?.Note ?? "";
            bool same = from.Length > 0 && Compare(p.Version, from) == 0;
            if (same) kind = ScanKind.Installed;
            else if (man.Channel == "test") { kind = ScanKind.Test; text = "Not finished yet. Tick it if you want to try it."; }
            else if (from.Length == 0) kind = ScanKind.New;
            else if (Compare(p.Version, from) > 0) kind = ScanKind.Update;
            else { kind = ScanKind.Older; text = $"You have {from}."; }
            if (!same)
                foreach (var g in groups)
                    if (have.Taken.TryGetValue(g.Id, out var other) && other.PackId != p.Id)
                    {
                        kind = ScanKind.Taken;
                        text = $"Same mod as {other.Title}. Remove that one first.";
                        break;
                    }
        }
        var name = p.Title.Length > 0 ? p.Title : Path.GetFileName(p.Inner.Length > 0 ? p.Inner : file);
        if (p.Inner.Length > 0) text = $"Inside {Path.GetFileName(file)}. {text}".TrimEnd();
        return new ScanRow
        {
            Key = p.Inner.Length > 0 ? file + "|" + p.Inner : file, Zip = file, Inner = p.Inner, Kind = kind,
            Id = p.Id, Name = name, Version = p.Version, From = from, Size = p.Size, Needs = p.Needs, Text = text,
            UnpackedBytes = man?.UnpackedBytes ?? 0, Loadout = man?.Info.Loadout == true,
            Groups = man?.Catalog.Groups ?? (IReadOnlyList<ModGroup>)Array.Empty<ModGroup>(), Cover = p.Cover,
        };
    }

    /// <summary>One row per pack id: a zip that can be used before one for a newer app or a broken one, then a finished
    /// build before a test build, then the highest version. Sorted as the list shows them.</summary>
    static List<ScanRow> OnePerPack(List<ScanRow> rows, HashSet<ScanRow> test)
    {
        static int Use(ScanRow r) => r.Kind == ScanKind.Need ? 1 : r.Kind == ScanKind.Bad ? 0 : 2;
        var kept = rows.Where(r => r.Id.Length == 0).ToList();
        foreach (var same in rows.Where(r => r.Id.Length > 0).GroupBy(r => r.Id, StringComparer.Ordinal))
        {
            var best = same.First();
            foreach (var r in same.Skip(1))
            {
                int c = Use(r).CompareTo(Use(best));
                if (c == 0) c = test.Contains(best).CompareTo(test.Contains(r));
                if (c == 0) c = Compare(r.Version, best.Version);
                if (c > 0) best = r;
            }
            kept.Add(best);
        }
        return kept.OrderBy(r => r.Kind).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Key, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
