using System.Windows;
using System.Windows.Media;
using SpektraLab.Core.Session;

namespace SpektraLab.App.Controls;

public sealed class LatitudeCardControl : FrameworkElement
{
    public static readonly DependencyProperty ResultProperty = DependencyProperty.Register(
        nameof(Result), typeof(SceneLatitudeResult), typeof(LatitudeCardControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public SceneLatitudeResult? Result { get => (SceneLatitudeResult?)GetValue(ResultProperty); set => SetValue(ResultProperty, value); }

    private static readonly Brush BgBrush = new SolidColorBrush(Color.FromRgb(18, 18, 21));
    private static readonly Brush WindowBrush = new SolidColorBrush(Color.FromArgb(35, 224, 138, 60));
    private static readonly Pen BoundaryPen = new(new SolidColorBrush(Color.FromRgb(224, 138, 60)), 1.2);
    private static readonly Brush HistBrush = new SolidColorBrush(Color.FromArgb(120, 175, 173, 168));
    private static readonly Brush PlacedBrush = new SolidColorBrush(Color.FromArgb(110, 224, 138, 60));

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 4 || h <= 4) return;
        dc.DrawRoundedRectangle(BgBrush, null, new Rect(0, 0, w, h), 4, 4);

        var r = Result;
        if (r == null || r.SceneFractions.Length == 0) return;

        double lo = r.SceneLoEv, hi = Math.Max(r.SceneLoEv + 1, r.SceneHiEv);
        double X(double ev) => Math.Clamp((ev - lo) / (hi - lo), 0, 1) * w;

        double wx0 = X(r.MediumShadowEv), wx1 = X(r.MediumHighlightEv);
        dc.DrawRectangle(WindowBrush, null, new Rect(wx0, 2, Math.Max(1, wx1 - wx0), h - 4));
        dc.DrawLine(BoundaryPen, new Point(wx0, 0), new Point(wx0, h));
        dc.DrawLine(BoundaryPen, new Point(wx1, 0), new Point(wx1, h));

        double maxF = Math.Max(1e-5, r.SceneFractions.Max());
        DrawHist(dc, r.SceneFractions, HistBrush, w, h, maxF);
        if (r.PlacedFractions is { Length: > 0 })
            DrawHist(dc, r.PlacedFractions, PlacedBrush, w, h, maxF);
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
