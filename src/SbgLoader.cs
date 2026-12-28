using System.Diagnostics;
using System.IO;

namespace ModSwitcher2;

/// <summary>
/// Which script loader the game runs (own loader, plan 2.6a, 2026-11-28), by the rules of tools/loaderctl.py _effective:
/// a winmm.dll beside GoWR.exe wins (GoWR MIO or another one); else our version.dll runs the scripts
/// unless mod\sbg_loader.ini says [loader] mode=off (any other value, or no file = auto). Ours = a version.dll whose
/// version info ProductName is "SBG loader" (native/sbgloader/src/version.rc); any other version.dll is no loader here.
/// Our loader dumps to GoWR MIO's paths with the same bytes, so the dump checks (Loader.DumpProblem / ColorProblem)
/// serve both. Detection only: LoaderInstall.cs installs, updates and removes the DLL.
/// Cost: 2-3 file checks and one small ini read; the version info (ours or not, file version) is read once per
/// version.dll (size + write time).
/// </summary>
public static class SbgLoader
{
    public const string Ini = @"mod\sbg_loader.ini";
    public const string Dll = "version.dll";
    public const string ProductName = "SBG loader";
    /// <summary>The answers of <see cref="Effective"/> (tools/loaderctl.py status EFFECTIVE gives the same kinds).</summary>
    public const string None = "none", Mio = "mio", OtherLoader = "other", Unknown = "unknown", Sbg = "sbg";

    /// <summary>The builds of GoWR MIO this app knows (size, sha256 of winmm.dll). Only these are ever moved out of the game.</summary>
    static readonly (long Bytes, string Sha)[] MioBuilds =
    {
        (GameLocator.MioWinmmBytes, "bc721ba5b82d27b4421cb9f7129c39ad98c9e3fec7ba2553bd60bb138b0d8fd4"),
    };

    /// <summary>The winmm.dll beside GoWR.exe: none / other / mio / unknown. GoWR MIO = size and checksum; the checksum is read once per file.</summary>
    public static string WinmmKind(string gameRoot)
    {
        var f = new FileInfo(Path.Combine(gameRoot, "winmm.dll"));
        if (!f.Exists) return None;
        if (f.Length == OtherLoaderMarks.WinmmBytes) return OtherLoader;
        return IsMio(f) ? Mio : Unknown;
    }

    static (string Path, long Len, DateTime Time, bool Mio)? _winmm;

