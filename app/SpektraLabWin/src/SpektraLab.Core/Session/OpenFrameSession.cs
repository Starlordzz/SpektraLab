using System.Runtime.InteropServices;
using System.Text.Json;
using SpektraLab.Core.Catalog;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;
using SpektraLab.Core.Storage;

namespace SpektraLab.Core.Session;

public sealed record SceneLatitudeResult(
    double MediumShadowEv,
    double MediumHighlightEv,
    double LatitudeStops,
    double[] RampEv,
    double[] RampY,
    double SceneLoEv,
    double SceneHiEv,
    double[] SceneFractions,
    double[]? PlacedFractions,
    double SolvedHighlightKnee,
    double SolvedHighlightRoom,
    double SolvedShadowKnee,
    double SolvedShadowRoom,
    double SolvedHighlightPullBack,
    double SolvedShadowPullBack,
    double SuggestedHighlightPullBack,
    double SuggestedShadowPullBack,
    bool SuggestionValid,
    bool SolvedActive,
    bool CanFit,
    string? RefusalReason);

/// <summary>
/// Reactive darkroom session managing an open frame (single, half-frame pair, or double exposure),
/// its Vulkan engine session, ProPhoto/Display P3 rendered buffers, histogram, undo history, and exports.
/// </summary>
public sealed class OpenFrameSession : IAsyncDisposable
{
    private readonly EngineActor _engine;
    private readonly RenderScheduler _scheduler;
    private readonly AppSettingsStore _settings;
    private readonly StockCatalog _catalog;
    private readonly Dictionary<string, CubeLutData> _lutCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly CancellationTokenSource _lifetime = new();
    private int _disposed;
    private SpkFloatFrameHandle? _decodedInput;
    private SpkFloatFrameHandle? _syntheticInput;
    private SpkSessionHandle? _nativeSession;
    private SpkRgba16FrameHandle? _developedProPhoto;
    private SpkRgba16FrameHandle? _originalLinearPreview;
    private Geometry? _originalGeometry;
    private int _originalLongEdge;
    private SortedDictionary<string, object> _appliedWire = new(StringComparer.Ordinal);
    private string _uploadedSceneStamp = "";
    private MaskMatrix _decodedToSource = MaskMatrix.Identity;

    public LibraryFrameRecord Frame { get; private set; }
    public FrameEdit Edit { get; private set; }
    public SpkProbeInfo Probe { get; private set; }
    public PixelSize SourceSize { get; private set; }
    public PixelSize DevelopedSize { get; private set; }
    public double LastRenderMs { get; private set; }
    public bool LastRenderWasReprint { get; private set; }
    public uint[] HistogramBins { get; private set; } = new uint[1024];
    public EditHistory History { get; } = new();

    public SpkRgba16FrameHandle? DevelopedFrame => _developedProPhoto;
    public SpkRgba16FrameHandle? OriginalPreviewFrame => _originalLinearPreview;

    // Called with the engine gate held, next to the viewport texture upload.
    public SpkRgba16FrameHandle? OriginalForCompare()
    {
        if (_decodedInput == null) return null;
        if (_originalLinearPreview != null && _originalGeometry == Edit.Geometry &&
            _originalLongEdge == _settings.Data.PreviewLongEdge)
            return _originalLinearPreview;

        var rendered = RenderSourceInternal("live", outputSrgb: true);
        _originalLinearPreview?.Dispose();
        _originalLinearPreview = rendered.Frame;
        _originalGeometry = Edit.Geometry;
        _originalLongEdge = _settings.Data.PreviewLongEdge;
        return _originalLinearPreview;
    }

    public event Action? FrameUpdated;
    public event Action? HistogramUpdated;
    public event Action<string>? ErrorOccurred;

    private OpenFrameSession(
        EngineActor engine,
        RenderScheduler scheduler,
        AppSettingsStore settings,
        LibraryFrameRecord frame,
        FrameEdit edit,
        StockCatalog catalog)
    {
        _engine = engine;
        _scheduler = scheduler;
        _settings = settings;
        _catalog = catalog;
        Frame = frame;
        Edit = edit;
        History.Seed(edit);
    }

