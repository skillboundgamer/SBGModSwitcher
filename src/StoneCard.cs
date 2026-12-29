using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Path = System.Windows.Shapes.Path;

namespace ModSwitcher2;

/// <summary>
/// A mod's picture as a carved stone card: the picture (or the empty frame with a drawn sign), and its short name cut into
/// the plate at the foot. It keeps the 4:5 shape at any width; the name shrinks to fit the plate. The picture is read off
/// the UI thread; while it is missing only the sign and the name show.
/// </summary>
public sealed class StoneCard : Grid
{
    readonly Image _art = new() { Stretch = Stretch.Uniform };
    readonly Viewbox _sign = new() { Stretch = Stretch.Uniform, IsHitTestVisible = false };
    readonly TextBlock _name = new() { FontWeight = FontWeights.SemiBold, FontSize = 34, TextAlignment = TextAlignment.Center };
    readonly Canvas _plate = new() { IsHitTestVisible = false };
    readonly Viewbox _fit = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };

    /// <param name="art">path inside the pictures folder (Pics.Card)</param>
    /// <param name="sign">drawn in the middle when the mod has no picture of its own; null = none</param>
    public StoneCard(string art, string name, Geometry? sign)
    {
        _name.Text = name;
        _name.SetResourceReference(TextBlock.FontFamilyProperty, "ThTitleFont");
        _name.Foreground = Palette.Brush("Stone");
        _name.Effect = new DropShadowEffect { BlurRadius = 0, ShadowDepth = 1, Direction = 90, Color = Palette.Now["Shadow"], Opacity = 1 };
        _fit.Child = _name;
        Children.Add(_art);
        if (sign != null)
        {
            _sign.Child = new Path { Data = sign, Width = 24, Height = 24, Stroke = Palette.Brush("Acc"), StrokeThickness = 1, Opacity = .85 };
            Children.Add(_sign);
        }
        _plate.Children.Add(_fit);
        Children.Add(_plate);
        SizeChanged += (_, _) => Lay();
        Load(art);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        double w = double.IsInfinity(constraint.Width) ? 200 : constraint.Width;
        var size = new Size(w, w * 1.25);
        base.MeasureOverride(size);
        return size;
    }

    async void Load(string art)
    {
        var picture = await Pics.GetAsync(art, 480);
        if (picture != null) _art.Source = picture;
    }

    void Lay()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        _fit.MaxWidth = w * .66;
        _fit.Width = w * .66;
        _fit.Height = h * .076;
        Canvas.SetLeft(_fit, w * .17);
        Canvas.SetTop(_fit, h * .892);
        _sign.Width = w * .38;
        _sign.Height = w * .38;
        _sign.Margin = new Thickness(0, -h * .1, 0, 0);
    }
}
