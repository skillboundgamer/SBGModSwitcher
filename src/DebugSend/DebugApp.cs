using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ModSwitcher2;

/// <summary>
/// The debug build (csproj SbgDebugSend=true, SBG_DEBUGSEND): the public app plus the better problem report, for the
/// few players who report bugs often. Everything under DebugSend\ is compiled only with that flag; the main and Nexus
/// builds hold none of it. It never installs an update (an update would put the main release in its place).
/// </summary>
public static class DebugBuild
{
    /// <summary>Added to the public version; the debug build takes no version number of its own.</summary>
    public const string Label = "debug 1";
    public static string Version => MainWindow.AppVersionText() + " " + Label;
}

public partial class MainWindow
{
    /// <summary>"debug build" in the title, the label beside the version.</summary>
    void DebugChrome()
    {
        Title += " (debug build)";
        VersionValue.Text += " " + DebugBuild.Label;
    }

    ReportView? _reportView;

    /// <summary>All report buttons and the search entry open this window. Always true: the caller stops there.</summary>
    bool OpenDebugReport()
    {
        try { ShowReport(); }
        catch (Exception ex) { ShowToast("Could not make the report: " + ex.Message, "Bad"); Log("Could not make the report: " + ex.Message, "Bad"); }
        return true;
    }

    ReportView ShowReport()
    {
        if (_reportView != null) return _reportView;
        // a snapshot of what the window shows: plain fields only, no file work on the click
        var input = new ReportV3.Input(DebugBuild.Version, _activity.ToString(), _settings.GamePath, null,
                                       Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName,
                                       Environment.MachineName, _settings)
        {
            EditionLine = _edition != null && !_packMode ? $"{_edition.Title} {_edition.Version}" : null,
            ModState = ReportState(),
        };
        var view = new ReportView(() => ReportV3.Build(input with { DataRoot = DataRoot.Find() }), CopyReport, CloseReport);
        System.Windows.Controls.Grid.SetColumnSpan(view, 2);
        System.Windows.Controls.Panel.SetZIndex(view, 39);   // over the rail, under the toast and the questions
        // the app behind stays as it is (disabling it re-drew every control: 40-60 ms); the dark layer takes the
        // clicks and ReportView keeps the keys
        ((System.Windows.Controls.Grid)Content).Children.Add(view);
        return _reportView = view;
    }

    void CloseReport()
    {
        if (_reportView == null) return;
        ((System.Windows.Controls.Grid)Content).Children.Remove(_reportView);
        _reportView = null;
    }

