using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace ModSwitcher2;

/// <summary>
/// A question or a message as a panel inside the window, instead of a Windows message box. The caller waits for the
/// answer exactly as with a message box (a nested message loop), so no flow around it changes. The rest of the window is
/// covered; only the window buttons above it stay. As with a message box the window cannot be closed while a question waits.
/// </summary>
public partial class MainWindow
{
    int _dialogs;                                                        // open ones: a second question lies on top of the first
    internal bool DialogOpen => _dialogs > 0;
#if SBG_DEV
    /// <summary>The hidden test modes answer here (title, text) instead of waiting for a click.</summary>
    internal static Func<string, string, bool>? DialogAnswer;
#endif

    /// <summary>Tab and the arrows go on to WPF, which moves between the panel's buttons (only for a key not marked handled).</summary>
    static bool MovesFocus(Key k) => k is Key.Tab or Key.Left or Key.Right or Key.Up or Key.Down;

    /// <summary>A message with one button.</summary>
    void Tell(string title, string text, string tone = "Ok", string icon = "IcInfo") => Ask(title, text, "OK", null, tone, icon);

    /// <returns>true = the player pressed the main button (<paramref name="yes"/>). Esc and the other button = false.</returns>
    bool Ask(string title, string text, string yes, string? no = "Cancel", string tone = "Warn", string icon = "IcWarn")
    {
#if SBG_DEV
        if (DialogAnswer != null) return DialogAnswer(title, text);
#endif
        var frame = new DispatcherFrame();
        bool answer = false;
        void Done(bool said) { answer = said; frame.Continue = false; }

        var mark = new Border
        {
            Style = (Style)FindResource("IcoBox"), Width = 58, Height = 58, CornerRadius = new CornerRadius(14), Background = Brush(tone + "Bg"),
            Child = new Path { Style = (Style)FindResource("Icon"), Data = (Geometry)FindResource(icon), Stroke = Brush(tone) },
        };
        var head = new TextBlock
        {
            Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 12, 0, 10),
        };
        AutomationProperties.SetAutomationId(head, "dialog.title");
        var body = new TextBlock { Text = text, FontSize = 13, LineHeight = 20, TextWrapping = TextWrapping.Wrap, Foreground = Brush("Dim") };
        AutomationProperties.SetAutomationId(body, "dialog.text");

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 20, 0, 0) };
        Button Add(string label, string style, string id, bool said)
        {
            var b = new Button { Content = label, Style = (Style)FindResource(style), Padding = new Thickness(18, 9, 18, 9), MinWidth = 96, Margin = new Thickness(5, 0, 5, 0) };
            AutomationProperties.SetAutomationId(b, id);
            b.Click += (_, _) => Done(said);
            buttons.Children.Add(b);
            return b;
        }
        var safe = no == null ? null : Add(no, "Btn", "dialog.no", false);
        var main = Add(yes, "BtnPri", "dialog.yes", true);

        var inside = new StackPanel();
        inside.Children.Add(mark);
        inside.Children.Add(head);
        inside.Children.Add(new ScrollViewer { MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = body });
        inside.Children.Add(buttons);
        var box = new Border
        {
            Width = 520, Background = Brush("Panel"), BorderBrush = Brush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18),
            Padding = new Thickness(28), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = inside,
        };
        KeyboardNavigation.SetTabNavigation(box, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(box, KeyboardNavigationMode.Cycle);

        // below the window buttons (60), above every other layer
        var over = new Grid { Background = Brush("Scrim"), AllowDrop = true };
        AutomationProperties.SetAutomationId(over, "dialog.overlay");
        Grid.SetRowSpan(over, 9);
        Grid.SetColumnSpan(over, 9);
        Panel.SetZIndex(over, 57 + _dialogs);
        over.Children.Add(box);
        over.KeyDown += (_, e) => { if (e.Key == Key.Escape) Done(false); e.Handled = !MovesFocus(e.Key); };   // no page shortcut while a question waits
        DragEventHandler refuse = (_, e) => { e.Effects = DragDropEffects.None; e.Handled = true; };
        over.DragEnter += refuse;
        over.DragOver += refuse;
        over.Drop += refuse;

        System.ComponentModel.CancelEventHandler stay = (_, e) => e.Cancel = true;
        var before = Keyboard.FocusedElement;
        Closing += stay;
        Root.Children.Add(over);
        _dialogs++;
        try
        {
            over.UpdateLayout();
            (safe ?? main).Focus();
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            _dialogs--;
            Closing -= stay;
            Root.Children.Remove(over);
            before?.Focus();
        }
        return answer;
    }
}
