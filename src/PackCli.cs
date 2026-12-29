using System.IO;

namespace ModSwitcher2;

/// <summary>
/// Headless pack steps for the scenario tests (batch B, 2026-10-27): the mods-off part of the window's update and
/// Remove (PacksView.cs TurnPackOffAsync), without the window. Used only by App.xaml.cs --pack-* modes (sandbox tests).
/// A file another installed pack uses now is left alone, as in the window (PackClash.cs).
/// Not done here: the Kratos loader chain of the last loadout pack (window: LoadoutOffIfLastAsync), and a broken
/// pack folder is an error (the window skips it). Next cut: one UI-free "turn off" core shared with the window.
/// </summary>
public static class PackCli
{
    /// <summary>Group id -> (pack id, title) of every installed pack: what PackInstaller.Taken holds in the window.</summary>
    public static Dictionary<string, (string PackId, string Title)> Taken()
    {
        var d = new Dictionary<string, (string, string)>();
        foreach (var p in Packs.List())
            foreach (var g in PackManifest.FromFolder(p.Root, PackManifest.AppVersion).Catalog.Groups)
                d.TryAdd(g.Id, (p.Info.Id, p.Info.Title));
        return d;
    }

    /// <summary>The mods of an installed pack that are on now: group id and preset name.</summary>
    public static List<(string Group, string Preset)> OnMods(InstalledPack p, string? game)
    {
        var on = new List<(string, string)>();
        if (!GameLocator.IsGameDir(game)) return on;
        var clash = PackClash.Installed(game!);
        foreach (var g in PackClash.GroupsOf(p.Root, p.Info.Id))
        {
            int i = clash.Read(g).Index;
            if (i >= 0 && i != g.Vanilla) on.Add((g.Id, g.Presets[i].Name));
        }
        return on;
    }

