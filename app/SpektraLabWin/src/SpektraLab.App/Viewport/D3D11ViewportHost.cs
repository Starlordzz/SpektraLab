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
    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinPoint { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out WinRect rect);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(nint hwnd, ref WinPoint point);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    private EngineActor? _engine;
    private NativeViewportBridge? _bridge;
    private nint _parentHwnd;
    private int _pixelWidth = 1;
    private int _pixelHeight = 1;

    private SpkLayer2Params? _pendingLayer2;
    private SpkViewState _pendingView = SpkViewState.CreateDefault();

    private SpkRgba16FrameHandle? _uploadedDevRef;
    private nint _uploadedDevHandle;
    private SpkRgba16FrameHandle? _uploadedOrigRef;
    private nint _uploadedOrigHandle;
    private int _uploadedOverlayIdx = int.MinValue;
    private readonly List<CachedLocalLayer> _uploadedLocals = [];

    private sealed class CachedLocalLayer
    {
        public int Enabled;
        public float Coverage;
        public uint Width;
        public uint Height;
        public readonly float[] Delta = new float[11];
        public ushort[] Mask = [];
    }

    public event Action? ViewportBoundsChanged;
    public event Action<string>? ViewportError;

    public bool HasBridge => _bridge != null;

    public void AttachEngine(EngineActor engine) => _engine = engine;

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        if (_engine == null)
            throw new InvalidOperationException("EngineActor must be attached before D3D11ViewportHost handle creation.");

        _parentHwnd = hwndParent.Handle;
        var dpi = VisualTreeHelper.GetDpi(this);
        _pixelWidth = Math.Max(1, (int)Math.Round(Math.Max(ActualWidth, 64) * dpi.DpiScaleX));
        _pixelHeight = Math.Max(1, (int)Math.Round(Math.Max(ActualHeight, 64) * dpi.DpiScaleY));

        _bridge = NativeViewportBridge.Create(_parentHwnd, _engine, _pixelWidth, _pixelHeight);
        if (_pendingLayer2.HasValue) _bridge.SetLayer2(_pendingLayer2.Value);
        _bridge.SetViewState(_pendingView);
        _bridge.Render();
        return new HandleRef(this, _bridge.Hwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _parentHwnd = 0;
        InvalidateSourceCache();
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
            try
            {
                _bridge?.Resize(w, h);
                _bridge?.Render();
            }
            catch (EngineException ex)
            {
                if (ex.Status == SpkStatus.ErrGpu && TryRecreateBridge())
                {
                    try { _bridge?.Render(); }
                    catch (EngineException retryEx) { ViewportError?.Invoke(retryEx.Message); }
                }
                else
                {
                    ViewportError?.Invoke(ex.Message);
                }
            }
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

        void Apply(NativeViewportBridge bridge, ReadOnlySpan<SpkLocalLayer> localSpan)
        {
            if (developedProPhoto != null && !IsSourceUnchanged(developedProPhoto, originalOpt, localSpan, activeOverlayIdx))
            {
                bridge.SetSource(developedProPhoto, originalOpt, localSpan, activeOverlayIdx);
                RecordUploadedSource(developedProPhoto, originalOpt, localSpan, activeOverlayIdx);
            }
            bridge.SetLayer2(layer2);
            bridge.SetViewState(viewState);
            bridge.Render();
        }

        try
        {
            Apply(_bridge, locals);
        }
        catch (EngineException ex) when (ex.Status == SpkStatus.ErrGpu && TryRecreateBridge() && _bridge != null)
        {
            Apply(_bridge, locals);
        }
    }

    private void InvalidateSourceCache()
    {
        _uploadedDevRef = null;
        _uploadedDevHandle = 0;
        _uploadedOrigRef = null;
        _uploadedOrigHandle = 0;
        _uploadedOverlayIdx = int.MinValue;
        _uploadedLocals.Clear();
    }

    private unsafe bool IsSourceUnchanged(
        SpkRgba16FrameHandle dev,
        SpkRgba16FrameHandle? orig,
        ReadOnlySpan<SpkLocalLayer> locals,
        int activeOverlayIdx)
    {
        nint devHandle = dev.DangerousGetHandle();
        nint origHandle = orig?.DangerousGetHandle() ?? 0;
        if (!ReferenceEquals(dev, _uploadedDevRef) || devHandle != _uploadedDevHandle ||
            !ReferenceEquals(orig, _uploadedOrigRef) || origHandle != _uploadedOrigHandle ||
            activeOverlayIdx != _uploadedOverlayIdx ||
            locals.Length != _uploadedLocals.Count)
        {
            return false;
        }

        for (int i = 0; i < locals.Length; i++)
        {
            SpkLocalLayer l = locals[i];
            CachedLocalLayer c = _uploadedLocals[i];
            if (l.Enabled != c.Enabled || l.Coverage != c.Coverage || l.Width != c.Width || l.Height != c.Height)
                return false;
            for (int k = 0; k < 11; k++)
            {
                if (l.Delta[k] != c.Delta[k]) return false;
            }
            int len = checked((int)(l.Width * l.Height));
            if (c.Mask.Length != len) return false;
            if (len > 0)
            {
                if (l.MaskU16 == 0) return false;
                var span = new ReadOnlySpan<ushort>((void*)l.MaskU16, len);
                if (!span.SequenceEqual(c.Mask)) return false;
            }
        }
        return true;
    }

    private unsafe void RecordUploadedSource(
        SpkRgba16FrameHandle dev,
        SpkRgba16FrameHandle? orig,
        ReadOnlySpan<SpkLocalLayer> locals,
        int activeOverlayIdx)
    {
        _uploadedDevRef = dev;
        _uploadedDevHandle = dev.DangerousGetHandle();
        _uploadedOrigRef = orig;
        _uploadedOrigHandle = orig?.DangerousGetHandle() ?? 0;
        _uploadedOverlayIdx = activeOverlayIdx;

        while (_uploadedLocals.Count > locals.Length)
            _uploadedLocals.RemoveAt(_uploadedLocals.Count - 1);
        while (_uploadedLocals.Count < locals.Length)
            _uploadedLocals.Add(new CachedLocalLayer());

        for (int i = 0; i < locals.Length; i++)
        {
            SpkLocalLayer l = locals[i];
            CachedLocalLayer c = _uploadedLocals[i];
            c.Enabled = l.Enabled;
            c.Coverage = l.Coverage;
            c.Width = l.Width;
            c.Height = l.Height;
            for (int k = 0; k < 11; k++)
                c.Delta[k] = l.Delta[k];
            int len = checked((int)(l.Width * l.Height));
            if (len <= 0 || l.MaskU16 == 0)
            {
                c.Mask = [];
            }
            else
            {
                if (c.Mask.Length != len) c.Mask = new ushort[len];
                new ReadOnlySpan<ushort>((void*)l.MaskU16, len).CopyTo(c.Mask);
            }
        }
    }

    public void UpdateViewState(SpkViewState viewState)
    {
        _pendingView = viewState;
        if (_bridge == null) return;
        try
        {
            _bridge.SetViewState(viewState);
            _bridge.Render();
        }
        catch (EngineException ex) when (ex.Status == SpkStatus.ErrGpu && TryRecreateBridge() && _bridge != null)
        {
            _bridge.SetViewState(viewState);
            _bridge.Render();
        }
    }

    private bool TryRecreateBridge()
    {
        if (_parentHwnd == 0 || _engine == null) return false;
        int x = 0, y = 0;
        bool hasPos = false;
        if (_bridge != null && GetWindowRect(_bridge.Hwnd, out var rect))
        {
            var pt = new WinPoint { X = rect.Left, Y = rect.Top };
            if (ScreenToClient(_parentHwnd, ref pt))
            {
                x = pt.X;
                y = pt.Y;
                hasPos = true;
            }
        }
        InvalidateSourceCache();
        _bridge?.Dispose();
        _bridge = null;
        try
        {
            _bridge = NativeViewportBridge.Create(_parentHwnd, _engine, _pixelWidth, _pixelHeight);
            if (hasPos)
                _ = SetWindowPos(_bridge.Hwnd, 0, x, y, _pixelWidth, _pixelHeight, 0x0004 | 0x0010);
            if (_pendingLayer2.HasValue) _bridge.SetLayer2(_pendingLayer2.Value);
            _bridge.SetViewState(_pendingView);
            return true;
        }
        catch (EngineException)
        {
            _bridge?.Dispose();
            _bridge = null;
            return false;
        }
    }

    public byte[]? TryReadback(int width, int height)
    {
        return _bridge?.ReadbackRgba8(width, height);
    }
}
