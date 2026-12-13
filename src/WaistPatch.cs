using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModSwitcher2;

/// <summary>A reason to stop that the player can fix (wrong wad, damaged patch, unknown boot-options.json).</summary>
public sealed class WaistStop : InvalidOperationException
{
    public WaistStop(string m) : base(m) { }
}

/// <summary>
/// The patch of the "waistpatch" step (Waist Guard as a Switcher pack, research/waistguard/switcher_pack_plan.md, step 1).
/// Ported from the 1.1.0 player script (research/waistguard/player/WaistGuard.ps1, classes WaistTool / WaistPatch).
/// waist.patch = "SBGWG001" + one gzip stream: the sha256 of the original wad and of the 3 new files, the root.lodpack
/// groups the new pack copies, then XOR runs (offset, length, bytes) for the wad and for each group in order.
/// The mod is built from the player's own r_heroa00.wad and root.lodpack: no game file is shipped.
/// </summary>
public sealed class WaistPatch
{
    public const string Magic = "SBGWG001";
    public const string PackName = "sbg_waist1c";
    /// <summary>The pack name of version 1.0.0 (manual install): taken out of patch-lodpacks when ours goes in.</summary>
    public const string OldPackName = "sbg_waist";
    public const string Wad = @"exec\wad\pc_le\r_heroa00.wad";
    public const string Lod = @"exec\wad\pc_le\root.lodpack";
    public const string Toc = Lod + ".toc";
    public const string OutPack = @"exec\wad\pc_le\" + PackName + ".lodpack";
    public const string OutToc = OutPack + ".toc";
    public const string Boot = @"exec\boot-options.json";

    /// <summary>Every game file the step writes or deletes (the pack preview).</summary>
    public static readonly string[] GameFiles = { Wad, OutPack, OutToc, Boot };

    const string Damaged = "waist.patch is damaged. Install the mod pack again.";
    internal const string BadLod = "Your root.lodpack is not the original one (another mod, or another game version). " +
                                   "Steam -> Verify integrity of game files, then try again (nothing was changed).";

    /// <summary>Raw (packed) sha256 of the player's original r_heroa00.wad.</summary>
    public string OrigWadSha { get; private set; } = "";
    /// <summary>Unpacked sha256 of the new wad, of the new pack, of the new toc.</summary>
    public string NewWadSha { get; private set; } = "";
    public string PackSha { get; private set; } = "";
    public string HeadSha { get; private set; } = "";
    public uint WadSize { get; private set; }
    public uint PackSize { get; private set; }
    public uint HeadSize { get; private set; }

    ulong[] _groupHash = Array.Empty<ulong>();
    uint[] _groupSize = Array.Empty<uint>();
    string[] _groupSha = Array.Empty<string>();
    string _path = "";

    /// <summary>The header only (shas, sizes, groups): cheap, the XOR runs are not read.</summary>
    public static WaistPatch ReadHeader(string path)
    {
        var p = new WaistPatch { _path = path };
        using var r = p.Open();
        return p;
    }

