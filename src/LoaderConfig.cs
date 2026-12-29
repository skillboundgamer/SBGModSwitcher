using System.IO;
using System.Text;

namespace ModSwitcher2;

/// <summary>
/// mod\sbg_loader.ini belongs to the app. The new text of the app is merged with three sides: the defaults the app wrote last (kept in the
/// app data folder; else those of 2.0.13, the one ini a public app shipped before), the file in the game, the app's new text:
///  - a value that is as the app wrote it takes the new default; any other value is the player's own and stays;
///  - a new key is added; a section or key the app does not know stays.
/// The first file found is saved once in the app data folder. A section [app] with ini=2 marks the version (the loader does not read it).
/// Values are compared, not bytes: a file with the right values is never written again. Call it off the UI thread, game closed.
/// </summary>
public static class LoaderConfig
{
    public const string IniVersion = "2";

    /// <summary>The values of the ini in 2.0.13 (and of every ini copied from it by hand).</summary>
    static readonly Dictionary<string, string> Shipped2013 = new(StringComparer.OrdinalIgnoreCase)
    {
        ["loader.mode"] = "auto",
        ["scripts.replace_lua"] = "1", ["scripts.replace_vs"] = "1", ["scripts.dump_lua"] = "0", ["scripts.dump_vs"] = "0", ["scripts.print"] = "1",
        ["lua_memory.enabled"] = "1", ["lua_memory.max_mb"] = "512", ["lua_memory.gc_help"] = "1",
        ["voice.enabled"] = "1", ["voice.key_next"] = "F6", ["voice.key_again"] = "F7", ["voice.key_all"] = "F8", ["voice.radius"] = "60",
        ["voice.solo"] = "1", ["voice.story"] = "0",
    };

    static string Dir => Path.Combine(AppSettings.Dir, "loader");
    static string LastPath(string game) => Path.Combine(Dir, $"sbg_loader-{LoaderSwitch.Key(game)}.last.ini");
    static string FirstPath(string game) => Path.Combine(Dir, $"sbg_loader-{LoaderSwitch.Key(game)}.first.ini");

    /// <summary>The app's own text: the ini in its loader folder with the version section at the end. Null = the folder has none.</summary>
    static string? AppText()
    {
        if (!File.Exists(LoaderInstall.SrcIni)) return null;
        var t = Read(LoaderInstall.SrcIni);
        var nl = t.Contains("\r\n") ? "\r\n" : "\n";
        return t.TrimEnd('\r', '\n') + nl + nl + "[app]" + nl + $"; Written by {Brand.Name}: your own values above stay when it brings newer settings." + nl + "ini=" + IniVersion + nl;
    }

    /// <summary>What <see cref="Write"/> would put into the game; null = nothing to do.</summary>
    /// <param name="fix">also switch the loader and its scripts on (Fix it)</param>
    static (string Text, List<string> Did)? Plan(string game, bool fix)
    {
        if (AppText() is not { } app) return null;
        var path = Path.Combine(game, SbgLoader.Ini);
        var did = new List<string>();
        if (!File.Exists(path)) return (app, new() { "the settings file is back" });
        var cur = Read(path);
        var text = Merge(cur, app, File.Exists(LastPath(game)) ? Values(Read(LastPath(game))) : Shipped2013, LoaderParts.OwnedKeys(game));
        if (Same(Values(text), Values(cur))) text = cur; else did.Add("brought up to date, your own values stay");
        if (fix)
        {
            if (SbgLoader.IniMode(game).Equals("off", StringComparison.OrdinalIgnoreCase)) { text = Set(text, "loader", "mode", "auto"); did.Add("the loader is on (mode=auto)"); }
            foreach (var k in new[] { "replace_lua", "replace_vs" })
                if (!SbgLoader.IniOn(game, k)) { text = Set(text, "scripts", k, "1"); did.Add($"{k}=1"); }
        }
        return did.Count == 0 ? null : (text, did);
    }

