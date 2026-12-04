using System.Windows;
using System.Windows.Media;

namespace SpektraLab.App.Controls;

public sealed class HistogramView : PlotControl
{
    public static readonly DependencyProperty BinsProperty = DependencyProperty.Register(
        nameof(Bins), typeof(uint[]), typeof(HistogramView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public uint[]? Bins { get => (uint[]?)GetValue(BinsProperty); set => SetValue(BinsProperty, value); }

    private static readonly Brush RedFill = new SolidColorBrush(Color.FromArgb(90, 224, 82, 82));
    private static readonly Brush GreenFill = new SolidColorBrush(Color.FromArgb(90, 82, 196, 120));
    private static readonly Brush BlueFill = new SolidColorBrush(Color.FromArgb(90, 82, 136, 224));

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 2 || h <= 2) return;

        var gridPen = new Pen(TranslucentBrush("BrushTextPrimary", 0.2), 1);
        dc.DrawRoundedRectangle(ThemeBrush("BrushPlot"), gridPen, new Rect(0, 0, w, h), 4, 4);
        for (int g = 1; g < 4; g++)
        {
            double x = w * g / 4.0;
            dc.DrawLine(gridPen, new Point(x, 0), new Point(x, h));
        }

        uint[]? bins = Bins;
        if (bins == null || bins.Length < 1024) return;

        // Find smooth percentile ceiling across interior bins (exclude extreme 0 & 255 spikes)
        uint peak = 1;
        for (int ch = 0; ch < 4; ch++)
        {
            int off = ch * 256;
            for (int i = 2; i < 254; i++)
                peak = Math.Max(peak, bins[off + i]);
        }
        double scale = (h - 6) / Math.Max(1.0, peak);

        DrawChannel(dc, bins, 0, RedFill, null, w, h, scale);
        DrawChannel(dc, bins, 256, GreenFill, null, w, h, scale);
        DrawChannel(dc, bins, 512, BlueFill, null, w, h, scale);
        DrawChannel(dc, bins, 768, TranslucentBrush("BrushTextPrimary", 0.18),
            new Pen(ThemeBrush("BrushTextSecondary"), 1.2), w, h, scale);
    }

    private static void DrawChannel(DrawingContext dc, uint[] bins, int offset, Brush fill, Pen? stroke, double w, double h, double scale)
    {
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(new Point(0, h), isFilled: true, isClosed: true);
            for (int i = 0; i < 256; i++)
            {
                double x = i / 255.0 * w;
                double y = h - Math.Min(h - 3, bins[offset + i] * scale);
                ctx.LineTo(new Point(x, y), isStroked: stroke != null, isSmoothJoin: true);
            }
            ctx.LineTo(new Point(w, h), isStroked: false, isSmoothJoin: false);
        }
        geom.Freeze();
        dc.DrawGeometry(fill, stroke, geom);
    }
}
