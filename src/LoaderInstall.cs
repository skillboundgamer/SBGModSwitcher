using System.IO;
using System.Security.Cryptography;

namespace ModSwitcher2;

/// <summary>What sits in the game folder, as the guide's step 2 and the Loader card see it (LoaderInstall.State).</summary>
public enum LoaderKind { None, Ours, OursOff, Foreign, Mio, MioNoIni, OtherLoader, UnknownWinmm }

/// <param name="Ok">a loader runs the mods: step 2 is done</param>
/// <param name="Button">the guide's button ("Install the SBG loader" / "Update loader"); null = none</param>
/// <param name="Enabled">false = the button is greyed: Status says what is in the way</param>
/// <param name="Managed">our player build is in and this app may take it out ("Remove loader")</param>
/// <param name="Card">the id of the card (LoaderCards.All); "ok" = nothing to show</param>
/// <param name="Second">its second button; "-" = none</param>
/// <param name="Extra">what goes away with GoWR MIO, only what is on; null = nothing</param>
/// <param name="Blocks">a mod that needs the loader cannot be turned on</param>
public sealed record LoaderState(LoaderKind Kind, bool Ok, string Title, string Text, string Status,
                                 string? Button = null, bool Enabled = false, bool Managed = false,
                                 string Card = LoaderCards.Ok, string Second = "-", string? Extra = null, bool Blocks = false);

/// <summary>
/// Puts our own mod loader (version.dll) into the game, updates it and takes it out (Switcher 2.0.13, 2026-12-22).
/// Since 2026-12-27 it is the only one: GoWR MIO is switched for it (LoaderSwitch.cs), and its ini belongs to the app (LoaderConfig.cs).
/// The app's zip carries it in loader\ beside the exe: version.dll (the player build), sbg_loader.ini, LICENSE.txt, THIRD_PARTY_NOTICES.txt.
/// Rules:
///  - only version.dll beside GoWR.exe and mod\sbg_loader.ini are written, nothing else;
///  - the bytes must be the build this app was made with (<see cref="PlayerSha"/>), else nothing is written;
///  - another version.dll is never overwritten, and no winmm.dll but a known GoWR MIO is ever moved;
///  - Update and Remove touch only a player build of ours (version info "SBG loader (player build)"), so a developer's
///    own build stays; Remove keeps the ini.
/// Speed: State = a few file checks, one small ini read and the cached version info; Install / Remove run off the UI thread.
/// </summary>
public static class LoaderInstall
{
    /// <summary>The player build in loader\ (switcher2\loader; tests compare it with the file and the build manifest).</summary>
    public const string PlayerVersion = "0.9.24";
    public const string PlayerSha = "50e7129d09d4bf1a1c375d1228cd44107acceff577056f75c584d035e8bcd0aa";

    public static string How => LoaderCards.All["noloader"].Text;
    public const string OtherLoaderText = "Another mod loader is in your game. Our mods need the SBG loader. Remove the other one first.";
    internal const string GameRuns = "The game is running: close it, then try again (nothing was changed).";

    /// <summary>The loader folder of this app; env SBG_LOADER_SRC = another one (tests; the sha rule stays).</summary>
    static string SrcDir => Environment.GetEnvironmentVariable("SBG_LOADER_SRC") is { Length: > 0 } d ? d : Path.Combine(AppContext.BaseDirectory, "loader");
    static string SrcDll => Path.Combine(SrcDir, SbgLoader.Dll);
    internal static string SrcIni => Path.Combine(SrcDir, "sbg_loader.ini");

    /// <summary>Another mod loader is in this game: its winmm.dll, or its receipt without GoWR MIO's winmm.dll. File name, size and receipt only.</summary>
    public static bool OtherLoaderIn(string game)
    {
        var kind = SbgLoader.WinmmKind(game);
        return kind == SbgLoader.OtherLoader || (kind != SbgLoader.Mio && Loader.OtherLoaderActive(game));
    }