    /// <summary>Brings the ini up to date, and with <paramref name="fix"/> switches it on. Returns its one log line; null = nothing to do.
    /// Throws when it cannot be written; the file is then as before.</summary>
    public static string? Write(string game, bool fix)
    {
        if (Plan(game, fix) is not { } p)
        {
            if (File.Exists(Path.Combine(game, SbgLoader.Ini))) SaveLast(game);
            return null;
        }
        var path = Path.Combine(game, SbgLoader.Ini);
        Directory.CreateDirectory(Dir);
        if (File.Exists(path) && !File.Exists(FirstPath(game)) && !File.Exists(LastPath(game))) File.Copy(path, FirstPath(game));
        Wrote.MakeDir(game, Path.GetDirectoryName(path)!);
        LoaderInstall.Put(path, Bytes(p.Text), true);
        SaveLast(game);
        return $"{SbgLoader.Ini}: {string.Join(", ", p.Did)}";
    }

    /// <summary>An Apply also brings an old ini up to date. It never stops the mod: one line says why it has to wait.</summary>
    public static string? AtApply(string game, bool gameRunning)
    {
        try
        {
            if (SbgLoader.Info(Path.Combine(game, SbgLoader.Dll)) is not { Ours: true, Player: true } || !SbgLoader.Runs(game)) return null;
            if (!File.Exists(Path.Combine(game, SbgLoader.Ini)) || Plan(game, false) == null) return null;
            if (gameRunning) return $"{SbgLoader.Ini}: newer settings wait until the game is closed, the next Apply does it";
            return Write(game, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"{SbgLoader.Ini}: could not be brought up to date now, the next Apply tries again ({ex.GetType().Name})";
        }
    }

    /// <summary>The file that was there before the app wrote its first one; null = none.</summary>
    internal static string? First(string game) => File.Exists(FirstPath(game)) ? FirstPath(game) : null;

    internal static bool WroteIt(string game) => File.Exists(LastPath(game));

    /// <summary>The file in the game has values of the player's own (not only ours).</summary>
    internal static bool IsOwn(string game)
    {
        var now = Values(Read(Path.Combine(game, SbgLoader.Ini)));
        foreach (var k in LoaderParts.OwnedKeys(game)) now.Remove(k);
        var ours = new[] { AppText() is { } app ? Values(app) : new(), File.Exists(LastPath(game)) ? Values(Read(LastPath(game))) : new(), Shipped2013 };
        return now.Any(kv => !ours.Any(o => o.TryGetValue(kv.Key, out var v) && v == kv.Value));
    }

    /// <summary>The full reset is done: the next loader starts with a fresh file. The first copy stays under another name.</summary>
    internal static void Forget(string game)
    {
        if (File.Exists(LastPath(game))) File.Delete(LastPath(game));
        if (File.Exists(FirstPath(game))) File.Move(FirstPath(game), FirstPath(game) + ".old", overwrite: true);
    }

    static void SaveLast(string game)
    {
        if (AppText() is not { } app) return;
        Directory.CreateDirectory(Dir);
        if (!File.Exists(LastPath(game)) || Read(LastPath(game)) != app) File.WriteAllBytes(LastPath(game), Bytes(app));
    }

    // ---------- the text of an ini: Windows reads the first section and the first key of a name ----------

    static string Read(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        f.CopyTo(ms);
        return Encoding.Latin1.GetString(ms.ToArray());   // Latin1 keeps every byte
    }
    static byte[] Bytes(string text) => Encoding.Latin1.GetBytes(text);

    /// <summary>Every line with its section ("" before the first) and key (null = a comment, an empty line or the section itself).
    /// Live = Windows reads this line.</summary>
    static IEnumerable<(string Raw, string Section, string? Key, string Value, bool Live)> Lines(string text)
    {
        var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string sec = ""; bool live = true;
        foreach (var raw in text.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            var t = raw.Trim();
            if (t.StartsWith("\u00ef\u00bb\u00bf")) t = t[3..];   // a byte order mark, read as Latin1
            if (t.StartsWith('[')) { sec = t.Trim('[', ']').Trim(); live = sections.Add(sec); yield return (raw, sec, null, "", live); continue; }
            int eq = t.IndexOf('=');
            if (t.Length == 0 || t[0] == ';' || eq <= 0) { yield return (raw, sec, null, "", live); continue; }
            var key = t[..eq].Trim();
            yield return (raw, sec, key, Plain(t[(eq + 1)..]), live && keys.Add(sec + "." + key));
        }
    }

    static string Plain(string v) { int c = v.IndexOf(';'); return (c < 0 ? v : v[..c]).Trim(); }

    internal static Dictionary<string, string> Values(string text)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in Lines(text)) if (l is { Live: true, Key: not null }) d[l.Section + "." + l.Key] = l.Value;
        return d;
    }

    static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

    static string Merge(string cur, string app, Dictionary<string, string> last, HashSet<string> keep)
    {
        var have = Values(cur);
        var ours = Values(app);
        var nl = app.Contains("\r\n") ? "\r\n" : "\n";
        var known = Lines(app).Where(l => l.Key == null && l.Raw.TrimStart().StartsWith('[')).Select(l => l.Section).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // the player's own lines for a section of ours: right under its head
        var extra = Lines(cur).Where(l => l is { Live: true, Key: not null } && known.Contains(l.Section) && !ours.ContainsKey(l.Section + "." + l.Key))
                              .GroupBy(l => l.Section, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(l => l.Raw).ToList(), StringComparer.OrdinalIgnoreCase);
        var o = new List<string>();
        foreach (var l in Lines(app))
        {
            if (l.Key != null && l.Live && !l.Section.Equals("app", StringComparison.OrdinalIgnoreCase) && have.TryGetValue(l.Section + "." + l.Key, out var mine)
                && mine != l.Value && (keep.Contains(l.Section + "." + l.Key) || !last.TryGetValue(l.Section + "." + l.Key, out var was) || was != mine))
                o.Add(l.Key + "=" + mine);
            else o.Add(l.Raw);
            if (l.Key == null && l.Live && l.Raw.TrimStart().StartsWith('[') && extra.TryGetValue(l.Section, out var add)) o.AddRange(add);
        }
        // whole sections the app does not know, as they are
        while (o.Count > 0 && o[^1].Length == 0) o.RemoveAt(o.Count - 1);
        var foreign = Lines(cur).Where(l => l.Section.Length > 0 && !known.Contains(l.Section)).Select(l => l.Raw).ToList();
        while (foreign.Count > 0 && foreign[^1].Length == 0) foreign.RemoveAt(foreign.Count - 1);
        if (foreign.Count > 0) { o.Add(""); o.AddRange(foreign); }
        return string.Join(nl, o) + nl;
    }

    /// <summary>One value in place; every other byte stays. value null = the line goes out again. A missing key is added under its section,
    /// a missing section at the end.</summary>
    internal static string Set(string text, string section, string key, string? value)
    {
        var rows = text.Split('\n').ToList();   // a line keeps its own '\r'
        int i = -1, head = -1;
        foreach (var l in Lines(text))
        {
            i++;
            if (!l.Live || !l.Section.Equals(section, StringComparison.OrdinalIgnoreCase)) continue;
            if (l.Key == null) { if (head < 0) head = i; continue; }
            if (!l.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            if (value == null) { rows.RemoveAt(i); return string.Join("\n", rows); }
            int eq = rows[i].IndexOf('='), at = eq + 1;
            while (at < rows[i].Length && rows[i][at] is ' ' or '\t') at++;
            rows[i] = rows[i][..at] + value + rows[i][(at + l.Value.Length)..];
            return string.Join("\n", rows);
        }
        if (value == null) return text;
        var cr = text.Contains("\r\n") ? "\r" : "";
        if (head >= 0) { rows.Insert(head + 1, key + "=" + value + cr); return string.Join("\n", rows); }
        var nl = cr + "\n";
        return text + (text.Length == 0 || text.EndsWith('\n') ? "" : nl) + nl + "[" + section + "]" + nl + key + "=" + value + nl;
    }

    /// <summary>One value of the ini in this game (null = not there).</summary>
    internal static string? Get(string game, string id)
    {
        var p = Path.Combine(game, SbgLoader.Ini);
        return File.Exists(p) && Values(Read(p)).TryGetValue(id, out var v) ? v : null;
    }

    /// <summary>Several values at once, in place (LoaderParts.cs).</summary>
    internal static void SetMany(string game, IEnumerable<(string Section, string Key, string? Value)> values)
    {
        var p = Path.Combine(game, SbgLoader.Ini);
        var was = Read(p);
        var text = values.Aggregate(was, (t, v) => Set(t, v.Section, v.Key, v.Value));
        if (text != was) LoaderInstall.Put(p, Bytes(text), true);
    }
}
