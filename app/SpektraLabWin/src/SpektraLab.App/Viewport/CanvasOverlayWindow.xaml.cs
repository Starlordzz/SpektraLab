using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using SpektraLab.Core.Model;

namespace SpektraLab.App.Viewport;

public enum CanvasInteractionTool
{
    Navigate,
    SplitCompare,
    Crop,
    Eyedropper,
    Brush,
    Eraser,
    LinearGradient,
    RadialGradient,
    SpotRepair,
    Watermark
}

/// <summary>
/// Owned transparent WPF overlay aligned over <see cref="D3D11ViewportHost"/> to bypass HwndHost airspace
/// for crisp vector handles (split wipe, crop, brush cursor, gradients, repair spots, watermarks) and unified pointer input.
/// </summary>
public partial class CanvasOverlayWindow : Window
{
    private Window? _ownerWindow;
    private FrameworkElement? _targetElement;
    private bool _shouldBeVisible;

    private bool _dragging;
    private Point _dragLast;
    private Point _dragStartNorm;
    private string _activeHandle = "";
    private List<MaskStrokePoint> _liveStroke = [];

    public CanvasInteractionTool Tool { get; set; } = CanvasInteractionTool.Navigate;
    public CompareMode CompareMode { get; set; } = CompareMode.Off;
    public double SplitPos { get; set; } = 0.5;
    public CropRect CropRect { get; set; } = CropRect.Identity;
    public double BrushRadiusNorm { get; set; } = 0.04;
    public LinearGradientMask? ActiveLinear { get; set; }
    public RadialGradientMask? ActiveRadial { get; set; }
    public IReadOnlyList<RepairSpot> RepairSpots { get; set; } = [];
    public IReadOnlyList<WatermarkPlacement> Watermarks { get; set; } = [];
    public int SelectedWatermarkIdx { get; set; } = -1;

    public event Action<double, double>? PanDelta;
    public event Action<double>? ZoomDelta;
    public event Action? DoubleClickedCanvas;
    public event Action<double>? SplitPosChanged;
    public event Action<CropRect>? CropChanged;
    public event Action<double, double>? EyedropperSampled;
    public event Action<IReadOnlyList<MaskStrokePoint>, bool>? BrushStrokeCompleted;
    public event Action<LinearGradientMask>? LinearGradientUpdated;
    public event Action<RadialGradientMask>? RadialGradientUpdated;
    public event Action<double, double>? RepairSpotPlaced;
    public event Action<int, double, double>? WatermarkMovedNormalized;

    public CanvasOverlayWindow()
    {
        InitializeComponent();
    }

    public void AttachTo(Window owner, FrameworkElement hostElement)
    {
        _ownerWindow = owner;
        _targetElement = hostElement;

        owner.Loaded += (_, _) =>
        {
            if (Owner == null && _ownerWindow?.IsVisible == true)
                Owner = _ownerWindow;
        };
        owner.LocationChanged += (_, _) => SyncBounds();
        owner.SizeChanged += (_, _) => SyncBounds();
        owner.StateChanged += (_, _) => SyncBounds();
        hostElement.SizeChanged += (_, _) => SyncBounds();
    }

    public void SetOverlayActive(bool active)
    {
        _shouldBeVisible = active;
        SyncBounds();
    }

    public void SyncBounds()
    {
        if (_ownerWindow == null || _targetElement == null ||
            !_shouldBeVisible ||
            !_ownerWindow.IsVisible ||
            _ownerWindow.WindowState == WindowState.Minimized ||
            !_targetElement.IsVisible ||
            _targetElement.ActualWidth < 8 ||
            _targetElement.ActualHeight < 8)
        {
            if (IsVisible) Hide();
            return;
        }

        try
        {
            if (Owner == null) Owner = _ownerWindow;
            var topLeftPx = _targetElement.PointToScreen(new Point(0, 0));
            var dpi = VisualTreeHelper.GetDpi(_ownerWindow);
            Left = topLeftPx.X / dpi.DpiScaleX;
            Top = topLeftPx.Y / dpi.DpiScaleY;
            Width = _targetElement.ActualWidth;
            Height = _targetElement.ActualHeight;
            if (!IsVisible) Show();
            RedrawOverlays();
        }
        catch
        {
            // Element not yet connected to PresentationSource
        }
    }