    public static async Task<OpenFrameSession> OpenAsync(
        EngineActor engine,
        RenderScheduler scheduler,
        AppSettingsStore settings,
        LibraryFrameRecord frame,
        StockCatalog? catalog = null,
        string tier = "live",
        CancellationToken ct = default)
    {
        scheduler.EnsureFrameMutationAllowed();
        var edit = CatalogStore.DeserializeEdit(frame.EditJson);
        var session = new OpenFrameSession(engine, scheduler, settings, frame, edit, catalog ?? StockCatalog.Shared);
        try
        {
            await session.DecodeAndDevelopAsync(tier, recordHistory: false, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public static async Task<OpenFrameSession> OpenSyntheticAsync(
        EngineActor engine,
        RenderScheduler scheduler,
        AppSettingsStore settings,
        SpkFloatFrameHandle syntheticInput,
        FrameEdit initialEdit,
        PixelSize sourceSize,
        string tier = "live",
        CancellationToken ct = default)
    {
        scheduler.EnsureFrameMutationAllowed();
        var rec = new LibraryFrameRecord
        {
            Id = Guid.NewGuid(),
            FileName = "Synthetic.tiff",
            Width = sourceSize.Width,
            Height = sourceSize.Height,
            EditJson = CatalogStore.SerializeEdit(initialEdit)
        };
        var session = new OpenFrameSession(engine, scheduler, settings, rec, initialEdit, StockCatalog.Shared);
        session._syntheticInput = syntheticInput;
        session.SourceSize = sourceSize;
        try
        {
            await session.OpenEngineAndRenderAsync(tier, forceReprint: false, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public WireContext BuildWireContext(string sceneStamp = "")
    {
        var d = _settings.Data;
        var dt = Frame.CapturedAt ?? DateTimeOffset.Now;
        string filmLabel = _catalog.Stock(Edit.Params.FilmStock)?.ShortName ?? Edit.Params.FilmStock;
        string defaultDate = DateBackSettings.FormatDate(dt, Edit.DateBack.Order);
        string perfData = new PerforationLine(
            null,
            null,
            Probe.ShutterS > 0 ? Probe.ShutterS : null,
            Probe.Aperture > 0 ? Probe.Aperture : null,
            Math.Abs(Edit.Params.ExposureCompensationEv) > 1e-4 ? Edit.Params.ExposureCompensationEv : 0.0).BuildText();

        return new WireContext(
            BodySeed: d.BodySeed,
            FNumber: Probe.Aperture,
            DiBlueCompensation: d.DiBlueCompensation,
            EdrByDefault: d.EdrByDefault,
            HdrByDefault: d.HdrByDefault,
            CropRemapsFrame: d.CropRemapsFrame,
            DefaultEdgeText: filmLabel,
            DefaultDateText: defaultDate,
            PerforationDataText: perfData,
            SceneLayersStamp: sceneStamp);
    }

    public async Task ApplyEditAsync(
        FrameEdit nextEdit,
        string tier = "live",
        bool recordHistory = true,
        string? historyLabel = null,
        CancellationToken ct = default)
    {
        _scheduler.EnsureFrameMutationAllowed();
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var prev = Edit;
        if (prev == nextEdit) return;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        ct = linked.Token;

        var oldCtx = BuildWireContext(_uploadedSceneStamp);
        var newCtxPreview = BuildWireContext(_uploadedSceneStamp);
        var impact = EngineWire.ClassifyChange(prev, nextEdit, oldCtx, newCtxPreview, _catalog);

        Edit = nextEdit;
        Frame = Frame with { EditJson = CatalogStore.SerializeEdit(nextEdit) };
        if (recordHistory)
            History.Record(prev, nextEdit, historyLabel);

        var work = impact switch
        {
            ChangeImpact.None or ChangeImpact.ViewOnly => NotifyViewOnlyAsync(),
            ChangeImpact.Layer2Only => _scheduler.EnqueueAsync(
                $"{Frame.Id}:layer2", RenderJobPriority.Canvas,
                async tok => await UpdateHistogramAndNotifyAsync(tok).ConfigureAwait(false),
                debounceMs: 35, callerCt: ct),
            ChangeImpact.LivePrintOnly => _scheduler.EnqueueAsync(
                $"{Frame.Id}:liveprint", RenderJobPriority.LivePrint,
                async tok => await UpdateSessionParamsAndRenderAsync(tier, forceReprint: true, tok).ConfigureAwait(false),
                debounceMs: 8, callerCt: ct),
            ChangeImpact.Reprint => _scheduler.EnqueueAsync(
                $"{Frame.Id}:reprint", RenderJobPriority.Canvas,
                async tok => await UpdateSessionParamsAndRenderAsync(tier, forceReprint: true, tok).ConfigureAwait(false),
                debounceMs: 30, callerCt: ct),
            ChangeImpact.Redevelop => _scheduler.EnqueueAsync(
                $"{Frame.Id}:redevelop", RenderJobPriority.Canvas,
                async tok => await UpdateSessionParamsAndRenderAsync(tier, forceReprint: false, tok).ConfigureAwait(false),
                debounceMs: 45, callerCt: ct),
            ChangeImpact.Redecode => _scheduler.EnqueueAsync(
                $"{Frame.Id}:redecode", RenderJobPriority.Canvas,
                async tok => await DecodeAndDevelopAsync(tier, recordHistory: false, tok).ConfigureAwait(false),
                debounceMs: 60, callerCt: ct),
            _ => Task.CompletedTask
        };
        await work.ConfigureAwait(false);
    }

    public async Task<bool> UndoAsync(string tier = "live", CancellationToken ct = default)
    {
        _scheduler.EnsureFrameMutationAllowed();
        var prev = History.Undo();
        if (prev == null) return false;
        await ApplyEditAsync(prev, tier, recordHistory: false, ct: ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> RedoAsync(string tier = "live", CancellationToken ct = default)
    {
        _scheduler.EnsureFrameMutationAllowed();
        var next = History.Redo();
        if (next == null) return false;
        await ApplyEditAsync(next, tier, recordHistory: false, ct: ct).ConfigureAwait(false);
        return true;
    }

    public async Task RenderNowAsync(string tier = "live", CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        await _scheduler.EnqueueAsync($"{Frame.Id}:settings", RenderJobPriority.Canvas,
            token => OpenEngineAndRenderAsync(tier, forceReprint: false, token), callerCt: linked.Token).ConfigureAwait(false);
    }

    private Task NotifyViewOnlyAsync()
    {
        FrameUpdated?.Invoke();
        return Task.CompletedTask;
    }

    private async Task DecodeAndDevelopAsync(string tier, bool recordHistory, CancellationToken ct)
    {
        try
        {
            await _engine.RunAsync(() =>
            {
                ct.ThrowIfCancellationRequested();
                DecodeInputInternal();
            }, ct).ConfigureAwait(false);

            await OpenEngineAndRenderAsync(tier, forceReprint: false, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ErrorOccurred?.Invoke(ex.Message);
            throw;
        }
    }

    private void DecodeInputInternal()
    {
        var opts = BuildDecodeOptions();

        SpkFloatFrameHandle inputFrame;
        SpkProbeInfo probe;
        if (_syntheticInput is { } synthetic)
        {
            inputFrame = EngineActor.CopySource(synthetic);
            probe = Probe;
        }
        else if (Frame.Kind == FrameKind.HalfFramePair && Frame.Pair is { } pair &&
            !string.IsNullOrEmpty(pair.LeftPath) && !string.IsNullOrEmpty(pair.RightPath))
        {
            using var da = EngineActor.DecodeFrame(pair.LeftPath, opts);
            using var db = EngineActor.DecodeFrame(pair.RightPath, opts);
            probe = da.Probe;
            inputFrame = EngineActor.ComposeHalfFrame(da.Frame, db.Frame, pair.ToNative());
        }
        else if (Frame.Kind == FrameKind.DoubleExposure && Frame.DoubleExposure is { } dbl &&
                 !string.IsNullOrEmpty(dbl.FrameAPath) && !string.IsNullOrEmpty(dbl.FrameBPath))
        {
            using var da = EngineActor.DecodeFrame(dbl.FrameAPath, opts);
            using var db = EngineActor.DecodeFrame(dbl.FrameBPath, opts);
            probe = da.Probe;
            inputFrame = EngineActor.ComposeDoubleExposure(da.Frame, db.Frame, dbl.ToNative());
        }
        else
        {
            var decoded = EngineActor.DecodeFrame(Frame.SourcePath, opts);
            inputFrame = decoded.Frame;
            probe = decoded.Probe;
        }

        try
        {
            PrepareDecodedInput(inputFrame, probe);
        }
        catch
        {
            inputFrame.Dispose();
            throw;
        }
    }

    private void PrepareDecodedInput(SpkFloatFrameHandle inputFrame, SpkProbeInfo probe)
    {
        var spots = Edit.ActiveRepairSpots;
        if (spots.Count > 0)
        {
            var nativeSpots = spots.Select(s => new SpkRepairSpot
            {
                X0 = (float)s.X0,
                Y0 = (float)s.Y0,
                X1 = (float)s.X1,
                Y1 = (float)s.Y1,
                Radius = (float)s.Radius,
                HasShift = s.HasShift ? 1 : 0,
                ShiftX = (float)s.ShiftX,
                ShiftY = (float)s.ShiftY
            }).ToArray();
            EngineActor.ApplySpotRepairs(inputFrame, nativeSpots);
        }

        NativeMethods.spkwin_float_frame_info(inputFrame.DangerousGetHandle(), out uint w, out uint h, out _);
        var sourceSize = new PixelSize((int)w, (int)h);
        var decodedToSource = MaskMatrix.Identity;
        if ((Edit.FilmEdge.Effective || Edit.Geometry.HasPerspective) && !Edit.Geometry.IsIdentity)
        {
            decodedToSource = Edit.Geometry.OutputToSource(sourceSize);
            EngineActor.ResampleSource(inputFrame, Edit.Geometry.OutputDimensions(sourceSize), decodedToSource);
        }
        _originalLinearPreview?.Dispose();
        _originalLinearPreview = null;
        _decodedInput?.Dispose();
        _decodedInput = inputFrame;
        Probe = probe;
        SourceSize = sourceSize;
        _decodedToSource = decodedToSource;

        _nativeSession?.Dispose();
        _nativeSession = null;
        _appliedWire.Clear();
        _uploadedSceneStamp = "";
    }

    private SpkDecodeOptions BuildDecodeOptions()
    {
        return new SpkDecodeOptions
        {
            RawHeadroom = Edit.Decode.Headroom == RawHeadroom.Headroom ? 1 : 0,
            HasCustomWb = (!Edit.Decode.TemperatureAsShot || !Edit.Decode.TintAsShot) ? 1 : 0,
            TemperatureK = Edit.Decode.Temperature,
            Tint = Edit.Decode.Tint,
            ApplyLensCustom = (Edit.Decode.LensCorrection && Edit.Decode.CustomLens.Active) ? 1 : 0,
            LensDistortionK1 = Edit.Decode.CustomLens.DistortionK1,
            LensVignettingK1 = Edit.Decode.CustomLens.VignettingK1,
            LensTcaR = Edit.Decode.CustomLens.TcaR,
            LensTcaB = Edit.Decode.CustomLens.TcaB
        };
    }

    private void SynchronizeNativeEdit()
    {
        if (_nativeSession == null)
        {
            if (_decodedInput == null) DecodeInputInternal();
            var initial = EngineWire.BuildMap(Edit, BuildWireContext(), _catalog);
            initial["preview_long_edge"] = (double)_settings.Data.PreviewLongEdge;
            var (session, _) = _engine.OpenSession(_decodedInput!, EngineWire.SerializeMap(initial));
            _nativeSession = session;
            _appliedWire = initial;
        }

        UploadSceneLayersIfNeededInternal();
        var current = EngineWire.BuildMap(Edit, BuildWireContext(_uploadedSceneStamp), _catalog);
        current["preview_long_edge"] = (double)_settings.Data.PreviewLongEdge;
        var applied = new SortedDictionary<string, object>(_appliedWire, StringComparer.Ordinal);
        var step = EngineWire.ComputeStepDelta(applied, current);
        if (step.Count > 0)
            _engine.SetSessionParams(_nativeSession!, EngineWire.SerializeMap(step));
        _appliedWire = applied;
    }

    private NativeRenderOutput RenderSourceInternal(string tier, bool outputSrgb = false)
    {
        if (_decodedInput == null) DecodeInputInternal();
        var source = _decodedInput!;
        var geometry = (Edit.FilmEdge.Effective || Edit.Geometry.HasPerspective) ? Geometry.Default : Edit.Geometry;
        using SpkFloatFrameHandle? transformed = geometry.IsIdentity ? null : EngineActor.CopySource(source);
        if (transformed != null)
        {
            EngineActor.ResampleSource(transformed, geometry.OutputDimensions(SourceSize), geometry.OutputToSource(SourceSize));
            source = transformed;
        }
        return _engine.RenderSource(source, SpkViewState.CreateDefault(),
            tier == "full" ? 0 : (uint)_settings.Data.PreviewLongEdge, outputSrgb);
    }

    private NativeRenderOutput RenderPicture(string tier, bool forceReprint = false)
    {
        if (!Edit.AppliesFilm) return RenderSourceInternal(tier);
        SynchronizeNativeEdit();
        return _engine.RenderSession(_nativeSession!, tier, forceReprint);
    }

    private async Task OpenEngineAndRenderAsync(string tier, bool forceReprint, CancellationToken ct)
    {
        await _engine.RunAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            var output = RenderPicture(tier, forceReprint);
            _developedProPhoto?.Dispose();
            _developedProPhoto = output.Frame;
            DevelopedSize = new PixelSize((int)output.Width, (int)output.Height);
            LastRenderMs = output.ElapsedMs;
            LastRenderWasReprint = output.Reprint;
            ComputeHistogramInternal();
        }, ct).ConfigureAwait(false);

        if (!ct.IsCancellationRequested) FrameUpdated?.Invoke();
    }

    private Task UpdateSessionParamsAndRenderAsync(string tier, bool forceReprint, CancellationToken ct) =>
        OpenEngineAndRenderAsync(tier, forceReprint, ct);

    private async Task UpdateHistogramAndNotifyAsync(CancellationToken ct)
    {
        await _engine.RunAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (_developedProPhoto != null) ComputeHistogramInternal();
        }, ct).ConfigureAwait(false);
        if (!ct.IsCancellationRequested) HistogramUpdated?.Invoke();
    }

    private unsafe void UploadSceneLayersIfNeededInternal()
    {
        if (_nativeSession == null) return;
        var active = Edit.Layers.Active(LayerStage.Scene);
        if (active.Count == 0)
        {
            if (!string.IsNullOrEmpty(_uploadedSceneStamp))
            {
                var ident = MaskMatrix.Identity.ToFloat9();
                _engine.SetSceneLayers(_nativeSession, ReadOnlySpan<SpkSceneLayerDesc>.Empty, ident, "");
                _uploadedSceneStamp = "";
            }
            return;
        }

        var planeSz = MaskBaker.CanonicalPlaneSize(SourceSize);
        var bakedList = new List<(LocalLayer Layer, uint W, uint H, (float R, float G, float B) Gain, ushort[] Data)>(active.Count);
        foreach (var l in active)
        {
            var data = MaskBaker.Bake(l, (uint)planeSz.Width, (uint)planeSz.Height);
            var gain = SceneLayerWire.LogGain(l.Scene);
            bakedList.Add((l, (uint)planeSz.Width, (uint)planeSz.Height, gain, data));
        }

        var stamp = SceneLayerWire.ComputeStamp(
            bakedList.Select(b => (b.Layer, b.W, b.H, b.Gain)).ToList(),
            _decodedToSource);

        if (stamp == _uploadedSceneStamp) return;

        var handles = new GCHandle[bakedList.Count];
        try
        {
            var descs = new SpkSceneLayerDesc[bakedList.Count];
            for (int i = 0; i < bakedList.Count; i++)
            {
                handles[i] = GCHandle.Alloc(bakedList[i].Data, GCHandleType.Pinned);
                descs[i] = new SpkSceneLayerDesc
                {
                    MaskU16 = handles[i].AddrOfPinnedObject(),
                    Width = bakedList[i].W,
                    Height = bakedList[i].H,
                    Coverage = bakedList[i].Layer.Coverage
                };
                descs[i].LogGain[0] = bakedList[i].Gain.R;
                descs[i].LogGain[1] = bakedList[i].Gain.G;
                descs[i].LogGain[2] = bakedList[i].Gain.B;
            }
            _engine.SetSceneLayers(_nativeSession, descs, _decodedToSource.ToFloat9(), stamp);
            _uploadedSceneStamp = stamp;
        }
        finally
        {
            for (int i = 0; i < handles.Length; i++)
                if (handles[i].IsAllocated) handles[i].Free();
        }
    }

    public TResult WithLayer2AndLocalLayers<TResult>(Func<SpkLayer2Params, SpkLocalLayer[], TResult> action)
    {
        var activeEdit = Edit.Layers.Active(LayerStage.Edit);
        var lutInfo = ResolveLoadedLut();

        var handles = new List<GCHandle>(activeEdit.Count + 1);
        try
        {
            nint lutPtr = 0;
            if (lutInfo != null)
            {
                var hLut = GCHandle.Alloc(lutInfo.TableRgb, GCHandleType.Pinned);
                handles.Add(hLut);
                lutPtr = hLut.AddrOfPinnedObject();
            }

            var l2 = Edit.Adjustments.ToNative(lutInfo, lutPtr);
            var localArr = new SpkLocalLayer[activeEdit.Count];
            var planeSize = MaskBaker.CanonicalPlaneSize(DevelopedSize.Width > 0 ? DevelopedSize : SourceSize);

            for (int i = 0; i < activeEdit.Count; i++)
            {
                var layer = activeEdit[i];
                ushort[] mask = MaskBaker.Bake(layer, (uint)planeSize.Width, (uint)planeSize.Height);
                var hMask = GCHandle.Alloc(mask, GCHandleType.Pinned);
                handles.Add(hMask);

                localArr[i] = new SpkLocalLayer
                {
                    Enabled = 1,
                    Coverage = layer.Coverage,
                    Width = (uint)planeSize.Width,
                    Height = (uint)planeSize.Height,
                    MaskU16 = hMask.AddrOfPinnedObject()
                };
                layer.Print.WriteTo(ref localArr[i]);
            }

            return action(l2, localArr);
        }
        finally
        {
            foreach (var h in handles)
                if (h.IsAllocated) h.Free();
        }
    }

    private CubeLutData? ResolveLoadedLut()
    {
        var lutRef = Edit.Adjustments.Lut;
        if (lutRef == null || !lutRef.On || string.IsNullOrWhiteSpace(lutRef.FilePath) || !File.Exists(lutRef.FilePath))
            return null;
        if (!_lutCache.TryGetValue(lutRef.FilePath, out var data))
        {
            data = CubeLutParser.ParseFile(lutRef.FilePath);
            _lutCache[lutRef.FilePath] = data;
        }
        return data;
    }

    private void ComputeHistogramInternal()
    {
        if (_developedProPhoto == null) return;
        HistogramBins = WithLayer2AndLocalLayers((l2, locals) =>
            _engine.ComputeViewHistogram(_developedProPhoto, l2, locals, BuildViewState()));
    }

    public async Task<float[]> SamplePixelAsync(float normU, float normV, CancellationToken ct = default)
    {
        return await _engine.RunAsync(() =>
        {
            if (_developedProPhoto == null) return [0f, 0f, 0f];
            return WithLayer2AndLocalLayers((l2, locals) =>
                _engine.SamplePixel(_developedProPhoto, l2, locals, normU, normV));
        }, ct).ConfigureAwait(false);
    }

    public async Task<ushort[]> ComputeSaliencySubjectMaskAsync(uint maskW = 512, uint maskH = 512, CancellationToken ct = default)
    {
        return await _engine.RunAsync(() =>
        {
            if (_developedProPhoto == null) throw new InvalidOperationException("No developed frame available.");
            return EngineActor.ComputeSaliencyMask(_developedProPhoto, maskW, maskH);
        }, ct).ConfigureAwait(false);
    }

    public async Task<SceneLatitudeResult> SolveSceneLatitudeAsync(
        double? highlightPullBack,
        double? shadowPullBack,
        double? rolloff = null,
        double? maxLift = null,
        CancellationToken ct = default)
    {
        return await _engine.RunAsync(() =>
        {
            if (_nativeSession == null) throw new InvalidOperationException("Session is not open.");
            var reqDict = new Dictionary<string, object>();
            if (highlightPullBack.HasValue) reqDict["highlight_pull_back"] = highlightPullBack.Value;
            if (shadowPullBack.HasValue) reqDict["shadow_pull_back"] = shadowPullBack.Value;
            if (rolloff.HasValue) reqDict["rolloff"] = rolloff.Value;
            if (maxLift.HasValue) reqDict["max_lift"] = maxLift.Value;
            string replyJson = _engine.SolveSceneLatitude(_nativeSession, JsonSerializer.Serialize(reqDict));
            using var doc = JsonDocument.Parse(replyJson);
            var root = doc.RootElement;
            var med = root.GetProperty("medium");
            var scn = root.GetProperty("scene");
            var hist = scn.GetProperty("histogram");
            var fit = root.TryGetProperty("fit", out var fitEl) ? fitEl : default;
            var suggested = root.TryGetProperty("suggested", out var sgEl) ? sgEl : default;

            double[] ReadArr(JsonElement el, string prop)
            {
                if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array)
                    return [];
                return arr.EnumerateArray().Select(x => x.GetDouble()).ToArray();
            }

            double ReadNum(JsonElement obj, string prop, double fallback) =>
                obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.TryGetDouble(out double v)
                    ? v : fallback;

            bool ReadBool(JsonElement obj, string prop, bool fallback) =>
                obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) &&
                el.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? el.GetBoolean() : fallback;

            var delta = fit.ValueKind == JsonValueKind.Object && fit.TryGetProperty("params_delta", out var dEl) ? dEl : default;
            var hlSide = fit.ValueKind == JsonValueKind.Object && fit.TryGetProperty("highlight", out var hlEl) ? hlEl : default;
            var shSide = fit.ValueKind == JsonValueKind.Object && fit.TryGetProperty("shadow", out var shEl) ? shEl : default;

            bool sugValid = ReadBool(suggested, "valid", false);
            double sugHl = ReadNum(suggested, "highlight_pull_back", 0.0);
            double sugSh = ReadNum(suggested, "shadow_pull_back", 0.0);

            bool canFit = ReadBool(fit, "valid", false);
            bool hlOn = ReadBool(hlSide, "on", false);
            bool shOn = ReadBool(shSide, "on", false);
            bool solvedActive = ReadBool(delta, "scene_latitude_active", hlOn || shOn);

            double hlKnee = ReadNum(delta, "scene_latitude_highlight_knee", ReadNum(hlSide, "knee", 2.0));
            double hlRoom = ReadNum(delta, "scene_latitude_highlight_room", ReadNum(hlSide, "room", 0.0));
            double shKnee = ReadNum(delta, "scene_latitude_shadow_knee", ReadNum(shSide, "knee", -2.0));
            double shRoom = ReadNum(delta, "scene_latitude_shadow_room", ReadNum(shSide, "room", 0.0));
            double hlPull = ReadNum(hlSide, "pull_back", highlightPullBack ?? sugHl);
            double shPull = ReadNum(shSide, "pull_back", shadowPullBack ?? sugSh);

            string? refusalReason = null;
            if (!canFit)
            {
                if (fit.ValueKind == JsonValueKind.Object && fit.TryGetProperty("issues", out var issuesEl) &&
                    issuesEl.ValueKind == JsonValueKind.Array)
                {
                    var msgs = new List<string>();
                    foreach (var issue in issuesEl.EnumerateArray())
                    {
                        if (issue.ValueKind == JsonValueKind.Object &&
                            issue.TryGetProperty("message", out var msgEl) &&
                            msgEl.GetString() is { Length: > 0 } msg)
                        {
                            msgs.Add(msg);
                        }
                    }
                    if (msgs.Count > 0)
                        refusalReason = string.Join(" ", msgs);
                }
                refusalReason ??= fit.ValueKind == JsonValueKind.Object && fit.TryGetProperty("refused", out var rfn)
                    ? rfn.GetString()
                    : null;
                refusalReason ??= Localizer.L("Cannot fit scene within this film/paper window.");
            }

            return new SceneLatitudeResult(
                med.GetProperty("shadow_ev").GetDouble(),
                med.GetProperty("highlight_ev").GetDouble(),
                med.GetProperty("latitude_stops").GetDouble(),
                ReadArr(med, "ramp_ev"),
                ReadArr(med, "ramp_y"),
                hist.GetProperty("lo_ev").GetDouble(),
                hist.GetProperty("hi_ev").GetDouble(),
                ReadArr(hist, "fractions"),
                hist.TryGetProperty("placed_fractions", out _) ? ReadArr(hist, "placed_fractions") : null,
                hlKnee,
                hlRoom,
                shKnee,
                shRoom,
                hlPull,
                shPull,
                sugHl,
                sugSh,
                sugValid,
                solvedActive,
                canFit,
                refusalReason);
        }, ct).ConfigureAwait(false);
    }

    public async Task ExportAsync(
        string outputPath,
        ExportRecipe recipe,
        byte[]? watermarkRgba8 = null,
        uint watermarkW = 0,
        uint watermarkH = 0,
        bool fullResolution = true,
        CancellationToken ct = default)
    {
        if (!Edit.AppliesFilm && recipe.Format is ExportFormat.TiffDi or ExportFormat.Cube)
            throw new InvalidOperationException(Localizer.L("This format requires film simulation."));
        if (recipe.Format == ExportFormat.Cube)
        {
            await _engine.RunAsync(() =>
                _engine.ExportCubeLut(Edit.Params.PrintStock, $"{Edit.Params.PrintStock} LUT", outputPath, recipe.OverwriteExisting), ct)
                .ConfigureAwait(false);
            return;
        }

        await _engine.RunAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (Edit.AppliesFilm) SynchronizeNativeEdit();

            SpkRgba16FrameHandle? ownedFull = null;
            try
            {
                SpkRgba16FrameHandle srcFrame;
                if (recipe.Format == ExportFormat.TiffDi)
                {
                    var di = _engine.RenderDigitalIntermediate(_nativeSession!);
                    ownedFull = di.Frame;
                    srcFrame = di.Frame;
                }
                else if (fullResolution || _developedProPhoto == null)
                {
                    var ren = RenderPicture("full");
                    ownedFull = ren.Frame;
                    srcFrame = ren.Frame;
                }
                else
                {
                    srcFrame = _developedProPhoto;
                }

                nint pOut = Marshal.StringToCoTaskMemUTF8(outputPath);
                nint pFmt = Marshal.StringToCoTaskMemUTF8(recipe.Format.WireCode());
                nint pSpace = Marshal.StringToCoTaskMemUTF8(recipe.TargetSpace.WireCode());
                GCHandle hWm = default;
                try
                {
                    nint wmPtr = 0;
                    if (watermarkRgba8 is { Length: > 0 } && watermarkW > 0 && watermarkH > 0)
                    {
                        hWm = GCHandle.Alloc(watermarkRgba8, GCHandleType.Pinned);
                        wmPtr = hWm.AddrOfPinnedObject();
                    }

                    var opts = new SpkExportOptions
                    {
                        OutputPathUtf8 = pOut,
                        Format = pFmt,
                        TargetSpace = pSpace,
                        JpegQuality = recipe.JpegQuality.Clamp(1, 100),
                        MaxLongEdge = (uint)Math.Max(0, recipe.MaxLongEdge),
                        Dpi = (uint)Math.Max(72, recipe.Dpi),
                        Overwrite = recipe.OverwriteExisting ? 1 : 0,
                        IncludeMetadata = recipe.IncludeMetadata ? 1 : 0,
                        HasExif = recipe.IncludeMetadata ? 1 : 0,
                        Exif = Probe,
                        CropX = (float)Edit.PrintCrop.Crop.X,
                        CropY = (float)Edit.PrintCrop.Crop.Y,
                        CropW = (float)Edit.PrintCrop.Crop.W,
                        CropH = (float)Edit.PrintCrop.Crop.H,
                        StraightenDeg = (float)Edit.PrintCrop.StraightenDeg,
                        RotateSteps = Edit.PrintCrop.NormalizedTurns,
                        FlipH = Edit.PrintCrop.FlipH ? 1 : 0,
                        FlipV = Edit.PrintCrop.FlipV ? 1 : 0,
                        WatermarkRgba8 = wmPtr,
                        WatermarkW = watermarkW,
                        WatermarkH = watermarkH
                    };

                    WithLayer2AndLocalLayers((l2, locals) =>
                    {
                        _engine.ExportImage(srcFrame, l2, locals, opts);
                        return true;
                    });
                }
                finally
                {
                    Marshal.ZeroFreeCoTaskMemUTF8(pOut);
                    Marshal.ZeroFreeCoTaskMemUTF8(pFmt);
                    Marshal.ZeroFreeCoTaskMemUTF8(pSpace);
                    if (hWm.IsAllocated) hWm.Free();
                }
            }
            finally
            {
                ownedFull?.Dispose();
            }
        }, ct).ConfigureAwait(false);
    }

    public Task ExportPrintSheetAsync(string path, ExportFormat format, PrintLayout layout, CancellationToken ct = default) =>
        _engine.RunAsync(() =>
        {
            var rendered = RenderPicture("full");
            using var frame = rendered.Frame;
            ct.ThrowIfCancellationRequested();
            var crop = Edit.PrintCrop;
            var picture = crop.OutputDimensions(new PixelSize((int)rendered.Width, (int)rendered.Height));
            var plan = PrintSheetPlan.Compute(layout, picture);
            if (plan.Refusal is { } refusal)
                throw new InvalidOperationException(Localizer.L("Print layout cannot be rendered: %@", refusal.ToString()));

            WritePrintSheet(path, format, plan, frame, crop);
        }, ct);

    private unsafe void WritePrintSheet(string path, ExportFormat format, PrintSheetPlan plan,
        SpkRgba16FrameHandle frame, PrintCrop crop)
    {
        WithLayer2AndLocalLayers((layer2, locals) =>
        {
            nint pathUtf8 = 0, formatUtf8 = 0, spaceUtf8 = 0;
            try
            {
                pathUtf8 = Marshal.StringToCoTaskMemUTF8(path);
                formatUtf8 = Marshal.StringToCoTaskMemUTF8(format.WireCode());
                spaceUtf8 = Marshal.StringToCoTaskMemUTF8("srgb");
                fixed (SpkLocalLayer* masks = locals)
                {
                    var item = new SpkSheetItem
                    {
                        Frame = frame.DangerousGetHandle(),
                        Layer2 = layer2,
                        LocalLayers = (nint)masks,
                        LocalLayerCount = (uint)locals.Length,
                        CropX = (float)crop.Crop.X,
                        CropY = (float)crop.Crop.Y,
                        CropW = (float)crop.Crop.W,
                        CropH = (float)crop.Crop.H,
                        RotateSteps = crop.NormalizedTurns,
                        FlipH = crop.FlipH ? 1 : 0,
                        FlipV = crop.FlipV ? 1 : 0
                    };
                    var options = new SpkSheetOptions
                    {
                        OutputPathUtf8 = pathUtf8, Format = formatUtf8, TargetSpace = spaceUtf8,
                        PageW = (uint)plan.SheetPixels.Width, PageH = (uint)plan.SheetPixels.Height,
                        Cols = 1, Rows = 1, Dpi = (uint)plan.Layout.Ppi, JpegQuality = 95,
                        CropMarks = plan.Layout.CropMarks ? 1 : 0, Overwrite = 1
                    };
                    options.BgRgb[0] = options.BgRgb[1] = options.BgRgb[2] = 255;
                    options.TextRgb[0] = options.TextRgb[1] = options.TextRgb[2] = 40;
                    var area = plan.AreaPixels;
                    var placed = plan.PlacedPixels;
                    var placement = new SpkPrintSheetPlacement
                    {
                        AreaX0 = area.MinX, AreaY0 = area.MinY, AreaX1 = area.MaxX, AreaY1 = area.MaxY,
                        PlacedX0 = placed.MinX, PlacedY0 = placed.MinY,
                        PlacedX1 = placed.MaxX, PlacedY1 = placed.MaxY,
                        StraightenDeg = (float)crop.StraightenDeg
                    };
                    _engine.ExportPrintSheet(item, options, placement);
                }
            }
            finally
            {
                Marshal.ZeroFreeCoTaskMemUTF8(pathUtf8);
                Marshal.ZeroFreeCoTaskMemUTF8(formatUtf8);
                Marshal.ZeroFreeCoTaskMemUTF8(spaceUtf8);
            }
            return true;
        });
    }

    public SpkViewState BuildViewState(
        float zoom = 0f,
        float panX = 0f,
        float panY = 0f,
        CompareMode compare = CompareMode.Off,
        float splitPos = 0.5f,
        bool showCropGrid = false,
        bool maskOverlay = false)
    {
        var v = SpkViewState.CreateDefault();
        v.Zoom = zoom;
        v.PanX = panX;
        v.PanY = panY;
        v.CropX = (float)Edit.PrintCrop.Crop.X;
        v.CropY = (float)Edit.PrintCrop.Crop.Y;
        v.CropW = (float)Edit.PrintCrop.Crop.W;
        v.CropH = (float)Edit.PrintCrop.Crop.H;
        v.StraightenDeg = (float)Edit.PrintCrop.StraightenDeg;
        v.RotateSteps = Edit.PrintCrop.NormalizedTurns;
        v.FlipH = Edit.PrintCrop.FlipH ? 1 : 0;
        v.FlipV = Edit.PrintCrop.FlipV ? 1 : 0;
        v.CompareMode = (int)compare;
        v.SplitPos = splitPos.Clamp(0f, 1f);
        v.ShowCropGrid = showCropGrid ? 1 : 0;
        v.MaskOverlay = maskOverlay ? 1 : 0;
        return v;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lifetime.Cancel();
        try
        {
            // Wait for any native work already using these handles before releasing them.
            await _engine.RunAsync(() =>
            {
                _developedProPhoto?.Dispose();
                _originalLinearPreview?.Dispose();
                _nativeSession?.Dispose();
                _decodedInput?.Dispose();
                _syntheticInput?.Dispose();
                _syntheticInput = null;
                _developedProPhoto = null;
                _originalLinearPreview = null;
                _nativeSession = null;
                _decodedInput = null;
            }).ConfigureAwait(false);
        }
        finally
        {
            _lifetime.Dispose();
        }
    }
}
