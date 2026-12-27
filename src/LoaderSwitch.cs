using System.IO;
using System.Text;
using System.Text.Json;

namespace ModSwitcher2;

/// <summary>
/// Takes GoWR MIO out of the game and puts our loader in, and the way back. Every step is written down first (the journal), so a break at any
/// point leaves a game with one working loader, and the next start of the app offers Finish and Put GoWR MIO back:
///  1 look (nothing is written) · 2 journal · 3 copies into the safe place, compared · 4 our loader and its ini in (it stays off beside MIO)
///  · 5 MIO's two files out, only when they are still the copied ones · 6 ask again who runs the mods.
/// A failure puts the whole folder back as it was. Nothing is deleted for good: the safe place is never cleared. No value of MIO's settings is
/// taken over. An unknown winmm.dll, or one of another loader, is never touched. Call it off the UI thread.
/// </summary>
public static class LoaderSwitch
{
    const string Winmm = "winmm.dll", OurIniBefore = "sbg_loader.ini.before", OurDllBefore = "version.dll.before", OurIniLast = "sbg_loader.ini.last";

    sealed class Journal
    {
        public string Root { get; set; } = "";
        public string Safe { get; set; } = "";
        public int Step { get; set; }
        public bool Done { get; set; }
        public string WinmmSha { get; set; } = "";
        /// <summary>The checksum of MIO's ini; null = there was none.</summary>
        public string? MioIniSha { get; set; }
        /// <summary>What stood in the way of our own two files before: null = nothing, else the checksum.</summary>
        public string? IniSha { get; set; }
        public string? DllSha { get; set; }
        /// <summary>A developer's own build of our loader is there: neither it nor its ini is touched.</summary>
        public bool KeepOurs { get; set; }
    }

    /// <summary>A short name of the game folder for files of the app.</summary>
    public static string Key(string game) => Loader.Sha(Encoding.UTF8.GetBytes(Loader.RootKey(game)))[..10];

    static string SavedDir => Path.Combine(AppSettings.Dir, "saved");
    static string JournalPath(string game) => Path.Combine(SavedDir, $"switch-{Key(game)}.json");

