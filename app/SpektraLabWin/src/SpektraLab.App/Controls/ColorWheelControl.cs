using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpektraLab.App.Controls;

public sealed class ColorWheelControl : PlotControl
{
    public static readonly DependencyProperty HueDegProperty = DependencyProperty.Register(
        nameof(HueDeg), typeof(double), typeof(ColorWheelControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SaturationProperty = DependencyProperty.Register(
        nameof(Saturation), typeof(double), typeof(ColorWheelControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double HueDeg { get => (double)GetValue(HueDegProperty); set => SetValue(HueDegProperty, value); }
    public double Saturation { get => (double)GetValue(SaturationProperty); set => SetValue(SaturationProperty, value); }

    public event Action<double, double>? WheelChanged;
    public event Action? GestureStarted;
    public event Action? GestureEnded;
    public bool IsDragging => _dragging;

    private static WriteableBitmap? _wheelBmp;
    private bool _dragging;

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 12) return;

        EnsureWheelBitmap();
        double ox = (ActualWidth - size) * 0.5;
        double oy = (ActualHeight - size) * 0.5;
        dc.DrawImage(_wheelBmp!, new Rect(ox, oy, size, size));

        double r = size * 0.5 - 2;
        double cx = ActualWidth * 0.5;
        double cy = ActualHeight * 0.5;
        dc.DrawEllipse(null, new Pen(ThemeBrush("BrushBorderStrong"), 1), new Point(cx, cy), r, r);

        double rad = HueDeg * Math.PI / 180.0;
        double px = cx + Math.Cos(rad) * Math.Clamp(Saturation, 0, 1) * r;
        double py = cy - Math.Sin(rad) * Math.Clamp(Saturation, 0, 1) * r;
        dc.DrawEllipse(ThemeBrush("BrushSelection"), new Pen(Brushes.Black, 1.5), new Point(px, py), 4.5, 4.5);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            SetCurrentValue(HueDegProperty, 0.0);
            SetCurrentValue(SaturationProperty, 0.0);
            WheelChanged?.Invoke(0.0, 0.0);
            e.Handled = true;
            return;
        }
        _dragging = true;
        GestureStarted?.Invoke();
        CaptureMouse();
        UpdateFromPointer(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging) UpdateFromPointer(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            ReleaseMouseCapture();
            GestureEnded?.Invoke();
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_dragging)
        {
            _dragging = false;
            GestureEnded?.Invoke();
        }
    }

    private void UpdateFromPointer(Point pt)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        double r = Math.Max(4.0, size * 0.5 - 2);
        double dx = pt.X - ActualWidth * 0.5;
        double dy = ActualHeight * 0.5 - pt.Y;
        double sat = Math.Clamp(double.Hypot(dx, dy) / r, 0.0, 1.0);
        double deg = Math.Atan2(dy, dx) * 180.0 / Math.PI;
        if (deg < 0) deg += 360.0;
        SetCurrentValue(HueDegProperty, deg);
        SetCurrentValue(SaturationProperty, sat);
        WheelChanged?.Invoke(deg, sat);
    }

    private static void EnsureWheelBitmap()
    {
        if (_wheelBmp != null) return;
        const int sz = 128;
        var wb = new WriteableBitmap(sz, sz, 96, 96, PixelFormats.Bgra32, null);
        var px = new byte[sz * sz * 4];
        double half = sz * 0.5;
        for (int y = 0; y < sz; y++)
        {
            double dy = half - (y + 0.5);
            for (int x = 0; x < sz; x++)
            {
                double dx = (x + 0.5) - half;
                double dist = double.Hypot(dx, dy) / (half - 1.5);
                int idx = (y * sz + x) * 4;
                if (dist > 1.0)
                {
                    px[idx + 3] = 0;
                    continue;
                }
                double h = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                if (h < 0) h += 360.0;
                var (r, g, b) = HsvToRgb(h, dist, 0.55);
                px[idx + 0] = (byte)(b * 255);
                px[idx + 1] = (byte)(g * 255);
                px[idx + 2] = (byte)(r * 255);
                px[idx + 3] = dist > 0.96 ? (byte)((1.0 - (dist - 0.96) / 0.04) * 255) : (byte)255;
            }
        }
        wb.WritePixels(new Int32Rect(0, 0, sz, sz), px, sz * 4, 0);
        wb.Freeze();
        _wheelBmp = wb;
    }

    private static (double R, double G, double B) HsvToRgb(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c;
        (double r1, double g1, double b1) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return (r1 + m, g1 + m, b1 + m);
    }
}
