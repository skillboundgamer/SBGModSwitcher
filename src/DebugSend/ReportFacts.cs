using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ModSwitcher2;

// The v2 classes gain a few "partial" doors for report v3 (debug build only): same code, no copy.
public static partial class ReportV2
{
    internal static List<string> V3LoaderLines(string game) => LoaderLines(game);
    internal static string V3SettingsText(AppSettings? s) => SettingsText(s);
    internal static string V3ExeText(string exe) => ExeText(exe);
}

public sealed partial class FileOwners
{
    /// <summary>Every file the app's presets, packs and loader chain write (lower case, backslashes).</summary>
    internal static HashSet<string> V3PresetFiles(string? dataRoot) => OurFilesReadOnly(dataRoot);
}

/// <summary>The new facts of report v3: graphics card, RAM, the version of every game file a mod may touch, the
/// short crash lists and the preset of each mod. Read only; call it off the UI thread.</summary>
public static class ReportFacts
{
    public const long HashLimit = 1L << 30;
    public const int MaxFiles = 300, RecentDumps = 5, LoaderSummaries = 10;
    const long MaxDump = 200L << 20;

    // ---------- this PC ----------

    public static List<string> Graphics()
    {
        const string cls = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        var found = new List<string>();
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(cls);
            foreach (var name in root?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                if (name.Length != 4 || !name.All(char.IsDigit)) continue;
                try
                {
                    using var k = root!.OpenSubKey(name);
                    if (k?.GetValue("DriverDesc") is not string desc) continue;
                    var ver = k.GetValue("DriverVersion") as string ?? "?";
                    var date = k.GetValue("DriverDate") as string;
                    var line = $"Graphics card: {desc}, driver {ver}{NvidiaName(desc, ver)}{(date == null ? "" : $" ({date})")}";
                    if (!found.Contains(line)) found.Add(line);
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        // Windows keeps the entry of its stand-in driver beside the real card: only noise then
        if (found.Count > 1) found.RemoveAll(l => l.Contains("Microsoft Basic Display"));
        if (found.Count == 0) found.Add("Graphics card: (not found)");
        return found.Take(3).ToList();
    }

    /// <summary>NVIDIA names its drivers by the last five digits: 32.0.15.7283 is 572.83.</summary>
    static string NvidiaName(string desc, string ver)
    {
        var p = ver.Split('.');
        if (!desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || p.Length != 4) return "";
        var d = p[2] + p[3].PadLeft(4, '0');
        return d.Length < 5 ? "" : $", NVIDIA {d[^5..^2]}.{d[^2..]}";
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalMemoryStatusEx(ref MemoryStatus s);

    public static string Ram()
    {
        var s = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref s)) return "RAM: (not found)";
        string Gb(ulong b) => (b / (double)(1UL << 30)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        return $"RAM: {Gb(s.TotalPhys)} GB";
    }

    // ---------- game file versions ----------

    static readonly ConcurrentDictionary<(string, long, long), string> Hashes = new();   // path + size + date

    public sealed class Hasher
    {
        readonly long _limit;
        public long Spent { get; private set; }
        public int Files { get; private set; }
        public Hasher(long limit) => _limit = limit;

        /// <summary>The first 16 hex digits of the file's sha256, or the reason there is none.</summary>
        public (string? Sha, string Text) Hash(FileInfo f)
        {
            try
            {
                var key = (f.FullName.ToLowerInvariant(), f.Length, f.LastWriteTimeUtc.Ticks);
                if (!Hashes.TryGetValue(key, out var sha))
                {
                    if (Spent + f.Length > _limit) return (null, "not hashed (over the hash limit)");
                    sha = FileOwners.Sha(f.FullName);
                    Spent += f.Length; Files++;
                    Hashes[key] = sha;
                }
                return (sha, sha[..16]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, "could not hash"); }
        }
    }

    /// <summary>Every file the app has a backup of, every file in VOTG's receipt, every file a preset writes:
    /// size, date, sha256 and the backup's sha256.</summary>
    public static List<string> GameFiles(string game, string? dataRoot, Hasher hasher)
    {
        var o = new List<string>();
        try
        {
            var bdir = dataRoot != null ? DataRoot.BackupDir(dataRoot) : Path.Combine(AppSettings.Dir, "originals", "game_files");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rows = new List<string>();
            void Add(IEnumerable<string> rels)
            {
                foreach (var raw in rels.Select(r => r.Replace('/', '\\').TrimStart('\\')).OrderBy(r => r, StringComparer.OrdinalIgnoreCase))
                    if (raw.Length > 0 && !Path.IsPathRooted(raw) && !raw.Split('\\').Contains("..") && seen.Add(raw)) rows.Add(raw);
            }
            if (Directory.Exists(bdir)) Add(Directory.EnumerateFiles(bdir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(bdir, f)));
            Add(VotgReceipt.Files(game) ?? new List<string>());
            int absent = 0;
            var presets = new List<string>();
            foreach (var rel in FileOwners.V3PresetFiles(dataRoot))
                if (File.Exists(Path.Combine(game, rel))) presets.Add(rel);
                else if (!seen.Contains(rel)) absent++;
            Add(presets);

            foreach (var rel in rows.Take(MaxFiles)) o.Add(FileRow(rel, game, bdir, hasher));
            if (rows.Count > MaxFiles) o.Add($"... {rows.Count - MaxFiles} more files not listed");
            if (rows.Count == 0) o.Add("(no backup, no VOTG receipt and no mod file in the game folder)");
            if (absent > 0) o.Add($"({absent} files our mods can write are not in the game folder)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { o.Add("(could not read the game files: " + ex.Message + ")"); }
        return o;
    }

    static string FileRow(string rel, string game, string bdir, Hasher hasher)
    {
        var g = new FileInfo(Path.Combine(game, rel));
        var b = new FileInfo(Path.Combine(bdir, rel));
        if (!g.Exists)
            return $"{rel}  MISSING in the game" + (b.Exists ? $"  backup {b.Length:N0} bytes, sha256 {hasher.Hash(b).Text}" : "");
        var (sha, text) = hasher.Hash(g);
        var row = $"{rel}  {g.Length:N0} bytes  {g.LastWriteTime:yyyy-MM-dd HH:mm}  sha256 {text}";
        if (!b.Exists) return row + "  no backup";
        var (bsha, btext) = hasher.Hash(b);
        var state = g.Length != b.Length ? $"changed (backup {b.Length:N0} bytes)"
                    : sha == null || bsha == null ? "same size, not compared"
                    : sha == bsha ? "same as backup" : "changed (same size)";
        return row + $"  backup {btext}  {state}";
    }

    // ---------- crash lists ----------

    public static List<string> RecentDumpLines(string game, FileOwners owners)
    {
        var o = new List<string>();
        try
        {
            var dir = new DirectoryInfo(Path.Combine(game, CrashInfo.ReportsRel));
            if (!dir.Exists) return o;
            var dumps = dir.EnumerateFiles("*.dmp", SearchOption.AllDirectories).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            if (dumps.Count == 0) return o;
            o.Add($"Recent dumps (newest first, {Math.Min(RecentDumps, dumps.Count)} of {dumps.Count}):");
            foreach (var d in dumps.Take(RecentDumps))
            {
                var line = $"  {d.Name}  {d.LastWriteTime:yyyy-MM-dd HH:mm}  {d.Length:N0} bytes";
                try
                {
                    if (d.Length <= MaxDump)
                    {
                        var r = CrashInfo.Read(d.FullName, p => CrashInfo.TagModule(p, game, owners.VotgLoader));
                        line += $"  0x{r.Code:X8} at {r.Where}" + (r.Known != null ? "  " + r.Known : "");
                    }
                }
                catch (Exception ex) { line += "  (could not read: " + ex.Message + ")"; }
                o.Add(line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { o.Add("(could not list the dumps: " + ex.Message + ")"); }
        return o;
    }

    /// <summary>The script loader's crash log as a block count and the last blocks, one line each.</summary>
    public static List<string> LoaderCrashSummaries(string game)
    {
        var blocks = new List<(string Time, string Kind, string What)>();
        foreach (var l in ReportV2.ReadLines(Path.Combine(game, "GOWR-Script-Loader-Crash.log")))
        {
            if (l.StartsWith("====") && l.Contains("crash report")) blocks.Add(("?", "", ""));
            else if (blocks.Count == 0) continue;
            else if (l.StartsWith("Time: ") && l.Length >= 25)
            {
                int k = l.IndexOf("Kind: ", StringComparison.Ordinal);
                var kind = k < 0 ? "" : l[(k + 6)..].Split(" (")[0].Trim();
                blocks[^1] = (l.Substring(6, 19), kind, blocks[^1].What);
            }
            else if (l.StartsWith("Exception: ")) blocks[^1] = (blocks[^1].Time, blocks[^1].Kind, l[11..].Trim());
        }
        var o = new List<string>();
        if (blocks.Count == 0) return o;
        int n = Math.Min(LoaderSummaries, blocks.Count);
        o.Add($"Script loader crash log: {blocks.Count} block{(blocks.Count == 1 ? "" : "s")}, last {n}:");
        foreach (var (t, kind, what) in blocks.TakeLast(n)) o.Add($"  {t}  {kind}  {what}");
        return o;
    }

    // ---------- mods ----------

    /// <summary>The preset each mod is on, read from the files (headless; the window passes what it already shows).</summary>
    public static List<string> ModState(string game, string? dataRoot)
    {
        var o = new List<string>();
        void Take(ModCatalog cat, string root)
        {
            var m = new ModMatcher(game, root);
            foreach (var g in cat.Groups)
            {
                string now;
                try { int i = m.Check(g); now = i < 0 || i >= g.Presets.Count ? "custom" : g.Presets[i].Label; }
                catch (Exception ex) { now = "not checked (" + ex.Message + ")"; }
                o.Add($"  {g.Name}: {now}");
            }
        }
        if (dataRoot != null && File.Exists(DataRoot.CatalogPath(dataRoot)))
            try { Take(ModCatalog.Load(DataRoot.CatalogPath(dataRoot), Edition.Load(dataRoot)), dataRoot); }
            catch (Exception ex) { o.Add("  (could not read mods.json: " + ex.Message + ")"); }
        foreach (var (root, info) in FileOwners.PacksReadOnly())
            try { Take(PackManifest.FromFolder(root, PackManifest.AppVersion).Catalog, root); }
            catch (Exception ex) { o.Add($"  (could not read pack {info.Id}: {ex.Message})"); }
        if (o.Count == 0) o.Add("  (no mod list)");
        return o;
    }
}
