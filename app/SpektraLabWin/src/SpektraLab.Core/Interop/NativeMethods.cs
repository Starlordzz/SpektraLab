using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SpektraLab.Core.Interop;

/// <summary>
/// Resolves native libraries and resources across development, test, and packaged runs.
/// </summary>
public static class NativeLocator
{
    private static int _initialized;

#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void Init() => EnsureInitialized();
#pragma warning restore CA2255

    public static void EnsureInitialized()
    {
        if (Interlocked.Exchange(ref _initialized, 1) != 0) return;
        NativeLibrary.SetDllImportResolver(typeof(NativeMethods).Assembly, ResolveDll);
    }

    private static nint ResolveDll(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, NativeMethods.DllName, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(libraryName, NativeMethods.DllName + ".dll", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        string? dllPath = FindNativeDll();
        if (dllPath != null && NativeLibrary.TryLoad(dllPath, out nint handle))
            return handle;

        return NativeLibrary.Load(libraryName, assembly, searchPath);
    }

    public static string? FindNativeDll()
    {
        string baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "spektralab_win_native.dll")
        };

        // Walk ancestors up to worktree/repo root looking for build/win-msvc-{cfg}/engine/win_native
        string? cur = baseDir;
        for (int i = 0; i < 8 && cur != null; i++)
        {
#if DEBUG
            candidates.Add(Path.Combine(cur, "build", "win-msvc-debug", "engine", "win_native", "spektralab_win_native.dll"));
            candidates.Add(Path.Combine(cur, "build", "win-msvc-release", "engine", "win_native", "spektralab_win_native.dll"));
#else
            candidates.Add(Path.Combine(cur, "build", "win-msvc-release", "engine", "win_native", "spektralab_win_native.dll"));
            candidates.Add(Path.Combine(cur, "build", "win-msvc-debug", "engine", "win_native", "spektralab_win_native.dll"));
#endif
            cur = Path.GetDirectoryName(cur);
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    public static string? FindEngineResourcesDir()
    {
        string baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "EngineResources"),
            Path.Combine(baseDir, "resources"),
        };

        string? cur = baseDir;
        for (int i = 0; i < 8 && cur != null; i++)
        {
            candidates.Add(Path.Combine(cur, "build", "win-msvc-release", "engine", "resources"));
            candidates.Add(Path.Combine(cur, "build", "win-msvc-debug", "engine", "resources"));
            candidates.Add(Path.Combine(cur, "engine", "resources"));
            cur = Path.GetDirectoryName(cur);
        }

        return candidates.FirstOrDefault(d => Directory.Exists(d) && File.Exists(Path.Combine(d, "spektralab_constants.bin")));
    }

    public static string? FindAppResourceFile(string fileName)
    {
        string baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "Resources", fileName),
            Path.Combine(baseDir, fileName),
        };

        string? cur = baseDir;
        for (int i = 0; i < 8 && cur != null; i++)
        {
            candidates.Add(Path.Combine(cur, "app", "SpektraLabWin", "src", "SpektraLab.Core", "Resources", fileName));
            candidates.Add(Path.Combine(cur, "app", "SpektraLab", "Resources", fileName));
            cur = Path.GetDirectoryName(cur);
        }

        return candidates.FirstOrDefault(File.Exists);
    }
}

public sealed class SpkEngineHandle : SafeHandle
{
    private SpkEngineHandle() : base(0, ownsHandle: true) { }
    internal SpkEngineHandle(nint ptr) : base(0, ownsHandle: true) { SetHandle(ptr); }
    public override bool IsInvalid => handle == 0;
    protected override bool ReleaseHandle()
    {
        if (handle != 0) NativeMethods.spkwin_engine_destroy(handle);
        return true;
    }
}

public sealed class SpkSessionHandle : SafeHandle
{
    private SpkSessionHandle() : base(0, ownsHandle: true) { }
    internal SpkSessionHandle(nint ptr) : base(0, ownsHandle: true) { SetHandle(ptr); }
    public override bool IsInvalid => handle == 0;
    protected override bool ReleaseHandle()
    {
        if (handle != 0) NativeMethods.spkwin_session_close(handle);
        return true;
    }
}

