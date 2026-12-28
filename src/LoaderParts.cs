using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModSwitcher2;

/// <summary>pack.json "needsLoader": the lowest version of our loader and the parts of it a pack needs, by name (never raw settings).</summary>
public sealed class LoaderNeed
{
    public string Version { get; set; } = "";
    public List<string> Parts { get; set; } = new();
}

/// <summary>One entry of pack.json "plugins": a script file the pack puts into mod\ and our live.lua has to start.</summary>
public sealed class PackPlugin
{
    public string File { get; set; } = "";
}

/// <summary>
/// What the mods that are on want from the loader: parts (settings of mod\sbg_loader.ini) and script files (mod\sbg_plugins.lua, read by
/// live.lua "public 5"). The app keeps who wants what, and the value that stood in the ini before the first one; the last mod that goes off
/// gives it back. Two mods that want one setting differently cannot be on together: the new one turns the other off (Apply.cs).
/// Off the UI thread.
/// </summary>
public static class LoaderParts
{
    /// <param name="Words">for the player, "Mod loader: exact turns on"</param>
    /// <param name="Since">the first loader version that has it</param>
    /// <param name="Proof">the line of a game start that shows it runs (LoaderProof.cs)</param>
    public sealed record Part(string Name, string Words, (string Section, string Key, string Value)[] Keys, Version Since, string Proof);

    static readonly Part[] Table =
    {
        new("attack", "exact turns", new[] { ("attack_state", "enabled", "1") }, new(0, 9, 24), "attack: on ("),
        new("voice", "creature voices", new[] { ("voice", "enabled", "1") }, new(0, 9, 9), "voice: on ("),
    };

    public const string PluginsFile = @"mod\sbg_plugins.lua";
    static readonly Regex PluginRx = new(@"^sbg_[A-Za-z0-9_]+\.lua\z");

