using System.IO;

namespace ModSwitcher2;

/// <summary>
/// The "waistpatch" step of mods.json: ["waistpatch", "&lt;waist.patch in the pack&gt;", "on" | "off"] (WaistPatch.cs).
/// On = the mod built from the player's own r_heroa00.wad and root.lodpack: the new wad, sbg_waist1c.lodpack(.toc) and the
/// name in patch-lodpacks. Off = the saved original wad back, the name taken out (other names stay), the 2 pack files gone.
/// Same rules as the player script it replaces: a wad or lodpack that is not the original is refused before any write,
/// a wad changed by another mod after On is left alone at Off. All of it is file work: off the UI thread (Actions.ApplyAsync).
/// </summary>
public sealed partial class ModApplier
{
    void StepWaist(string patchRel, string mode, ApplyResult r)
    {
        if (mode is not ("on" or "off")) throw new InvalidDataException("waistpatch: the mode must be on or off, not " + mode);
        if (_m.WaistMatches(patchRel, mode)) return;
        if (_gameRunning()) throw new InvalidOperationException("Close the game first: the Waist Guard files are read at game start (nothing was changed)");
        var patch = WaistPatch.ReadHeader(Src(patchRel));
        if (mode == "on") WaistOn(patch, r); else WaistOff(patch, r);
        r.FullRestart = true;
    }

    static WaistStop Missing(string rel) =>
        new($"A game file is missing: {rel}. Steam -> Verify integrity of game files, then try again (nothing was changed).");