public sealed class SpkFloatFrameHandle : SafeHandle
{
    private SpkFloatFrameHandle() : base(0, ownsHandle: true) { }
    internal SpkFloatFrameHandle(nint ptr) : base(0, ownsHandle: true) { SetHandle(ptr); }
    public override bool IsInvalid => handle == 0;
    protected override bool ReleaseHandle()
    {
        if (handle != 0) NativeMethods.spkwin_float_frame_free(handle);
        return true;
    }
}

public sealed class SpkRgba16FrameHandle : SafeHandle
{
    private SpkRgba16FrameHandle() : base(0, ownsHandle: true) { }
    internal SpkRgba16FrameHandle(nint ptr) : base(0, ownsHandle: true) { SetHandle(ptr); }
    public override bool IsInvalid => handle == 0;
    protected override bool ReleaseHandle()
    {
        if (handle != 0) NativeMethods.spkwin_rgba16_frame_free(handle);
        return true;
    }
}

public sealed class SpkViewportHandle : SafeHandle
{
    private SpkViewportHandle() : base(0, ownsHandle: true) { }
    internal SpkViewportHandle(nint ptr) : base(0, ownsHandle: true) { SetHandle(ptr); }
    public override bool IsInvalid => handle == 0;
    protected override bool ReleaseHandle()
    {
        if (handle != 0) NativeMethods.spkwin_viewport_destroy(handle);
        return true;
    }
}

