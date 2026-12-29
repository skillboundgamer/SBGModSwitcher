using System.IO;
using System.Security.Cryptography;

namespace ModSwitcher2;

/// <summary>
/// A patch recipe (tools/mkrecipe.py, notes/16 section 3.1): our changed bytes only. The player's own original +
/// the recipe = the patched file, so no game file ships with the app.
/// </summary>
public sealed class Recipe
{
    public string Target = "", Source = "", Pack = "none", Orig = "", Result = "";
    public int Size;
    /// <summary>Size changes, in file order, each offset in the file as it is at that point: "insert" (bytes of a donor
    /// file; Donor is a game path, or "2018" = the file of the needs2018 line), "delete" and "zero" (zero bytes added).</summary>
    public readonly List<(string Op, int Off, int Len, string Donor, int DonorOff, string Sha)> Edits = new();
    public readonly List<(int Off, byte[] Data)> Patches = new();

    /// <summary>"base file": the target is a NEW game file, made from this other file of the player's game (a pack adds
    /// a creature of its own this way, without shipping it). Empty = the recipe changes the target itself.</summary>
    public string Base = "";

    /// <summary>"needs2018 file sha256": a file of the player's God of War (2018) the recipe takes bytes from.</summary>
    public string File2018 = "", Sha2018 = "";
    public const string Donor2018 = "2018";
    /// <summary>What the player reads after the apply: "say-built", "say-missing", "say-other" lines.</summary>
    public string SayBuilt = "", SayMissing = "", SayOther = "";

    public static Recipe Parse(string path)
    {
        var r = new Recipe();
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (f[0])
            {
                case "target": r.Target = f[1]; break;
                case "source": r.Source = f[1]; break;
                case "pack": r.Pack = f[1]; break;
                case "orig": r.Orig = f[1]; break;
                case "result": r.Result = f[1]; break;
                case "size": r.Size = int.Parse(f[1]); break;
                case "insert": r.Edits.Add(("insert", Hex(f[1]), int.Parse(f[4]), f[2], Hex(f[3]), f[5])); break;
                case "delete" or "zero": r.Edits.Add((f[0], Hex(f[1]), int.Parse(f[2]), "", 0, "")); break;
                case "patch": r.Patches.Add((Hex(f[1]), Convert.FromHexString(f[2]))); break;
                case "base": r.Base = SafeExec(f[1], path); break;
                case "needs2018": r.File2018 = SafeExec(f[1], path); r.Sha2018 = f[2]; break;
                case "say-built": r.SayBuilt = line[f[0].Length..].Trim(); break;
                case "say-missing": r.SayMissing = line[f[0].Length..].Trim(); break;
                case "say-other": r.SayOther = line[f[0].Length..].Trim(); break;
                default: throw new InvalidDataException($"{Path.GetFileName(path)}: unknown line '{f[0]}'");
            }
        }
        if (r.Target.Length == 0 || r.Orig.Length != 64 || r.Result.Length != 64)
            throw new InvalidDataException($"{Path.GetFileName(path)}: not a complete recipe");
        if (r.File2018.Length == 0 && r.Edits.Any(e => e.Donor == Donor2018))
            throw new InvalidDataException($"{Path.GetFileName(path)}: not a complete recipe (no needs2018 line)");
        return r;
        static int Hex(string s) => Convert.ToInt32(s, 16);
    }

    /// <summary>A recipe comes from a downloaded pack: a file it reads (base, 2018) may only be a data file under that
    /// game's exec\.</summary>
    static string SafeExec(string rel, string recipe)
    {
        var n = rel.Replace('/', '\\');
        if (!n.StartsWith(@"exec\", StringComparison.OrdinalIgnoreCase) || n.Contains(':') || n.Split('\\').Any(x => x is ".." or "." or ""))
            throw new InvalidDataException($"{Path.GetFileName(recipe)}: unsafe path {rel}");
        return n;
    }

    public static readonly byte[] Lz4Magic = { 0x04, 0x22, 0x4d, 0x18 };

    public static byte[] Unpack(byte[] data) =>
        data.Length >= 4 && data.AsSpan(0, 4).SequenceEqual(Lz4Magic) ? GowrTools.Lz4Decompress(data) : data;

    /// <summary>
    /// sha256 of a file's unpacked bytes, read as a stream: only small buffers live, never the whole wad
    /// (a 90 MB shore wad made the default GC keep ~850 MB after a status check). Same value as Sha(Unpack(bytes)).
    /// Speed: runs inside the mod check (off the UI thread), one pass, no big array.
    /// </summary>
    public static string UnpackedShaOf(string path)
    {
        using var r = new Lz4FrameReader(path);
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[1 << 16];
        int n;
        while ((n = r.Read(buf, 0, buf.Length)) > 0) h.AppendData(buf, 0, n);
        return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
    }

    public static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    /// <summary>
    /// The patched file, ready to write (packed again when the target is an LZ4 file).
    /// original: the raw bytes of the player's untouched file; donor(target) gives the raw bytes of a donor file.
    /// </summary>
    public byte[] Build(byte[] original, Func<string, byte[]> donor)
    {
        var o = Unpack(original);
        if (Sha(o) != Orig)
            throw new InvalidDataException($"{Path.GetFileName(Target)}: the original on this PC does not match the recipe (another game version, or the file was changed by another mod). Steam -> Verify integrity of game files, then try again.");
        var b = new List<byte>(o);
        var read = new Dictionary<string, byte[]>(); // each donor file read once (a recipe may take 100+ blocks of one)
        foreach (var (op, off, len, d, doff, sha) in Edits)
        {
            if (off < 0 || len < 0 || off > b.Count || (op == "delete" && off + len > b.Count))
                throw new InvalidDataException("recipe step past the end of the file");
            if (op == "delete") { b.RemoveRange(off, len); continue; }
            if (op == "zero") { b.InsertRange(off, new byte[len]); continue; }
            var name = d == Donor2018 ? Path.GetFileName(File2018) : Path.GetFileName(d);
            if (!read.TryGetValue(d, out var src)) read[d] = src = Unpack(donor(d));
            if (doff + len > src.Length) throw new InvalidDataException($"donor {name} is too short");
            var blk = src.AsSpan(doff, len).ToArray();
            if (Sha(blk) != sha) throw new InvalidDataException($"donor {name} does not match the recipe");
            b.InsertRange(off, blk);
        }
        var arr = b.ToArray();
        foreach (var (off, data) in Patches)
        {
            if (off + data.Length > arr.Length) throw new InvalidDataException("patch past the end of the file");
            data.CopyTo(arr, off);
        }
        if (Sha(arr) != Result) throw new InvalidDataException($"{Path.GetFileName(Target)}: result hash mismatch");
        return Pack == "lz4" ? GowrTools.Lz4Compress(arr) : arr;
    }

    /// <summary>Are the blocks this recipe copies from a donor file in it, as Build wants them? raw = the file's bytes.</summary>
    public bool DonorFits(string donor, byte[] raw)
    {
        var src = Unpack(raw);
        return Edits.Where(e => e.Op == "insert" && string.Equals(e.Donor, donor, StringComparison.OrdinalIgnoreCase))
            .All(e => e.DonorOff + e.Len <= src.Length && Sha(src.AsSpan(e.DonorOff, e.Len).ToArray()) == e.Sha);
    }

    /// <summary>Where the player's original of a "dump" recipe is: the MIO dump next to the override.</summary>
    public static string DumpPath(string target) =>
        target.StartsWith(@"mod\int9\", StringComparison.OrdinalIgnoreCase) ? @"mod\dump\int9\" + target[@"mod\int9\".Length..] : target;
}
