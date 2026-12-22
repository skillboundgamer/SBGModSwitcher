using System.IO;
using System.Security.Cryptography;

namespace ModSwitcher2;

/// <summary>What sits in the game folder, as the guide's step 2 and the Loader card see it (LoaderInstall.State).</summary>
public enum LoaderKind { None, Ours, OursOff, Foreign, Mio, MioNoIni, OtherLoader, UnknownWinmm }

/// <param name="Ok">a loader runs the mods: step 2 is done</param>
/// <param name="Button">the guide's button ("Install the SBG loader" / "Update loader"); null = none</param>
/// <param name="Enabled">false = the button is greyed: Status says what is in the way</param>
/// <param name="Managed">our player build is in and this app may take it out ("Remove loader")</param>
public sealed record LoaderState(LoaderKind Kind, bool Ok, string Title, string Text, string Status,
                                 string? Button = null, bool Enabled = false, bool Managed = false);

/// <summary>
/// Puts our own mod loader (version.dll) into the game, updates it and takes it out (Switcher 2.0.13, 2026-12-22).
/// The app's zip carries it in loader\ beside the exe: version.dll (the player build), sbg_loader.ini, LICENSE.txt, THIRD_PARTY_NOTICES.txt.
/// Rules:
///  - only version.dll beside GoWR.exe and (when there is none) mod\sbg_loader.ini are written, nothing else;
///  - the bytes must be the build this app was made with (<see cref="PlayerSha"/>), else nothing is written;
///  - another version.dll is never overwritten, and no winmm.dll is ever moved, changed or deleted;
///  - Update and Remove touch only a player build of ours (version info "SBG loader (player build)"), so a developer's
///    own build stays; Remove keeps the ini.
/// Speed: State = a few file checks, one small ini read and the cached version info; Install / Remove run off the UI thread.
/// </summary>
public static class LoaderInstall
{
    /// <summary>The player build in loader\ (switcher2\loader; tests compare it with the file and the build manifest).</summary>
    public const string PlayerVersion = "0.9.9";
    public const string PlayerSha = "c1c915ed7dc1f494655d9764493e4e2a67c7b49e3d873c74f175d0bbf8e1d15f";

    public const string How = "The SBG loader loads the mods into the game. One click puts it next to GoWR.exe. Already use GoWR MIO? That works too.";
    public const string OtherLoaderText = "Another mod loader is in your game. Our mods need the SBG loader. Remove the other one first.";
    const string InstallText = "Install the SBG loader", UpdateText = "Update loader";

    /// <summary>The loader folder of this app; env SBG_LOADER_SRC = another one (tests; the sha rule stays).</summary>
    static string SrcDir => Environment.GetEnvironmentVariable("SBG_LOADER_SRC") is { Length: > 0 } d ? d : Path.Combine(AppContext.BaseDirectory, "loader");
    static string SrcDll => Path.Combine(SrcDir, SbgLoader.Dll);
    static string SrcIni => Path.Combine(SrcDir, "sbg_loader.ini");

    /// <summary>Another mod loader is in this game: its winmm.dll, or its receipt without GoWR MIO's winmm.dll. File name, size and receipt only.</summary>
    public static bool OtherLoaderIn(string game)
    {
        var kind = SbgLoader.WinmmKind(game);
        return kind == SbgLoader.OtherLoader || (kind != SbgLoader.Mio && Loader.OtherLoaderActive(game));
    }

    /// <summary>The one answer for the guide, the chip, the hero line and the Loader card. A winmm.dll is asked first: our loader
    /// stays off beside any of them.</summary>
    public static LoaderState State(string game)
    {
        const string install = "Install the mod loader", have = "The mod loader";
        LoaderState Blocked(LoaderKind k, string status) => new(k, false, install, How, status, InstallText);
        if (OtherLoaderIn(game)) return Blocked(LoaderKind.OtherLoader, OtherLoaderText);
        if (GameLocator.HasModLoader(game)) return new(LoaderKind.Mio, true, have, "Your game has GoWR MIO. It loads the mods.", "GoWR MIO is installed");
        var winmm = SbgLoader.WinmmKind(game);
        if (winmm == SbgLoader.Mio) return Blocked(LoaderKind.MioNoIni, @"GoWR MIO is in your game, but its settings file mod\GOWR_MIO.ini is missing.");
        if (winmm != SbgLoader.None) return Blocked(LoaderKind.UnknownWinmm, "An unknown winmm.dll is in your game folder. Our loader stays off while it is there.");

        var dll = Path.Combine(game, SbgLoader.Dll);
        if (!File.Exists(dll))
            return File.Exists(SrcDll) ? new(LoaderKind.None, false, install, How, "No mod loader in your game folder", InstallText, true)
                : Blocked(LoaderKind.None, "No mod loader in your game folder, and this app's loader folder is missing. Unpack the whole Switcher zip again.");
        if (SbgLoader.Info(dll) is not { Ours: true } v) return Blocked(LoaderKind.Foreign, "Another version.dll is in your game folder. Remove it first.");
        if (!SbgLoader.Runs(game))
            return new(LoaderKind.OursOff, false, have, "The SBG loader is in your game, but it is switched off.", @"In mod\sbg_loader.ini set mode=auto under [loader].", Managed: v.Player);
        bool older = v.Player && v.Version < Version.Parse(PlayerVersion) && File.Exists(SrcDll);
        return new(LoaderKind.Ours, true, have, "Your game has the SBG loader. It loads the mods." + (older ? " A newer one is in this app." : ""),
                   "The SBG loader is installed", older ? UpdateText : null, older, v.Player);
    }

