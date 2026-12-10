using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace ModSwitcher2;

/// <summary>The window side of "recipe2018" steps: ask for the God of War (2018) folder when Steam does not have it,
/// and show the player what happened after the apply.</summary>
public partial class MainWindow
{
    /// <summary>Sentences of the applies of this round, shown once at its end (Pending.cs).</summary>
    readonly List<string> _applyNotes = new();

    /// <summary>
    /// Before an apply: the preset wants a file of God of War (2018) and it was not found. The player may choose the
    /// folder (it is saved) or go on without it; the apply then skips that step and says so.
    /// </summary>
    async Task Ask2018Async(ModPreset p, ModMatcher m)
    {
        var file = await Task.Run(() => p.Steps.Where(s => s[0] == "recipe2018" && !m.RecipeMatches(s[1], s[2]))
            .Select(s => m.RecipeOf(s[1])).FirstOrDefault(r => m.State2018(r) == Gow2018State.NotFound)?.File2018);
        if (file == null) return;
        while (true)
        {
            var ask = MessageBox.Show(this, $"This mod can use sounds from your own copy of {Gow2018.Title}. It was not found in your Steam libraries.\n\n" +
                $"Do you want to choose its folder?\n\nYes: pick the {Gow2018.Title} folder.\nNo: install the mod without those sounds.",
                Gow2018.Title, MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ask != MessageBoxResult.Yes) return;
            var dlg = new OpenFolderDialog { Title = $"Pick the {Gow2018.Title} folder (the one with GoW.exe)" };
            if (dlg.ShowDialog(this) != true) continue;
            if (Gow2018.Holds(dlg.FolderName, file))
            {
                _settings.Gow2018Path = dlg.FolderName;
                TrySave();
                Log($"{Gow2018.Title} folder: {dlg.FolderName}", "Ok");
                return;
            }
            MessageBox.Show(this, $"That folder does not have the sound file this mod needs:\n{Path.GetFileName(file)}", "Wrong folder",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void ShowApplyNotes()
    {
        if (_applyNotes.Count == 0) return;
        var text = string.Join("\n\n", _applyNotes.Distinct());
        _applyNotes.Clear();
        MessageBox.Show(this, text, "Installed", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
