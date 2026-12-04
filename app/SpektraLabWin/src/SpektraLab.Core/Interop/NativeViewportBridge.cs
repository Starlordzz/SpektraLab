using System.Runtime.InteropServices;

namespace SpektraLab.Core.Interop;

/// <summary>
/// Managed wrapper around the native D3D11 hardware swapchain viewport (`spkwin_viewport`).
/// Passing <c>parentHwnd == 0</c> creates an offscreen D3D11 device suitable for agreement tests.
/// </summary>
public sealed unsafe class NativeViewportBridge : IDisposable
{
    private readonly SpkViewportHandle _handle;
    private bool _disposed;

    private NativeViewportBridge(SpkViewportHandle handle) => _handle = handle;

    public static NativeViewportBridge Create(nint parentHwnd, EngineActor engine, int width, int height)
    {
        NativeLocator.EnsureInitialized();
        nint ptr = NativeMethods.spkwin_viewport_create(
            parentHwnd,
            engine.UnsafeEngineHandle.DangerousGetHandle(),
            Math.Max(1, width),
            Math.Max(1, height),
            out nint errPtr);
        string err = NativeMethods.ConsumeOwnedString(errPtr);
        if (ptr == 0)
            throw new EngineException(SpkStatus.ErrGpu, string.IsNullOrEmpty(err) ? "spkwin_viewport_create failed" : err);
        return new NativeViewportBridge(new SpkViewportHandle(ptr));
    }

    public nint Hwnd
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return NativeMethods.spkwin_viewport_hwnd(_handle.DangerousGetHandle());
        }
    }

    public void Resize(int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var st = NativeMethods.spkwin_viewport_resize(_handle.DangerousGetHandle(), Math.Max(1, width), Math.Max(1, height));
        if (st != SpkStatus.Ok) throw new EngineException(st, $"Viewport resize failed ({st})");
    }

    public void SetSource(
        SpkRgba16FrameHandle developedProphoto,
        SpkRgba16FrameHandle? originalSrgbOpt = null,
        ReadOnlySpan<SpkLocalLayer> localLayers = default,
        int activeOverlayLayerIdx = -1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        fixed (SpkLocalLayer* lp = localLayers)
        {
            var st = NativeMethods.spkwin_viewport_set_source(
                _handle.DangerousGetHandle(),
                developedProphoto.DangerousGetHandle(),
                originalSrgbOpt?.DangerousGetHandle() ?? 0,
                lp,
                (uint)localLayers.Length,
                activeOverlayLayerIdx,
                out nint errPtr);
            string err = NativeMethods.ConsumeOwnedString(errPtr);
            if (st != SpkStatus.Ok)
                throw new EngineException(st, string.IsNullOrEmpty(err) ? $"Viewport set_source failed ({st})" : err);
        }
    }

    public void SetLayer2(SpkLayer2Params layer2)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var st = NativeMethods.spkwin_viewport_set_layer2(_handle.DangerousGetHandle(), ref layer2, out nint errPtr);
        string err = NativeMethods.ConsumeOwnedString(errPtr);
        if (st != SpkStatus.Ok)
            throw new EngineException(st, string.IsNullOrEmpty(err) ? $"Viewport set_layer2 failed ({st})" : err);
    }

    public void SetViewState(SpkViewState state)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var st = NativeMethods.spkwin_viewport_set_view_state(_handle.DangerousGetHandle(), ref state);
        if (st != SpkStatus.Ok)
            throw new EngineException(st, $"Viewport set_view_state failed ({st})");
    }

    public void Render()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var st = NativeMethods.spkwin_viewport_render(_handle.DangerousGetHandle(), out nint errPtr);
        string err = NativeMethods.ConsumeOwnedString(errPtr);
        if (st != SpkStatus.Ok)
            throw new EngineException(st, string.IsNullOrEmpty(err) ? $"Viewport render failed ({st})" : err);
    }

    public byte[] ReadbackRgba8(int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int w = Math.Max(1, width), h = Math.Max(1, height);
        var st = NativeMethods.spkwin_viewport_readback_rgba8(_handle.DangerousGetHandle(), w, h, out nint ptr, out nint errPtr);
        string err = NativeMethods.ConsumeOwnedString(errPtr);
        try
        {
            if (st != SpkStatus.Ok || ptr == 0)
                throw new EngineException(st, string.IsNullOrEmpty(err) ? $"Viewport readback failed ({st})" : err);
            int byteLen = checked(w * h * 4);
            var bytes = new byte[byteLen];
            Marshal.Copy(ptr, bytes, 0, byteLen);
            return bytes;
        }
        finally
        {
            if (ptr != 0) NativeMethods.spkwin_free_bytes(ptr);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _handle.Dispose();
    }
}
