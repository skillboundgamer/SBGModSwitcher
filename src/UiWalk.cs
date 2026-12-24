#if SBG_DEV
using System.IO;

namespace ModSwitcher2;

public partial class App
{
    /// <summary>--ui-walk OUT APPDATA GAME: the click-everything walk of the window (dev build only). OUT is the report file.
    /// GAME must be a sandbox game folder (sbg_sandbox.txt), else exit code 2 (StartDevRun, PlayerCheck.cs).</summary>
    void StartUiWalk(string outPath, string appData, string game) =>
        StartDevRun("--ui-walk", outPath, appData, game, w => w.RunUiWalkAsync(outPath));
}

public partial class MainWindow
{
    /// <summary>STUB. Returns the process exit code. It checks nothing, so it says VOID and ends with code 3.</summary>
    internal Task<int> RunUiWalkAsync(string outPath)
    {
        File.WriteAllText(outPath, "VOID\t--ui-walk is not built yet: nothing was checked\n");
        return Task.FromResult(3);
    }
}
#endif
