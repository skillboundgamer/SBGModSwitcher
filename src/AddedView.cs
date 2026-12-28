using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace ModSwitcher2;

/// <summary>
/// After mods were added (PackBatchView.cs): the Mods page opens at the first new mod, a line on top of it says what was added
/// and takes it back ("Undo this"), and a new mod is marked until it is touched. And "Remove all" of the page Add mods.
/// Speed: a click changes one card and the words of the tabs; no file is read on it.
/// </summary>
public partial class MainWindow
{
    readonly HashSet<string> _newMods = new();   // group ids of mods that were added and not touched yet
    bool _addedShown;                            // the line on top of the Mods page, until it is closed or the next mods are added
    bool _addNote;                               // the line on the page Add mods: some failed, or the player pressed Stop

    // ---------- the line ----------

    /// <summary>"3 mods added", "1 mod added, 1 updated", "2 mods added, 1 not added".</summary>
    string AddedTitle()
    {
        var ok = _batch.Where(i => i.State == BatchState.Done).ToList();
        int news = ok.Count(i => i.Row.From.Length == 0), ups = ok.Count - news, bad = _batch.Count(i => i.State == BatchState.Failed);
        static string Of(int n) => $"{n} mod{(n == 1 ? "" : "s")}";
        if (ok.Count == 0) return bad > 0 ? $"{Of(bad)} could not be added" : "Nothing was added";
        return (news == 0 ? $"{Of(ups)} updated" : $"{Of(news)} added" + (ups > 0 ? $", {ups} updated" : "")) + (bad > 0 ? $", {bad} not added" : "");
    }

    List<ModGroup> AddedGroups()
    {
        var ids = _batch.Where(i => i.State == BatchState.Done).Select(i => i.Row.Id).ToHashSet();
        return _catalog?.Groups.Where(g => ids.Contains(g.PackId)).ToList() ?? new();
    }

    /// <summary>The line on top of the Mods page: texts only.</summary>
    void PaintAdded()
    {
        bool show = _addedShown && ModTabs.Visibility == Visibility.Visible;
        AddedLine.Visibility = Show(show);
        if (!show) return;
        AddedText.Text = AddedTitle() + ".";
        var mods = AddedGroups();
        AddedHint.Text = mods.Any(g => _pending.ContainsKey(g.Id)) ? "Press Apply to put them in the game."
            : mods.Any(g => _newMods.Contains(g.Id)) ? "Turn on what you want, then press Apply." : "";
    }

    void AddedClose_Click(object sender, RoutedEventArgs e) { _addedShown = false; PaintAdded(); }
    void AddedUndo_Click(object sender, RoutedEventArgs e) => _ = UndoBatchAsync();

    /// <summary>The Mods page at the first new mod (else the first updated one).</summary>
    void OpenAdded()
    {
        var ok = _batch.Where(i => i.State == BatchState.Done).ToList();
        if ((ok.FirstOrDefault(i => i.Row.From.Length == 0) ?? ok.FirstOrDefault()) is { } first) ShowPack(first.Row.Id);
    }

    /// <summary>The card of an installed pack (its first mod; a pack that is only the Kratos loadout: that card).</summary>
    void ShowPack(string id)
    {
        if (_catalog?.Groups.FirstOrDefault(g => g.PackId == id && _cards.ContainsKey(g.Id)) is { } mod) { GoToCard(mod); return; }
        if (_packs.FirstOrDefault(p => p.Info.Id == id) is not { } pack) return;
        if (pack.Info.Loadout && _loadoutRoot != null) { TabValhalla.IsChecked = true; FlashCard(_loadoutRoot); }
        else if (pack.Info.Tabs.Select(TabFor).FirstOrDefault(t => t is { Visibility: Visibility.Visible }) is { } tab) tab.IsChecked = true;
    }

    /// <summary>A pack of the last batch is gone by another way: nothing to undo for it any more. The old version of a mod the player
    /// has removed must not come back, also not with a later Retry and "Undo this" (it uses the same batch).</summary>
    async Task AddedForgetAsync(string id)
    {
        if (_batch.FirstOrDefault(i => i.Row.Id == id && i.State == BatchState.Done) is not { } item) return;
        _batch.Remove(item);
        var batch = _batchId;
        bool forgot = await Task.Run(() => PackBatch.Forget(batch, id));
        if (!forgot) _batchId = "";   // a Retry starts a new batch then
        if (!forgot || !_batch.Any(i => i.State == BatchState.Done)) _addedShown = false;
        if (!_batch.Any(i => i.State is BatchState.Done or BatchState.Failed)) _addNote = false;
        PaintAdded();
    }

    // ---------- new mods ----------

    /// <summary>Is a mod (or the second switch under its card) new and not touched?</summary>
    bool IsNew(Card c) => _newMods.Count > 0 && SecondsOf(c).Prepend(c).Any(x => _newMods.Contains(x.Group.Id));