    static bool IsMio(FileInfo f)
    {
        if (!MioBuilds.Any(b => b.Bytes == f.Length)) return false;
        try
        {
            lock (Gate) if (_winmm is { } s && s.Path == f.FullName && s.Len == f.Length && s.Time == f.LastWriteTimeUtc) return s.Mio;
            var sha = Loader.Sha(File.ReadAllBytes(f.FullName));
            bool mio = MioBuilds.Any(b => b.Bytes == f.Length && b.Sha == sha);
#if SBG_DEV
            mio |= Environment.GetEnvironmentVariable("SBG_TEST_MIO_SHA") is { Length: 64 } test && test.Equals(sha, StringComparison.OrdinalIgnoreCase);   // tests: a stand-in file
#endif
            lock (Gate) _winmm = (f.FullName, f.Length, f.LastWriteTimeUtc, mio);
            return mio;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The loader that runs the scripts in this game folder: none / mio / other / unknown / sbg.</summary>
    public static string Effective(string gameRoot)
    {
        var kind = WinmmKind(gameRoot);
        if (kind != None) return kind;
        return IsOurs(Path.Combine(gameRoot, Dll)) && !IniMode(gameRoot).Equals("off", StringComparison.OrdinalIgnoreCase) ? Sbg : None;
    }

    /// <summary>True when our loader runs the scripts: it is the effective loader and there is no receipt of
    /// another loader (that receipt keeps its own rules, as in Loader.Problem).</summary>
    public static bool Runs(string gameRoot) => !Loader.OtherLoaderActive(gameRoot) && Effective(gameRoot) == Sbg;

    /// <summary>The player-facing name of a loader kind.</summary>
    public static string Name(string kind) => kind switch
    {
        Mio => "GoWR MIO", Sbg => ProductName, OtherLoader or Unknown => "another mod loader", _ => "none",
    };

    /// <summary>Why our loader cannot run the loader chain (replace_lua is 0 in mod\sbg_loader.ini); null = it can. The dumps
    /// may be off (the player ini's default, 2026-12-22): the app takes the originals from the player's own wads (DumpFill).</summary>
    public static string? ScriptsProblem(string gameRoot) =>
        ScriptOn(ReadIni(gameRoot), "replace_lua") ? null : @"In mod\sbg_loader.ini set replace_lua=1 under [scripts].";

    /// <summary>What the player does when an original can only come from a loader's dump (its wad is missing or changed):
    /// one step for the loader that is in this game.</summary>
    public static string DumpHow(string gameRoot)
    {
        if (Runs(gameRoot))
        {
            var text = ReadIni(gameRoot);
            return ScriptOn(text, "dump_lua") && ScriptOn(text, "dump_vs") ? "start the game once and load a save"
                : @"in mod\sbg_loader.ini set dump_lua=1 and dump_vs=1 under [scripts], then start the game once and load a save";
        }
        return "turn on the dump in your mod loader (the SBG loader or GoWR MIO), then start the game once and load a save";
    }

    /// <summary>[loader] mode as loaderctl.py ini_mode reads it ("" = no file or no key).</summary>
    public static string IniMode(string gameRoot)
    {
        string sec = "";
        foreach (var raw in ReadIni(gameRoot).Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) sec = line.Trim('[', ']').ToLowerInvariant();
            else if (sec == "loader" && line.IndexOf('=') is int eq and > -1 && line[..eq].Trim().Equals("mode", StringComparison.OrdinalIgnoreCase))
            {
                var v = line[(eq + 1)..];
                int semi = v.IndexOf(';');
                return (semi < 0 ? v : v[..semi]).Trim();
            }
        }
        return "";
    }

    /// <summary>A [scripts] switch as the DLL reads it (GetPrivateProfileInt, default 1): missing = on, a value whose
    /// leading number is 0 (or no number) = off.</summary>
    static bool ScriptOn(string ini, string key)
    {
        string sec = "";
        foreach (var raw in ini.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == ';') continue;
            if (line[0] == '[') { sec = line.Trim('[', ']').Trim().ToLowerInvariant(); continue; }
            int eq = line.IndexOf('=');
            if (sec != "scripts" || eq <= 0 || !line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            var v = line[(eq + 1)..].Trim();
            int n = 0;
            while (n < v.Length && char.IsAsciiDigit(v[n])) n++;
            return n > 0 && v[..n].TrimStart('0').Length > 0;
        }
        return true;
    }

    /// <summary>A [scripts] switch of mod\sbg_loader.ini in this game (the problem report).</summary>
    public static bool IniOn(string gameRoot, string key) => ScriptOn(ReadIni(gameRoot), key);

    static string ReadIni(string gameRoot)
    {
        try
        {
            var p = Path.Combine(gameRoot, Ini);
            return File.Exists(p) ? File.ReadAllText(p) : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    static readonly object Gate = new();
    static (string Path, long Len, DateTime Time, DllInfo Info)? _seen;

    /// <summary>A version.dll by its version info: ours (ProductName), our player build (FileDescription "... (player build)"), its version.</summary>
    public sealed record DllInfo(bool Ours, bool Player, Version Version);

    /// <summary>True when this file is our version.dll (version info ProductName "SBG loader").</summary>
    public static bool IsOurs(string dll) => Info(dll) is { Ours: true };

    /// <summary>The version info of a version.dll, read once per file (path + size + write time); null = no such file or not readable.</summary>
    public static DllInfo? Info(string dll)
    {
        try
        {
            var f = new FileInfo(dll);
            if (!f.Exists) return null;
            var (path, len, time) = (f.FullName, f.Length, f.LastWriteTimeUtc);
            lock (Gate)
                if (_seen is { } s && s.Path == path && s.Len == len && s.Time == time) return s.Info;
            var vi = FileVersionInfo.GetVersionInfo(path);
            bool ours = string.Equals(vi.ProductName?.Trim(), ProductName, StringComparison.Ordinal);
            var info = new DllInfo(ours, ours && vi.FileDescription?.Contains("(player build)", StringComparison.Ordinal) == true,
                                   new Version(vi.FileMajorPart, vi.FileMinorPart, vi.FileBuildPart));
            lock (Gate) _seen = (path, len, time, info);
            return info;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
