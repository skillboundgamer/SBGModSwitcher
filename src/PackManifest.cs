using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModSwitcher2;

/// <summary>One game file a pack's mod may change: shown in the preview before install.</summary>
public sealed record PackGameFile(string Mod, string Path);

/// <summary>
/// The one gate of a mod pack (OpenIV way, plan 2026-10-26): pack.json, mods.json and every file name are read and
/// checked here, from the zip before anything is unpacked and from an installed folder before its mods are shown.
/// Nothing else reads a pack's pack.json or mods.json. Checks: names (no "..", no absolute path or drive, only data file
/// types, no reserved Windows names), sizes, pack.json and mods.json readable and matching, needsSwitcher, step kinds
/// and their item count, game paths only under mod\ and exec\, sources relative inside the pack, a put keeps its file
/// type. All of it is file work: call it off the UI thread.
/// </summary>
public sealed class PackManifest
{
    public const string FileName = "pack.json";
    public const long MaxZipBytes = 50L * 1024 * 1024;      // the Tyr pack is well under 1 MB
    public const long MaxUnpackedBytes = 200L * 1024 * 1024;
    public const int MaxEntries = 4000;
    public const int MaxJsonBytes = 2 * 1024 * 1024;        // pack.json and mods.json, unpacked
    public const int MaxSummary = 90;
    static readonly string[] AllowedExt = { ".json", ".recipe", ".lua", ".txt", ".md", ".patch" };   // .patch: a "waistpatch" step's data (2.0.11)
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "con", "prn", "aux", "nul", "conin$", "conout$",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9", "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };
    internal static readonly Regex IdRx = new("^[a-z0-9][a-z0-9-]{0,39}$");

    /// <summary>The app version a pack's "needsSwitcher" is compared with (csproj Version).</summary>
    public static Version AppVersion => typeof(PackManifest).Assembly.GetName().Version ?? new Version(2, 0);

    public Edition Info { get; }
    public ModCatalog Catalog { get; }

    /// <summary>Every game file a preset of the pack may write or delete, by mod, sorted (the preview list).</summary>
    public IReadOnlyList<PackGameFile> GameFiles { get; }

    /// <summary>pack.json "channel": "test" = a test build (never ticked by itself); "" else.</summary>
    public string Channel { get; private init; } = "";
    /// <summary>pack.json "summary": one line for the list, at most <see cref="MaxSummary"/> characters; "" = none.</summary>
    public string Summary { get; private init; } = "";
    /// <summary>The size of the unpacked files (0 for an installed folder).</summary>
    public long UnpackedBytes { get; private init; }

    PackManifest(Edition info, ModCatalog cat)
    {
        Info = info;
        Catalog = cat;
        var files = new List<PackGameFile>();
        foreach (var g in cat.Groups)
        {
            var seen = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in g.Presets)
                foreach (var s in p.Steps)
                {
                    foreach (var i in StepKinds[s[0]].Game) seen.Add(s[i].Replace('/', '\\'));
                    if (s[0] == "slot") seen.Add(SizeTable);
                    if (s[0] == "waistpatch") foreach (var f in WaistPatch.GameFiles) seen.Add(f);
                }
            files.AddRange(seen.Select(f => new PackGameFile(g.Name, f)));
        }
        // the loader chain once: for the loadout card, else for the presets that need it ("loader": true, 2.0.3)
        var chainBy = info.Loadout ? "Kratos loadout"
            : cat.Groups.Any(g => g.Presets.Any(p => p.UsesLoader)) ? "Lua plug-in loader" : null;
        if (chainBy != null)
            files.AddRange(Loader.Files.Select(f => new PackGameFile(chainBy, f.Game)));
        GameFiles = files;
    }

    const string SizeTable = @"exec\dc\pc_le\gbl_wadsizetable.dcb";   // a "slot" step also writes it (Apply.cs SlotSet)

    /// <summary>Read and check a pack zip without unpacking it. Throws PackError with the reason for the player.</summary>
    public static PackManifest FromZip(string zipPath, Version app)
    {
        var fi = new FileInfo(zipPath);
        if (!fi.Exists) throw new PackError("The file is gone: " + zipPath);
        TooBig(fi.Length);
        FileStream file;
        try { file = File.OpenRead(zipPath); }
        catch (IOException) { throw new PackError("This is not a zip file (or it is damaged)."); }
        using (file) return FromStream(file, fi.Length, app);
    }

    static void TooBig(long length)
    {
        if (length > MaxZipBytes) throw new PackError($"Too big for a mod pack ({length / 1048576} MB, the limit is {MaxZipBytes / 1048576} MB).");
    }

    /// <summary>The same check for a zip that is already open (a zip inside another zip, read into memory).</summary>
    public static PackManifest FromStream(Stream stream, long length, Version app)
    {
        TooBig(length);
        ZipArchive zip;
        try { zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true); }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { throw new PackError("This is not a zip file (or it is damaged)."); }
        using (zip)
        {
            if (zip.Entries.Count > MaxEntries) throw new PackError($"Too many files in the zip ({zip.Entries.Count}).");
            long total = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in zip.Entries)
            {
                var rel = SafeName(e.FullName);
                if (rel == null) continue;   // a folder entry
                if (!seen.Add(rel)) throw new PackError("The zip holds the same file twice: " + rel);
                total += e.Length;
                if (total > MaxUnpackedBytes) throw new PackError("The zip unpacks to too much data.");
            }
            var packEntry = zip.GetEntry(FileName) ?? throw new PackError("Not a mod pack: pack.json is missing at the top of the zip.");
            var modsEntry = zip.Entries.FirstOrDefault(x => SafeName(x.FullName) is { } r && r.Equals(ModsJson, StringComparison.OrdinalIgnoreCase))
                            ?? throw new PackError("Not a mod pack: switcher2/mods.json is missing.");
            return Parse(ReadText(packEntry), ReadText(modsEntry), app, total);
        }
    }

    /// <summary>Read and check an installed pack folder (the same checks: a folder may have been changed by hand).</summary>
    public static PackManifest FromFolder(string root, Version app)
    {
        string packText, modsText;
        try
        {
            packText = File.ReadAllText(Path.Combine(root, FileName));
            modsText = File.ReadAllText(Path.Combine(root, ModsJson));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new PackError($"{Path.GetFileName(root)}: {ex.Message}"); }
        return Parse(packText, modsText, app, 0);
    }

    /// <summary>Only pack.json of an installed folder (the pack list): id, title, version. Throws PackError.</summary>
    public static Edition ReadInfo(string root)
    {
        var name = Path.GetFileName(root);
        Edition info;
        try { info = Edition.Parse(File.ReadAllText(Path.Combine(root, FileName)), name + @"\" + FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { throw new PackError(ex.Message); }
        if (info.Id != name) throw new PackError($"{name}: pack.json says id \"{info.Id}\"");
        return info;
    }

    const string ModsJson = @"switcher2\mods.json";

    static PackManifest Parse(string packText, string modsText, Version app, long unpacked)
    {
        Edition info;
        ModCatalog cat;
        try
        {
            info = Edition.Parse(packText, FileName);
            cat = ModCatalog.Parse(modsText, info, FileName);
        }
        catch (InvalidDataException ex) { throw new PackError(ex.Message); }
        catch (Exception ex) when (ex is not PackError) { throw new PackError("pack.json or mods.json is broken: " + ex.Message); }
        CheckInfo(info, app);
        CheckSteps(cat);
        var (channel, summary) = Extras(packText);
        return new PackManifest(info, cat) { Channel = channel, Summary = summary, UnpackedBytes = unpacked };
    }

    /// <summary>The two optional fields of pack.json that only the list reads (Edition.cs ignores them).</summary>
    static (string Channel, string Summary) Extras(string packText)
    {
        using var doc = JsonDocument.Parse(packText, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        string channel = "", summary = "";
        foreach (var f in doc.RootElement.EnumerateObject())
        {
            if (f.Value.ValueKind != JsonValueKind.String) continue;
            var v = (f.Value.GetString() ?? "").Trim();
            if (f.Name.Equals("channel", StringComparison.OrdinalIgnoreCase)) channel = v.Equals("test", StringComparison.OrdinalIgnoreCase) ? "test" : "";
            else if (f.Name.Equals("summary", StringComparison.OrdinalIgnoreCase))
            {
                var line = string.Join(' ', v.Split(new[] { '\r', '\n', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries));
                summary = line.Length > MaxSummary ? line[..MaxSummary] : line;
            }
        }
        return (channel, summary);
    }

    /// <summary>No group id that another installed pack uses (<paramref name="taken"/>: group id -> (pack id, title));
    /// its own older version does not count.</summary>
    public void CheckGroupsFree(IReadOnlyDictionary<string, (string PackId, string Title)> taken)
    {
        foreach (var g in Catalog.Groups)
            if (taken.TryGetValue(g.Id, out var other) && other.PackId != Info.Id)
                throw new PackError($"\"{g.Name}\" is already in {other.Title}. Remove that one first.");
    }

    static void CheckInfo(Edition info, Version app)
    {
        if (!IdRx.IsMatch(info.Id)) throw new PackError("pack.json: \"id\" must be lower-case letters, digits and '-' (up to 40).");
        if (info.NeedsSwitcher.Length > 0)
        {
            if (!Version.TryParse(info.NeedsSwitcher, out var need)) throw new PackError("pack.json: \"needsSwitcher\" is not a version.");
            if (Norm(need) > Norm(app))
                throw new PackError($"{info.Title} needs {Brand.Name} {info.NeedsSwitcher} or newer. You have {app.ToString(3)}: get the new version first.");
        }
        LoaderParts.CheckPack(info);
    }

    /// <summary>The step kinds of mods.json with their item count, and which items are game paths / pack files (Apply.cs).</summary>
    internal static readonly Dictionary<string, (int Len, int[] Game, int[] Src)> StepKinds = new()
    {
        ["put"] = (3, new[] { 2 }, new[] { 1 }), ["putrestart"] = (3, new[] { 2 }, new[] { 1 }),
        ["recipe"] = (3, new[] { 2 }, new[] { 1 }), ["reciperestart"] = (3, new[] { 2 }, new[] { 1 }),
        ["recipe2018"] = (3, new[] { 2 }, new[] { 1 }),
        ["rm"] = (2, new[] { 1 }, Array.Empty<int>()),
        ["restore"] = (2, new[] { 1 }, Array.Empty<int>()), ["restorerestart"] = (2, new[] { 1 }, Array.Empty<int>()),
        ["kingvo"] = (3, new[] { 1 }, Array.Empty<int>()),
        ["slot"] = (4, new[] { 2 }, Array.Empty<int>()),
        ["waistpatch"] = (3, Array.Empty<int>(), new[] { 1 }),   // [k, patch in the pack, on|off]: its game files are fixed (WaistPatch.GameFiles)
    };

    /// <summary>
    /// A pack's steps may only touch the game's mod\ and exec\ folders and read its own files: every path relative,
    /// no "..", no drive; a put keeps its file type. Else turning a mod on could write or delete anywhere (review 10-26).
    /// </summary>
    internal static void CheckSteps(ModCatalog cat)
    {
        foreach (var g in cat.Groups)
            foreach (var p in g.Presets)
                foreach (var s in p.Steps)
                {
                    var where = $"mods.json, \"{g.Name}\" / \"{p.Name}\"";
                    if (s.Length == 0 || !StepKinds.TryGetValue(s[0], out var k) || s.Length != k.Len)
                        throw new PackError($"{where}: unknown or broken step [{string.Join(", ", s)}]");
                    foreach (var i in k.Game)
                    {
                        var rel = RelPath(s[i], where);
                        if (!rel.StartsWith(@"mod\", StringComparison.OrdinalIgnoreCase) && !rel.StartsWith(@"exec\", StringComparison.OrdinalIgnoreCase))
                            throw new PackError($"{where}: a mod may change only the game's mod\\ and exec\\ folders, not {s[i]}");
                    }
                    foreach (var i in k.Src) RelPath(s[i], where);
                    if (s[0] is "put" or "putrestart" && !Path.GetExtension(s[1]).Equals(Path.GetExtension(s[2]), StringComparison.OrdinalIgnoreCase))
                        throw new PackError($"{where}: a put must keep the file type ({s[1]} -> {s[2]})");
                    if (s[0] == "waistpatch" && s[2] is not ("on" or "off"))
                        throw new PackError($"{where}: a waistpatch step is on or off, not {s[2]}");
                }
    }

    static string RelPath(string path, string where)
    {
        var n = path.Replace('/', '\\');
        if (n.Length == 0 || n.StartsWith('\\') || n.Contains(':') || Path.IsPathRooted(n) || n.Split('\\').Any(x => x is ".." or "." or ""))
            throw new PackError($"{where}: unsafe path {path}");
        return n;
    }

    static Version Norm(Version v) => new(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0));

    /// <summary>A text entry, never more than <see cref="MaxJsonBytes"/> (the size in the zip's list can lie).</summary>
    static string ReadText(ZipArchiveEntry e)
    {
        var tooBig = $"{e.FullName} in the zip is too big (the limit is {MaxJsonBytes / 1048576} MB).";
        if (e.Length > MaxJsonBytes) throw new PackError(tooBig);
        var ms = new MemoryStream();
        using (var s = e.Open())
        {
            var buffer = new byte[81920];
            for (int n; (n = s.Read(buffer, 0, buffer.Length)) > 0;)
            {
                ms.Write(buffer, 0, n);
                if (ms.Length > MaxJsonBytes) throw new PackError(tooBig);
            }
        }
        ms.Position = 0;
        using var r = new StreamReader(ms);
        return r.ReadToEnd();
    }

    /// <summary>The entry's path with '\' separators, or null for a folder entry. Throws on anything unsafe.</summary>
    internal static string? SafeName(string fullName)
    {
        if (fullName.EndsWith('/') || fullName.EndsWith('\\')) return null;
        var n = fullName.Replace('/', '\\');
        if (n.StartsWith('\\') || n.Contains(':') || Path.IsPathRooted(n))
            throw new PackError("The zip has a file with an absolute path: " + fullName);
        var parts = n.Split('\\');
        if (parts.Any(p => p == ".." || p == "." || p.Length == 0 || p.Trim().Length != p.Length || p.EndsWith('.')))
            throw new PackError("The zip has a file with an unsafe path: " + fullName);
        if (n.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || parts.Any(p => p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new PackError("The zip has a file with an unsafe name: " + fullName);
        // Windows device names (con, nul, com1 ...) are not files, also with an extension
        if (parts.Any(p => Reserved.Contains(p.Split('.')[0])))
            throw new PackError("The zip has a file with a reserved Windows name: " + fullName);
        var ext = Path.GetExtension(n).ToLowerInvariant();
        if (!AllowedExt.Contains(ext))
            throw new PackError($"A mod pack may hold only data files (.json .recipe .lua .txt .md .patch), not {(ext.Length == 0 ? "\"" + parts[^1] + "\"" : ext)}.");
        return n;
    }
}