    void CopyReport(string text)
    {
        Clipboard.SetText(text);
        ShowToast(ReportText.Hint, "Acc");
        Log(ReportText.Hint);
        try { Process.Start(new ProcessStartInfo(Edition.SafeUrl(ReportText.DiscordInvite)) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Log("Copied, but Discord could not be opened: " + ex.Message, "Warn"); }
    }

    /// <summary>The mod lines the old "Copy bug report" had: presets as the cards show them, loader, VOTG, tweaks, loadout.</summary>
    List<string> ReportState()
    {
        var o = new List<string>();
        if (_catalog != null)
            foreach (var g in _catalog.Groups)
            {
                var idx = _active.TryGetValue(g.Id, out var a) ? a : int.MinValue;
                var now = idx == int.MinValue ? "not checked" : idx < 0 ? "custom" : g.Presets[idx].Label;
                o.Add($"  {g.Name}: {now}" + (_pending.TryGetValue(g.Id, out var p) ? $"  (edit not applied: {g.Presets[p].Label})" : ""));
            }
        o.Add("Game running: " + (_gameRunning == true ? "yes" : "no"));
        o.Add("Script loader: " + (_ldr == null ? "-" : _ldr.Present ? (_ldr.Mine ? "in (ours)" : "in (not ours)") : "off")
              + (_ldr?.Problem is { } lp ? " (cannot run: " + lp + ")" : "")
              + (_loaderWait.Count > 0 ? "  |  waiting for it: " + string.Join(", ", WaitingNames()) : ""));
        o.Add("VOTG: " + (_votgLine ?? "not found"));
        if (_edition == null)
            o.Add($"Tweaks: FOV {(_fovSaved.On ? _fovSaved.Deg + "°" : "game default")}, bar names \"{_namesSaved ?? "-"}\", messages {(_msgsSaved == true ? "on" : "off")}");
        if (_loList != null)
            o.Add($"Loadout: {(_loSaved.Exists ? (_loSaved.On ? "on" : "off") + $", rev {_loSaved.Rev}, {_loSaved.Glyphs.Count} glyphs" : "none")}"
                  + (_loCode != null ? $", plug-in app v{_loCode.App} / game v{_loCode.Game ?? "-"}" : "")
                  + $", loader {(_loProblem != null ? "blocked: " + _loProblem : "ok")}");
        return o;
    }

    /// <summary>--perf with PERF_ONLY=report: times the report window (open, report in the preview, typing a note),
    /// checks that the preview equals the report, saves a picture beside OUT.txt. Does not copy, writes nothing else.</summary>
    async Task<bool> DebugReportPerfAsync()
    {
        if (Environment.GetEnvironmentVariable("PERF_ONLY") != "report") return false;
        try
        {
            await Task.Delay(3000);   // the start-up checks (mods, VOTG, loader) finish first
            await Idle();
            for (int round = 1; round <= 3; round++)
            {
                var sw = Stopwatch.StartNew();
                var view = ShowReport();
                double made = sw.Elapsed.TotalMilliseconds;
                UpdateLayout();
                double open = sw.Elapsed.TotalMilliseconds;
                await view.Ready;
                double ready = sw.Elapsed.TotalMilliseconds;
                await Idle();
                if (view.Report == null) { _perf.Add("ERROR " + view.Preview.Text); break; }
                _perf.Add($"report window #{round}: open (UI thread) {open:0.0} ms (built {made:0.0}) | text into preview (UI thread) {view.ShowTextMs:0.0} ms"
                          + $" | ready after {ready:0} ms | {view.Preview.Text.Length:N0} chars, hashed {view.Report.HashedFiles} files {view.Report.HashedBytes >> 20} MB");
                const string typed = "The game closed when I opened the map.\nSecond line for JANES-RIG.";
                await PerfCase("type one letter in the note", 20, k => () => view.Note.Text = typed + new string('a', k + 1));
                _perf.Add("  preview equals the report after typing: " + (view.Preview.Text == view.Report.Text(view.Note.Text) ? "OK" : "FAIL"));
                view.Preview.ScrollToHome();
                await Idle();
                if (round == 1) Picture((FrameworkElement)Content, PerfOut + ".report.png");
                await PerfCase("close the report window", 1, _ => CloseReport);
            }
        }
        catch (Exception ex) { _perf.Add("ERROR " + ex); }
        File.WriteAllLines(PerfOut!, _perf);
        Application.Current.Shutdown(0);
        return true;
    }

    void Picture(FrameworkElement e, string path)
    {
        double w = e.ActualWidth, h = e.ActualHeight;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brush("Bg"), null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(e) { Stretch = Stretch.None }, null, new Rect(0, 0, w, h));
        }
        var bmp = new RenderTargetBitmap((int)w, (int)h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(path);
        enc.Save(f);
    }
}

/// <summary>Headless modes of the debug build (tests):
///   --report-v3 [--game D] [--data D] [--appdata D] [--user D] [--name N] [--pc N] [--note FILE] [--code C]
///               [--trigger manual|crash] [--exit-code N] [--cap N] [--hash-limit BYTES]
///   --scrub-v3 FILE [--game D] [--user D] [--name N] [--pc N]</summary>
public static class DebugCli
{
    public static int? Run(string[] a, TextWriter console)
    {
        if (a[0] != "--report-v3" && a[0] != "--scrub-v3") return null;
        string? Opt(string name) { int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }
        using var o = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
        var user = Opt("--user") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var name = Opt("--name") ?? Environment.UserName;
        var pc = Opt("--pc") ?? Environment.MachineName;
        if (a[0] == "--scrub-v3")
        {
            var text = File.ReadAllText(a.Length > 1 ? a[1] : throw new ArgumentException("--scrub-v3 FILE"));
            o.Write(new ReportScrub(Opt("--game"), user, name, pc).Apply(text));
            return 0;
        }
        var settings = AppSettings.Load();
        long Number(string option, long other) => Opt(option) is { } v ? long.Parse(v, CultureInfo.InvariantCulture) : other;
        var sw = Stopwatch.StartNew();
        var report = ReportV3.Build(new ReportV3.Input(DebugBuild.Version, "", Opt("--game") ?? settings.GamePath,
                                    Opt("--data") ?? DataRoot.Find(), user, name, pc, settings)
        {
            Code = Opt("--code"), Trigger = Opt("--trigger") ?? "manual",
            ExitCode = Opt("--exit-code") is { } x ? (uint)long.Parse(x, CultureInfo.InvariantCulture) : null,
            Cap = (int)Number("--cap", ReportV3.Cap), HashLimit = Number("--hash-limit", ReportFacts.HashLimit),
        });
        var all = report.Text(Opt("--note") is { } nf ? File.ReadAllText(nf) : null);
        var ms = sw.ElapsedMilliseconds;
        o.Write(all);
        Console.Error.WriteLine($"report-v3: {all.Length} chars, {Encoding.UTF8.GetByteCount(all)} bytes, built in {ms} ms, "
                                + $"hashed {report.HashedFiles} files {report.HashedBytes >> 20} MB");
        return 0;
    }
}
