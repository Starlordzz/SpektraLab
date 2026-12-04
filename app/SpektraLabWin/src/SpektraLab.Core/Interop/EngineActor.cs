using SpektraLab.Core.Model;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;

namespace SpektraLab.Core.Interop;

public sealed class EngineException : Exception
{
    public SpkStatus Status { get; }
    public EngineException(SpkStatus status, string message) : base(message) => Status = status;
}

public sealed record NativeRenderOutput(
    SpkRgba16FrameHandle Frame,
    double ElapsedMs,
    bool Reprint,
    uint Width,
    uint Height);

public sealed record NativeDecodedFrame(
    SpkFloatFrameHandle Frame,
    SpkProbeInfo Probe,
    uint Width,
    uint Height,
    uint Channels) : IDisposable
{
    public void Dispose() => Frame.Dispose();
}

public sealed record NativeThumbnailResult(
    byte[] Rgba8,
    uint Width,
    uint Height,
    string Source);

/// <summary>
/// Thread-safe serialized actor owning the single <see cref="SpkEngineHandle"/> instance
/// so all Vulkan, LibRaw, Layer-2, and export calls execute cleanly without races.
/// </summary>
public sealed class EngineActor : IAsyncDisposable, IDisposable
{
    private readonly SpkEngineHandle _engine;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public string ResourcesDir { get; }

    public EngineActor(string? resourcesDir = null)
    {
        NativeLocator.EnsureInitialized();
        ResourcesDir = resourcesDir ?? NativeLocator.FindEngineResourcesDir()
            ?? throw new DirectoryNotFoundException("Could not locate SpektraLab EngineResources directory.");

        nint ptr = NativeMethods.spkwin_engine_create(ResourcesDir);
        if (ptr == 0)
            throw new EngineException(SpkStatus.ErrEngine, $"Failed to create SpektraLab engine from '{ResourcesDir}'.");

        _engine = new SpkEngineHandle(ptr);
    }

    public SpkEngineHandle UnsafeEngineHandle => _engine;

    public async Task<T> RunAsync<T>(Func<T> work, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ct.ThrowIfCancellationRequested();
            return await Task.Run(work, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RunAsync(Action work, CancellationToken ct = default)
    {
        await RunAsync(() => { work(); return true; }, ct).ConfigureAwait(false);
    }

    // The WPF viewport copies frame data into D3D textures on its owning thread.
    public async Task RunOnCallerAsync(Action work)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            work();
        }
        finally
        {
            _gate.Release();
        }
    }