    /// <summary>--packs-scan / --packs-install / --packs-undo: the Add mods page without the window (PackScan.cs, PackBatch.cs).</summary>
    public static int Batch(string[] a, TextWriter o)
    {
        string? Opt(string name) { int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }
        if (Opt("--appdata") == null) throw new ArgumentException(a[0] + " needs --appdata <folder>");
        var app = Opt("--app-version") is { } av ? Version.Parse(av) : PackManifest.AppVersion;
        var game = Opt("--game") ?? AppSettings.Load().GamePath;
        var recycle = Opt("--recycle") ?? ModApplier.DefaultRecycle;
        bool running = GameLocator.IsGameDir(game) && GameLocator.IsGameRunningIn(game!);
        var packs = Packs.List();   // also finishes or undoes an install that was cut off
        bool AnyOn(string id) => packs.FirstOrDefault(x => x.Info.Id == id) is { } p && OnMods(p, game).Count > 0;
        var hooks = new BatchHooks
        {
            Taken = () => Taken(),
            TurnOff = p => Task.FromResult(TurnOff(p, game!, recycle, o)),
            Picks = p => Task.FromResult<IReadOnlyList<(string, string)>>(OnMods(p, game)),
        };

        if (a[0] == "--packs-undo")
        {
            var last = PackBatch.LastBatch() ?? throw new PackError("There is nothing to undo.");
            var lines = Task.Run(() => PackBatch.UndoAsync(last, hooks, game, running, AnyOn)).GetAwaiter().GetResult();
            foreach (var (what, id, why) in lines) o.WriteLine($"{what}\t{id}\t{why}");
            return lines.Any(x => x.What == "failed") ? 1 : 0;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var have = new ScanInstalled(packs.ToDictionary(p => p.Info.Id, p => p.Info.Version), Taken());
        var drop = Opt("--drop")?.Split(';', StringSplitOptions.RemoveEmptyEntries);
        var scan = new PackScan(app).Scan(a.Length > 1 ? a[1] : null, drop, have);
        sw.Stop();

        var ticked = new List<ScanRow>();
        var said = new Dictionary<string, string>();   // row key -> why it cannot be ticked
        foreach (var r in scan.Rows)
        {
            var why = PackBatch.Block(r, game, running, AnyOn);
            if (why.Length == 0 && PackBatch.ByItself(r))
            {
                if (PackBatch.SameAs(r, ticked) is { } other) why = "Same mod as " + other;
                else ticked.Add(r);
            }
            if (why.Length > 0) said[r.Key] = why;
        }

        if (a[0] == "--packs-scan")
        {
            foreach (var r in scan.Rows)
            {
                var file = Path.GetFileName(r.Zip) + (r.Inner.Length > 0 ? "|" + r.Inner : "");
                o.WriteLine(string.Join('\t', "row", r.Kind, r.Id, r.Version, r.From, ticked.Contains(r) ? "1" : "0", file, said.GetValueOrDefault(r.Key) ?? r.Text));
            }
            foreach (var name in scan.Others) o.WriteLine("other\t" + name);
            if (scan.FolderError.Length > 0) o.WriteLine("error\t" + scan.FolderError);
            o.WriteLine("ms\t" + sw.ElapsedMilliseconds);
            return 0;
        }

        // --packs-install
        if (scan.FolderError.Length > 0) throw new PackError(scan.FolderError);
        var ids = Opt("--ids")?.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var rows = ids == null ? ticked : scan.Rows.Where(r => ids.Contains(r.Id) && PackBatch.CanAdd(r)).ToList();
        foreach (var r in rows.Where(r => PackBatch.Block(r, game, running, AnyOn).Length > 0).ToList())
        {
            o.WriteLine($"failed\t{r.Id}\t{r.Version}\t{PackBatch.Block(r, game, running, AnyOn)}");
            rows.Remove(r);
        }
        if (PackBatch.NoRoom(rows) is { Length: > 0 } noRoom) throw new PackError(noRoom);
        var items = rows.Select(r => new BatchItem { Row = r }).ToList();
        int stopAfter = int.MaxValue;
#if SBG_DEV
        if (int.TryParse(Environment.GetEnvironmentVariable("SBG_BATCH_STOP_AFTER"), out var n)) stopAfter = n;
#endif
        var batch = Task.Run(() => PackBatch.RunAsync(items, hooks, app, () => items.Count(i => i.State is BatchState.Done or BatchState.Failed) >= stopAfter))
            .GetAwaiter().GetResult();
        foreach (var i in items)
        {
            var what = i.State switch { BatchState.Done => i.Row.From.Length > 0 ? "updated" : "added", BatchState.Failed => "failed", _ => "stopped" };
            o.WriteLine($"{what}\t{i.Row.Id}\t{i.Row.Version}\t{i.Why}");
            foreach (var (group, preset) in i.Picks) o.WriteLine($"pick\t{i.Row.Id}\t{group}\t{preset}");
        }
        o.WriteLine("batch\t" + batch);
        return items.Any(i => i.State == BatchState.Failed) ? 1 : 0;
    }

    /// <summary>Every group of the pack back to its vanilla preset; false (and a log line) when one failed.</summary>
    public static bool TurnOff(InstalledPack p, string game, string recycle, TextWriter log)
    {
        if (!GameLocator.IsGameDir(game)) throw new PackError("Set the game folder first: its mods must be turned off before it can go.");
        bool ok = true;
        var clash = PackClash.Installed(game);
        foreach (var g in PackClash.GroupsOf(p.Root, p.Info.Id))
        {
            if (clash.Read(g).Index == g.Vanilla) continue;
            try
            {
                var (off, left, stays) = clash.ForOff(g, packGoes: true);
                foreach (var line in stays) log.WriteLine(line);
                foreach (var line in left) log.WriteLine(line);
                try { foreach (var line in new ModApplier(game, p.Root, recycle, new ModMatcher(game, p.Root)) { Group = g, TurningOff = true }.Apply(off).Log) log.WriteLine(line); }
                finally { clash.Forget(off); }
                log.WriteLine($"off\t{g.Id}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
            {
                log.WriteLine($"failed\t{g.Id}\t{ex.Message}");
                ok = false;
            }
        }
        return ok;
    }
}
