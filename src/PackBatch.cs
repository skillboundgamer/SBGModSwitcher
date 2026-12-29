using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace ModSwitcher2;

public enum BatchState { Waiting, Working, Done, Failed, Stopped }

/// <summary>One pack of a batch and how far it is.</summary>
public sealed class BatchItem
{
    public required ScanRow Row { get; init; }
    public BatchState State { get; set; }
    public string Why { get; set; } = "";
    /// <summary>An update: the mods of the old version that were on or picked (group id, preset name).</summary>
    public List<(string Group, string Preset)> Picks { get; } = new();
    public InstalledPack? Installed { get; set; }
    /// <summary>Set when the old version's mods were turned off.</summary>
    public InstalledPack? OldOff { get; set; }
}

/// <summary>What the window (or the command line) does around one install; all are called on the caller's thread.</summary>
public sealed class BatchHooks
{
    /// <summary>Group id to (pack id, title) of the installed packs, asked again before each pack.</summary>
    public required Func<IReadOnlyDictionary<string, (string PackId, string Title)>> Taken;
    /// <summary>An update, or an undo: the pack's mods to vanilla. False = they could not all be turned off.</summary>
    public required Func<InstalledPack, Task<bool>> TurnOff;
    /// <summary>The mods of an installed pack that are on or picked (read before they are turned off).</summary>
    public Func<InstalledPack, Task<IReadOnlyList<(string Group, string Preset)>>>? Picks;
    /// <summary>Show a pack that is now installed; a throw undoes the install.</summary>
    public Func<InstalledPack, PackManifest, BatchItem, Task>? Show;
    /// <summary>Undo only: the pack is about to be deleted (the window: the script loader of the last loadout).</summary>
    public Func<InstalledPack, Task>? BeforeDelete;
    /// <summary>Undo only: the pack is deleted (with=null), or its old folder is back (the old version).</summary>
    public Func<InstalledPack, InstalledPack?, Task>? Undone;
    /// <summary>A pack failed: the window takes away what was shown and puts the old cards back.</summary>
    public Func<BatchItem, PackInstaller, Task>? Failed;
    public Action<BatchItem>? Changed;
}

/// <summary>
/// Install many packs, one after the other, each through the one installer (PackInstaller), and undo the whole batch.
/// No UI. What Undo needs is kept in <c>packs_undo\&lt;batch&gt;\</c>: batch.json and a copy of each updated pack's old folder.
/// </summary>
public static class PackBatch
{
    const long FreeMargin = 50L * 1024 * 1024;

    static string UndoDir => Path.Combine(AppSettings.Dir, "packs_undo");
    static string TempDir => Path.Combine(AppSettings.Dir, "packs_tmp");
    const string BatchFile = "batch.json";

    sealed class Entry
    {
        public string Id { get; set; } = "";
        /// <summary>The version it replaced; "" = a new pack.</summary>
        public string From { get; set; } = "";
    }

    sealed class Record
    {
        public string Batch { get; set; } = "";
        public List<Entry> Packs { get; set; } = new();
    }

    // ---------- what can be ticked ----------

    public static bool CanAdd(ScanRow r) => r.Kind is ScanKind.New or ScanKind.Update or ScanKind.Test or ScanKind.Older;
    public static bool ByItself(ScanRow r) => r.Kind is ScanKind.New or ScanKind.Update;

    /// <summary>Why a row that replaces an installed pack must wait; "" = it need not.</summary>
    /// <param name="anyModOn">Is a mod of the pack with this id on?</param>
    public static string Block(ScanRow r, string? game, bool gameRunning, Func<string, bool> anyModOn) =>
        !CanAdd(r) || r.From.Length == 0 ? ""
        : !GameLocator.IsGameDir(game) ? "Needs the game folder"
        : gameRunning && anyModOn(r.Id) ? "Close the game first"
        : "";

    /// <summary>The name of a ticked row that holds one of the same mods; null = none does.</summary>
    public static string? SameAs(ScanRow r, IEnumerable<ScanRow> ticked)
    {
        var ids = r.Groups.Select(g => g.Id).ToHashSet();
        return ticked.FirstOrDefault(t => t.Key != r.Key && t.Groups.Any(g => ids.Contains(g.Id)))?.Name;
    }