    public string CapabilitiesJson()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return NativeMethods.ReadBorrowedString(NativeMethods.spkwin_capabilities(_engine.DangerousGetHandle()));
    }

    public string ParamsSchemaJson()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return NativeMethods.ReadBorrowedString(NativeMethods.spkwin_params_schema(_engine.DangerousGetHandle()));
    }

    public string MemoryReportJson()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return NativeMethods.ReadBorrowedString(NativeMethods.spkwin_memory_report(_engine.DangerousGetHandle()));
    }

    public ulong TrimPool(ulong keepBytes = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return (ulong)NativeMethods.spkwin_trim_pool(_engine.DangerousGetHandle(), (nuint)keepBytes);
    }

    public string PrintLutCatalogJson()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return NativeMethods.ReadBorrowedString(NativeMethods.spkwin_print_lut_catalog(_engine.DangerousGetHandle()));
    }

    public static string OverscanFormatsJson()
    {
        NativeLocator.EnsureInitialized();
        var st = NativeMethods.spkwin_overscan_formats(out nint outJson);
        string text = NativeMethods.ConsumeOwnedString(outJson);
        if (st != SpkStatus.Ok) throw new EngineException(st, text);
        return text;
    }

    public (float[] Table, uint Size)? TryGetPrintLutTable(string printStock)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var st = NativeMethods.spkwin_print_lut_table(_engine.DangerousGetHandle(), printStock, out nint ptr, out uint sz);
        if (st != SpkStatus.Ok || ptr == 0 || sz == 0) return null;
        int len = checked((int)(sz * sz * sz * 3));
        var table = new float[len];
        Marshal.Copy(ptr, table, 0, len);
        return (table, sz);
    }

    public static SpkProbeInfo ProbeFile(string path)
    {
        NativeLocator.EnsureInitialized();
        var st = NativeMethods.spkwin_probe_file(path, out SpkProbeInfo info, out nint errPtr);
        string err = NativeMethods.ConsumeOwnedString(errPtr);
        if (st != SpkStatus.Ok) throw new EngineException(st, string.IsNullOrEmpty(err) ? $"Probe failed ({st})" : err);
        return info;
    }

    public static NativeThumbnailResult LoadThumbnail(string path, uint maxLongEdge = 512)
    {
        NativeLocator.EnsureInitialized();
        var st = NativeMethods.spkwin_thumbnail_rgba8(
            path, maxLongEdge, out nint rgbaPtr, out uint w, out uint h, out nint srcPtr, out nint errPtr);
        string src = NativeMethods.ConsumeOwnedString(srcPtr);
        string err = NativeMethods.ConsumeOwnedString(errPtr);
        try
        {
            if (st != SpkStatus.Ok || rgbaPtr == 0)
                throw new EngineException(st, string.IsNullOrEmpty(err) ? $"Thumbnail failed ({st})" : err);
            int byteLen = checked((int)(w * h * 4));
            var bytes = new byte[byteLen];
            Marshal.Copy(rgbaPtr, bytes, 0, byteLen);
            return new NativeThumbnailResult(bytes, w, h, src);
        }
        finally
        {
            if (rgbaPtr != 0) NativeMethods.spkwin_free_bytes(rgbaPtr);
        }
    }

    public static NativeDecodedFrame DecodeFrame(string path, SpkDecodeOptions? options = null)
    {
        NativeLocator.EnsureInitialized();
        SpkStatus st;
        nint framePtr;
        SpkProbeInfo probe;
        nint errPtr;
        if (options.HasValue)
        {
            var opts = options.Value;
            st = NativeMethods.spkwin_decode_frame(path, ref opts, out framePtr, out probe, out errPtr);
        }
        else
        {
            st = NativeMethods.spkwin_decode_frame(path, 0, out framePtr, out probe, out errPtr);
        }
        string err = NativeMethods.ConsumeOwnedString(errPtr);
        if (st != SpkStatus.Ok || framePtr == 0)
            throw new EngineException(st, string.IsNullOrEmpty(err) ? $"Decode failed ({st})" : err);

        NativeMethods.spkwin_float_frame_info(framePtr, out uint w, out uint h, out uint c);
        return new NativeDecodedFrame(new SpkFloatFrameHandle(framePtr), probe, w, h, c);
    }

    public static unsafe SpkFloatFrameHandle CreateFloatFrame(uint width, uint height, uint channels, ReadOnlySpan<float> rgbData)
    {
        NativeLocator.EnsureInitialized();
        int need = checked((int)(width * height * channels));
        if (rgbData.Length < need) throw new ArgumentException("Buffer smaller than dimensions require.", nameof(rgbData));
        fixed (float* p = rgbData)
        {
            var st = NativeMethods.spkwin_create_float_frame(width, height, channels, p, out nint outPtr);
            if (st != SpkStatus.Ok || outPtr == 0) throw new EngineException(st, $"CreateFloatFrame failed ({st})");
            return new SpkFloatFrameHandle(outPtr);
        }
    }

    public static (uint Width, uint Height, uint Channels) GetFloatFrameInfo(SpkFloatFrameHandle frame)
    {
        NativeMethods.spkwin_float_frame_info(frame.DangerousGetHandle(), out uint w, out uint h, out uint c);
        return (w, h, c);
    }

    public static SpkFloatFrameHandle ComposeHalfFrame(SpkFloatFrameHandle a, SpkFloatFrameHandle b, SpkHalfFrameOptions opts)
    {
        var st = NativeMethods.spkwin_compose_half_frame(
            a.DangerousGetHandle(), b.DangerousGetHandle(), ref opts, out nint outFrame, out nint errPtr);
        string err = NativeMethods.ConsumeOwnedString(errPtr);
        if (st != SpkStatus.Ok || outFrame == 0)
            throw new EngineException(st, string.IsNullOrEmpty(err) ? $"Half-frame compose failed ({st})" : err);
        return new SpkFloatFrameHandle(outFrame);
    }

    public static SpkFloatFrameHandle ComposeDoubleExposure(SpkFloatFrameHandle a, SpkFloatFrameHandle b, SpkDoubleExposureOptions opts)
    {
        var st = NativeMethods.spkwin_compose_double_exposure(
            a.DangerousGetHandle(), b.DangerousGetHandle(), ref opts, out nint outFrame, out nint errPtr);
        string err = NativeMethods.ConsumeOwnedString(errPtr);
        if (st != SpkStatus.Ok || outFrame == 0)
            throw new EngineException(st, string.IsNullOrEmpty(err) ? $"Double exposure failed ({st})" : err);
        return new SpkFloatFrameHandle(outFrame);
    }

    public static unsafe void ApplySpotRepairs(SpkFloatFrameHandle frame, ReadOnlySpan<SpkRepairSpot> spots)
    {
        if (spots.IsEmpty) return;
        fixed (SpkRepairSpot* p = spots)
        {
            var st = NativeMethods.spkwin_apply_spot_repairs(frame.DangerousGetHandle(), p, (uint)spots.Length, out nint errPtr);
            string err = NativeMethods.ConsumeOwnedString(errPtr);
            if (st != SpkStatus.Ok)
                throw new EngineException(st, string.IsNullOrEmpty(err) ? $"Spot repair failed ({st})" : err);
        }
    }

    public (SpkSessionHandle Session, string ReplyJson) OpenSession(SpkFloatFrameHandle input, string paramsDeltaJson)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        nint ptr = NativeMethods.spkwin_session_open(_engine.DangerousGetHandle(), input.DangerousGetHandle(), paramsDeltaJson, out nint jsonPtr);
        string json = NativeMethods.ConsumeOwnedString(jsonPtr);
        if (ptr == 0)
        {
            string lastErr = NativeMethods.ReadBorrowedString(NativeMethods.spkwin_last_error(_engine.DangerousGetHandle()));
            throw new EngineException(SpkStatus.ErrEngine, string.IsNullOrEmpty(json) ? lastErr : json);
        }
        return (new SpkSessionHandle(ptr), json);
    }

    public string SetSessionParams(SpkSessionHandle session, string deltaJson)
    {
        var st = NativeMethods.spkwin_session_set_params(session.DangerousGetHandle(), deltaJson, out nint jsonPtr);
        string json = NativeMethods.ConsumeOwnedString(jsonPtr);
        if (st != SpkStatus.Ok) throw new EngineException(st, string.IsNullOrEmpty(json) ? $"set_params failed ({st})" : json);
        return json;
    }

    public string GetSessionParams(SpkSessionHandle session)
    {
        var st = NativeMethods.spkwin_session_get_params(session.DangerousGetHandle(), out nint jsonPtr);
        string json = NativeMethods.ConsumeOwnedString(jsonPtr);
        if (st != SpkStatus.Ok) throw new EngineException(st, json);
        return json;
    }

    public unsafe string SetSceneLayers(SpkSessionHandle session, ReadOnlySpan<SpkSceneLayerDesc> layers, ReadOnlySpan<float> matrix9, string stamp)
    {
        if (matrix9.Length != 9) throw new ArgumentException("Matrix must have 9 elements", nameof(matrix9));
        fixed (SpkSceneLayerDesc* lp = layers)
        fixed (float* mp = matrix9)
        {
            var st = NativeMethods.spkwin_session_set_scene_layers(
                session.DangerousGetHandle(), lp, (uint)layers.Length, mp, stamp, out nint jsonPtr);
            string json = NativeMethods.ConsumeOwnedString(jsonPtr);
            if (st != SpkStatus.Ok) throw new EngineException(st, string.IsNullOrEmpty(json) ? $"set_scene_layers failed ({st})" : json);
            return json;
        }
    }

    public string SolveSceneLatitude(SpkSessionHandle session, string requestJson)
    {
        var st = NativeMethods.spkwin_session_scene_latitude(session.DangerousGetHandle(), requestJson, out nint jsonPtr);
        string json = NativeMethods.ConsumeOwnedString(jsonPtr);
        if (st != SpkStatus.Ok) throw new EngineException(st, string.IsNullOrEmpty(json) ? $"scene_latitude failed ({st})" : json);
        return json;
    }

    public string GetHdrCurve(SpkSessionHandle session, string requestJson)
    {
        var st = NativeMethods.spkwin_session_hdr_curve(session.DangerousGetHandle(), requestJson, out nint jsonPtr);
        string json = NativeMethods.ConsumeOwnedString(jsonPtr);
        if (st != SpkStatus.Ok) throw new EngineException(st, string.IsNullOrEmpty(json) ? $"hdr_curve failed ({st})" : json);
        return json;
    }

    public string GetOverscanGeometry(SpkSessionHandle session)
    {
        var st = NativeMethods.spkwin_session_overscan_geometry(session.DangerousGetHandle(), out nint jsonPtr);
        string json = NativeMethods.ConsumeOwnedString(jsonPtr);
        if (st != SpkStatus.Ok) throw new EngineException(st, string.IsNullOrEmpty(json) ? $"overscan_geometry failed ({st})" : json);
        return json;
    }

    public NativeRenderOutput RenderSession(SpkSessionHandle session, string tier = "preview", bool forceReprint = false)
    {
        var st = NativeMethods.spkwin_session_render(
            session.DangerousGetHandle(), tier, forceReprint ? 1 : 0,
            out nint framePtr, out double ms, out int reprintOut, out nint errPtr);
        string err = NativeMethods.ConsumeOwnedString(errPtr);
        if (st != SpkStatus.Ok || framePtr == 0)
            throw new EngineException(st, string.IsNullOrEmpty(err) ? $"render failed ({st})" : err);
        NativeMethods.spkwin_rgba16_frame_info(framePtr, out uint w, out uint h);
        return new NativeRenderOutput(new SpkRgba16FrameHandle(framePtr), ms, reprintOut != 0, w, h);
    }

    public (SpkRgba16FrameHandle Frame, string Json) RenderDigitalIntermediate(SpkSessionHandle session)
    {
        var st = NativeMethods.spkwin_session_render_di(session.DangerousGetHandle(), out nint framePtr, out nint jsonPtr);
        string json = NativeMethods.ConsumeOwnedString(jsonPtr);
        if (st != SpkStatus.Ok || framePtr == 0)
            throw new EngineException(st, string.IsNullOrEmpty(json) ? $"render_di failed ({st})" : json);
        return (new SpkRgba16FrameHandle(framePtr), json);
    }

    public unsafe SpkRgba16FrameHandle ApplyLayer2(
        SpkRgba16FrameHandle prophotoFrame,
        SpkLayer2Params layer2,
        ReadOnlySpan<SpkLocalLayer> localLayers)
    {
        fixed (SpkLocalLayer* lp = localLayers)
        {
            var st = NativeMethods.spkwin_layer2_apply(
                _engine.DangerousGetHandle(),
                prophotoFrame.DangerousGetHandle(),
                ref layer2,
                lp,
                (uint)localLayers.Length,
                out nint p3Ptr,
                out nint errPtr);
            string err = NativeMethods.ConsumeOwnedString(errPtr);
            if (st != SpkStatus.Ok || p3Ptr == 0)
                throw new EngineException(st, string.IsNullOrEmpty(err) ? $"layer2_apply failed ({st})" : err);
            return new SpkRgba16FrameHandle(p3Ptr);
        }
    }

    public unsafe uint[] ComputeHistogram(
        SpkRgba16FrameHandle prophotoFrame,
        SpkLayer2Params layer2,
        ReadOnlySpan<SpkLocalLayer> localLayers)
    {
        var bins = new uint[1024];
        fixed (SpkLocalLayer* lp = localLayers)
        fixed (uint* bp = bins)
        {
            var st = NativeMethods.spkwin_compute_histogram(
                _engine.DangerousGetHandle(),
                prophotoFrame.DangerousGetHandle(),
                ref layer2,
                lp,
                (uint)localLayers.Length,
                bp,
                out nint errPtr);
            string err = NativeMethods.ConsumeOwnedString(errPtr);
            if (st != SpkStatus.Ok)
                throw new EngineException(st, string.IsNullOrEmpty(err) ? $"compute_histogram failed ({st})" : err);
        }
        return bins;
    }

    public unsafe float[] SamplePixel(
        SpkRgba16FrameHandle prophotoFrame,
        SpkLayer2Params layer2,
        ReadOnlySpan<SpkLocalLayer> localLayers,
        float normU,
        float normV)
    {
        var rgb = new float[3];
        fixed (SpkLocalLayer* lp = localLayers)
        fixed (float* rp = rgb)
        {
            var st = NativeMethods.spkwin_sample_pixel(
                _engine.DangerousGetHandle(),
                prophotoFrame.DangerousGetHandle(),
                ref layer2,
                lp,
                (uint)localLayers.Length,
                normU,
                normV,
                rp,
                out nint errPtr);
            string err = NativeMethods.ConsumeOwnedString(errPtr);
            if (st != SpkStatus.Ok)
                throw new EngineException(st, string.IsNullOrEmpty(err) ? $"sample_pixel failed ({st})" : err);
        }
        return rgb;
    }

    public static unsafe ushort[] ComputeSaliencyMask(SpkRgba16FrameHandle frame, uint maskW, uint maskH)
    {
        var mask = new ushort[checked((int)(maskW * maskH))];
        fixed (ushort* p = mask)
        {
            var st = NativeMethods.spkwin_compute_saliency_mask(frame.DangerousGetHandle(), maskW, maskH, p);
            if (st != SpkStatus.Ok) throw new EngineException(st, $"saliency_mask failed ({st})");
        }
        return mask;
    }

    public unsafe void ExportImage(
        SpkRgba16FrameHandle prophotoFrame,
        SpkLayer2Params layer2,
        ReadOnlySpan<SpkLocalLayer> localLayers,
        SpkExportOptions options)
    {
        fixed (SpkLocalLayer* lp = localLayers)
        {
            var st = NativeMethods.spkwin_export_image(
                _engine.DangerousGetHandle(),
                prophotoFrame.DangerousGetHandle(),
                ref layer2,
                lp,
                (uint)localLayers.Length,
                ref options,
                out nint errPtr);
            string err = NativeMethods.ConsumeOwnedString(errPtr);
            if (st != SpkStatus.Ok)
                throw new EngineException(st, string.IsNullOrEmpty(err) ? $"export_image failed ({st})" : err);
        }
    }

    public void ExportCubeLut(string printStock, string title, string outputPath, bool overwrite = true)
    {
        var st = NativeMethods.spkwin_export_cube_lut(
            _engine.DangerousGetHandle(), printStock, title, outputPath, overwrite ? 1 : 0, out nint errPtr);
        string err = NativeMethods.ConsumeOwnedString(errPtr);
        if (st != SpkStatus.Ok)
            throw new EngineException(st, string.IsNullOrEmpty(err) ? $"export_cube_lut failed ({st})" : err);
    }

    public unsafe void ExportSheet(ReadOnlySpan<SpkSheetItem> items, SpkSheetOptions options)
    {
        fixed (SpkSheetItem* ip = items)
        {
            var st = NativeMethods.spkwin_export_sheet(
                _engine.DangerousGetHandle(), ip, (uint)items.Length, ref options, out nint errPtr);
            string err = NativeMethods.ConsumeOwnedString(errPtr);
            if (st != SpkStatus.Ok)
                throw new EngineException(st, string.IsNullOrEmpty(err) ? $"export_sheet failed ({st})" : err);
        }
    }

    internal unsafe uint[] ComputeViewHistogram(SpkRgba16FrameHandle frame, SpkLayer2Params layer2,
        ReadOnlySpan<SpkLocalLayer> locals, SpkViewState view)
    {
        var bins = new uint[1024];
        fixed (SpkLocalLayer* layers = locals)
        fixed (uint* counts = bins)
        {
            var status = NativeMethods.spkwin_compute_view_histogram(
                _engine.DangerousGetHandle(), frame, ref layer2, layers, (uint)locals.Length,
                ref view, counts, out nint errorPointer);
            string error = NativeMethods.ConsumeOwnedString(errorPointer);
            if (status != SpkStatus.Ok)
                throw new EngineException(status, string.IsNullOrEmpty(error) ? $"Histogram failed ({status})" : error);
        }
        return bins;
    }

    internal static unsafe SpkFloatFrameHandle CopySource(SpkFloatFrameHandle source)
    {
        var (width, height, channels) = GetFloatFrameInfo(source);
        int count = checked((int)width * (int)height * (int)channels);
        var data = new ReadOnlySpan<float>(NativeMethods.spkwin_float_frame_data(source.DangerousGetHandle()), count);
        var copy = CreateFloatFrame(width, height, channels, data);
        GC.KeepAlive(source);
        return copy;
    }

    internal static unsafe void ResampleSource(SpkFloatFrameHandle frame, PixelSize size, MaskMatrix mapping)
    {
        fixed (float* matrix = mapping.ToFloat9())
        {
            var status = NativeMethods.spkwin_float_frame_resample(frame, (uint)size.Width, (uint)size.Height,
                matrix, out nint errorPointer);
            string error = NativeMethods.ConsumeOwnedString(errorPointer);
            if (status != SpkStatus.Ok)
                throw new EngineException(status, string.IsNullOrEmpty(error) ? $"Source geometry failed ({status})" : error);
        }
    }

    internal NativeRenderOutput RenderSource(SpkFloatFrameHandle source, SpkViewState geometry,
        uint longEdge, bool outputSrgb)
    {
        var status = NativeMethods.spkwin_render_source(_engine.DangerousGetHandle(), source, ref geometry,
            longEdge, outputSrgb ? 1 : 0, out nint frame, out nint errorPointer);
        string error = NativeMethods.ConsumeOwnedString(errorPointer);
        if (status != SpkStatus.Ok || frame == 0)
            throw new EngineException(status, string.IsNullOrEmpty(error) ? $"Source render failed ({status})" : error);
        var handle = new SpkRgba16FrameHandle(frame);
        NativeMethods.spkwin_rgba16_frame_info(frame, out uint width, out uint height);
        return new NativeRenderOutput(handle, 0, false, width, height);
    }

    internal void ExportPrintSheet(SpkSheetItem item, SpkSheetOptions options, SpkPrintSheetPlacement placement)
    {
        var status = NativeMethods.spkwin_export_print_sheet(
            _engine.DangerousGetHandle(), ref item, ref options, ref placement, out nint errorPointer);
        string error = NativeMethods.ConsumeOwnedString(errorPointer);
        if (status != SpkStatus.Ok)
            throw new EngineException(status, string.IsNullOrEmpty(error) ? $"Print sheet failed ({status})" : error);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _engine.Dispose();
        _gate.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
