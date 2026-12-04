using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using SpektraLab.Core.Interop;

namespace SpektraLab.App.Viewport;

/// <summary>
/// Hardware D3D11/DXGI FLIP_DISCARD swapchain viewport hosted cleanly inside WPF via <see cref="HwndHost"/>.
/// </summary>
public sealed class D3D11ViewportHost : HwndHost
{
    private EngineActor? _engine;
    private NativeViewportBridge? _bridge;
    private int _pixelWidth = 1;
    private int _pixelHeight = 1;

    private SpkLayer2Params? _pendingLayer2;
    private SpkViewState _pendingView = SpkViewState.CreateDefault();

    public event Action? ViewportBoundsChanged;

    public bool HasBridge => _bridge != null;

    public void AttachEngine(EngineActor engine) => _engine = engine;

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        if (_engine == null)
            throw new InvalidOperationException("EngineActor must be attached before D3D11ViewportHost handle creation.");

        var dpi = VisualTreeHelper.GetDpi(this);
        _pixelWidth = Math.Max(1, (int)Math.Round(Math.Max(ActualWidth, 64) * dpi.DpiScaleX));
        _pixelHeight = Math.Max(1, (int)Math.Round(Math.Max(ActualHeight, 64) * dpi.DpiScaleY));

        _bridge = NativeViewportBridge.Create(hwndParent.Handle, _engine, _pixelWidth, _pixelHeight);
        if (_pendingLayer2.HasValue) _bridge.SetLayer2(_pendingLayer2.Value);
        _bridge.SetViewState(_pendingView);
        _bridge.Render();
        return new HandleRef(this, _bridge.Hwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _bridge?.Dispose();
        _bridge = null;
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = Math.Max(1, (int)Math.Round(rcBoundingBox.Width * dpi.DpiScaleX));
        int h = Math.Max(1, (int)Math.Round(rcBoundingBox.Height * dpi.DpiScaleY));
        if (w != _pixelWidth || h != _pixelHeight)
        {
            _pixelWidth = w;
            _pixelHeight = h;
            _bridge?.Resize(w, h);
            _bridge?.Render();
        }
        ViewportBoundsChanged?.Invoke();
    }

    public void UpdateAll(
        SpkRgba16FrameHandle? developedProPhoto,
        SpkRgba16FrameHandle? originalOpt,
        ReadOnlySpan<SpkLocalLayer> locals,
        int activeOverlayIdx,
        SpkLayer2Params layer2,
        SpkViewState viewState)
    {
        _pendingLayer2 = layer2;
        _pendingView = viewState;
        if (_bridge == null) return;

        if (developedProPhoto != null)
            _bridge.SetSource(developedProPhoto, originalOpt, locals, activeOverlayIdx);
        _bridge.SetLayer2(layer2);
        _bridge.SetViewState(viewState);
        _bridge.Render();
    }

    public void UpdateViewState(SpkViewState viewState)
    {
        _pendingView = viewState;
        if (_bridge == null) return;
        _bridge.SetViewState(viewState);
        _bridge.Render();
    }

    public byte[]? TryReadback(int width, int height)
    {
        return _bridge?.ReadbackRgba8(width, height);
    }
}
