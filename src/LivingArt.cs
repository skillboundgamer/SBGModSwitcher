using System.Windows;
using System.Windows.Controls;

namespace ModSwitcher2;

/// <summary>The living photo behind the whole window.</summary>
public sealed class LivingArt : Grid
{
    public Task ShowAsync(string theme) => Task.CompletedTask;
    public bool Playing { get; set; }
    public bool Dim { get; set; }
    public Rect TextArea { get; set; }
    public string State { get; private set; } = "drawn: not loaded";
}
