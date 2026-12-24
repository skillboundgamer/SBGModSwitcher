#if SBG_DEV
using System.IO;

namespace ModSwitcher2;

public partial class App
{
    /// <summary>--ui-shots OUT APPDATA GAME: pictures of the pages of the window (dev build only). OUT is a folder.
    /// GAME must be a sandbox game folder (sbg_sandbox.txt), else exit code 2 (StartDevRun, PlayerCheck.cs).</summary>
    void StartUiShots(string outDir, string appData, string game) =>
        StartDevRun("--ui-shots", outDir, appData, game, w => w.RunUiShotsAsync(outDir));
}

public partial class MainWindow
{
    /// <summary>STUB. Returns the process exit code. It takes no picture, so it says VOID and ends with code 3.</summary>
    internal Task<int> RunUiShotsAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "void.txt"), "VOID\t--ui-shots is not built yet: no picture was taken\n");
        return Task.FromResult(3);
    }
}
#endif
