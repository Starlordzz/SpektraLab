using System.Windows;
using System.Windows.Media;
using SpektraLab.Core.Session;

namespace SpektraLab.App.Controls;

public sealed class LatitudeCardControl : PlotControl
{
    public static readonly DependencyProperty ResultProperty = DependencyProperty.Register(
        nameof(Result), typeof(SceneLatitudeResult), typeof(LatitudeCardControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public SceneLatitudeResult? Result { get => (SceneLatitudeResult?)GetValue(ResultProperty); set => SetValue(ResultProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 4 || h <= 4) return;
        dc.DrawRoundedRectangle(ThemeBrush("BrushLatitudeOutside"), null, new Rect(0, 0, w, h), 4, 4);

        var r = Result;
        if (r == null || r.SceneFractions.Length == 0) return;

        double lo = r.SceneLoEv, hi = Math.Max(r.SceneLoEv + 1, r.SceneHiEv);
        double X(double ev) => Math.Clamp((ev - lo) / (hi - lo), 0, 1) * w;

        double wx0 = X(r.MediumShadowEv), wx1 = X(r.MediumHighlightEv);
        dc.DrawRectangle(ThemeBrush("BrushLatitudeInside"), null, new Rect(wx0, 2, Math.Max(1, wx1 - wx0), h - 4));
        var boundary = new Pen(ThemeBrush("BrushLatitudeEdge"), 1.2);
        dc.DrawLine(boundary, new Point(wx0, 0), new Point(wx0, h));
        dc.DrawLine(boundary, new Point(wx1, 0), new Point(wx1, h));

        double maxF = Math.Max(1e-5, r.SceneFractions.Max());
        DrawHist(dc, r.SceneFractions, TranslucentBrush("BrushTextPrimary", 0.4), w, h, maxF);
        if (r.PlacedFractions is { Length: > 0 })
            DrawHist(dc, r.PlacedFractions, TranslucentBrush("BrushAccent", 0.5), w, h, maxF);
    }

    private static void DrawHist(DrawingContext dc, double[] frac, Brush fill, double w, double h, double maxF)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(0, h), true, true);
            for (int i = 0; i < frac.Length; i++)
            {
                double x = i / (double)Math.Max(1, frac.Length - 1) * w;
                double y = h - Math.Min(h - 4, frac[i] / maxF * (h - 6));
                ctx.LineTo(new Point(x, y), false, false);
            }
            ctx.LineTo(new Point(w, h), false, false);
        }
        g.Freeze();
        dc.DrawGeometry(fill, null, g);
    }
}