    // ---------- preflight ----------

    /// <summary>"" = there is room for these packs, else the one line that says why nothing starts.</summary>
    public static string NoRoom(IEnumerable<ScanRow> rows)
    {
        long need = 2 * rows.Sum(r => r.UnpackedBytes) + FreeMargin;
        var drive = Path.GetPathRoot(Path.GetFullPath(AppSettings.Dir))!;
        long free;
        try { free = new DriveInfo(drive).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }   // a share: the install says
#if SBG_DEV
        if (long.TryParse(Environment.GetEnvironmentVariable("SBG_PACK_FREE"), out var test)) free = test;
#endif
        return free > need ? "" : $"Not enough free space on drive {drive.TrimEnd('\\')} ({Mb(need)} needed, {Mb(free)} free). Nothing was added.";
    }

    static string Mb(long bytes) => $"{(bytes + 1048575) / 1048576} MB";

    // ---------- install ----------

    /// <summary>Install the items one after the other. A failure is noted and the rest goes on, except when an install
    /// could not be undone: then the batch stops. <paramref name="stop"/> is asked between two packs.</summary>
    /// <param name="addTo">A Retry: the batch these items belong to, so Undo still takes back all of it.</param>
    /// <returns>The batch id for <see cref="UndoAsync"/>.</returns>
    public static async Task<string> RunAsync(IReadOnlyList<BatchItem> items, BatchHooks hooks, Version app, Func<bool> stop, string? addTo = null)
    {
        var old = string.IsNullOrEmpty(addTo) ? null : await Task.Run(() => Load(Path.Combine(UndoDir, addTo)));
        if (old == null && !string.IsNullOrEmpty(addTo) && File.Exists(Path.Combine(UndoDir, addTo, BatchFile)))
            throw new PackError("Can't read what Undo needs right now. Try again.");
        var batch = old?.Batch ?? DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];
        var dir = Path.Combine(UndoDir, batch);
        var record = old ?? new Record { Batch = batch };
        await Task.Run(() =>
        {
            if (old == null) TryDelete(UndoDir);   // only the last batch can be undone
            TryDelete(TempDir);
            Directory.CreateDirectory(dir);
            Save(dir, record);
        });
        bool stopped = false;
        foreach (var item in items)
        {
            if (stopped || stop())
            {
                stopped = true;
                item.State = BatchState.Stopped;
                hooks.Changed?.Invoke(item);
                continue;
            }
            item.State = BatchState.Working;
            hooks.Changed?.Invoke(item);
            stopped = !await OneAsync(item, hooks, app, dir, record);
            hooks.Changed?.Invoke(item);
        }
        await Task.Run(() => TryDelete(TempDir));
        return batch;
    }

    /// <summary>One pack. False = an install could not be undone, the batch must stop.</summary>
    static async Task<bool> OneAsync(BatchItem item, BatchHooks hooks, Version app, string dir, Record record)
    {
        var row = item.Row;
        PackInstaller? inst = null;
        string? temp = null;
        Entry? noted = null;   // this try's line in batch.json
        try
        {
            var zip = row.Zip;
            if (row.Inner.Length > 0) zip = temp = await Task.Run(() => TakeOut(row.Zip, row.Inner));

            var target = Path.Combine(Packs.Dir, row.Id);
            InstalledPack? old = null;
            var saved = Path.Combine(dir, row.Id);
            var known = record.Packs.Any(e => e.Id == row.Id);   // a Retry: the first saved copy and line stay
            if (PackManifest.IdRx.IsMatch(row.Id) && Directory.Exists(target))
            {
                old = await Task.Run(() =>
                {
                    var p = new InstalledPack(PackManifest.ReadInfo(target), target);
                    if (!known) Copy(target, saved);
                    return p;
                });
                if (hooks.Picks != null) item.Picks.AddRange(await hooks.Picks(old));
            }

            // written before the install, so an Undo after a crash in the middle knows this pack and keeps the old version
            if (!known)
            {
                record.Packs.Add(noted = new Entry { Id = row.Id, From = old?.Info.Version ?? "" });
                await Task.Run(() => Save(dir, record));
            }

            inst = new PackInstaller
            {
                Taken = hooks.Taken(),
                Confirm = man => man.Info.Id == row.Id && man.Info.Version == row.Version
                    ? Task.FromResult(true)
                    : throw new PackError("The file changed. Read the folder again."),
                TurnOldOff = async _ =>
                {
                    if (old == null) return true;
                    if (!await hooks.TurnOff(old)) return false;
                    item.OldOff = old;
                    return true;
                },
                Show = async (pack, man) => { if (hooks.Show != null) await hooks.Show(pack, man, item); },
            };
#if SBG_DEV
            TestSwitches(inst, row);
#endif
            item.Installed = await inst.InstallAsync(zip, app);
            item.State = BatchState.Done;
            return true;
        }
        catch (Exception ex)   // every failure is one row of the result, never the end of the window
        {
            item.State = BatchState.Failed;
            item.Why = ex is FileNotFoundException or DirectoryNotFoundException ? "The file is gone. Read the folder again." : ex.Message;
            if (noted != null && inst?.UndoFailed != true)   // nothing of it stayed: no line for it
            {
                record.Packs.Remove(noted);
                try { await Task.Run(() => Save(dir, record)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // the line stays: its Undo finds nothing new
            }
            if (inst != null && hooks.Failed != null) await hooks.Failed(item, inst);
            return inst?.UndoFailed != true;
        }
        finally
        {
            if (temp != null) await Task.Run(() => TryDeleteFile(temp));
        }
    }

    /// <summary>The zip inside a zip as a file of our own.</summary>
    static string TakeOut(string outer, string inner)
    {
        using var zip = ZipFile.OpenRead(outer);
        var e = zip.GetEntry(inner) ?? throw new PackError("The file changed. Read the folder again.");
        using var mem = PackScan.ReadEntry(e, PackManifest.MaxZipBytes);
        Directory.CreateDirectory(TempDir);
        var file = Path.Combine(TempDir, Guid.NewGuid().ToString("N") + ".zip");
        File.WriteAllBytes(file, mem.ToArray());
        return file;
    }

    // ---------- undo ----------

    /// <summary>The batch that can be undone, or null.</summary>
    public static string? LastBatch() =>
        Directory.Exists(UndoDir)
            ? Directory.GetDirectories(UndoDir).Where(d => File.Exists(Path.Combine(d, BatchFile))).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).LastOrDefault()
            : null;

    /// <summary>Take a batch back: new packs off and deleted, updated packs back to the old version.</summary>
    /// <returns>One line per pack: "removed", "restored" or "failed", the id, and why.</returns>
    public static async Task<List<(string What, string Id, string Why)>> UndoAsync(string batch, BatchHooks hooks, string? game, bool gameRunning,
                                                                                  Func<string, bool> anyModOn)
    {
        var dir = Path.Combine(UndoDir, batch);
        var record = await Task.Run(() => Load(dir)) ?? throw new PackError("There is nothing to undo.");
        if (gameRunning && record.Packs.Any(e => anyModOn(e.Id))) throw new PackError("Close the game first: some of these mods are on.");
        var lines = new List<(string, string, string)>();
        bool all = true;
        foreach (var e in Enumerable.Reverse(record.Packs).ToList())
        {
            try
            {
                if (!PackManifest.IdRx.IsMatch(e.Id)) throw new PackError("Bad pack id.");
                var target = Path.Combine(Packs.Dir, e.Id);
                var saved = Path.Combine(dir, e.Id);
                if (e.From.Length > 0 && !Directory.Exists(saved)) throw new PackError("The old version is not there any more.");
                if (Directory.Exists(target))
                {
                    var now = await Task.Run(() => new InstalledPack(PackManifest.ReadInfo(target), target));
                    if (!await hooks.TurnOff(now)) throw new PackError("Some of its mods could not be turned off (see Activity).");
                    if (e.From.Length == 0)
                    {
                        if (hooks.BeforeDelete != null) await hooks.BeforeDelete(now);
                        await Task.Run(() => Packs.Delete(e.Id));
                        if (hooks.Undone != null) await hooks.Undone(now, null);
                    }
                    else
                    {
                        var old = await Task.Run(() => PutBack(saved, target, e.Id));
                        if (hooks.Undone != null) await hooks.Undone(now, old);
                    }
                }
                else if (e.From.Length > 0)   // the folder is gone (a half-done undo): the old version still comes back
                {
                    var old = await Task.Run(() => PutBack(saved, target, e.Id));
                    if (hooks.Undone != null) await hooks.Undone(old, old);
                }
                lines.Add((e.From.Length == 0 ? "removed" : "restored", e.Id, ""));
                record.Packs.Remove(e);
            }
            catch (Exception ex) when (ex is PackError or IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            {
                lines.Add(("failed", e.Id, ex.Message));
                all = false;
            }
        }
        await Task.Run(() => { if (all) TryDelete(dir); else Save(dir, record); });
        return lines;
    }

    /// <summary>The player removed this pack by another way: the undo of its batch must not touch it any more, nor bring its old version back.</summary>
    /// <returns>False when that could not be written: the batch must not be used again.</returns>
    public static bool Forget(string batch, string id)
    {
        if (batch.Length == 0) return true;
        var dir = Path.Combine(UndoDir, batch);
        if (!Directory.Exists(dir)) return true;
        try
        {
            if (Load(dir) is not { } record) return false;
            if (record.Packs.RemoveAll(e => e.Id == id) == 0) return true;
            Save(dir, record);
            if (PackManifest.IdRx.IsMatch(id)) TryDelete(Path.Combine(dir, id));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The saved folder becomes the pack again (same drive: two renames, the new one back when the second fails).</summary>
    static InstalledPack PutBack(string saved, string target, string id)
    {
        var gone = Path.Combine(Packs.Dir, ".del-" + Guid.NewGuid().ToString("N"));
        bool had = Directory.Exists(target);
        if (had) Directory.Move(target, gone);
        try { Directory.Move(saved, target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (had) Directory.Move(gone, target);
            throw;
        }
        TryDelete(gone);
        return new InstalledPack(PackManifest.ReadInfo(target), target);
    }

    // ---------- files ----------

    static void Copy(string from, string to)
    {
        TryDelete(to);
        Directory.CreateDirectory(to);
        foreach (var d in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, d)));
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(f, Path.Combine(to, Path.GetRelativePath(from, f)));
    }

    static void Save(string dir, Record r)
    {
        var file = Path.Combine(dir, BatchFile);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(r));
        File.Move(file + ".tmp", file, overwrite: true);
    }

    static Record? Load(string dir)
    {
        try { return JsonSerializer.Deserialize<Record>(File.ReadAllText(Path.Combine(dir, BatchFile))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // a file in use: the next batch tries again
    }

    static void TryDeleteFile(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

#if SBG_DEV
    static FileStream? _held;

    /// <summary>Test only. SBG_BATCH_CRASH_ID + SBG_BATCH_CRASH_AT: end the process at that point of that pack (case 23).
    /// SBG_BATCH_SWAP=zip|other: the zip is replaced after the scan (case 29).</summary>
    static void TestSwitches(PackInstaller inst, ScanRow row)
    {
        if (Environment.GetEnvironmentVariable("SBG_BATCH_CRASH_ID") is { } crash)
            PackInstaller.CrashAt = crash == row.Id ? Environment.GetEnvironmentVariable("SBG_BATCH_CRASH_AT") : null;
        if (Environment.GetEnvironmentVariable("SBG_BATCH_SWAP")?.Split('|') is [var zip, var other] && zip == row.Zip)
            File.Copy(other, zip, overwrite: true);
        UndoFailTest(inst, row.Id);
    }

    /// <summary>Test only (case 24): SBG_BATCH_UNDOFAIL=&lt;id&gt; fails that install after the swap and holds a file of the new
    /// folder open, so the undo cannot run.</summary>
    static void UndoFailTest(PackInstaller inst, string id)
    {
        if (Environment.GetEnvironmentVariable("SBG_BATCH_UNDOFAIL") != id) return;
        inst.Show = (pack, _) =>
        {
            _held = new FileStream(Path.Combine(pack.Root, PackManifest.FileName), FileMode.Open, FileAccess.Read, FileShare.None);
            throw new PackError("Test: the install fails after the swap.");
        };
    }
#endif
}