    public void RedrawOverlays()
    {
        OverlayCanvas.Children.Clear();
        double w = OverlayCanvas.ActualWidth, h = OverlayCanvas.ActualHeight;
        if (w < 4 || h < 4) return;

        // Compare split divider line
        if (CompareMode == CompareMode.SplitWipe)
        {
            double sx = w * Math.Clamp(SplitPos, 0.02, 0.98);
            var line = new Line
            {
                X1 = sx, Y1 = 0, X2 = sx, Y2 = h,
                Stroke = new SolidColorBrush(Color.FromArgb(220, 224, 138, 60)),
                StrokeThickness = 1.5
            };
            OverlayCanvas.Children.Add(line);
            var knob = new Ellipse
            {
                Width = 14, Height = 14,
                Fill = new SolidColorBrush(Color.FromRgb(224, 138, 60)),
                Stroke = Brushes.Black, StrokeThickness = 1.2
            };
            Canvas.SetLeft(knob, sx - 7);
            Canvas.SetTop(knob, h * 0.5 - 7);
            OverlayCanvas.Children.Add(knob);
        }

        // Crop guide rectangle & corner handles
        if (Tool == CanvasInteractionTool.Crop)
        {
            double x = CropRect.X * w, y = CropRect.Y * h, cw = CropRect.W * w, ch = CropRect.H * h;
            var border = new Rectangle
            {
                Width = Math.Max(4, cw), Height = Math.Max(4, ch),
                Stroke = new SolidColorBrush(Color.FromRgb(241, 239, 234)),
                StrokeThickness = 1.5
            };
            Canvas.SetLeft(border, x);
            Canvas.SetTop(border, y);
            OverlayCanvas.Children.Add(border);

            var thirdsPen = new SolidColorBrush(Color.FromArgb(110, 241, 239, 234));
            for (int i = 1; i <= 2; i++)
            {
                OverlayCanvas.Children.Add(new Line { X1 = x + cw * i / 3.0, Y1 = y, X2 = x + cw * i / 3.0, Y2 = y + ch, Stroke = thirdsPen, StrokeThickness = 1 });
                OverlayCanvas.Children.Add(new Line { X1 = x, Y1 = y + ch * i / 3.0, X2 = x + cw, Y2 = y + ch * i / 3.0, Stroke = thirdsPen, StrokeThickness = 1 });
            }

            foreach (var (hx, hy) in new[] { (x, y), (x + cw, y), (x, y + ch), (x + cw, y + ch) })
            {
                var hdl = new Rectangle { Width = 10, Height = 10, Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = 1 };
                Canvas.SetLeft(hdl, hx - 5);
                Canvas.SetTop(hdl, hy - 5);
                OverlayCanvas.Children.Add(hdl);
            }
        }

        // Brush stroke live polyline
        if (_liveStroke.Count > 1)
        {
            var poly = new Polyline
            {
                Stroke = Tool == CanvasInteractionTool.Eraser ? Brushes.Cyan : new SolidColorBrush(Color.FromArgb(200, 224, 64, 64)),
                StrokeThickness = Math.Max(2, BrushRadiusNorm * Math.Max(w, h) * 0.5),
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            foreach (var pt in _liveStroke)
                poly.Points.Add(new Point(pt.X * w, pt.Y * h));
            OverlayCanvas.Children.Add(poly);
        }

        // Linear/Radial gradient gizmo
        if (Tool == CanvasInteractionTool.LinearGradient && ActiveLinear is { } lg)
        {
            OverlayCanvas.Children.Add(new Line
            {
                X1 = lg.StartX * w, Y1 = lg.StartY * h,
                X2 = lg.EndX * w, Y2 = lg.EndY * h,
                Stroke = new SolidColorBrush(Color.FromRgb(224, 138, 60)),
                StrokeThickness = 1.5,
                StrokeDashArray = [4, 2]
            });
            DrawPin(lg.StartX * w, lg.StartY * h, Color.FromRgb(224, 138, 60));
            DrawPin(lg.EndX * w, lg.EndY * h, Color.FromRgb(241, 239, 234));
        }

        if (Tool == CanvasInteractionTool.RadialGradient && ActiveRadial is { } rg)
        {
            var ell = new Ellipse
            {
                Width = Math.Max(8, rg.RadiusX * 2 * w),
                Height = Math.Max(8, rg.RadiusY * 2 * h),
                Stroke = new SolidColorBrush(Color.FromRgb(224, 138, 60)),
                StrokeThickness = 1.5,
                StrokeDashArray = [4, 2]
            };
            Canvas.SetLeft(ell, rg.CenterX * w - rg.RadiusX * w);
            Canvas.SetTop(ell, rg.CenterY * h - rg.RadiusY * h);
            OverlayCanvas.Children.Add(ell);
            DrawPin(rg.CenterX * w, rg.CenterY * h, Color.FromRgb(224, 138, 60));
        }

        // Spot repair pins
        if (Tool == CanvasInteractionTool.SpotRepair)
        {
            foreach (var s in RepairSpots)
            {
                double r = Math.Max(5, s.Radius * Math.Min(w, h));
                var c = new Ellipse { Width = r * 2, Height = r * 2, Stroke = Brushes.LightGreen, StrokeThickness = 1.3 };
                Canvas.SetLeft(c, s.X0 * w - r);
                Canvas.SetTop(c, s.Y0 * h - r);
                OverlayCanvas.Children.Add(c);
            }
        }

        // Watermark placement boxes
        if (Tool == CanvasInteractionTool.Watermark)
        {
            for (int i = 0; i < Watermarks.Count; i++)
            {
                var wm = Watermarks[i];
                if (!wm.On) continue;
                var (cx, cy) = WatermarkGeometry.CenterOnCanvas(wm, w, h);
                double bw = wm.Size * Math.Min(w, h);
                double bh = Math.Max(20, bw * 0.25);
                var box = new Rectangle
                {
                    Width = bw, Height = bh,
                    Stroke = i == SelectedWatermarkIdx ? Brushes.Orange : Brushes.White,
                    StrokeThickness = i == SelectedWatermarkIdx ? 2 : 1,
                    StrokeDashArray = [3, 2]
                };
                Canvas.SetLeft(box, cx - bw * 0.5);
                Canvas.SetTop(box, cy - bh * 0.5);
                OverlayCanvas.Children.Add(box);
            }
        }
    }

    private void DrawPin(double x, double y, Color col)
    {
        var el = new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(col), Stroke = Brushes.Black, StrokeThickness = 1 };
        Canvas.SetLeft(el, x - 5);
        Canvas.SetTop(el, y - 5);
        OverlayCanvas.Children.Add(el);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        _ownerWindow?.Focus();
        double w = Math.Max(1, OverlayCanvas.ActualWidth), h = Math.Max(1, OverlayCanvas.ActualHeight);
        var pos = e.GetPosition(OverlayCanvas);
        double nx = Math.Clamp(pos.X / w, 0, 1), ny = Math.Clamp(pos.Y / h, 0, 1);

        if (e.ClickCount == 2 && Tool == CanvasInteractionTool.Navigate)
        {
            DoubleClickedCanvas?.Invoke();
            e.Handled = true;
            return;
        }

        _dragging = true;
        _dragLast = pos;
        _dragStartNorm = new Point(nx, ny);
        OverlayCanvas.CaptureMouse();

        if (CompareMode == CompareMode.SplitWipe && Math.Abs(nx - SplitPos) < 0.025)
        {
            _activeHandle = "split";
            return;
        }

        switch (Tool)
        {
            case CanvasInteractionTool.Eyedropper:
                EyedropperSampled?.Invoke(nx, ny);
                _dragging = false;
                OverlayCanvas.ReleaseMouseCapture();
                break;
            case CanvasInteractionTool.Crop:
                _activeHandle = HitCropCorner(nx, ny);
                break;
            case CanvasInteractionTool.Brush or CanvasInteractionTool.Eraser:
                _liveStroke = [new MaskStrokePoint(nx, ny)];
                RedrawOverlays();
                break;
            case CanvasInteractionTool.SpotRepair:
                RepairSpotPlaced?.Invoke(nx, ny);
                _dragging = false;
                OverlayCanvas.ReleaseMouseCapture();
                break;
        }
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        double w = Math.Max(1, OverlayCanvas.ActualWidth), h = Math.Max(1, OverlayCanvas.ActualHeight);
        var pos = e.GetPosition(OverlayCanvas);
        double nx = Math.Clamp(pos.X / w, 0, 1), ny = Math.Clamp(pos.Y / h, 0, 1);

        if (_activeHandle == "split")
        {
            SplitPos = Math.Clamp(nx, 0.02, 0.98);
            SplitPosChanged?.Invoke(SplitPos);
            RedrawOverlays();
            return;
        }

        switch (Tool)
        {
            case CanvasInteractionTool.Navigate:
                PanDelta?.Invoke((pos.X - _dragLast.X) / w * 2.0, -(pos.Y - _dragLast.Y) / h * 2.0);
                _dragLast = pos;
                break;
            case CanvasInteractionTool.Crop:
                UpdateCropDrag(nx, ny);
                RedrawOverlays();
                break;
            case CanvasInteractionTool.Brush or CanvasInteractionTool.Eraser:
                _liveStroke.Add(new MaskStrokePoint(nx, ny));
                RedrawOverlays();
                break;
            case CanvasInteractionTool.LinearGradient:
                var lg = new LinearGradientMask(_dragStartNorm.X, _dragStartNorm.Y, nx, ny);
                ActiveLinear = lg;
                LinearGradientUpdated?.Invoke(lg);
                RedrawOverlays();
                break;
            case CanvasInteractionTool.RadialGradient:
                double rx = Math.Clamp(Math.Abs(nx - _dragStartNorm.X), 0.03, 0.95);
                double ry = Math.Clamp(Math.Abs(ny - _dragStartNorm.Y), 0.03, 0.95);
                var rg = new RadialGradientMask(_dragStartNorm.X, _dragStartNorm.Y, rx, ry);
                ActiveRadial = rg;
                RadialGradientUpdated?.Invoke(rg);
                RedrawOverlays();
                break;
            case CanvasInteractionTool.Watermark:
                if (SelectedWatermarkIdx >= 0)
                    WatermarkMovedNormalized?.Invoke(SelectedWatermarkIdx, nx, ny);
                RedrawOverlays();
                break;
        }
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        _activeHandle = "";
        OverlayCanvas.ReleaseMouseCapture();

        if (Tool is CanvasInteractionTool.Brush or CanvasInteractionTool.Eraser && _liveStroke.Count > 0)
        {
            var finished = _liveStroke.ToList();
            _liveStroke.Clear();
            BrushStrokeCompleted?.Invoke(finished, Tool == CanvasInteractionTool.Eraser);
            RedrawOverlays();
        }
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        double factor = e.Delta > 0 ? 1.15 : 1.0 / 1.15;
        ZoomDelta?.Invoke(factor);
        e.Handled = true;
    }

