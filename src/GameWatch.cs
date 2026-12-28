using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace ModSwitcher2;

/// <summary>
/// Does the game run, and is the old Mod Switcher open? Asked as rarely as possible, because this is all the app does while
/// nobody uses it:
///  - the game runs: no question at all. One wait on its process wakes the app when it ends;
///  - it does not run: every 2 s in front, every 30 s behind, never minimised, and at once when the window comes back.
/// One question = one list of processes from Windows, compared in place (no Process objects), off the UI thread.
/// </summary>
public partial class MainWindow
{
    static readonly TimeSpan WatchFront = TimeSpan.FromSeconds(2), WatchBehind = TimeSpan.FromSeconds(30);
    bool _watchOn;                       // false until the start has ended, and in the hidden modes
    RegisteredWaitHandle? _gameWait;

    void StartWatch()
    {
        _watchOn = true;
        Activated += (_, _) => WatchPace(true);
        Deactivated += (_, _) => WatchPace(false);
        StateChanged += (_, _) => WatchPace(WindowState != WindowState.Minimized);
        WatchPace(false);
    }

    /// <summary>The timer's pace for the state the window is in; look = ask once now.</summary>
    void WatchPace(bool look)
    {
        if (!_watchOn) return;
        _watch.Stop();
        if (WindowState == WindowState.Minimized) return;
        if (look) _ = CheckGameAsync();
        if (_gameWait != null) return;   // its end wakes us
        _watch.Interval = IsActive ? WatchFront : WatchBehind;
        _watch.Start();
    }

    async Task CheckGameAsync()
    {
        if (_checking) return;
        _checking = true;
        try
        {
            var (pid, old) = await Task.Run(() => ProcessLook.Now());
            if (old != _oldSwitcherOpen) { _oldSwitcherOpen = old; UpdateBanner(); }
            if (pid != 0 && _gameRunning != true && _settings.GamePath is { Length: > 0 } game) _ = Task.Run(() => LoaderProof.Seen(game, pid));
            SetGameRunning(pid != 0);
            if (pid != 0 && _gameWait == null) WaitForGameEnd(pid);
        }
        catch (Exception) { /* a process query can fail during shutdown; the next look tries again */ }
        finally { _checking = false; }
    }

    void SetGameRunning(bool running)
    {
        if (running == _gameRunning) return;
        _gameRunning = running;
        Motion.GameRuns = running;
        RestartWatch(running);
        UpdateChips();
        UpdateBanner();
        _startFile.Clear();
        UpdatePendingUi();   // the Apply bar: "close the game first" lines, the result line's words and its Play
    }

    void WaitForGameEnd(uint pid)
    {
        if (ProcessLook.Open(pid) is not { } wait) return;   // not allowed to wait (another user's process): the timer goes on
        _gameWait = ThreadPool.RegisterWaitForSingleObject(wait, (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _gameWait?.Unregister(null);
            _gameWait = null;
            wait.Dispose();
            SetGameRunning(false);       // also while minimised, where WatchPace does not look: else a game that is started again meanwhile counts as the old one
            WatchPace(true);
        }), null, Timeout.Infinite, true);
        _watch.Stop();
    }
}

/// <summary>One look at the running programs through the light Windows calls.</summary>
static class ProcessLook
{
    const int NameAt = 44, Size = 568;      // PROCESSENTRY32W on 64 bit: dwSize at 0, the process id at 8, the exe name at 44
    [ThreadStatic] static IntPtr _buf;

    /// <summary>The process id of GoWR.exe (0 = it does not run), and whether the old PowerShell Switcher's window is open.</summary>
    public static (uint Game, bool OldSwitcher) Now()
    {
        uint game = 0;
        HashSet<uint>? shells = null;
        IntPtr snap = CreateToolhelp32Snapshot(2, 0);
        if (snap == new IntPtr(-1)) throw new InvalidOperationException("no process list");
        if (_buf == IntPtr.Zero) _buf = Marshal.AllocHGlobal(Size);
        try
        {
            Marshal.WriteInt32(_buf, Size);
            for (bool ok = Process32FirstW(snap, _buf); ok; ok = Process32NextW(snap, _buf))
            {
                if (Is(GameLocator.ExeName)) game = (uint)Marshal.ReadInt32(_buf, 8);
                else if (Is("powershell.exe")) (shells ??= new()).Add((uint)Marshal.ReadInt32(_buf, 8));
            }
        }
        finally { CloseHandle(snap); }
        return (game, shells != null && HasOldWindow(shells));
    }

    /// <summary>Is the old PowerShell Switcher's window open? A question that fails = no.</summary>
    public static bool OldSwitcherOpen()
    {
        try { return Now().OldSwitcher; }
        catch (InvalidOperationException) { return false; }
    }

    static bool Is(string name)
    {
        for (int i = 0; i < name.Length; i++)
            if (char.ToLowerInvariant((char)Marshal.ReadInt16(_buf, NameAt + i * 2)) != char.ToLowerInvariant(name[i])) return false;
        return Marshal.ReadInt16(_buf, NameAt + name.Length * 2) == 0;
    }

    static bool HasOldWindow(HashSet<uint> shells)
    {
        bool found = false;
        var sb = new StringBuilder(64);
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out uint pid);
            if (!shells.Contains(pid)) return true;
            sb.Clear();
            GetWindowTextW(h, sb, sb.Capacity);
            return !(found = sb.ToString().StartsWith("GoWR Mod Switcher", StringComparison.Ordinal));
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>A handle that is only good for waiting on the end of the process.</summary>
    public static WaitHandle? Open(uint pid)
    {
        var h = OpenProcess(0x00100000 /* SYNCHRONIZE */, false, pid);
        return h == IntPtr.Zero ? null : new ProcessEnd(h);
    }

    sealed class ProcessEnd : WaitHandle
    {
        public ProcessEnd(IntPtr h) => SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(h, true);
    }

    delegate bool WindowProc(IntPtr h, IntPtr p);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll")] static extern bool Process32FirstW(IntPtr snap, IntPtr entry);
    [DllImport("kernel32.dll")] static extern bool Process32NextW(IntPtr snap, IntPtr entry);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowProc f, IntPtr p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int max);
}