    public static Part? Find(string name)
    {
#if SBG_DEV
        // tests: "test-near=voice.radius:20;test-far=voice.radius:100"
        foreach (var t in (Environment.GetEnvironmentVariable("SBG_TEST_PARTS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            if (Regex.Match(t, @"^(.+?)=(.+?)\.(.+?):(.+)$") is { Success: true } m && m.Groups[1].Value == name)
                return new(name, name, new[] { (m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value) }, new(0, 9), "");
#endif
        return Table.FirstOrDefault(p => p.Name == name);
    }

    /// <summary>The gate of a pack's two fields (PackManifest.cs).</summary>
    public static void CheckPack(Edition info)
    {
        var have = Version.Parse(LoaderInstall.PlayerVersion);
        if (info.NeedsLoader is { } n)
        {
            bool newer = false;
            if (n.Version.Length > 0)
            {
                if (!Version.TryParse(n.Version, out var need)) throw new PackError("pack.json: \"needsLoader\" has a version that is not one.");
                newer = need > have;
            }
            if (newer || n.Parts.Any(p => Find(p) is not { } part || part.Since > have)) throw new PackError($"This mod needs a newer {Brand.Name}: get the new version first.");
        }
        foreach (var p in info.Plugins)
            if (!PluginRx.IsMatch(p.File)) throw new PackError($"pack.json: \"plugins\" may name only files like sbg_name.lua, not {p.File}");
    }

    // ---------- who wants what ----------

    sealed class Want
    {
        public string Pack { get; set; } = "";
        public string Group { get; set; } = "";
        public string Name { get; set; } = "";
        public bool NeedsOurs { get; set; }
        public List<string> Parts { get; set; } = new();
        public List<string> Plugins { get; set; } = new();
    }

    sealed class Book
    {
        public List<Want> Wants { get; set; } = new();
        /// <summary>"section.key" -> the value before the first mod wanted it (null = it was not there).</summary>
        public Dictionary<string, string?> Before { get; set; } = new();
    }

    static string BookPath(string game) => Path.Combine(AppSettings.Dir, "loader", $"parts-{LoaderSwitch.Key(game)}.json");

    /// <param name="forWrite">the caller saves the book again: a book that cannot be read must stop it, not count as
    /// empty (the other mods' script files and the player's own settings would be forgotten)</param>
    static Book Load(string game, bool forWrite = false)
    {
        Book b = new();
        try { if (File.Exists(BookPath(game))) b = JsonSerializer.Deserialize<Book>(File.ReadAllText(BookPath(game))) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            if (forWrite) throw new IOException("Can't read which mods use the mod loader right now, so this mod was not turned on. Close other programs and try again.", ex);
        }
        b.Wants.RemoveAll(w => !File.Exists(Path.Combine(Packs.Dir, w.Pack, PackManifest.FileName)));   // its pack is gone
        return b;
    }

    static void Save(string game, Book b)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(BookPath(game))!);
        var tmp = BookPath(game) + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(b, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, BookPath(game), overwrite: true);
    }

    static IEnumerable<(string Id, string Section, string Key, string Value)> Keys(IEnumerable<string> parts) =>
        parts.Select(Find).Where(p => p != null).SelectMany(p => p!.Keys).Select(k => (k.Section + "." + k.Key, k.Section, k.Key, k.Value));

    /// <summary>The mods that are on and stop without our loader, by name. A mod whose files the player took out by hand is off.</summary>
    public static List<string> Users(string game) => Load(game).Wants.Where(w => w.NeedsOurs && !IsOff(game, w)).Select(w => w.Name).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();

    static bool IsOff(string game, Want w)
    {
        try
        {
            var root = Path.Combine(Packs.Dir, w.Pack);
            return PackClash.GroupsOf(root, w.Pack).FirstOrDefault(g => g.Id == w.Group) is { } g && new ModMatcher(game, root).Check(g, true) == g.Vanilla;
        }
        catch (Exception ex) when (ex is IOException or PackError or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The book knows this mod as on.</summary>
    internal static bool Has(string game, ModGroup g) => Load(game).Wants.Any(w => (w.Pack, w.Group) == (g.PackId, g.Id));

    /// <summary>Turning it on failed at one of its files: it wants nothing.</summary>
    internal static void Drop(string game, ModGroup g, bool running)
    {
        try { Off(game, g, running); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // the reason of the failure before is the one to say
    }

    /// <summary>The parts the mods that are on need.</summary>
    public static List<Part> Needed(string game) => Load(game).Wants.SelectMany(w => w.Parts).Distinct().Select(Find).OfType<Part>().ToList();

    /// <summary>The settings a mod has set: an update of the ini leaves them alone (LoaderConfig.cs).</summary>
    internal static HashSet<string> OwnedKeys(string game) => Load(game).Before.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

    // ---------- a mod goes on or off (Apply.cs) ----------

    /// <summary>Checked before anything is written: a part or a newer loader needs a closed game.</summary>
    public static void CheckOn(string game, Edition info, Func<bool> running)
    {
        if (info.NeedsLoader is not { } n) return;
        bool change = LoaderInstall.IsOlder(game, n.Version) || Keys(n.Parts).Any(k => LoaderConfig.Get(game, k.Id) != k.Value);
        if (change && running()) throw new InvalidOperationException("Close the game first: this mod changes a setting of the mod loader (nothing was changed)");
    }

    /// <summary>The mods that are on and want one setting differently: (pack, group, name).</summary>
    public static List<(string Pack, string Group, string Name)> Clashes(string game, ModGroup g, Edition info)
    {
        var mine = Keys(info.NeedsLoader?.Parts ?? new()).ToDictionary(k => k.Id, k => k.Value, StringComparer.OrdinalIgnoreCase);
        return Load(game).Wants.Where(w => (w.Pack, w.Group) != (g.PackId, g.Id) && Keys(w.Parts).Any(k => mine.TryGetValue(k.Id, out var v) && v != k.Value))
                         .Select(w => (w.Pack, w.Group, w.Name)).ToList();
    }

    /// <summary>The mod goes on: a newer loader and its parts first. Returns the lines of the Apply list; empty = nothing changed.</summary>
    public static List<string> On(string game, ModGroup g, Edition info)
    {
        var log = new List<string>();
        var b = Load(game, forWrite: info.NeedsLoader != null || info.Plugins.Count > 0);
        b.Wants.RemoveAll(w => (w.Pack, w.Group) == (g.PackId, g.Id));
        if (info.NeedsLoader == null && info.Plugins.Count == 0) { return log; }
        if (info.NeedsLoader is { } n)
        {
            if (LoaderInstall.IsOlder(game, n.Version))
            {
                var was = LoaderInstall.VersionIn(game);
                LoaderInstall.PutOurs(game);
                log.Add($"Mod loader {was} -> {LoaderInstall.PlayerVersion}");
            }
            var set = Keys(n.Parts).Where(k => LoaderConfig.Get(game, k.Id) != k.Value).ToList();
            foreach (var k in Keys(n.Parts)) if (!b.Before.ContainsKey(k.Id)) b.Before[k.Id] = LoaderConfig.Get(game, k.Id);
            Save(game, b);                       // the values before are safe first
            if (set.Count > 0) LoaderConfig.SetMany(game, set.Select(k => (k.Section, k.Key, (string?)k.Value)));
            foreach (var p in n.Parts.Select(Find).OfType<Part>().Where(p => p.Keys.Any(k => set.Any(s => s.Section == k.Section && s.Key == k.Key)))) log.Add($"Mod loader: {p.Words} on");
        }
        b.Wants.Add(new() { Pack = g.PackId, Group = g.Id, Name = g.Name, NeedsOurs = info.NeedsLoader != null, Parts = info.NeedsLoader?.Parts.ToList() ?? new(),
                            Plugins = info.Plugins.Select(p => p.File).ToList() });
        Save(game, b);
        if (info.Plugins.Count > 0) WritePlugins(game, b);
        if (log.Count > 0) LoaderProof.Changed(game);
        return log;
    }

    /// <summary>The mod is off: what only it wanted goes back. A running game keeps its settings: the next Apply does it then.</summary>
    public static List<string> Off(string game, ModGroup g, bool running)
    {
        var b = Load(game);
        if (b.Wants.RemoveAll(w => (w.Pack, w.Group) == (g.PackId, g.Id)) == 0) return new();
        Save(game, b);
        // off always works: a list or a setting that cannot be written now never stops it
        string? late = null;
        try { WritePlugins(game, b); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { late = $"{PluginsFile}: could not be written now ({ex.GetType().Name}), a script that is not there is skipped"; }
        var log = Settle(game, running);
        if (late != null) log.Add(late);
        return log;
    }

    /// <summary>Settings nobody wants any more go back to the player's own value.</summary>
    public static List<string> Settle(string game, bool running)
    {
        var log = new List<string>();
        var b = Load(game);
        if (b.Before.Count == 0) return log;
        var wanted = Keys(b.Wants.SelectMany(w => w.Parts)).Select(k => k.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var free = b.Before.Where(kv => !wanted.Contains(kv.Key)).ToList();
        if (free.Count == 0) return log;
        if (running) { log.Add("Mod loader: its settings go back when the game is closed (the next Apply does it)"); return log; }
        if (File.Exists(Path.Combine(game, SbgLoader.Ini)))
        {
            try { LoaderConfig.SetMany(game, free.Select(kv => (kv.Key[..kv.Key.IndexOf('.')], kv.Key[(kv.Key.IndexOf('.') + 1)..], kv.Value))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Add($"{SbgLoader.Ini}: your own settings could not be put back now, the next Apply tries again ({ex.GetType().Name})");
                return log;
            }
            log.Add("Mod loader: your own settings are back");
        }
        foreach (var kv in free) b.Before.Remove(kv.Key);
        Save(game, b);
        LoaderProof.Changed(game);
        return log;
    }

    /// <summary>Fix it and Switch: the parts of the mods that are on are set again.</summary>
    public static List<string> SetAgain(string game)
    {
        var log = new List<string>();
        var b = Load(game);
        if (!File.Exists(Path.Combine(game, SbgLoader.Ini))) return log;
        var set = Keys(b.Wants.SelectMany(w => w.Parts).Distinct()).Where(k => LoaderConfig.Get(game, k.Id) != k.Value).ToList();
        if (set.Count == 0) return log;
        foreach (var k in set) b.Before.TryAdd(k.Id, LoaderConfig.Get(game, k.Id));
        Save(game, b);
        LoaderConfig.SetMany(game, set.Select(k => (k.Section, k.Key, (string?)k.Value)));
        log.AddRange(b.Wants.SelectMany(w => w.Parts).Distinct().Select(Find).OfType<Part>().Where(p => p.Keys.Any(k => set.Any(s => s.Section == k.Section && s.Key == k.Key)))
                            .Select(p => $"Mod loader: {p.Words} on"));
        return log;
    }

    /// <summary>Our ini went out with our loader (GoWR MIO is back): the values before belonged to that file.</summary>
    internal static void IniIsGone(string game)
    {
        var b = Load(game);
        if (b.Before.Count == 0) return;
        b.Before.Clear();
        Save(game, b);
    }

    /// <summary>A mod that is on wants a script file started.</summary>
    internal static bool AnyPlugin(string game) => Load(game).Wants.Any(w => w.Plugins.Count > 0);

    /// <summary>mod\sbg_plugins.lua: the script files of all mods that are on; none = no file.</summary>
    static void WritePlugins(string game, Book b)
    {
        var path = Path.Combine(game, PluginsFile);
        var files = b.Wants.SelectMany(w => w.Plugins).Where(f => PluginRx.IsMatch(f)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.Ordinal).ToList();
        if (files.Count == 0) { if (File.Exists(path)) File.Delete(path); return; }
        Wrote.MakeDir(game, Path.GetDirectoryName(path)!);
        var text = $"-- SBG list of script files, written by {Brand.Name}: live.lua starts them\nreturn {{\n" + string.Concat(files.Select(f => $"  \"{f}\",\n")) + "}\n";
        LoaderInstall.Put(path, Encoding.ASCII.GetBytes(text), true);
    }
}
