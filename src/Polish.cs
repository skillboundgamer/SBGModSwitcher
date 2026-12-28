using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace ModSwitcher2;

/// <summary>
/// Phase 7, warnings polish: rule warnings on the cards and in the Apply list, "close the game first" marks, the
/// old-Switcher banner, and the bug report for Settings -> About.
/// </summary>
public partial class MainWindow
{
    bool _oldSwitcherOpen;

    // ---------- rule warnings ----------

    Dictionary<string, List<string>> CurrentWarnings()
    {
        if (_catalog == null) return new();
        bool namesUsed = _extra.ContainsKey("names") ? _namesNow.Length > 0 : (_namesSaved ?? "").Length > 0;
        bool msgsOn = _extra.ContainsKey("msgs") ? _msgsNow : _msgsSaved == true;
        var st = new RuleState
        {
            Active = new Dictionary<string, int>(_active), Pending = new Dictionary<string, int>(_pending),
            Extras = _extra.Keys.ToList(), NamesUsed = namesUsed, MsgsOn = msgsOn, ProbeUnavailable = ProbeOnMissing(),
        };
        return Rules.Check(_catalog.Rules, st, _catalog.Groups);
    }

    /// <summary>The amber line under a card's presets: what the edit will cause (never a block).</summary>
    void ShowRuleWarnings(Dictionary<string, List<string>> w)
    {
        foreach (var c in _cards.Values)
        {
            bool has = w.TryGetValue(c.Group.Id, out var list);
            if (!has && !_pending.ContainsKey(c.Group.Id) && _lostTo.TryGetValue(c.Group.Id, out var others))
            {
                has = true;
                list = new List<string> { $"{others} now uses some of the same game files, so this mod is only half in. Turn it off, or apply it again" };
            }
            c.WarnLine.Text = has ? "⚠ " + string.Join("\n⚠ ", list!) : "";
            c.WarnLine.Visibility = Show(has);
        }
    }

    const string CloseFirst = "Close the game first";
    /// <summary>"does this preset write a start-time file" reads game files: asked once per preset while the game runs
    /// (emptied when the game starts or stops and after an Apply).</summary>
    readonly Dictionary<ModPreset, bool> _startFile = new();

    /// <summary>Marks for one Apply-list row: rule warnings, and "close the game first" when it writes a start-time file.</summary>
    List<string> RowMarks(Dictionary<string, List<string>> warnings, string key, ModPreset? preset, string reload, string? root = null)
    {
        var marks = warnings.TryGetValue(key, out var l) ? new List<string>(l) : new List<string>();
        if (_gameRunning == true)
        {
            bool startFile = false;
            if (preset != null && (root ?? _dataRoot) != null && GameLocator.IsGameDir(_settings.GamePath))
            {
                if (!_startFile.TryGetValue(preset, out startFile))
                {
                    try { startFile = new ModApplier(_settings.GamePath!, (root ?? _dataRoot)!, ModApplier.DefaultRecycle, Matcher(root)).NeedsClosedGame(preset); }
                    catch (Exception) { startFile = reload == "full"; }
                    _startFile[preset] = startFile;
                }
            }
            else startFile = key.StartsWith("slot:");
            if (startFile) marks.Add(CloseFirst + ": this writes a file the game reads at start (Apply would refuse it)");
        }
        return marks;
    }

    // ---------- bug report ----------

    // Settings' and Home's buttons and the search: the same report as Help's (HelpView.cs), read before it is copied
    void CopyBugReport_Click(object sender, RoutedEventArgs e) => OpenReport();

    // ---------- one app at a time ----------

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);

    /// <summary>Called by App when a second copy starts: bring the first window to the front. Both builds share the
    /// mutex, so the first copy may be the other exe (public SBGModSwitcher, dev SBGSwitcherDev).</summary>
    public static void FocusOtherInstance()
    {
        using var me = Process.GetCurrentProcess();
        foreach (var p in Process.GetProcessesByName("SBGModSwitcher").Concat(Process.GetProcessesByName("SBGSwitcherDev")))
            using (p)
                if (p.Id != me.Id && p.MainWindowHandle != IntPtr.Zero)
                {
                    ShowWindow(p.MainWindowHandle, 9); // SW_RESTORE
                    SetForegroundWindow(p.MainWindowHandle);
                    return;
                }
    }
}