    /// <summary>The one answer for the first start, Home, Settings and a mod's switch: which card (LoaderCards.cs) and what its button does.
    /// Only our own loader counts as done. File checks; the checksum of a winmm.dll is read once per file.</summary>
    /// <param name="askGame">false = the caller does not need the button, so Windows is not asked if the game runs (some ms: never on the window's thread)</param>
    public static LoaderState State(string game, bool askGame = true)
    {
        LoaderState Card(LoaderKind kind, string id, bool ok = false, bool managed = false, string? extra = null, bool button = true, string? status = null)
        {
            var c = LoaderCards.All[id];
            bool wait = askGame && button && LoaderCards.Writes(id) && Loader.GameRunning(game);
            return new(kind, ok, c.Title, c.Text, status ?? c.Line ?? c.Title, !button || c.Button == "-" ? null : wait ? LoaderCards.CloseGame : c.Button, button && c.Button != "-" && !wait,
                       managed, id, c.Second, extra, c.Blocks);
        }
        var winmm = SbgLoader.WinmmKind(game);
        // files of another loader stay in charge of the game folder, also beside GoWR MIO's winmm.dll: nothing of ours can run there
        if (OtherLoaderIn(game) || Loader.OtherLoaderActive(game)) return Card(LoaderKind.OtherLoader, "otherloader");
        if (winmm == SbgLoader.Unknown) return Card(LoaderKind.UnknownWinmm, "winmm");
        if (LoaderSwitch.Half(game)) return Card(LoaderKind.Mio, "half");
        if (winmm == SbgLoader.Mio)
            return LoaderSwitch.Extras(game) is { } on ? Card(LoaderKind.Mio, "mioextras", extra: "This goes with MIO: " + on + ".")
                : Card(File.Exists(Path.Combine(game, Loader.Ini)) ? LoaderKind.Mio : LoaderKind.MioNoIni, "mio");

        var dll = Path.Combine(game, SbgLoader.Dll);
        if (!File.Exists(dll))
        {
            if (!File.Exists(SrcDll)) return Card(LoaderKind.None, "noloader", button: false, status: "This app's loader folder is missing. Unpack the app's whole zip again.");
            return Card(LoaderKind.None, WasPut(game) ? "gone" : "noloader");
        }
        if (SbgLoader.Info(dll) is not { Ours: true } v) return Card(LoaderKind.Foreign, "otherversion");
        // a developer's own build is never changed by the app: no button
        if (!v.Player) return Runs(game) ? Card(LoaderKind.Ours, LoaderCards.Ok, ok: true) : Card(LoaderKind.OursOff, "inioff", button: false);
        if (!File.Exists(Path.Combine(game, SbgLoader.Ini))) return Card(LoaderKind.OursOff, "inimissing", managed: true);
        if (!Runs(game)) return Card(LoaderKind.OursOff, "inioff", managed: true);
        return IsOlder(game, PlayerVersion) && File.Exists(SrcDll) ? Card(LoaderKind.Ours, "oldloader", ok: true, managed: true)
            : Card(LoaderKind.Ours, LoaderCards.Ok, ok: true, managed: true);
    }

    /// <summary>Our loader runs, and its scripts are on.</summary>
    static bool Runs(string game) => SbgLoader.Runs(game) && SbgLoader.IniOn(game, "replace_lua") && SbgLoader.IniOn(game, "replace_vs");

    /// <summary>The version of our player build in this game is lower than this one ("" = never).</summary>
    public static bool IsOlder(string game, string than) =>
        Version.TryParse(than, out var t) && SbgLoader.Info(Path.Combine(game, SbgLoader.Dll)) is { Ours: true, Player: true } v && v.Version < t;
    public static string VersionIn(string game) => SbgLoader.Info(Path.Combine(game, SbgLoader.Dll))?.Version.ToString() ?? "none";

