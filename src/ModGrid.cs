using System.Windows;
using System.Windows.Controls;

namespace ModSwitcher2;

/// <summary>
/// The stone cards of one tab, centred in the room the page has. A card's width comes from the window size and the number of
/// cards (the approved look), never from what stands under a picture, so a line that comes or goes does not resize the
/// pictures. A child with <see cref="UnderProperty"/> is a small line under that card (a second switch of the same mod); a
/// child with a width of its own (a big panel) gets its own row. It stays a plain panel: every child is a card's own root,
/// so packs add and take away cards as before.
/// </summary>
public sealed class ModGrid : Panel
{
    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached("Key", typeof(string), typeof(ModGrid));
    public static readonly DependencyProperty UnderProperty = DependencyProperty.RegisterAttached("Under", typeof(string), typeof(ModGrid));
    /// <summary>The most lines of 36 px a card can have under its picture.</summary>
    public static readonly DependencyProperty LinesProperty = DependencyProperty.RegisterAttached("Lines", typeof(int), typeof(ModGrid), new PropertyMetadata(3));
    public static readonly DependencyProperty WideProperty = DependencyProperty.RegisterAttached("Wide", typeof(IWideCard), typeof(ModGrid));

    /// <summary>A card with a width of its own (the Kratos loadout sizes itself): it stands in the row, and the other
    /// cards of the tab take its width.</summary>
    public static readonly DependencyProperty IsCardProperty = DependencyProperty.RegisterAttached("IsCard", typeof(bool), typeof(ModGrid));

    public static bool GetIsCard(UIElement e) => (bool)e.GetValue(IsCardProperty);
    public static void SetIsCard(UIElement e, bool card) => e.SetValue(IsCardProperty, card);
    public static void SetKey(UIElement e, string key) => e.SetValue(KeyProperty, key);
    public static void SetUnder(UIElement e, string key) => e.SetValue(UnderProperty, key);
    public static void SetLines(UIElement e, int lines) => e.SetValue(LinesProperty, lines);
    public static void SetWide(UIElement e, IWideCard wide) => e.SetValue(WideProperty, wide);

    /// <summary>A card that can show a second half beside itself when it is alone on its tab.</summary>
    public interface IWideCard
    {
        bool IsWide { get; }
        /// <summary>Widths of the card and of the half beside it; the window width sets the size of its parts.</summary>
        void Size(double card, double gap, double beside, double window);
    }

    /// <summary>The scroll viewer around the page: its size is the room. Not the measure constraint, which changes with the scroll bar.</summary>
    public FrameworkElement? Host { get; set; }
    public Window? Win { get; set; }
    /// <summary>Paddings of the page inside the host, and the width kept free for the scroll bar.</summary>
    public double RoomX { get; set; } = 68 + 12;
    public double RoomY { get; set; } = 36;

    double _bottom;
    /// <summary>Extra room under the last row (the Apply bar lies over the page); the cards do not move for it.</summary>
    public double BottomRoom { get => _bottom; set { if (_bottom != value) { _bottom = value; InvalidateMeasure(); } } }

    readonly List<(UIElement El, Rect At)> _places = new();
    double _width;

