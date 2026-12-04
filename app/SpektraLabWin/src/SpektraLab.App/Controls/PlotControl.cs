using System.Windows;
using System.Windows.Media;

namespace SpektraLab.App.Controls;

public abstract class PlotControl : FrameworkElement
{
    private static readonly DependencyProperty PlotTextBrushProperty = DependencyProperty.Register(
        "PlotTextBrush", typeof(Brush), typeof(PlotControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    protected PlotControl() => SetResourceReference(PlotTextBrushProperty, "BrushTextPrimary");

    protected Brush ThemeBrush(string key) => TryFindResource(key) as Brush ?? Brushes.Transparent;

    protected Brush TranslucentBrush(string key, double opacity)
    {
        var brush = ThemeBrush(key).CloneCurrentValue();
        brush.Opacity = opacity;
        brush.Freeze();
        return brush;
    }
}
