using System.Runtime.InteropServices;
using System.Windows.Interop;
using SpektraLab.Core.Interop;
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
    private string? _notice;
    private bool _noticeIsError;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);

    public SpkViewState PictureView { get; set; }
    public PixelSize PictureSize { get; set; }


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
    public event Action? EditGestureStarted;
    public event Action? EditGestureEnded;
    private bool _editGesture;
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
        owner.DpiChanged += (_, _) => Dispatcher.BeginInvoke(SyncBounds);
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
            var bottomRightPx = _targetElement.PointToScreen(new Point(_targetElement.ActualWidth, _targetElement.ActualHeight));
            if (!IsVisible) Show();
            const uint keepZOrderAndActivation = 0x0004 | 0x0010;
            _ = SetWindowPos(new WindowInteropHelper(this).Handle, 0,
                (int)Math.Round(topLeftPx.X), (int)Math.Round(topLeftPx.Y),
                (int)Math.Round(bottomRightPx.X - topLeftPx.X), (int)Math.Round(bottomRightPx.Y - topLeftPx.Y),
                keepZOrderAndActivation);
            RedrawOverlays();
        }
        catch
        {
            // Element not yet connected to PresentationSource
        }
    }

    public void SetNotice(string? text, bool error)
    {
        _notice = text;
        _noticeIsError = error;
    }

    public Rect CurrentPhotoBounds =>
        PhotoBounds(Math.Max(1, OverlayCanvas.ActualWidth), Math.Max(1, OverlayCanvas.ActualHeight), rightSide: true);

    private Brush ThemeBrush(string key, Color fallback) =>
        TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);

    private bool TryToFrameUv(double cropU, double cropV, out double frameU, out double frameV) =>
        ViewportCoordinateMapper.TryCropUvToFrameUv(cropU, cropV, PictureView, PictureSize, out frameU, out frameV);

    private Point FrameUvToPhotoPoint(double frameU, double frameV, double photoW, double photoH)
    {
        var (cu, cv) = ViewportCoordinateMapper.FrameUvToCropUv(frameU, frameV, PictureView, PictureSize);
        return new Point(cu * photoW, cv * photoH);
    }

    private Rect PhotoBounds(double width, double height, bool rightSide)
    {
        if (PictureSize.Width <= 0 || PictureSize.Height <= 0) return new Rect(0, 0, width, height);
        var state = PictureView;
        bool odd = (state.RotateSteps & 1) != 0;
        double pictureWidth = (odd ? PictureSize.Height : PictureSize.Width) * Math.Max(0.001, state.CropW);
        double pictureHeight = (odd ? PictureSize.Width : PictureSize.Height) * Math.Max(0.001, state.CropH);
        bool split = CompareMode == CompareMode.SideBySide;
        double half = width / 2;
        double seam = 1.0 / VisualTreeHelper.GetDpi(this).DpiScaleX;
        double slotWidth = split ? Math.Max(1, half - seam) : width;
        double slotX = split && rightSide ? half + seam : 0;
        double fit = Math.Min(slotWidth / pictureWidth, height / pictureHeight);
        double scale = fit * (state.Zoom > 0 ? state.Zoom : 1);
        double w = pictureWidth * scale, h = pictureHeight * scale;
        return new Rect(slotX + (slotWidth - w) / 2 + state.PanX * w,
            (height - h) / 2 + state.PanY * h, w, h);
    }

    public void RedrawOverlays()
    {
        OverlayCanvas.Children.Clear();
        double w = OverlayCanvas.ActualWidth, h = OverlayCanvas.ActualHeight;
        if (w < 4 || h < 4) return;

        var accent = ThemeBrush("BrushAccent", Color.FromRgb(225, 169, 95));
        var selection = ThemeBrush("BrushSelection", Color.FromRgb(250, 248, 244));
        var success = ThemeBrush("BrushSuccess", Color.FromRgb(117, 196, 151));
        var halo = new SolidColorBrush(Color.FromArgb(185, 0, 0, 0));
        var haloThin = new SolidColorBrush(Color.FromArgb(145, 0, 0, 0));
        halo.Freeze();
        haloThin.Freeze();

        // Compare split divider line
        if (CompareMode == CompareMode.SplitWipe)
        {
            double sx = w * Math.Clamp(SplitPos, 0.02, 0.98);
            OverlayCanvas.Children.Add(new Line
            {
                X1 = sx, Y1 = 0, X2 = sx, Y2 = h,
                Stroke = halo,
                StrokeThickness = 3.0
            });
            OverlayCanvas.Children.Add(new Line
            {
                X1 = sx, Y1 = 0, X2 = sx, Y2 = h,
                Stroke = accent,
                StrokeThickness = 1.5
            });
            var knob = new Ellipse
            {
                Width = 14, Height = 14,
                Fill = accent,
                Stroke = halo, StrokeThickness = 1.2
            };
            Canvas.SetLeft(knob, sx - 7);
            Canvas.SetTop(knob, h * 0.5 - 7);
            OverlayCanvas.Children.Add(knob);
        }

        var photo = PhotoBounds(w, h, rightSide: true);
        double canvasWidth = w, canvasHeight = h;
        w = photo.Width;
        h = photo.Height;
        int firstHandle = OverlayCanvas.Children.Count;

        // Crop guide rectangle & corner handles
        if (Tool == CanvasInteractionTool.Crop)
        {
            double x = CropRect.X * w, y = CropRect.Y * h, cw = CropRect.W * w, ch = CropRect.H * h;
            var borderHalo = new Rectangle
            {
                Width = Math.Max(4, cw), Height = Math.Max(4, ch),
                Stroke = halo,
                StrokeThickness = 3.0
            };
            Canvas.SetLeft(borderHalo, x);
            Canvas.SetTop(borderHalo, y);
            OverlayCanvas.Children.Add(borderHalo);

            var border = new Rectangle
            {
                Width = Math.Max(4, cw), Height = Math.Max(4, ch),
                Stroke = selection,
                StrokeThickness = 1.5
            };
            Canvas.SetLeft(border, x);
            Canvas.SetTop(border, y);
            OverlayCanvas.Children.Add(border);

            var thirdsBrush = selection.CloneCurrentValue();
            thirdsBrush.Opacity = 0.6;
            thirdsBrush.Freeze();
            for (int i = 1; i <= 2; i++)
            {
                OverlayCanvas.Children.Add(new Line { X1 = x + cw * i / 3.0, Y1 = y, X2 = x + cw * i / 3.0, Y2 = y + ch, Stroke = haloThin, StrokeThickness = 2.0 });
                OverlayCanvas.Children.Add(new Line { X1 = x + cw * i / 3.0, Y1 = y, X2 = x + cw * i / 3.0, Y2 = y + ch, Stroke = thirdsBrush, StrokeThickness = 1.0 });
                OverlayCanvas.Children.Add(new Line { X1 = x, Y1 = y + ch * i / 3.0, X2 = x + cw, Y2 = y + ch * i / 3.0, Stroke = haloThin, StrokeThickness = 2.0 });
                OverlayCanvas.Children.Add(new Line { X1 = x, Y1 = y + ch * i / 3.0, X2 = x + cw, Y2 = y + ch * i / 3.0, Stroke = thirdsBrush, StrokeThickness = 1.0 });
            }

            foreach (var (hx, hy) in new[] { (x, y), (x + cw, y), (x, y + ch), (x + cw, y + ch) })
            {
                var hdl = new Rectangle { Width = 10, Height = 10, Fill = selection, Stroke = halo, StrokeThickness = 1.2 };
                Canvas.SetLeft(hdl, hx - 5);
                Canvas.SetTop(hdl, hy - 5);
                OverlayCanvas.Children.Add(hdl);
            }
        }

        // Brush stroke live polyline (projected from canonical frame UV)
        if (_liveStroke.Count > 1)
        {
            double thickness = Math.Max(2, BrushRadiusNorm * Math.Max(w, h) * 0.5);
            var strokeBrush = Tool == CanvasInteractionTool.Eraser
                ? ThemeBrush("BrushBorderStrong", Color.FromRgb(110, 195, 220))
                : ThemeBrush("BrushDanger", Color.FromRgb(232, 121, 107));
            var polyHalo = new Polyline
            {
                Stroke = haloThin,
                StrokeThickness = thickness + 2.0,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            var poly = new Polyline
            {
                Stroke = strokeBrush,
                StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            foreach (var pt in _liveStroke)
            {
                var p = FrameUvToPhotoPoint(pt.X, pt.Y, w, h);
                polyHalo.Points.Add(p);
                poly.Points.Add(p);
            }
            OverlayCanvas.Children.Add(polyHalo);
            OverlayCanvas.Children.Add(poly);
        }

        // Linear/Radial gradient gizmo (projected from canonical frame UV)
        if (Tool == CanvasInteractionTool.LinearGradient && ActiveLinear is { } lg)
        {
            var start = FrameUvToPhotoPoint(lg.StartX, lg.StartY, w, h);
            var end = FrameUvToPhotoPoint(lg.EndX, lg.EndY, w, h);
            OverlayCanvas.Children.Add(new Line
            {
                X1 = start.X, Y1 = start.Y,
                X2 = end.X, Y2 = end.Y,
                Stroke = halo,
                StrokeThickness = 3.0,
                StrokeDashArray = [4, 2]
            });
            OverlayCanvas.Children.Add(new Line
            {
                X1 = start.X, Y1 = start.Y,
                X2 = end.X, Y2 = end.Y,
                Stroke = accent,
                StrokeThickness = 1.5,
                StrokeDashArray = [4, 2]
            });
            DrawPin(start.X, start.Y, accent, halo);
            DrawPin(end.X, end.Y, selection, halo);
        }

        if (Tool == CanvasInteractionTool.RadialGradient && ActiveRadial is { } rg)
        {
            var center = FrameUvToPhotoPoint(rg.CenterX, rg.CenterY, w, h);
            var edgeX = FrameUvToPhotoPoint(rg.CenterX + rg.RadiusX, rg.CenterY, w, h);
            var edgeY = FrameUvToPhotoPoint(rg.CenterX, rg.CenterY + rg.RadiusY, w, h);
            double radX = Math.Max(4, Math.Max(Math.Abs(edgeX.X - center.X), Math.Abs(edgeY.X - center.X)));
            double radY = Math.Max(4, Math.Max(Math.Abs(edgeX.Y - center.Y), Math.Abs(edgeY.Y - center.Y)));

            var ellHalo = new Ellipse
            {
                Width = radX * 2,
                Height = radY * 2,
                Stroke = halo,
                StrokeThickness = 3.0,
                StrokeDashArray = [4, 2]
            };
            Canvas.SetLeft(ellHalo, center.X - radX);
            Canvas.SetTop(ellHalo, center.Y - radY);
            OverlayCanvas.Children.Add(ellHalo);

            var ell = new Ellipse
            {
                Width = radX * 2,
                Height = radY * 2,
                Stroke = accent,
                StrokeThickness = 1.5,
                StrokeDashArray = [4, 2]
            };
            Canvas.SetLeft(ell, center.X - radX);
            Canvas.SetTop(ell, center.Y - radY);
            OverlayCanvas.Children.Add(ell);
            DrawPin(center.X, center.Y, accent, halo);
        }

        // Spot repair pins (projected from canonical frame UV)
        if (Tool == CanvasInteractionTool.SpotRepair)
        {
            double fullScaleMin = Math.Min(
                w / Math.Max(0.001, PictureView.CropW > 0 ? PictureView.CropW : 1.0),
                h / Math.Max(0.001, PictureView.CropH > 0 ? PictureView.CropH : 1.0));
            foreach (var s in RepairSpots)
            {
                var p = FrameUvToPhotoPoint(s.X0, s.Y0, w, h);
                double r = Math.Max(5, s.Radius * fullScaleMin);
                var cHalo = new Ellipse { Width = r * 2, Height = r * 2, Stroke = halo, StrokeThickness = 2.6 };
                Canvas.SetLeft(cHalo, p.X - r);
                Canvas.SetTop(cHalo, p.Y - r);
                OverlayCanvas.Children.Add(cHalo);

                var c = new Ellipse { Width = r * 2, Height = r * 2, Stroke = success, StrokeThickness = 1.4 };
                Canvas.SetLeft(c, p.X - r);
                Canvas.SetTop(c, p.Y - r);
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
                var boxHalo = new Rectangle
                {
                    Width = bw, Height = bh,
                    Stroke = halo,
                    StrokeThickness = i == SelectedWatermarkIdx ? 3.5 : 2.5,
                    StrokeDashArray = [3, 2]
                };
                Canvas.SetLeft(boxHalo, cx - bw * 0.5);
                Canvas.SetTop(boxHalo, cy - bh * 0.5);
                OverlayCanvas.Children.Add(boxHalo);

                var box = new Rectangle
                {
                    Width = bw, Height = bh,
                    Stroke = i == SelectedWatermarkIdx ? accent : selection,
                    StrokeThickness = i == SelectedWatermarkIdx ? 2 : 1.2,
                    StrokeDashArray = [3, 2]
                };
                Canvas.SetLeft(box, cx - bw * 0.5);
                Canvas.SetTop(box, cy - bh * 0.5);
                OverlayCanvas.Children.Add(box);
            }
        }
        for (int index = firstHandle; index < OverlayCanvas.Children.Count; index++)
            OverlayCanvas.Children[index].RenderTransform = new TranslateTransform(photo.X, photo.Y);

        if (!string.IsNullOrWhiteSpace(_notice))
        {
            var status = new Border
            {
                Background = TryFindResource("BrushBgElevated") as Brush,
                BorderBrush = TryFindResource(_noticeIsError ? "BrushDanger" : "BrushBorderStrong") as Brush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(12, 6, 12, 6),
                MaxWidth = Math.Max(1, canvasWidth - 32),
                Child = new TextBlock
                {
                    Text = _notice,
                    Foreground = TryFindResource("BrushTextPrimary") as Brush,
                    TextWrapping = TextWrapping.Wrap
                }
            };
            status.Measure(new Size(status.MaxWidth, canvasHeight));
            Canvas.SetLeft(status, (canvasWidth - status.DesiredSize.Width) / 2);
            Canvas.SetTop(status, _noticeIsError ? Math.Max(0, canvasHeight - status.DesiredSize.Height - 12) : 12);
            OverlayCanvas.Children.Add(status);
        }
    }

    private void DrawPin(double x, double y, Brush fill, Brush stroke)
    {
        var el = new Ellipse { Width = 10, Height = 10, Fill = fill, Stroke = stroke, StrokeThickness = 1.2 };
        Canvas.SetLeft(el, x - 5);
        Canvas.SetTop(el, y - 5);
        OverlayCanvas.Children.Add(el);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        _ownerWindow?.Focus();
        double w = Math.Max(1, OverlayCanvas.ActualWidth), h = Math.Max(1, OverlayCanvas.ActualHeight);
        var pos = e.GetPosition(OverlayCanvas);
        var photo = PhotoBounds(w, h, rightSide: pos.X >= w / 2);
        bool onSplit = CompareMode == CompareMode.SplitWipe && Math.Abs(pos.X / w - SplitPos) < 0.025;
        if (!onSplit && Tool != CanvasInteractionTool.Navigate && !photo.Contains(pos)) return;
        double nx = Math.Clamp((pos.X - photo.X) / photo.Width, 0, 1);
        double ny = Math.Clamp((pos.Y - photo.Y) / photo.Height, 0, 1);

        if (e.ClickCount == 2 && Tool == CanvasInteractionTool.Navigate)
        {
            DoubleClickedCanvas?.Invoke();
            e.Handled = true;
            return;
        }

        double fx = nx, fy = ny;
        bool frameTool = !onSplit && Tool is CanvasInteractionTool.Eyedropper or CanvasInteractionTool.Brush
            or CanvasInteractionTool.Eraser or CanvasInteractionTool.LinearGradient
            or CanvasInteractionTool.RadialGradient or CanvasInteractionTool.SpotRepair;
        if (frameTool && !TryToFrameUv(nx, ny, out fx, out fy)) return;

        _dragging = true;
        _dragLast = pos;
        _dragStartNorm = frameTool ? new Point(fx, fy) : new Point(nx, ny);
        OverlayCanvas.CaptureMouse();

        if (onSplit)
        {
            _activeHandle = "split";
            return;
        }

        _editGesture = Tool is CanvasInteractionTool.Crop or CanvasInteractionTool.LinearGradient
            or CanvasInteractionTool.RadialGradient or CanvasInteractionTool.Watermark;
        if (_editGesture) EditGestureStarted?.Invoke();

        switch (Tool)
        {
            case CanvasInteractionTool.Eyedropper:
                EyedropperSampled?.Invoke(fx, fy);
                _dragging = false;
                OverlayCanvas.ReleaseMouseCapture();
                break;
            case CanvasInteractionTool.Crop:
                _activeHandle = HitCropCorner(nx, ny);
                break;
            case CanvasInteractionTool.Brush or CanvasInteractionTool.Eraser:
                _liveStroke = [new MaskStrokePoint(fx, fy)];
                RedrawOverlays();
                break;
            case CanvasInteractionTool.SpotRepair:
                RepairSpotPlaced?.Invoke(fx, fy);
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
        var photo = PhotoBounds(w, h, rightSide: _dragLast.X >= w / 2);
        double nx = Math.Clamp((pos.X - photo.X) / photo.Width, 0, 1);
        double ny = Math.Clamp((pos.Y - photo.Y) / photo.Height, 0, 1);

        if (_activeHandle == "split")
        {
            SplitPos = Math.Clamp(pos.X / w, 0.02, 0.98);
            SplitPosChanged?.Invoke(SplitPos);
            RedrawOverlays();
            return;
        }

        TryToFrameUv(nx, ny, out double rawFx, out double rawFy);
        double fx = Math.Clamp(rawFx, 0, 1);
        double fy = Math.Clamp(rawFy, 0, 1);

        switch (Tool)
        {
            case CanvasInteractionTool.Navigate:
                PanDelta?.Invoke((pos.X - _dragLast.X) / photo.Width, (pos.Y - _dragLast.Y) / photo.Height);
                _dragLast = pos;
                break;
            case CanvasInteractionTool.Crop:
                UpdateCropDrag(nx, ny);
                RedrawOverlays();
                break;
            case CanvasInteractionTool.Brush or CanvasInteractionTool.Eraser:
                _liveStroke.Add(new MaskStrokePoint(fx, fy));
                RedrawOverlays();
                break;
            case CanvasInteractionTool.LinearGradient:
                var lg = new LinearGradientMask(_dragStartNorm.X, _dragStartNorm.Y, fx, fy);
                ActiveLinear = lg;
                LinearGradientUpdated?.Invoke(lg);
                RedrawOverlays();
                break;
            case CanvasInteractionTool.RadialGradient:
                double rx = Math.Clamp(Math.Abs(fx - _dragStartNorm.X), 0.03, 0.95);
                double ry = Math.Clamp(Math.Abs(fy - _dragStartNorm.Y), 0.03, 0.95);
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
        if (_editGesture)
        {
            _editGesture = false;
            EditGestureEnded?.Invoke();
        }

        if (Tool is CanvasInteractionTool.Brush or CanvasInteractionTool.Eraser && _liveStroke.Count > 0)
        {
            var finished = _liveStroke.ToList();
            _liveStroke.Clear();
            BrushStrokeCompleted?.Invoke(finished, Tool == CanvasInteractionTool.Eraser);
            RedrawOverlays();
        }
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        _activeHandle = "";
        _liveStroke.Clear();
        if (_editGesture)
        {
            _editGesture = false;
            EditGestureEnded?.Invoke();
        }
        RedrawOverlays();
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        double factor = Math.Pow(1.15, e.Delta / 120.0);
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