    protected override Size MeasureOverride(Size constraint)
    {
        double winW = Win?.ActualWidth > 0 ? Win.ActualWidth : 1180, winH = Win?.ActualHeight > 0 ? Win.ActualHeight : 760;
        double avail = Host?.ActualWidth > RoomX ? Host.ActualWidth - RoomX : double.IsInfinity(constraint.Width) ? winW - 160 : constraint.Width;
        if (!double.IsInfinity(constraint.Width)) avail = Math.Min(avail, constraint.Width);
        double view = Host?.ActualHeight > RoomY ? Host.ActualHeight - RoomY : winH - 170;
        _width = double.IsInfinity(constraint.Width) ? avail : constraint.Width;
        _places.Clear();

        var cards = new List<FrameworkElement>();
        var panels = new List<FrameworkElement>();
        var under = new List<FrameworkElement>();
        foreach (FrameworkElement c in InternalChildren)
        {
            if (c.Visibility == Visibility.Collapsed) { c.Measure(default); continue; }
            if (c.GetValue(UnderProperty) is string) under.Add(c);
            else if (double.IsNaN(c.Width) || GetIsCard(c)) cards.Add(c);
            else panels.Add(c);
        }
        // a line whose card is not here (filtered away) stands like a card
        var keys = cards.Select(c => (string?)c.GetValue(KeyProperty)).ToHashSet();
        foreach (var u in under.Where(u => !keys.Contains((string)u.GetValue(UnderProperty))).ToList()) { under.Remove(u); cards.Add(u); }

        int lines = cards.Count == 0 ? 3 : cards.Max(c => (int)c.GetValue(LinesProperty));
        double high = Math.Max(150, (view - 10 - lines * 36) * .8);
        var rows = new List<List<(FrameworkElement El, double W, double H)>>();
        double gap = 18, rowGap = 22;

        var wide = cards.Count == 1 && panels.Count == 0 ? cards[0].GetValue(WideProperty) as IWideCard : null;
        if (wide is { IsWide: true })
        {
            double w = Math.Max(150, Math.Min(Math.Min(Math.Clamp(winW * .2, 330, 400), winW * .34), high));
            double between = Math.Clamp(winW * .05, 28, 84);
            double beside = Math.Max(300, Math.Min(620, avail - w - between));
            wide.Size(w, between, beside, winW);
            cards[0].Measure(new Size(w + between + beside, double.PositiveInfinity));
            rows.Add(new() { (cards[0], w + between + beside, cards[0].DesiredSize.Height) });
        }
        else if (cards.Count > 0)
        {
            var (cols, g, w) = Columns(cards.Count, winW, avail, high);
            gap = g;
            foreach (var own in cards.Where(c => !double.IsNaN(c.Width))) w = Math.Min(w, own.Width);
            for (int i = 0; i < cards.Count; i += cols)
            {
                var row = new List<(FrameworkElement, double, double)>();
                foreach (var c in cards.Skip(i).Take(cols))
                {
                    (c.GetValue(WideProperty) as IWideCard)?.Size(w, 0, 0, winW);
                    double slot = double.IsNaN(c.Width) ? w : c.Width;
                    c.Measure(new Size(slot, double.PositiveInfinity));
                    double h = c.DesiredSize.Height;
                    var key = c.GetValue(KeyProperty) as string;
                    foreach (var u in under.Where(u => (string)u.GetValue(UnderProperty) == key))
                    {
                        u.Measure(new Size(w, double.PositiveInfinity));
                        h += u.DesiredSize.Height;
                    }
                    row.Add((c, slot, h));
                }
                rows.Add(row);
            }
        }

        var extraRows = new List<(FrameworkElement El, double W, double H)>();
        double used = 0;
        foreach (var p in panels)
        {
            p.Measure(new Size(avail, double.PositiveInfinity));
            var size = p.DesiredSize;
            if (extraRows.Count > 0 && used + 16 + size.Width > avail) { rows.Add(new(extraRows)); extraRows.Clear(); used = 0; }
            used += (extraRows.Count > 0 ? 16 : 0) + size.Width;
            extraRows.Add((p, size.Width, size.Height));
        }
        if (extraRows.Count > 0) rows.Add(extraRows);

        double total = rows.Sum(r => r.Max(x => x.H)) + Math.Max(0, rows.Count - 1) * rowGap;
        double y = total < view ? (view - total) / 2 : 0;
        foreach (var row in rows)
        {
            bool panelRow = row.Count > 0 && !double.IsNaN(row[0].El.Width) && !GetIsCard(row[0].El);
            double g = panelRow ? 16 : gap;
            double line = row.Sum(x => x.W) + (row.Count - 1) * g;
            double x = Math.Max(0, (_width - line) / 2), rowH = row.Max(a => a.H);
            foreach (var (el, w, h) in row)
            {
                double own = panelRow ? h : el.DesiredSize.Height;
                _places.Add((el, new Rect(x, y, w, own)));
                var key = el.GetValue(KeyProperty) as string;
                double below = y + own;
                foreach (var u in under.Where(u => (string)u.GetValue(UnderProperty) == key))
                {
                    _places.Add((u, new Rect(x, below, w, u.DesiredSize.Height)));
                    below += u.DesiredSize.Height;
                }
                x += w + g;
            }
            y += rowH + rowGap;
        }
        double bottom = rows.Count == 0 ? 0 : y - rowGap;
        return new Size(_width, Math.Max(view, bottom + _bottom));
    }

    /// <summary>How many cards in a row, the gap and the card width, for this many cards in this window.</summary>
    static (int Cols, double Gap, double Width) Columns(int n, double win, double avail, double high)
    {
        double Fit(int cols, double gap) => (avail - (cols - 1) * gap) / cols;
        if (n <= 4)
        {
            double gap = win <= 1100 ? 18 : 22;
            return (n, gap, Math.Max(150, Math.Min(Math.Min(Math.Clamp(win * .2, 330, 400), Fit(n, gap)), high)));
        }
        if (n == 5 && win >= 1343) return (5, 20, Math.Max(150, Math.Min(Math.Min(Math.Clamp(win * .17, 260, 340), Fit(5, 20)), high)));
        if (n == 5 && win >= 1160) return (5, 14, Math.Min(260, Fit(5, 14)));
        if (n > 10)
        {
            int many = win >= 1778 ? 8 : win >= 1572 ? 7 : win >= 1366 ? 6 : win >= 1160 ? 5 : 4;
            return (many, 16, Math.Min(220, Fit(many, 16)));
        }
        int columns = win >= 1829 ? 7 : win >= 1586 ? 6 : win >= 1343 ? 5 : win <= 1100 ? 3 : 4;
        return (columns, 18, Math.Min(260, Fit(columns, 18)));
    }

    protected override Size ArrangeOverride(Size size)
    {
        double shift = (size.Width - _width) / 2;
        var placed = new HashSet<UIElement>();
        foreach (var (el, at) in _places) { el.Arrange(new Rect(at.X + shift, at.Y, at.Width, at.Height)); placed.Add(el); }
        foreach (UIElement c in InternalChildren) if (!placed.Contains(c)) c.Arrange(default);
        return size;
    }
}
