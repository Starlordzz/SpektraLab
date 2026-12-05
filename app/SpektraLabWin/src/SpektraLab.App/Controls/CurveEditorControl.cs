using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;

namespace SpektraLab.App.Controls;

public sealed class CurveEditorControl : PlotControl
{
    public static readonly DependencyProperty ChannelProperty = DependencyProperty.Register(
        nameof(Channel), typeof(CurveChannel), typeof(CurveEditorControl),
        new FrameworkPropertyMetadata(CurveChannel.Rgb, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CurveSetProperty = DependencyProperty.Register(
        nameof(CurveSet), typeof(CurveSet), typeof(CurveEditorControl),
        new FrameworkPropertyMetadata(new CurveSet(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsSceneCurveProperty = DependencyProperty.Register(
        nameof(IsSceneCurve), typeof(bool), typeof(CurveEditorControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public CurveChannel Channel { get => (CurveChannel)GetValue(ChannelProperty); set => SetValue(ChannelProperty, value); }
    public CurveSet CurveSet { get => (CurveSet)GetValue(CurveSetProperty); set => SetValue(CurveSetProperty, value); }
    public bool IsSceneCurve { get => (bool)GetValue(IsSceneCurveProperty); set => SetValue(IsSceneCurveProperty, value); }

    public event Action<CurveSet>? CurveChanged;
    public event Action? GestureStarted;
    public event Action? GestureEnded;
    public bool IsDragging => _inGesture;

    private int _dragIdx = -1;
    private int _selectedIdx = -1;
    private bool _inGesture;
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        var gridPen = new Pen(TranslucentBrush("BrushTextPrimary", 0.15), 1);
        var diagonal = new Pen(TranslucentBrush("BrushTextPrimary", 0.25), 1);
        dc.DrawRoundedRectangle(ThemeBrush("BrushPlot"), gridPen, new Rect(0, 0, w, h), 4, 4);
        for (int i = 1; i < 4; i++)
        {
            dc.DrawLine(gridPen, new Point(w * i / 4, 0), new Point(w * i / 4, h));
            dc.DrawLine(gridPen, new Point(0, h * i / 4), new Point(w, h * i / 4));
        }
        dc.DrawLine(diagonal, new Point(0, h), new Point(w, 0));

        var pts = CurveSet.Points(Channel);
        var tbl = CurveMath.SampleTable(pts, 128);
        var curveBrush = Channel switch
        {
            CurveChannel.R => new SolidColorBrush(Color.FromRgb(235, 92, 92)),
            CurveChannel.G => new SolidColorBrush(Color.FromRgb(92, 214, 130)),
            CurveChannel.B => new SolidColorBrush(Color.FromRgb(92, 150, 240)),
            CurveChannel.Luma => ThemeBrush("BrushAccent"),
            _ => ThemeBrush("BrushTextPrimary")
        };
        var pen = new Pen(curveBrush, 1.8);

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            for (int i = 0; i < tbl.Length; i++)
            {
                double x = (double)i / (tbl.Length - 1) * w;
                double y = (1.0 - tbl[i]) * h;
                if (i == 0) ctx.BeginFigure(new Point(x, y), false, false);
                else ctx.LineTo(new Point(x, y), true, true);
            }
        }
        geom.Freeze();
        dc.DrawGeometry(null, pen, geom);

        int activeIdx = _dragIdx >= 0 && _dragIdx < pts.Count ? _dragIdx : (_selectedIdx >= 0 && _selectedIdx < pts.Count ? _selectedIdx : -1);
        var ptPen = new Pen(Brushes.Black, 1);
        var activePen = new Pen(ThemeBrush("BrushAccent"), 1.6);
        for (int i = 0; i < pts.Count; i++)
        {
            var pt = pts[i];
            bool isActive = i == activeIdx;
            double r = isActive ? 5.5 : 4.5;
            dc.DrawEllipse(curveBrush, isActive ? activePen : ptPen, new Point(pt.X * w, (1.0 - pt.Y) * h), r, r);
        }

        if (activeIdx >= 0)
        {
            var active = pts[activeIdx];
            string readout = IsSceneCurve
                ? $"{FormatEv(active.X)} EV → {FormatEv(active.Y)} EV"
                : $"{Math.Round(active.X * 255):0} → {Math.Round(active.Y * 255):0}";
            var ft = new FormattedText(
                readout,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),
                11,
                ThemeBrush("BrushTextSecondary"),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(ft, new Point(6, 4));
        }
    }

    private static string FormatEv(double unit)
    {
        double ev = (unit * 2.0 - 1.0) * FilmParams.SceneCurveStops;
        return ev.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture).Replace('-', '−');
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        double w = Math.Max(1, ActualWidth), h = Math.Max(1, ActualHeight);
        var pos = e.GetPosition(this);
        double nx = Math.Clamp(pos.X / w, 0.0, 1.0);
        double ny = Math.Clamp(1.0 - pos.Y / h, 0.0, 1.0);

        var pts = CurveMath.Normalized(CurveSet.Points(Channel));
        int hit = -1;
        double bestDist = 14.0;
        for (int i = 0; i < pts.Count; i++)
        {
            double d = double.Hypot((pts[i].X * w) - pos.X, ((1.0 - pts[i].Y) * h) - pos.Y);
            if (d < bestDist) { bestDist = d; hit = i; }
        }

        if (hit >= 0)
        {
            if (e.ClickCount == 2 && hit > 0 && hit < pts.Count - 1)
            {
                pts.RemoveAt(hit);
                _selectedIdx = -1;
                UpdatePoints(pts);
                e.Handled = true;
                return;
            }
            _dragIdx = hit;
            _selectedIdx = hit;
            _inGesture = true;
            GestureStarted?.Invoke();
        }
        else
        {
            int nearX = pts.FindIndex(p => Math.Abs(p.X - nx) < 0.012);
            if (nearX >= 0)
            {
                _dragIdx = nearX;
                _selectedIdx = nearX;
                pts[nearX] = new CurvePoint(pts[nearX].X, ny);
                _inGesture = true;
                GestureStarted?.Invoke();
                UpdatePoints(pts);
            }
            else
            {
                pts.Add(new CurvePoint(nx, ny));
                pts = CurveMath.Normalized(pts);
                int bestIdx = 0;
                double bestXDiff = double.MaxValue;
                for (int i = 0; i < pts.Count; i++)
                {
                    double diff = Math.Abs(pts[i].X - nx);
                    if (diff < bestXDiff) { bestXDiff = diff; bestIdx = i; }
                }
                _dragIdx = bestIdx;
                _selectedIdx = bestIdx;
                _inGesture = true;
                GestureStarted?.Invoke();
                UpdatePoints(pts);
            }
        }

        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        double w = Math.Max(1, ActualWidth), h = Math.Max(1, ActualHeight);
        var pos = e.GetPosition(this);
        var pts = CurveMath.Normalized(CurveSet.Points(Channel));
        if (pts.Count <= 2) return;
        int hit = pts.FindIndex(p => double.Hypot(p.X * w - pos.X, (1.0 - p.Y) * h - pos.Y) < 14.0);
        if (hit > 0 && hit < pts.Count - 1)
        {
            pts.RemoveAt(hit);
            _selectedIdx = -1;
            UpdatePoints(pts);
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragIdx < 0) return;
        double w = Math.Max(1, ActualWidth), h = Math.Max(1, ActualHeight);
        var pos = e.GetPosition(this);
        double nx = Math.Clamp(pos.X / w, 0.0, 1.0);
        double ny = Math.Clamp(1.0 - pos.Y / h, 0.0, 1.0);

        var pts = CurveMath.Normalized(CurveSet.Points(Channel));
        if (_dragIdx >= pts.Count) return;

        const double minGap = 0.002;
        double minX = _dragIdx == 0 ? 0.0 : pts[_dragIdx - 1].X + minGap;
        double maxX = _dragIdx == pts.Count - 1 ? 1.0 : pts[_dragIdx + 1].X - minGap;
        if (minX > maxX)
        {
            double mid = _dragIdx > 0 && _dragIdx < pts.Count - 1
                ? 0.5 * (pts[_dragIdx - 1].X + pts[_dragIdx + 1].X)
                : Math.Clamp(pts[_dragIdx].X, 0.0, 1.0);
            minX = maxX = mid;
        }
        pts[_dragIdx] = new CurvePoint(Math.Clamp(nx, minX, maxX), ny);
        UpdatePoints(pts);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_inGesture)
        {
            _inGesture = false;
            _dragIdx = -1;
            ReleaseMouseCapture();
            GestureEnded?.Invoke();
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_inGesture)
        {
            _inGesture = false;
            _dragIdx = -1;
            GestureEnded?.Invoke();
        }
    }

    private void UpdatePoints(List<CurvePoint> pts)
    {
        var next = CurveSet.WithPoints(Channel, pts);
        SetCurrentValue(CurveSetProperty, next);
        CurveChanged?.Invoke(next);
    }
}