    void WaistOn(WaistPatch h, ApplyResult r)
    {
        string wadP = Game(WaistPatch.Wad), lodP = Game(WaistPatch.Lod), tocP = Game(WaistPatch.Toc), bootP = Game(WaistPatch.Boot);
        string packP = Game(WaistPatch.OutPack), outTocP = Game(WaistPatch.OutToc);
        foreach (var rel in new[] { WaistPatch.Wad, WaistPatch.Lod, WaistPatch.Toc, WaistPatch.Boot })
            if (!File.Exists(Game(rel))) throw Missing(rel);

        // the original wad: the game's own file, or (the mod's wad is in already: a repair) the saved original
        var gameWad = File.ReadAllBytes(wadP);
        bool wadIsOrig = Recipe.Sha(gameWad) == h.OrigWadSha;
        bool wadIsOurs = !wadIsOrig && UnpackedSha(gameWad) == h.NewWadSha;
        var savedP = Orig(WaistPatch.Wad);
        byte[]? saved = File.Exists(savedP) ? File.ReadAllBytes(savedP) : null;
        bool savedOk = saved != null && Recipe.Sha(saved) == h.OrigWadSha;
        byte[] orig;
        if (wadIsOrig) orig = gameWad;
        else if (wadIsOurs && savedOk) orig = saved!;
        else if (wadIsOurs)
            throw new WaistStop("The Waist Guard r_heroa00.wad is in, but this app has no saved original of it to build from. " +
                                "Steam -> Verify integrity of game files, then try again (nothing was changed).");
        else
            throw new WaistStop("Your r_heroa00.wad is not the game's original file. The reason can be: another mod (blades, outfit), " +
                                "the old Waist Guard 1.0.0, or a new game version. Turn the other mod off, or Steam -> Verify integrity " +
                                "of game files (it can remove your other mods), then try again (nothing was changed).");
        // Off puts the saved original back: one that is another file would put back the wrong wad
        if (saved != null && !savedOk)
            throw new WaistStop("This app's saved original of r_heroa00.wad is another file than the game's original " +
                                $"({savedP}), so Off could not put the right one back (nothing was changed).");

        var (bootText, bom) = WaistBoot.Read(bootP);
        var bootNew = WaistBoot.Add(bootText);

        // build next to the game files (same disk: the moves below are renames); nothing in the game changes before all is checked
        string tmpPack = packP + ".sbgtmp", tmpToc = outTocP + ".sbgtmp";
        bool packIn = false, tocIn = false, wadIn = false, bootIn = false;
        // a repair finds our 2 files in already: a failed write keeps them (the name may be listed), it deletes only new ones
        bool packWas = File.Exists(packP), tocWas = File.Exists(outTocP);
        try
        {
            byte[] newWad, head;
            using (var fs = new FileStream(tmpPack, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                (newWad, head) = h.Build(orig, lodP, tocP, fs);
                fs.Flush(true);
            }
            var wadBytes = GowrTools.Lz4Compress(newWad);
            var tocBytes = GowrTools.Lz4Compress(head);
            if (UnpackedSha(wadBytes) != h.NewWadSha || UnpackedSha(tocBytes) != h.HeadSha)
                throw new IOException("Waist Guard: a new file came out wrong after packing (nothing was changed)");
            File.WriteAllBytes(tmpToc, tocBytes);

            if (saved == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(savedP)!);
                File.WriteAllBytes(savedP, orig);
                if (Recipe.Sha(File.ReadAllBytes(savedP)) != h.OrigWadSha) throw new IOException("the saved original of r_heroa00.wad came out wrong: is the disk full? (nothing was changed)");
                r.Log.Add("original saved: " + savedP);
            }

            // our own new files first, the wad, then the name: the game never lists a pack that is not there
            File.Move(tmpPack, packP, overwrite: true); packIn = true; _m.Invalidate(packP);
            Changed(r, "built " + WaistPatch.OutPack);
            File.Move(tmpToc, outTocP, overwrite: true); tocIn = true; _m.Invalidate(outTocP);
            Changed(r, "built " + WaistPatch.OutToc);
            if (!wadIsOurs)
            {
                GowrTools.SafeWrite(wadP, wadBytes); wadIn = true; _m.Invalidate(wadP);
                if (UnpackedSha(File.ReadAllBytes(wadP)) != h.NewWadSha) throw new IOException("write verify failed for " + WaistPatch.Wad);
                Changed(r, "built " + WaistPatch.Wad);
                Wrote.Note(_game, WaistPatch.Wad);
            }
            if (bootNew != bootText)
            {
                SaveReplaced(WaistPatch.Boot, r);
                GowrTools.SafeWrite(bootP, WaistBoot.Bytes(bootNew, bom)); bootIn = true; _m.Invalidate(bootP);
                Changed(r, $"added {WaistPatch.PackName} to patch-lodpacks in {WaistPatch.Boot}");
                if (WaistBoot.Names(bootText).Contains(WaistPatch.OldPackName))
                    r.Log.Add($"took the 1.0.0 name {WaistPatch.OldPackName} out of patch-lodpacks");
            }
        }
        catch (Exception ex) when (packIn || tocIn || wadIn || bootIn)
        {
            // put the game back as it was: the old bytes are still in memory
            try
            {
                if (bootIn) { GowrTools.SafeWrite(bootP, WaistBoot.Bytes(bootText, bom)); _m.Invalidate(bootP); }
                if (wadIn) { GowrTools.SafeWrite(wadP, gameWad); _m.Invalidate(wadP); }
                if (tocIn && !tocWas) { File.Delete(outTocP); _m.Invalidate(outTocP); }
                if (packIn && !packWas) { File.Delete(packP); _m.Invalidate(packP); }
                r.Log.Add("Waist Guard: the write failed, the old files are back");
            }
            catch (Exception uex) when (uex is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"{ex.Message}. Putting the old files back failed too ({uex.Message}): turn Waist Guard Off, " +
                                      "or Steam -> Verify integrity of game files.", ex);
            }
            throw;
        }
        finally
        {
            foreach (var t in new[] { tmpPack, tmpToc })
                try { if (File.Exists(t)) File.Delete(t); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    void WaistOff(WaistPatch h, ApplyResult r)
    {
        string wadP = Game(WaistPatch.Wad), bootP = Game(WaistPatch.Boot);
        bool wadIsOurs = File.Exists(wadP) && UnpackedSha(File.ReadAllBytes(wadP)) == h.NewWadSha;
        byte[]? orig = null;
        if (wadIsOurs)
        {
            var savedP = Orig(WaistPatch.Wad);
            orig = File.Exists(savedP) ? File.ReadAllBytes(savedP) : null;
            if (orig == null || Recipe.Sha(orig) != h.OrigWadSha)
                throw new WaistStop("There is no good saved original of r_heroa00.wad. Steam -> Verify integrity of game files, " +
                                    "then turn Waist Guard Off again (nothing was changed).");
        }
        string? bootText = null, bootNew = null;
        bool bom = false;
        if (File.Exists(bootP))
        {
            (bootText, bom) = WaistBoot.Read(bootP);
            if (WaistBoot.Names(bootText).Contains(WaistPatch.PackName)) bootNew = WaistBoot.Remove(bootText);
        }

        // the name first (the game never lists a pack that is gone), then the wad, then our 2 files
        if (bootNew != null)
        {
            SaveReplaced(WaistPatch.Boot, r);
            GowrTools.SafeWrite(bootP, WaistBoot.Bytes(bootNew, bom)); _m.Invalidate(bootP);
            Changed(r, $"took {WaistPatch.PackName} out of patch-lodpacks in {WaistPatch.Boot} (other names stay)");
        }
        if (orig != null)
        {
            GowrTools.SafeWrite(wadP, orig); _m.Invalidate(wadP);
            if (Recipe.Sha(File.ReadAllBytes(wadP)) != h.OrigWadSha) throw new IOException("write verify failed for " + WaistPatch.Wad);
            Wrote.Drop(_game, WaistPatch.Wad);
            Changed(r, "original back: " + WaistPatch.Wad);
        }
        else if (File.Exists(wadP) && Recipe.Sha(File.ReadAllBytes(wadP)) != h.OrigWadSha)
        {
            r.Log.Add($"{WaistPatch.Wad} was changed after Waist Guard was turned on (another mod, or a game update): left as it is");
            r.Notes.Add(PackClash.LeftAlone(OtherLoader.Norm(WaistPatch.Wad)));
        }
        // made by On from the player's own files (On makes them again), 352 MB: deleted, not kept in the recycle folder;
        // a build cut off by a killed app leaves its .sbgtmp files: those go too
        foreach (var rel in new[] { WaistPatch.OutPack, WaistPatch.OutToc, WaistPatch.OutPack + ".sbgtmp", WaistPatch.OutToc + ".sbgtmp" })
        {
            var p = Game(rel);
            if (!File.Exists(p)) continue;
            File.Delete(p); _m.Invalidate(p);
            Changed(r, "deleted " + rel);
        }
    }

    static string UnpackedSha(byte[] raw)
    {
        try { return Recipe.Sha(Recipe.Unpack(raw)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return ""; }   // not a readable LZ4 frame: not ours
    }
}

public sealed partial class ModMatcher
{
    sealed record WaistNames(List<string> Names);

    /// <summary>The hero wad in the game is the one this patch makes.</summary>
    internal bool WaistMakes(string patchRel) => new FileInfo(Path.Combine(_game, WaistPatch.Wad)) is { Exists: true } wad && UnpackedSha(wad) == WaistHeader(patchRel).NewWadSha;

    WaistPatch WaistHeader(string patchRel)
    {
        var path = Path.Combine(_data, patchRel);
        return Cached(new FileInfo(path), () => WaistPatch.ReadHeader(path));
    }

    /// <summary>
    /// on: the mod's wad, the 2 pack files (the pack by size: a 352 MB sha at every status read is too slow; Apply checks
    /// its sha when it builds it) and our name in patch-lodpacks. off: none of the four (a wad of another mod counts as off).
    /// </summary>
    internal bool WaistMatches(string patchRel, string mode)
    {
        if (mode is not ("on" or "off")) throw new InvalidDataException("waistpatch: the mode must be on or off, not " + mode);
        var h = WaistHeader(patchRel);
        var wad = new FileInfo(Path.Combine(_game, WaistPatch.Wad));
        var pack = new FileInfo(Path.Combine(_game, WaistPatch.OutPack));
        var toc = new FileInfo(Path.Combine(_game, WaistPatch.OutToc));
        var boot = new FileInfo(Path.Combine(_game, WaistPatch.Boot));
        bool named = boot.Exists && Cached(boot, () => new WaistNames(WaistBoot.Names(WaistBoot.Read(boot.FullName).Text)))
                         .Names.Contains(WaistPatch.PackName);
        bool wadOurs = wad.Exists && UnpackedSha(wad) == h.NewWadSha;
        if (mode == "off") return !named && !wadOurs && !pack.Exists && !toc.Exists;
        return named && wadOurs && pack.Exists && pack.Length == h.PackSize && toc.Exists && UnpackedSha(toc) == h.HeadSha;
    }
}