    void MarkNew(IEnumerable<BatchItem> items)
    {
        var ids = items.Where(i => i.State == BatchState.Done && i.Row.From.Length == 0).Select(i => i.Row.Id).ToHashSet();
        foreach (var c in _cards.Values.Where(c => ids.Contains(c.Group.PackId)).ToList())
        {
            _newMods.Add(c.Group.Id);
            PaintCard(c);
        }
        UpdateModTabs();
    }

    /// <summary>The player changed something on this card: it is not new any more, and neither is the rest of the card.</summary>
    void Touched(ModGroup g)
    {
        if (_newMods.Count == 0) return;
        var head = ParentOf(g) ?? g.Id;
        _newMods.Remove(head);
        foreach (var c in _cards.Values) if (c.Under == head) _newMods.Remove(c.Group.Id);
    }

    // ---------- "Remove all" ----------

    /// <summary>One question that names every installed mod. Each one is turned off first, then its pack is deleted; one that cannot
    /// be turned off stays and is named. The zips and the mod loader stay.</summary>
    async Task RemoveAllAsync()
    {
        if (PacksAreBusy() || _addStep != AddStep.List || _packs.Count < 2) return;
        _packBusy = true;
        var all = _packs.ToList();
        var p = OpenPackPanel($"Remove all {all.Count} mods?", "Mods that are on are turned off first. Your zips stay where they are, and the mod loader stays in the game.", Array.Empty<string>());
        p.Track.Visibility = p.Eta.Visibility = Visibility.Collapsed;
        p.IconBox.Child = IconPath("IcTrash", "Bad", 1.2);
        p.IconBox.Background = Brush("BadBg");
        var names = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };
        AutomationProperties.SetAutomationId(names, "add.removeAll.names");
        foreach (var x in all) names.Children.Add(new TextBlock { Text = x.Info.Title, TextWrapping = TextWrapping.Wrap });
        var list = new Border
        {
            Background = Brush("Well"), CornerRadius = new CornerRadius(10),
            Child = new ScrollViewer { MaxHeight = 190, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = names },
        };
        var host = (StackPanel)p.Steps.Parent;
        host.Children.Insert(host.Children.IndexOf(p.Steps), list);
        var answer = new TaskCompletionSource<bool>();
        p.Buttons.Visibility = Visibility.Visible;
        var no = Button("Cancel", "removeAll-no", false, () => answer.TrySetResult(false));
        no.IsCancel = true;
        var yes = Button("Remove all", "removeAll-yes", true, () => answer.TrySetResult(true));
        yes.Margin = new Thickness(8, 0, 0, 0);
        p.Buttons.Children.Add(no);
        p.Buttons.Children.Add(yes);
        if (!await answer.Task) { ClosePackPanel(); return; }

        host.Children.Remove(list);
        p.Buttons.Visibility = Visibility.Collapsed;
        p.Track.Visibility = p.Eta.Visibility = Visibility.Visible;
        p.IconBox.Background = Brush("AccBg");
        var spin = Spinner();
        ShowSpinner(spin, true);
        p.IconBox.Child = spin;
        p.Title.Text = "Removing";
        p.Clock.Restart();
        var stay = new List<string>();
        int gone = 0;
        foreach (var pack in all)
        {
            p.Sub.Text = pack.Info.Title;
            PackProgress(p, (gone + stay.Count) / (double)all.Count);
            try
            {
                if (!await TurnPackOffAsync(pack))
                {
                    stay.Add(pack.Info.Title);
                    Log($"remove {pack.Info.Title}: a mod could not be turned off", "Bad");
                    continue;
                }
                if (!await RemoveLoaderIfLastAsync(pack, keepLoader: true))   // the loader stays, so the loadout would run on without its card
                {
                    stay.Add(pack.Info.Title);
                    Log($"remove {pack.Info.Title}: the Kratos loadout could not be turned off", "Bad");
                    continue;
                }
                await Task.Run(() => Packs.Delete(pack.Info.Id));
                _packs.Remove(pack);
                RemovePackCards(pack.Info.Id, animate: false);
                PacksGone(pack);
                await AddedForgetAsync(pack.Info.Id);
                gone++;
                Log($"removed {pack.Info.Title} {pack.Info.Version}", "Ok");
            }
            catch (Exception ex)   // one mod that cannot go never stops the others, and never leaves the panel standing
            {
                stay.Add(pack.Info.Title);
                Log($"remove {pack.Info.Title} failed: {ex.Message}", "Bad");
                if (ex is not (PackError or System.IO.IOException or UnauthorizedAccessException)) Log("  " + ex, "Bad");
            }
        }
        UpdatePackHeader();
        RebuildSearch();
        RefreshAfterPackChange();
        if (stay.Count == 0)
            PackFinish(p, true, $"{gone} mods removed", "Your game files are back to normal. The zips and the mod loader are still there.", ("Done", true, ClosePackPanel));
        else
            PackFinish(p, false, gone == 0 ? "Nothing was removed" : $"{gone} mod{(gone == 1 ? "" : "s")} removed, {stay.Count} not",
                       $"Still there: {string.Join(", ", stay)}. The History on the page Help says why." + (_gameRunning == true ? " Close the game first, then try again." : ""), ("Close", true, ClosePackPanel));
    }
}