    // the app put version.dll in here: when it is gone, something else took it out
    static string PutMark(string game) => Path.Combine(AppSettings.Dir, "loader", $"put-{LoaderSwitch.Key(game)}");
    static bool WasPut(string game) => File.Exists(PutMark(game));
    internal static void ForgetPut(string game) { if (WasPut(game)) File.Delete(PutMark(game)); }

    /// <summary>The app's loader file, checked.</summary>
    internal static byte[] SourceDll()
    {
        if (!File.Exists(SrcDll)) throw new FileNotFoundException("This app's loader folder is missing. Unpack the app's whole zip again (nothing was changed).");
        var bytes = File.ReadAllBytes(SrcDll);
        if (Sha(bytes) != PlayerSha)
            throw new InvalidDataException("The app's loader file is damaged (wrong checksum). Download the app's zip again (nothing was changed).");
        return bytes;
    }

    /// <summary>May the app write beside GoWR.exe and in mod\? A small file goes in and out again.</summary>
    internal static void CanWrite(string game)
    {
        foreach (var dir in new[] { game, Path.Combine(game, "mod") }.Where(Directory.Exists))
        {
            var probe = Path.Combine(dir, ".sbgwrite.sbgtmp");
            try { File.WriteAllBytes(probe, Array.Empty<byte>()); File.Delete(probe); }
            catch (UnauthorizedAccessException ex) { throw AsCard(ex); }
        }
    }

    /// <summary>A failure as the card that names it: Windows said no.</summary>
    internal static Exception AsCard(Exception ex) => ex is UnauthorizedAccessException
        ? new LoaderCardException("noaccess", LoaderCards.All["noaccess"].Title + " (nothing was changed).", ex) : ex;

    /// <summary>The main button of every card that writes: Add, Switch, Finish, Update, Fix it. It puts everything right in one go, the loader
    /// and its settings. Returns log lines (one per file); throws with the plain reason, and then the game folder is as before.</summary>
    public static List<string> Install(string game)
    {
        if (Loader.GameRunning(game)) throw new InvalidOperationException(GameRuns);
        var st = State(game);
        switch (st.Card)
        {
            case "winmm" or "otherloader" or "otherversion":
                throw new InvalidOperationException(st.Text);
            case "mio" or "mioextras" or "half":
                var log = LoaderSwitch.Run(game);
                log.AddRange(LoaderParts.SetAgain(game));
                LoaderProof.Changed(game);
                return log;
            default:
                if (st.Button != null && !st.Enabled || st.Card == "noloader" && st.Button == null) throw new InvalidOperationException(st.Status);
                if (SbgLoader.Info(Path.Combine(game, SbgLoader.Dll)) is { Player: false }) return new() { st.Status + ": nothing to do" };   // a developer's build
                var did = PutOurs(game);
                did.AddRange(LoaderParts.SetAgain(game));
                if (did.Count == 0) return new() { st.Status + ": nothing to do" };
                LoaderProof.Changed(game);
                return did;
        }
    }