internal static unsafe class NativeMethods
{
    internal const string DllName = "spektralab_win_native";

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint spkwin_engine_create([MarshalAs(UnmanagedType.LPUTF8Str)] string resourcesDirUtf8);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void spkwin_engine_destroy(nint engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint spkwin_last_error(nint engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void spkwin_free_string(nint str);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void spkwin_free_bytes(nint bytes);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint spkwin_capabilities(nint engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint spkwin_params_schema(nint engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint spkwin_memory_report(nint engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nuint spkwin_trim_pool(nint engine, nuint keepBytes);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_overscan_formats(out nint outJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint spkwin_print_lut_catalog(nint engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_print_lut_table(
        nint engine,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string printStock,
        out nint outTable,
        out uint outSize);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_output_transform_json(
        nint engine,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string srcCs,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string dstCs,
        out nint outJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_probe_file(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pathUtf8,
        out SpkProbeInfo outInfo,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_thumbnail_rgba8(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pathUtf8,
        uint maxLongEdge,
        out nint outRgba8,
        out uint outW,
        out uint outH,
        out nint outSource,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_decode_frame(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pathUtf8,
        ref SpkDecodeOptions opts,
        out nint outFrame,
        out SpkProbeInfo outInfo,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_decode_frame(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pathUtf8,
        nint nullOpts,
        out nint outFrame,
        out SpkProbeInfo outInfo,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_create_float_frame(
        uint width,
        uint height,
        uint channels,
        float* rgbData,
        out nint outFrame);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void spkwin_float_frame_info(nint frame, out uint outW, out uint outH, out uint outChannels);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern float* spkwin_float_frame_data(nint frame);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void spkwin_float_frame_free(nint frame);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_compose_half_frame(
        nint a,
        nint b,
        ref SpkHalfFrameOptions opts,
        out nint outFrame,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_compose_double_exposure(
        nint a,
        nint b,
        ref SpkDoubleExposureOptions opts,
        out nint outFrame,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_apply_spot_repairs(
        nint frame,
        SpkRepairSpot* spots,
        uint count,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint spkwin_session_open(
        nint engine,
        nint inputFrame,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string paramsDeltaJson,
        out nint outJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void spkwin_session_close(nint session);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_session_set_params(
        nint session,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string paramsDeltaJson,
        out nint outJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_session_get_params(nint session, out nint outJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_session_solve(
        nint session,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string target,
        out nint outJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_session_set_scene_layers(
        nint session,
        SpkSceneLayerDesc* layers,
        uint count,
        float* frameToSource9,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string stamp,
        out nint outJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_session_scene_latitude(
        nint session,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string requestJson,
        out nint outJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_session_hdr_curve(
        nint session,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string requestJson,
        out nint outJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_session_overscan_geometry(nint session, out nint outJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_session_render(
        nint session,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tier,
        int reprint,
        out nint outFrame,
        out double outElapsedMs,
        out int outReprint,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_session_render_di(
        nint session,
        out nint outFrame,
        out nint outJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_session_preview_stock_lut(
        nint session,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string printStock,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tier,
        out nint outFrame,
        out nint outJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void spkwin_rgba16_frame_info(nint frame, out uint outW, out uint outH);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern ushort* spkwin_rgba16_frame_data(nint frame);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void spkwin_rgba16_frame_free(nint frame);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void spkwin_layer2_default_params(out SpkLayer2Params @out);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void spkwin_view_default_state(out SpkViewState @out);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_layer2_apply(
        nint engine,
        nint prophotoFrame,
        ref SpkLayer2Params layer2,
        SpkLocalLayer* localLayers,
        uint localCount,
        out nint outP3Frame,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_compute_histogram(
        nint engine,
        nint prophotoFrame,
        ref SpkLayer2Params layer2,
        SpkLocalLayer* localLayers,
        uint localCount,
        uint* outBins1024,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_sample_pixel(
        nint engine,
        nint prophotoFrame,
        ref SpkLayer2Params layer2,
        SpkLocalLayer* localLayers,
        uint localCount,
        float normU,
        float normV,
        float* outRgb01,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_compute_saliency_mask(
        nint frame,
        uint maskW,
        uint maskH,
        ushort* outMaskU16);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint spkwin_viewport_create(
        nint parentHwnd,
        nint engine,
        int width,
        int height,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void spkwin_viewport_destroy(nint vp);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern nint spkwin_viewport_hwnd(nint vp);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_viewport_resize(nint vp, int width, int height);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_viewport_set_source(
        nint vp,
        nint developedProphoto,
        nint originalSrgbOpt,
        SpkLocalLayer* localLayers,
        uint localCount,
        int activeOverlayLayerIdx,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_viewport_set_layer2(
        nint vp,
        ref SpkLayer2Params layer2,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_viewport_set_view_state(nint vp, ref SpkViewState state);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_viewport_render(nint vp, out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_viewport_readback_rgba8(
        nint vp,
        int width,
        int height,
        out nint outRgba8,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_export_image(
        nint engine,
        nint prophotoFrame,
        ref SpkLayer2Params layer2,
        SpkLocalLayer* localLayers,
        uint localCount,
        ref SpkExportOptions opts,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_export_cube_lut(
        nint engine,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string printStock,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string title,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string outputPathUtf8,
        int overwrite,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_export_sheet(
        nint engine,
        SpkSheetItem* items,
        uint itemCount,
        ref SpkSheetOptions opts,
        out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_export_print_sheet(
        nint engine, ref SpkSheetItem item, ref SpkSheetOptions opts,
        ref SpkPrintSheetPlacement placement, out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_render_source(
        nint engine, SpkFloatFrameHandle source, ref SpkViewState geometry,
        uint longEdge, int outputSrgb, out nint frame, out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_compute_view_histogram(
        nint engine, SpkRgba16FrameHandle frame, ref SpkLayer2Params layer2,
        SpkLocalLayer* layers, uint count, ref SpkViewState view, uint* bins, out nint outError);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern SpkStatus spkwin_float_frame_resample(
        SpkFloatFrameHandle frame, uint width, uint height, float* matrix, out nint outError);

    internal static string ConsumeOwnedString(nint ptr)
    {
        if (ptr == 0) return string.Empty;
        try { return Marshal.PtrToStringUTF8(ptr) ?? string.Empty; }
        finally { spkwin_free_string(ptr); }
    }

    internal static string ReadBorrowedString(nint ptr) =>
        ptr == 0 ? string.Empty : (Marshal.PtrToStringUTF8(ptr) ?? string.Empty);
}