    /// <summary>A fresh reader of the gzip body, positioned after the header (which it reads again into this object).</summary>
    BinaryReader Open()
    {
        var f = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var magic = new byte[8];
            if (f.Read(magic, 0, 8) != 8 || Encoding.ASCII.GetString(magic) != Magic) throw new WaistStop(Damaged);
            var r = new BinaryReader(new GZipStream(f, CompressionMode.Decompress));
            OrigWadSha = Hash(r);
            WadSize = U32(r); NewWadSha = Hash(r);
            PackSize = U32(r); PackSha = Hash(r);
            HeadSize = U32(r); HeadSha = Hash(r);
            uint g = U32(r);
            if (g == 0 || g > 100000) throw new WaistStop(Damaged);
            _groupHash = new ulong[g]; _groupSize = new uint[g]; _groupSha = new string[g];
            for (int i = 0; i < g; i++) { _groupHash[i] = U64(r); _groupSize[i] = U32(r); _groupSha[i] = Hash(r); }
            return r;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            f.Dispose();
            throw new WaistStop(Damaged);
        }
        catch
        {
            f.Dispose();
            throw;
        }
    }

    static byte[] Take(BinaryReader r, int n)
    {
        byte[] d = r.ReadBytes(n);
        if (d.Length != n) throw new WaistStop(Damaged);
        return d;
    }
    static string Hash(BinaryReader r) => Convert.ToHexString(Take(r, 32)).ToLowerInvariant();
    static uint U32(BinaryReader r) => BitConverter.ToUInt32(Take(r, 4));
    static ulong U64(BinaryReader r) => BitConverter.ToUInt64(Take(r, 8));

    static void ApplyRuns(BinaryReader r, byte[] buf)
    {
        uint count = U32(r);
        for (uint i = 0; i < count; i++)
        {
            long off = U32(r), n = U32(r);
            if (off + n > buf.Length || n > int.MaxValue) throw new WaistStop(Damaged);
            byte[] x = Take(r, (int)n);
            for (int k = 0; k < x.Length; k++) buf[off + k] ^= x[k];
        }
    }

    sealed class Group { public ulong Offset; public uint Size, Flag; public int Index; }
    sealed class Item { public uint Group, Offset, Size, Flag; public ulong Hash; }

    /// <summary>
    /// Builds the mod from the player's original r_heroa00.wad (its packed bytes, sha already checked by the caller) and
    /// root.lodpack(.toc). The new pack is written to <paramref name="packOut"/> (352 MB: never held in memory) and its
    /// sha256 checked; returns the new wad and the new toc, both unpacked and sha-checked. Throws WaistStop.
    /// </summary>
    public (byte[] Wad, byte[] Head) Build(byte[] origWad, string lodPath, string tocPath, Stream packOut)
    {
        try { return BuildCore(origWad, lodPath, tocPath, packOut); }
        catch (Exception ex) when (ex is InvalidDataException) { throw new WaistStop(Damaged); }   // the gzip body is broken
    }

    (byte[] Wad, byte[] Head) BuildCore(byte[] origWad, string lodPath, string tocPath, Stream packOut)
    {
        using var r = Open();
        byte[] wad;
        try { wad = Recipe.Unpack(origWad); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { throw new WaistStop("r_heroa00.wad cannot be read (nothing was changed)."); }
        if (wad.Length != WadSize) throw new WaistStop("r_heroa00.wad has the wrong size (nothing was changed).");
        ApplyRuns(r, wad);
        if (Recipe.Sha(wad) != NewWadSha) throw new WaistStop(Damaged);

        byte[] toc;
        try { toc = Recipe.Unpack(File.ReadAllBytes(tocPath)); }
        catch (Exception ex) when (ex is not (OutOfMemoryException or IOException or UnauthorizedAccessException)) { throw new WaistStop(BadLod); }
        if (toc.Length < 16) throw new WaistStop(BadLod);
        uint n1 = BitConverter.ToUInt32(toc, 0), n2 = BitConverter.ToUInt32(toc, 4);
        if (16 + ((long)n1 + n2) * 24 > toc.Length) throw new WaistStop(BadLod);
        var root = new Dictionary<ulong, Group>();
        for (int i = 0; i < n1; i++)
        {
            int at = 16 + i * 24;
            root[BitConverter.ToUInt64(toc, at + 8)] = new Group
            {
                Offset = BitConverter.ToUInt64(toc, at), Size = BitConverter.ToUInt32(toc, at + 16),
                Flag = BitConverter.ToUInt32(toc, at + 20), Index = i,
            };
        }
        var items = new Dictionary<uint, List<Item>>();
        for (int i = 0; i < n2; i++)
        {
            int at = 16 + ((int)n1 + i) * 24;
            var it = new Item
            {
                Group = BitConverter.ToUInt32(toc, at), Offset = BitConverter.ToUInt32(toc, at + 4),
                Hash = BitConverter.ToUInt64(toc, at + 8), Size = BitConverter.ToUInt32(toc, at + 16),
                Flag = BitConverter.ToUInt32(toc, at + 20),
            };
            if (!items.TryGetValue(it.Group, out var list)) items[it.Group] = list = new List<Item>();
            list.Add(it);
        }

        // the new toc: our groups and their items, each hash + 1 (the game ignores a patch pack with root's own hashes)
        int g = _groupHash.Length;
        var mine = new List<Item>();
        for (int gi = 0; gi < g; gi++)
        {
            if (!root.TryGetValue(_groupHash[gi], out var gr) || gr.Size != _groupSize[gi]) throw new WaistStop(BadLod);
            if (items.TryGetValue((uint)gr.Index, out var list))
                foreach (var it in list)
                    mine.Add(new Item { Group = (uint)gi, Offset = it.Offset, Hash = it.Hash + 1, Size = it.Size, Flag = it.Flag });
        }
        mine.Sort((a, b) => a.Hash.CompareTo(b.Hash));
        long headLen = 16 + ((long)g + mine.Count) * 24;
        if (headLen != HeadSize) throw new WaistStop(BadLod);

        var h = new MemoryStream((int)headLen);
        var w = new BinaryWriter(h);
        w.Write((uint)g); w.Write((uint)mine.Count); w.Write(0u); w.Write(1u);
        ulong off = (ulong)headLen;
        for (int gi = 0; gi < g; gi++)
        {
            w.Write(off); w.Write(_groupHash[gi] + 1); w.Write(_groupSize[gi]); w.Write(root[_groupHash[gi]].Flag);
            off += _groupSize[gi];
        }
        foreach (var it in mine) { w.Write(it.Group); w.Write(it.Offset); w.Write(it.Hash); w.Write(it.Size); w.Write(it.Flag); }
        w.Flush();
        var head = h.ToArray();
        if (Recipe.Sha(head) != HeadSha) throw new WaistStop(BadLod);

        // the new pack: the head, then each group from root.lodpack (sha-checked) with its runs
        using var packSha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long written = 0;
        void Put(byte[] b) { packOut.Write(b, 0, b.Length); packSha.AppendData(b); written += b.Length; }
        Put(head);
        using (var f = new FileStream(lodPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
        {
            for (int gi = 0; gi < g; gi++)
            {
                var gr = root[_groupHash[gi]];
                if ((long)gr.Offset + gr.Size > f.Length) throw new WaistStop(BadLod);
                var block = new byte[gr.Size];
                f.Position = (long)gr.Offset;
                f.ReadExactly(block);
                if (Recipe.Sha(block) != _groupSha[gi]) throw new WaistStop(BadLod);
                ApplyRuns(r, block);
                Put(block);
            }
        }
        if (r.BaseStream.ReadByte() != -1 || written != PackSize) throw new WaistStop(Damaged);
        if (Convert.ToHexString(packSha.GetHashAndReset()).ToLowerInvariant() != PackSha) throw new WaistStop(Damaged);
        return (wad, head);
    }
}

/// <summary>
/// The patch-lodpacks list(s) of exec\boot-options.json. Ported from Get-PackNames / Edit-PackList / Add-Pack of the player
/// script, with one change: adding our name at the end of a list and taking it out again give back the same bytes, so
/// Off leaves the file as it was before On when nobody else changed it. Only the lists change: BOM and line ends stay.
/// </summary>
public static class WaistBoot
{
    static readonly Regex ListRx = new(@"(""patch-lodpacks""\s*:\s*\[)([^\]]*)(\])");
    static readonly Regex NameRx = new(@"""([^""]*)""");
    const string Unknown = "exec\\boot-options.json has a form this app does not know, so it was not changed. " +
                           "Steam -> Verify integrity of game files, then try again (nothing was changed).";

    public static (string Text, bool Bom) Read(string path)
    {
        var b = File.ReadAllBytes(path);
        bool bom = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
        return (new UTF8Encoding(false).GetString(b, bom ? 3 : 0, b.Length - (bom ? 3 : 0)), bom);
    }

    public static byte[] Bytes(string text, bool bom)
    {
        var body = new UTF8Encoding(false).GetBytes(text);
        return bom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray() : body;
    }

    /// <summary>Every name in every patch-lodpacks list.</summary>
    public static List<string> Names(string text) =>
        ListRx.Matches(text).SelectMany(m => NameRx.Matches(m.Groups[2].Value).Select(n => n.Groups[1].Value)).ToList();

    /// <summary>The text with our pack in every patch-lodpacks list (the 1.0.0 name taken out). Throws WaistStop.</summary>
    public static string Add(string text)
    {
        string nw;
        if (ListRx.IsMatch(text))
            nw = Edit(text, list => list.Where(n => n is not WaistPatch.PackName and not WaistPatch.OldPackName).Append(WaistPatch.PackName).ToList(), append: true);
        else
        {
            // no patch-lodpacks list yet: one after patch-texpacks, else after playgo-chunks
            var anchor = Regex.Matches(text, @"(?m)^([ \t]*)""patch-texpacks""\s*:\s*\[[^\]]*\]");
            if (anchor.Count == 0) anchor = Regex.Matches(text, @"(?m)^([ \t]*)""playgo-chunks""\s*:\s*\[[^\]]*\]");
            if (anchor.Count == 0) throw new WaistStop(Unknown);
            string nl = text.Contains("\r\n") ? "\r\n" : "\n";
            nw = text;
            for (int i = anchor.Count - 1; i >= 0; i--)
            {
                var m = anchor[i];
                nw = nw.Insert(m.Index + m.Length, "," + nl + m.Groups[1].Value + "\"patch-lodpacks\": [\"" + WaistPatch.PackName + "\"]");
            }
        }
        CheckJson(nw);
        return nw;
    }

    /// <summary>The text with our pack taken out of every patch-lodpacks list; other names stay. Throws WaistStop.</summary>
    public static string Remove(string text)
    {
        var nw = Edit(text, list => list.Where(n => n != WaistPatch.PackName).ToList(), append: false);
        CheckJson(nw);
        return nw;
    }

    /// <summary>
    /// Each list -> want(list). The usual cases are small edits that keep every other byte: our name appended after the
    /// last one, or taken out together with the ", " before it. Anything else rewrites the list as names joined by ", ".
    /// </summary>
    static string Edit(string text, Func<List<string>, List<string>> want, bool append)
    {
        var found = ListRx.Matches(text);
        for (int i = found.Count - 1; i >= 0; i--)
        {
            var m = found[i];
            var inner = m.Groups[2].Value;
            var old = NameRx.Matches(inner).Select(n => n.Groups[1].Value).ToList();
            var nwList = want(old);
            if (old.SequenceEqual(nwList)) continue;
            string? small = append ? Appended(inner, old, nwList) : Removed(inner, nwList);
            var newInner = small ?? string.Join(", ", nwList.Select(n => "\"" + n + "\""));
            text = text[..m.Groups[2].Index] + newInner + text[(m.Groups[2].Index + m.Groups[2].Length)..];
        }
        return text;
    }

    static string? Appended(string inner, List<string> old, List<string> nw)
    {
        if (!old.Append(WaistPatch.PackName).SequenceEqual(nw)) return null;   // the 1.0.0 name or ours was in it: rewrite
        var body = inner.TrimEnd();
        var tail = inner[body.Length..];
        var add = "\"" + WaistPatch.PackName + "\"";
        return body.Length == 0 ? add + tail : body + ", " + add + tail;
    }

    static string? Removed(string inner, List<string> nw)
    {
        var name = "\"" + WaistPatch.PackName + "\"";
        foreach (var rx in new[] { @"\s*,\s*" + Regex.Escape(name), Regex.Escape(name) + @"\s*,\s*", Regex.Escape(name) })
        {
            var m = Regex.Match(inner, rx);
            if (!m.Success) continue;
            var cut = inner[..m.Index] + inner[(m.Index + m.Length)..];
            if (NameRx.Matches(cut).Select(n => n.Groups[1].Value).SequenceEqual(nw)) return cut;
        }
        return null;
    }

    static void CheckJson(string text)
    {
        try { using var _ = JsonDocument.Parse(text); }
        catch (JsonException) { throw new WaistStop(Unknown); }
    }
}