    /// <summary>Our two files: the ini first (without it the loader would start with other settings), then version.dll when it is missing or
    /// older. A failure puts both back as they were.</summary>
    internal static List<string> PutOurs(string game)
    {
        string dll = Path.Combine(game, SbgLoader.Dll), ini = Path.Combine(game, SbgLoader.Ini);
        GameReset.Used(game);   // from here on the game is not "as it was" any more
        bool update = File.Exists(dll);
        bool need = !update || IsOlder(game, PlayerVersion);
        var bytes = need ? SourceDll() : Array.Empty<byte>();
        byte[]? iniWas = File.Exists(ini) ? File.ReadAllBytes(ini) : null, dllWas = update && need ? File.ReadAllBytes(dll) : null;
        var log = new List<string>();
        try
        {
            if (LoaderConfig.Write(game, fix: true) is { } line) log.Add(line);
            if (need)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PutMark(game))!);
                File.WriteAllText(PutMark(game), PlayerVersion);
                Put(dll, bytes, update);
                log.Add($"{SbgLoader.Dll} <- SBG loader {PlayerVersion} (sha256 {PlayerSha[..16]})" + (update ? " (update)" : ""));
            }
            return log;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (need && ex is not LoaderCardException) ForgetPut(game);   // it never got in
                if (iniWas == null) File.Delete(ini); else if (!File.ReadAllBytes(ini).AsSpan().SequenceEqual(iniWas)) Put(ini, iniWas, true);
                if (dllWas != null && !(File.Exists(dll) && File.ReadAllBytes(dll).AsSpan().SequenceEqual(dllWas))) Put(dll, dllWas, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw AsCard(ex);
        }
    }

    /// <summary>Takes our loader out (only a player build of ours); its ini stays. Returns log lines; throws with the plain reason.</summary>
    public static List<string> Remove(string game)
    {
        if (Loader.GameRunning(game)) throw new InvalidOperationException("The game is running: close it, then try again (nothing was changed).");
        if ((LoaderUse.RemoveBlock(game) ?? PartsBlock(game)) is { } block) throw new InvalidOperationException(block);
        var dll = Path.Combine(game, SbgLoader.Dll);
        if (!File.Exists(dll)) return new() { SbgLoader.Dll + ": not in the game, nothing to do" };
        if (SbgLoader.Info(dll) is not { Ours: true, Player: true })
            throw new InvalidOperationException("The version.dll in the game folder is not the loader this app installs: left as it is.");
        File.Delete(dll);
        ForgetPut(game);
        LoaderProof.Changed(game);
        return new() { $@"{SbgLoader.Dll}: removed ({SbgLoader.Ini} stays)" };
    }

    /// <summary>"Remove loader": the loader files this app put in first, our version.dll last, so a failure half way leaves the
    /// loader in and the button there. <paramref name="log"/> gets each finished half.</summary>
    public static void RemoveAll(string game, List<string> log)
    {
        if ((LoaderUse.RemoveBlock(game) ?? PartsBlock(game)) is { } block) throw new InvalidOperationException(block);
        bool theirs = File.Exists(Path.Combine(game, SbgLoader.Dll)) && !State(game).Managed;
        if (theirs && Loader.Mine(game).Count == 0)
            throw new InvalidOperationException("The version.dll in the game folder is not the loader this app installs: left as it is.");
        log.AddRange(Loader.Remove(game));
        if (!theirs) log.AddRange(Remove(game));   // another version.dll stays, only our script files go
    }

    /// <summary>A mod that is on needs our loader: it goes off first.</summary>
    static string? PartsBlock(string game) => LoaderParts.Users(game) is { Count: > 0 } u ? $"refused: {string.Join(", ", u)} needs the mod loader (turn it off first)" : null;

    /// <summary>Temp file beside the target, moved in, read back and compared.</summary>
    internal static void Put(string dst, byte[] bytes, bool replace)
    {
        var tmp = dst + ".sbgtmp";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, dst, replace);
        }
        finally { try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
#if SBG_DEV
        if (Environment.GetEnvironmentVariable("SBG_TEST_VANISH") == Path.GetFileName(dst)) File.Delete(dst);   // tests: an antivirus takes it
#endif
        bool same;
        try { same = File.Exists(dst) && File.ReadAllBytes(dst).AsSpan().SequenceEqual(bytes); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { same = false; }
        if (!same && Path.GetFileName(dst).Equals(SbgLoader.Dll, StringComparison.OrdinalIgnoreCase))
            throw new LoaderCardException("gone", LoaderCards.All["gone"].Title + ". " + LoaderCards.All["gone"].Text);
        if (!same) throw new IOException(Path.GetFileName(dst) + ": the file is not in the game as written (did an antivirus take it?)");
    }

    static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
}