    /// <summary>Installs or updates our loader. Returns log lines (one per file, with its sha256); throws with the plain reason.</summary>
    public static List<string> Install(string game)
    {
        if (Loader.GameRunning(game)) throw new InvalidOperationException("The game is running: close it, then try again (nothing was changed).");
        var st = State(game);
        if (st.Button == null) return new() { st.Status + ": nothing to do" };
        if (!st.Enabled) throw new InvalidOperationException(st.Status);
        var bytes = File.ReadAllBytes(SrcDll);
        if (Sha(bytes) != PlayerSha)
            throw new InvalidDataException("The app's loader file is damaged (wrong checksum). Download the Switcher zip again (nothing was changed).");
        var log = new List<string>();
        var ini = Path.Combine(game, SbgLoader.Ini);
        bool newIni = !File.Exists(ini) && File.Exists(SrcIni);
        try
        {
            if (newIni)   // first: without it the loader would start with the creature voices off
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ini)!);
                var text = File.ReadAllBytes(SrcIni);
                Put(ini, text, false);
                log.Add($"{SbgLoader.Ini} <- the app's loader folder (sha256 {Sha(text)[..16]})");
            }
            Put(Path.Combine(game, SbgLoader.Dll), bytes, st.Kind == LoaderKind.Ours);   // only our own older build is replaced
        }
        catch (Exception ex)
        {
            if (log.Count > 0 && !File.Exists(Path.Combine(game, SbgLoader.Dll)))   // a dll that is in needs its ini
                try { File.Delete(ini); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (ex is UnauthorizedAccessException)
                throw new IOException("Windows does not let the app write into the game folder (nothing was changed).", ex);
            throw;
        }
        log.Add($"{SbgLoader.Dll} <- SBG loader {PlayerVersion} (sha256 {PlayerSha[..16]})" + (st.Kind == LoaderKind.Ours ? " (update)" : ""));
        return log;
    }

    /// <summary>Takes our loader out (only a player build of ours); its ini stays. Returns log lines; throws with the plain reason.</summary>
    public static List<string> Remove(string game)
    {
        if (Loader.GameRunning(game)) throw new InvalidOperationException("The game is running: close it, then try again (nothing was changed).");
        if (LoaderUse.RemoveBlock(game) is { } block) throw new InvalidOperationException(block);
        var dll = Path.Combine(game, SbgLoader.Dll);
        if (!File.Exists(dll)) return new() { SbgLoader.Dll + ": not in the game, nothing to do" };
        if (SbgLoader.Info(dll) is not { Ours: true, Player: true })
            throw new InvalidOperationException("The version.dll in the game folder is not the loader this app installs: left as it is.");
        File.Delete(dll);
        return new() { $@"{SbgLoader.Dll}: removed ({SbgLoader.Ini} stays)" };
    }

    /// <summary>"Remove loader": the loader files this app put in first, our version.dll last, so a failure half way leaves the
    /// loader in and the button there. <paramref name="log"/> gets each finished half.</summary>
    public static void RemoveAll(string game, List<string> log)
    {
        if (LoaderUse.RemoveBlock(game) is { } block) throw new InvalidOperationException(block);
        if (File.Exists(Path.Combine(game, SbgLoader.Dll)) && !State(game).Managed)
            throw new InvalidOperationException("The version.dll in the game folder is not the loader this app installs: left as it is.");
        log.AddRange(Loader.Remove(game));
        log.AddRange(Remove(game));
    }

    /// <summary>Temp file beside the target, moved in, read back and compared.</summary>
    static void Put(string dst, byte[] bytes, bool replace)
    {
        var tmp = dst + ".sbgtmp";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, dst, replace);
        }
        finally { try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        bool same;
        try { same = File.Exists(dst) && File.ReadAllBytes(dst).AsSpan().SequenceEqual(bytes); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { same = false; }
        if (!same) throw new IOException(Path.GetFileName(dst) + ": the file is not in the game as written (did an antivirus take it?)");
    }

    static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
}
