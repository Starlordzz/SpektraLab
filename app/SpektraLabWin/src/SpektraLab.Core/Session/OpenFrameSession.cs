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

    private SpkFloatFrameHandle? _decodedInput;
    private SpkSessionHandle? _nativeSession;
    private SpkRgba16FrameHandle? _developedProPhoto;
    private SpkRgba16FrameHandle? _originalLinearPreview;
    private SortedDictionary<string, object> _appliedWire = new(StringComparer.Ordinal);
    private string _uploadedSceneStamp = "";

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

    public void SetOriginalPreviewFrame(SpkRgba16FrameHandle? frame)
    {
        if (ReferenceEquals(_originalLinearPreview, frame)) return;
        _originalLinearPreview?.Dispose();
        _originalLinearPreview = frame;
    }

    public event Action? FrameUpdated;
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
        string tier = "preview",
        CancellationToken ct = default)
    {
        scheduler.EnsureFrameMutationAllowed();
        var edit = CatalogStore.DeserializeEdit(frame.EditJson);
        var session = new OpenFrameSession(engine, scheduler, settings, frame, edit, catalog ?? StockCatalog.Shared);
        await session.DecodeAndDevelopAsync(tier, recordHistory: false, ct).ConfigureAwait(false);
        return session;
    }

    public static async Task<OpenFrameSession> OpenSyntheticAsync(
        EngineActor engine,
        RenderScheduler scheduler,
        AppSettingsStore settings,
        SpkFloatFrameHandle syntheticInput,
        FrameEdit initialEdit,
        PixelSize sourceSize,
        string tier = "preview",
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
        session._decodedInput = syntheticInput;
        session.SourceSize = sourceSize;
        await session.OpenEngineAndRenderAsync(tier, forceReprint: false, ct).ConfigureAwait(false);
        return session;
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

    public Task ApplyEditAsync(
        FrameEdit nextEdit,
        string tier = "preview",
        bool recordHistory = true,
        string? historyLabel = null,
        CancellationToken ct = default)
    {
        _scheduler.EnsureFrameMutationAllowed();
        var prev = Edit;
        if (prev == nextEdit) return Task.CompletedTask;

        var oldCtx = BuildWireContext(_uploadedSceneStamp);
        var newCtxPreview = BuildWireContext(_uploadedSceneStamp);
        var impact = EngineWire.ClassifyChange(prev, nextEdit, oldCtx, newCtxPreview, _catalog);

        Edit = nextEdit;
        Frame = Frame with { EditJson = CatalogStore.SerializeEdit(nextEdit) };
        if (recordHistory)
            History.Record(prev, nextEdit, historyLabel);

        return impact switch
        {
            ChangeImpact.None or ChangeImpact.ViewOnly => NotifyViewOnlyAsync(),
            ChangeImpact.Layer2Only => _scheduler.EnqueueAsync(
                "layer2", RenderJobPriority.Canvas,
                async tok => await UpdateHistogramAndNotifyAsync(tok).ConfigureAwait(false),
                debounceMs: 0, callerCt: ct),
            ChangeImpact.LivePrintOnly => _scheduler.EnqueueAsync(
                "liveprint", RenderJobPriority.LivePrint,
                async tok => await UpdateSessionParamsAndRenderAsync(tier, forceReprint: false, tok).ConfigureAwait(false),
                debounceMs: 12, callerCt: ct),
            ChangeImpact.Reprint => _scheduler.EnqueueAsync(
                "reprint", RenderJobPriority.Canvas,
                async tok => await UpdateSessionParamsAndRenderAsync(tier, forceReprint: true, tok).ConfigureAwait(false),
                debounceMs: 30, callerCt: ct),
            ChangeImpact.Redevelop => _scheduler.EnqueueAsync(
                "redevelop", RenderJobPriority.Canvas,
                async tok => await UpdateSessionParamsAndRenderAsync(tier, forceReprint: false, tok).ConfigureAwait(false),
                debounceMs: 45, callerCt: ct),
            ChangeImpact.Redecode => _scheduler.EnqueueAsync(
                "redecode", RenderJobPriority.Canvas,
                async tok => await DecodeAndDevelopAsync(tier, recordHistory: false, tok).ConfigureAwait(false),
                debounceMs: 60, callerCt: ct),
            _ => Task.CompletedTask
        };
    }

    public async Task<bool> UndoAsync(string tier = "preview", CancellationToken ct = default)
    {
        _scheduler.EnsureFrameMutationAllowed();
        var prev = History.Undo();
        if (prev == null) return false;
        await ApplyEditAsync(prev, tier, recordHistory: false, ct: ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> RedoAsync(string tier = "preview", CancellationToken ct = default)
    {
        _scheduler.EnsureFrameMutationAllowed();
        var next = History.Redo();
        if (next == null) return false;
        await ApplyEditAsync(next, tier, recordHistory: false, ct: ct).ConfigureAwait(false);
        return true;
    }

    public async Task RenderNowAsync(string tier = "preview", CancellationToken ct = default)
    {
        await OpenEngineAndRenderAsync(tier, forceReprint: false, ct).ConfigureAwait(false);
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
        if (Frame.Kind == FrameKind.HalfFramePair && Frame.Pair is { } pair &&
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
        _decodedInput?.Dispose();
        _decodedInput = inputFrame;
        Probe = probe;
        SourceSize = new PixelSize((int)w, (int)h);

        _nativeSession?.Dispose();
        _nativeSession = null;
        _appliedWire.Clear();
        _uploadedSceneStamp = "";
    }

    private SpkDecodeOptions BuildDecodeOptions()
    {
        bool hostCut = Edit.FilmEdge.Effective && !Edit.Geometry.Crop.IsIdentity;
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
            LensTcaB = Edit.Decode.CustomLens.TcaB,
            HasCut = hostCut ? 1 : 0,
            CutX = Edit.Geometry.Crop.X,
            CutY = Edit.Geometry.Crop.Y,
            CutW = Edit.Geometry.Crop.W,
            CutH = Edit.Geometry.Crop.H
        };
    }

    private async Task OpenEngineAndRenderAsync(string tier, bool forceReprint, CancellationToken ct)
    {
        await _engine.RunAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (_decodedInput == null) DecodeInputInternal();

            var initialCtx = BuildWireContext(sceneStamp: "");
            var wireMap = EngineWire.BuildMap(Edit, initialCtx, _catalog);

            if (_nativeSession == null)
            {
                string json = EngineWire.SerializeMap(wireMap);
                var (ses, _) = _engine.OpenSession(_decodedInput!, json);
                _nativeSession = ses;
                _appliedWire = wireMap;
            }

            UploadSceneLayersIfNeededInternal();

            string stampNow = _uploadedSceneStamp;
            var fullMap = EngineWire.BuildMap(Edit, BuildWireContext(stampNow), _catalog);
            var step = EngineWire.ComputeStepDelta(_appliedWire, fullMap);
            if (step.Count > 0)
                _engine.SetSessionParams(_nativeSession!, EngineWire.SerializeMap(step));

            var output = _engine.RenderSession(_nativeSession!, tier, forceReprint);
            _developedProPhoto?.Dispose();
            _developedProPhoto = output.Frame;
            DevelopedSize = new PixelSize((int)output.Width, (int)output.Height);
            LastRenderMs = output.ElapsedMs;
            LastRenderWasReprint = output.Reprint;

            ComputeHistogramInternal();
        }, ct).ConfigureAwait(false);

        FrameUpdated?.Invoke();
    }

    private async Task UpdateSessionParamsAndRenderAsync(string tier, bool forceReprint, CancellationToken ct)
    {
        await _engine.RunAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (_nativeSession == null)
            {
                if (_decodedInput == null) DecodeInputInternal();
                var initMap = EngineWire.BuildMap(Edit, BuildWireContext(""), _catalog);
                var (ses, _) = _engine.OpenSession(_decodedInput!, EngineWire.SerializeMap(initMap));
                _nativeSession = ses;
                _appliedWire = initMap;
            }

            UploadSceneLayersIfNeededInternal();
            var fullMap = EngineWire.BuildMap(Edit, BuildWireContext(_uploadedSceneStamp), _catalog);
            var step = EngineWire.ComputeStepDelta(_appliedWire, fullMap);
            if (step.Count > 0)
                _engine.SetSessionParams(_nativeSession!, EngineWire.SerializeMap(step));

            var output = _engine.RenderSession(_nativeSession!, tier, forceReprint);
            _developedProPhoto?.Dispose();
            _developedProPhoto = output.Frame;
            DevelopedSize = new PixelSize((int)output.Width, (int)output.Height);
            LastRenderMs = output.ElapsedMs;
            LastRenderWasReprint = output.Reprint;

            ComputeHistogramInternal();
        }, ct).ConfigureAwait(false);

        FrameUpdated?.Invoke();
    }

    private async Task UpdateHistogramAndNotifyAsync(CancellationToken ct)
    {
        await _engine.RunAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (_developedProPhoto != null) ComputeHistogramInternal();
        }, ct).ConfigureAwait(false);
        FrameUpdated?.Invoke();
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
            MaskMatrix.Identity);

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
            _engine.SetSceneLayers(_nativeSession, descs, MaskMatrix.Identity.ToFloat9(), stamp);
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
            _engine.ComputeHistogram(_developedProPhoto, l2, locals));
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

            double[] ReadArr(JsonElement el, string prop)
            {
                if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array)
                    return [];
                return arr.EnumerateArray().Select(x => x.GetDouble()).ToArray();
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
                fit.ValueKind == JsonValueKind.Object && fit.TryGetProperty("highlight_knee", out var hk) ? hk.GetDouble() : 2.0,
                fit.ValueKind == JsonValueKind.Object && fit.TryGetProperty("highlight_room", out var hr) ? hr.GetDouble() : 0.0,
                fit.ValueKind == JsonValueKind.Object && fit.TryGetProperty("shadow_knee", out var sk) ? sk.GetDouble() : -2.0,
                fit.ValueKind == JsonValueKind.Object && fit.TryGetProperty("shadow_room", out var sr) ? sr.GetDouble() : 0.0,
                fit.ValueKind != JsonValueKind.Object || !fit.TryGetProperty("refused", out var rf) || string.IsNullOrEmpty(rf.GetString()),
                fit.ValueKind == JsonValueKind.Object && fit.TryGetProperty("refused", out var rfn) ? rfn.GetString() : null);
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
            if (_nativeSession == null)
            {
                if (_decodedInput == null) DecodeInputInternal();
                var initMap = EngineWire.BuildMap(Edit, BuildWireContext(""), _catalog);
                var (ses, _) = _engine.OpenSession(_decodedInput!, EngineWire.SerializeMap(initMap));
                _nativeSession = ses;
                _appliedWire = initMap;
            }
            UploadSceneLayersIfNeededInternal();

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
                    var ren = _engine.RenderSession(_nativeSession!, "full", forceReprint: false);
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

    public ValueTask DisposeAsync()
    {
        _developedProPhoto?.Dispose();
        _originalLinearPreview?.Dispose();
        _nativeSession?.Dispose();
        _decodedInput?.Dispose();
        return ValueTask.CompletedTask;
    }
}
