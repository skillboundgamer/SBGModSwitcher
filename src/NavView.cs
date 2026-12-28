using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace ModSwitcher2;

/// <summary>
/// Back and forward through the pages: the two arrows of the title bar, Alt+Left / Alt+Right and the side buttons of a mouse.
/// Places are the pages of the sidebar, the four mod tabs and the Kratos loadout page. Going back never undoes a change. The way
/// is forgotten when the app closes.
/// Speed: a click shows a page that is built already, like a click in the sidebar; nothing is read.
/// </summary>
public partial class MainWindow
{
    /// <summary>One stop on the way; Scroll = how far down the page was when it was left.</summary>
    sealed class NavPlace(RadioButton tab, bool loadout)
    {
        public readonly RadioButton Tab = tab;
        public readonly bool Loadout = loadout;
        public double Scroll;
        public bool Same(NavPlace o) => Tab == o.Tab && Loadout == o.Loadout;
    }

    const int NavMost = 50;
    readonly List<NavPlace> _nav = new();
    int _navAt = -1;
    bool _navGoing;   // an arrow is being followed: the page change is not a new stop

    bool LoadoutOpen => _loEditor is { Visibility: Visibility.Visible };

    NavPlace? NavHere()
    {
        var tab = new[] { TabOverview, TabBoss, TabCompanions, TabValhalla, TabTweaks, TabAdd, TabHelp, TabSettings }.FirstOrDefault(t => t.IsChecked == true);
        return tab == null ? null : new NavPlace(tab, tab == TabValhalla && LoadoutOpen);
    }

    void InitNav()
    {
        InputBindings.Add(new KeyBinding(new Relay(() => NavGo(-1)), Key.Left, ModifierKeys.Alt));
        InputBindings.Add(new KeyBinding(new Relay(() => NavGo(1)), Key.Right, ModifierKeys.Alt));
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2)) return;
            NavGo(e.ChangedButton == MouseButton.XButton1 ? -1 : 1);
            e.Handled = true;
        };
    }

    /// <summary>The page has changed: a new stop, and the page opens at its top. Called while the scroll position is still that of
    /// the page that was left.</summary>
    void NavNote()
    {
        if (_navGoing || NavHere() is not { } here) return;
        if (_navAt >= 0)
        {
            if (_nav[_navAt].Same(here)) return;
            _nav[_navAt].Scroll = PageScroll.VerticalOffset;
            _nav.RemoveRange(_navAt + 1, _nav.Count - _navAt - 1);
        }
        _nav.Add(here);
        if (_nav.Count > NavMost) _nav.RemoveAt(0);
        _navAt = _nav.Count - 1;
        PageScroll.ScrollToTop();
        NavPaint();
    }

    /// <summary>The next stop in this direction that can be shown now, or -1: a tab without mods is hidden, and so is the loadout
    /// page when its mod is gone.</summary>
    int NavNext(int step)
    {
        for (int i = _navAt + step; i >= 0 && i < _nav.Count; i += step)
        {
            var p = _nav[i];
            bool there = p.Tab.Visibility == Visibility.Visible && (!p.Loadout || _loadoutRoot is { Visibility: Visibility.Visible });
            if (there && !p.Same(_nav[_navAt])) return i;
        }
        return -1;
    }

    /// <summary>A question, the guide, the report or a pack's progress lies over the page.</summary>
    bool PageIsCovered => !Rail.IsEnabled || DialogOpen || ReportOpen || Disclaimer.IsVisible || GuideOverlay.IsVisible || PackOverlay.IsVisible;

    void NavGo(int step)
    {
        if (PageIsCovered) return;
        int to = NavNext(step);
        if (to < 0) return;
        var p = _nav[to];
        _nav[_navAt].Scroll = PageScroll.VerticalOffset;
        _navAt = to;
        _navGoing = true;
        CloseSheet();   // "More" belongs to what is left; the loadout page is on the same tab as its cards
        try
        {
            p.Tab.IsChecked = true;
            if (p.Loadout) LoOpenEditor(); else LoCloseEditor();
        }
        finally { _navGoing = false; }
        NavPaint();
        PageScroll.ScrollToTop();
        if (p.Scroll > 0)   // after the page's own layout, else it is shorter than the place to go to
            Dispatcher.InvokeAsync(() => { if (_navAt == to) PageScroll.ScrollToVerticalOffset(p.Scroll); }, DispatcherPriority.Loaded);
    }

    /// <summary>An arrow is grey when there is nowhere to go.</summary>
    void NavPaint()
    {
        NavBack.IsEnabled = NavNext(-1) >= 0;
        NavForward.IsEnabled = NavNext(1) >= 0;
    }

    void NavBack_Click(object sender, RoutedEventArgs e) => NavGo(-1);
    void NavForward_Click(object sender, RoutedEventArgs e) => NavGo(1);
}