    static Journal? Load(string game)
    {
        try
        {
            var p = JournalPath(game);
            return File.Exists(p) && JsonSerializer.Deserialize<Journal>(File.ReadAllText(p)) is { Safe.Length: > 0 } j && j.Root == Loader.RootKey(game) ? j : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    static void Save(string game, Journal j)
    {
        Directory.CreateDirectory(SavedDir);
        var tmp = JournalPath(game) + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(j, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, JournalPath(game), overwrite: true);
    }

    /// <summary>The switch began and did not finish.</summary>
    public static bool Half(string game) => Load(game) is { Done: false };

    /// <summary>A GoWR MIO lies in the safe place and can be put back.</summary>
    public static bool CanGoBack(string game) => Load(game) is { } j && (Is(Path.Combine(game, Winmm), j.WinmmSha) || Is(Path.Combine(j.Safe, Winmm), j.WinmmSha));

    /// <summary>The safe place of this game's GoWR MIO; null = none.</summary>
    public static string? SafePlace(string game) => Load(game)?.Safe;

    /// <summary>How many files in mod\int9 come from other mods: they stay, and our loader loads them ("What changes?"). Off the UI thread.</summary>
    public static int OthersCount(string game, string? dataRoot)
    {
        var dir = Path.Combine(game, "mod", "int9");
        if (!Directory.Exists(dir)) return 0;
        var owners = new FileOwners(game, dataRoot);
        return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count(f => owners.TagOf(Path.GetRelativePath(game, f)) != FileOwners.Ours);
    }

    /// <summary>What GoWR MIO's settings have on that goes with it: "view angle 100, faster Kratos"; null = nothing.</summary>
    public static string? Extras(string game)
    {
        Dictionary<string, string> v;
        try
        {
            var p = Path.Combine(game, Loader.Ini);
            if (!File.Exists(p)) return null;
            v = LoaderConfig.Values(File.ReadAllText(p));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        string Of(string key) => v.Where(kv => kv.Key.EndsWith("." + key, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Value).FirstOrDefault() ?? "";
        static bool Set(string s) => s.Length > 0 && s.Trim('0', '.', '-', ' ').Length > 0;
        var on = new List<string>();
        if (Set(Of("fov_angle"))) on.Add("view angle " + Of("fov_angle"));
        if (Set(Of("cam_dist"))) on.Add("camera distance");
        if (int.TryParse(Of("hero_speed"), out var s) && s is >= 11 and <= 20) on.Add("faster Kratos");
        if (v.TryGetValue("inventory.edit", out var e) && e == "1") on.Add("the inventory editor");
        if (v.TryGetValue("ui_text.patch", out var t) && t == "1") on.Add("changed menu texts");
        return on.Count == 0 ? null : string.Join(", ", on);
    }

    /// <summary>The whole switch, or the rest of it. Returns log lines; throws with the plain reason, and then the folder is as it was
    /// (or, when even that did not work, the card says "did not finish").</summary>
    public static List<string> Run(string game)
    {
        var log = new List<string>();
        var j = Load(game) is { Done: false } half ? half : null;
        if (j == null)
        {
            // 1: look, nothing is written
            if (SbgLoader.WinmmKind(game) != SbgLoader.Mio) throw new InvalidOperationException(LoaderCards.All["winmm"].Text);
            var dll = Path.Combine(game, SbgLoader.Dll);
            var info = File.Exists(dll) ? SbgLoader.Info(dll) ?? new(false, false, new()) : null;
            if (info is { Ours: false }) throw new LoaderCardException("otherversion", LoaderCards.All["otherversion"].Text + " (nothing was changed)");
            LoaderInstall.SourceDll();
            LoaderInstall.CanWrite(game);
            Stop("1");
            // 2: the journal
            j = new Journal
            {
                Root = Loader.RootKey(game), Safe = NewSafe(game), Step = 2, WinmmSha = ShaOf(Path.Combine(game, Winmm))!, MioIniSha = ShaOf(Path.Combine(game, Loader.Ini)),
                IniSha = ShaOf(Path.Combine(game, SbgLoader.Ini)), DllSha = ShaOf(dll), KeepOurs = info is { Player: false },
            };
            Save(game, j);
            Stop("2");
        }
        // another mod's version.dll came in since the switch began: nothing goes out, MIO least of all, until the player moved that file
        NotForeign(game);
        try
        {
            string winmm = Path.Combine(game, Winmm), mioIni = Path.Combine(game, Loader.Ini);
            if (File.Exists(winmm) && ShaOf(winmm) != j.WinmmSha) throw new InvalidOperationException("winmm.dll changed since the switch began: put GoWR MIO back or move that file out first.");
            // 3: copies, read back and compared
            Directory.CreateDirectory(j.Safe);
            if (File.Exists(winmm)) Keep(winmm, Path.Combine(j.Safe, Winmm));
            else if (!Is(Path.Combine(j.Safe, Winmm), j.WinmmSha)) log.Add($"{Winmm}: GoWR MIO is out and its copy is gone or damaged, so it cannot be put back; our loader goes in");
            if (File.Exists(mioIni)) { Keep(mioIni, Path.Combine(j.Safe, Path.GetFileName(mioIni))); j.MioIniSha = ShaOf(mioIni); }
            if (j.Step < 3 && !j.KeepOurs)
            {
                if (j.IniSha != null) Keep(Path.Combine(game, SbgLoader.Ini), Path.Combine(j.Safe, OurIniBefore));
                if (j.DllSha != null) Keep(Path.Combine(game, SbgLoader.Dll), Path.Combine(j.Safe, OurDllBefore));
            }
            if (j.Step < 3) j.Step = 3;
            Save(game, j);
            Stop("3");
            // 4: ours in; MIO still runs the game, our script part stays off beside it
            if (!j.KeepOurs) log.AddRange(LoaderInstall.PutOurs(game));
            NotForeign(game);
            if (!File.Exists(Path.Combine(game, SbgLoader.Dll))) throw new LoaderCardException("gone", LoaderCards.All["gone"].Title + ".");
            if (j.Step < 4) j.Step = 4;
            Save(game, j);
            Stop("4");
            // 5: MIO out, only the files that were copied
            if (File.Exists(winmm))
            {
                if (ShaOf(winmm) != j.WinmmSha) throw new InvalidOperationException("winmm.dll changed while the switch ran (nothing was changed).");
                File.Delete(winmm);
                if (File.Exists(winmm)) throw new IOException("winmm.dll could not be taken out.");
            }
            Stop("5a");
            if (File.Exists(mioIni)) File.Delete(mioIni);
            j.Step = 5;
            Save(game, j);
            Stop("5");
            if (Is(Path.Combine(j.Safe, Winmm), j.WinmmSha)) log.Add($"{Winmm}, {Loader.Ini}: GoWR MIO moved to {j.Safe}");
            // 6: who runs the mods now?
            if (!SbgLoader.Runs(game)) throw new LoaderCardException("gone", LoaderCards.All["gone"].Title + ".");
            j.Step = 6; j.Done = true;
            Save(game, j);
            Stop("6");
            return log;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            bool back = false;
            try { Restore(game, j, failed: true); back = true; File.Delete(JournalPath(game)); }
            catch (Exception e2) when (e2 is IOException or UnauthorizedAccessException or InvalidOperationException) { }   // the journal stays: "did not finish"
            // what is said is what is true: "back" only when it is
            if (!back) throw new LoaderCardException("half", $"{LoaderCards.All["half"].Title}: {ex.Message.Replace(" (nothing was changed)", "")}", ex);
            throw ex is LoaderCardException { Card: "gone" } ? new LoaderCardException("gone", LoaderCards.All["gone"].Title + ". GoWR MIO is back as before.", ex) : LoaderInstall.AsCard(ex);
        }
    }

    /// <summary>Puts GoWR MIO back: the folder is as it was before the switch. Returns log lines, first the mods that stop.</summary>
    public static List<string> Back(string game)
    {
        if (Loader.GameRunning(game)) throw new InvalidOperationException(LoaderInstall.GameRuns);
        if (Load(game) is not { } j) throw new InvalidOperationException("There is no GoWR MIO to put back.");
        var log = LoaderParts.Users(game).Select(n => $"stops: {n} needs our loader").ToList();
        try { Restore(game, j, failed: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw LoaderInstall.AsCard(ex); }
        File.Delete(JournalPath(game));
        LoaderInstall.ForgetPut(game);
        if (j.IniSha == null) LoaderParts.IniIsGone(game);   // else our ini of before the switch is back, and the values noted belong to it
        log.Add($"GoWR MIO is back ({Winmm}, {Loader.Ini}), our loader is out");
        return log;
    }

    /// <summary>The folder as the journal found it. MIO goes in first, so one loader works at every moment.</summary>
    static void Restore(string game, Journal j, bool failed)
    {
        string winmm = Path.Combine(game, Winmm), mioIni = Path.Combine(game, Loader.Ini), dll = Path.Combine(game, SbgLoader.Dll), ini = Path.Combine(game, SbgLoader.Ini);
        string At(string name) => Path.Combine(j.Safe, name);
        // look first: a file that is not ours is never written over
        if (File.Exists(winmm) ? ShaOf(winmm) != j.WinmmSha : ShaOf(At(Winmm)) != j.WinmmSha)
            throw new InvalidOperationException(File.Exists(winmm) ? "Another winmm.dll is in the game folder: move it out first (nothing was changed)." : "The copy of GoWR MIO in the safe place is damaged (nothing was changed).");
        bool ourDll = File.Exists(dll) && SbgLoader.Info(dll) is { Ours: true, Player: true };
        if (!j.KeepOurs && File.Exists(dll) && !ourDll) throw new InvalidOperationException("Another version.dll is in the game folder: move it out first (nothing was changed).");
        if (!failed) LoaderInstall.CanWrite(game);

        if (j.MioIniSha != null && !File.Exists(mioIni)) CopyBack(At(Path.GetFileName(mioIni)), mioIni, j.MioIniSha);
        if (!File.Exists(winmm)) CopyBack(At(Winmm), winmm, j.WinmmSha);
        if (j.KeepOurs || j.Step < 3) return;                    // our own two files were not touched yet
        if (j.DllSha == null) File.Delete(dll);
        else if (ShaOf(dll) != j.DllSha) CopyBack(At(OurDllBefore), dll, j.DllSha);
        if (ShaOf(ini) is { } now && now != j.IniSha && !failed) File.Copy(ini, At(OurIniLast), overwrite: true);   // the player's own values since then
        if (j.IniSha == null) File.Delete(ini);
        else if (ShaOf(ini) != j.IniSha) CopyBack(At(OurIniBefore), ini, j.IniSha);
    }

    static string NewSafe(string game)
    {
        var name = $"mio-{Path.GetFileName(Path.GetFullPath(game).TrimEnd('\\', '/'))}-{DateTime.Now:yyyy-MM-dd}";
        var dir = Path.Combine(SavedDir, name);
        for (int n = 2; Directory.Exists(dir); n++) dir = Path.Combine(SavedDir, $"{name}-{n}");
        return dir;
    }

    static string? ShaOf(string path) => File.Exists(path) ? Loader.Sha(File.ReadAllBytes(path)) : null;

    static bool Is(string path, string sha) => ShaOf(path) == sha;

    static void NotForeign(string game)
    {
        var dll = Path.Combine(game, SbgLoader.Dll);
        if (File.Exists(dll) && SbgLoader.Info(dll) is not { Ours: true }) throw new LoaderCardException("otherversion", LoaderCards.All["otherversion"].Text + " (nothing was changed)");
    }

    static void Keep(string from, string to)
    {
        var want = File.ReadAllBytes(from);
        File.WriteAllBytes(to, want);
        if (!File.ReadAllBytes(to).AsSpan().SequenceEqual(want)) throw new IOException($"{Path.GetFileName(from)}: the copy in the safe place is not the same (is the disk full?)");
    }

    static void CopyBack(string from, string to, string sha)
    {
        var b = File.ReadAllBytes(from);
        if (Loader.Sha(b) != sha) throw new IOException(Path.GetFileName(from) + ": the copy in the safe place is damaged");
        LoaderInstall.Put(to, b, true);
    }

    /// <summary>Tests only (dev build): the app dies right after this step.</summary>
    static void Stop(string step)
    {
#if SBG_DEV
        if (Environment.GetEnvironmentVariable("SBG_TEST_STOP") == step) Environment.Exit(77);
#endif
    }
}