    private string HitCropCorner(double nx, double ny)
    {
        double x0 = CropRect.X, y0 = CropRect.Y, x1 = CropRect.X + CropRect.W, y1 = CropRect.Y + CropRect.H;
        const double tol = 0.04;
        if (double.Hypot(nx - x0, ny - y0) < tol) return "tl";
        if (double.Hypot(nx - x1, ny - y0) < tol) return "tr";
        if (double.Hypot(nx - x0, ny - y1) < tol) return "bl";
        if (double.Hypot(nx - x1, ny - y1) < tol) return "br";
        return "move";
    }

    private void UpdateCropDrag(double nx, double ny)
    {
        var r = CropRect;
        const double minSz = 0.08;
        switch (_activeHandle)
        {
            case "tl":
                double newX = Math.Clamp(nx, 0, r.X + r.W - minSz);
                double newY = Math.Clamp(ny, 0, r.Y + r.H - minSz);
                CropRect = new CropRect(newX, newY, r.X + r.W - newX, r.Y + r.H - newY);
                break;
            case "tr":
                double newW = Math.Clamp(nx - r.X, minSz, 1 - r.X);
                double newYT = Math.Clamp(ny, 0, r.Y + r.H - minSz);
                CropRect = new CropRect(r.X, newYT, newW, r.Y + r.H - newYT);
                break;
            case "bl":
                double newXL = Math.Clamp(nx, 0, r.X + r.W - minSz);
                double newH = Math.Clamp(ny - r.Y, minSz, 1 - r.Y);
                CropRect = new CropRect(newXL, r.Y, r.X + r.W - newXL, newH);
                break;
            case "br":
                CropRect = new CropRect(r.X, r.Y, Math.Clamp(nx - r.X, minSz, 1 - r.X), Math.Clamp(ny - r.Y, minSz, 1 - r.Y));
                break;
            default:
                double dx = nx - _dragStartNorm.X, dy = ny - _dragStartNorm.Y;
                _dragStartNorm = new Point(nx, ny);
                CropRect = new CropRect(Math.Clamp(r.X + dx, 0, 1 - r.W), Math.Clamp(r.Y + dy, 0, 1 - r.H), r.W, r.H);
                break;
        }
        CropChanged?.Invoke(CropRect);
    }
}
