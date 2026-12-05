using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using SpektraLab.App.Viewport;
using SpektraLab.Core.Catalog;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;
using SpektraLab.Core.Session;
using SpektraLab.Core.Storage;

namespace SpektraLab.App.ViewModels;

public enum AppWorkspace
{
    Library,
    Develop,
    Edit,
    LightTable
}

public sealed class MainViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private AppWorkspace _workspace = AppWorkspace.Develop;
    private LibraryFrameRecord? _selectedFrame;
    private OpenFrameSession? _openSession;
    private readonly SemaphoreSlim _openGate = new(1, 1);
    private CancellationTokenSource? _openRequest;
    private bool _disposed;
    private AppSettingsData _appliedSettings;
    private FrameEdit _edit = new();
    private (Guid Frame, FrameEdit Edit)? _editGesture;
    private bool _dirtyEditDuringGesture;
    private SceneLatitudeResult? _latitudeResult;
    private string? _latitudeStatusText;
    private CanvasInteractionTool _activeTool = CanvasInteractionTool.Navigate;
    private CompareMode _compareMode = CompareMode.Off;
    private float _splitPos = 0.5f;
    private float _zoom; // <=0 = fit
    private float _panX;
    private float _panY;
    private bool _maskOverlay;
    private int _selectedLayerIndex = -1;
    private int _selectedWatermarkIndex = -1;
    private string _statusText = "";
    private string? _lastError;
    private bool _isBusy;
    private bool _isLoadingFrame;
    private SettingsClip? _clipboard;
    private string _sampledRgbText = "";

    public AppPaths Paths { get; }
    public AppSettingsStore Settings { get; }
    public CatalogStore Catalog { get; }
    public PresetAndMaskStore PresetStore { get; }
    public FolderSyncService FolderSync { get; }
    public EngineActor Engine { get; }
    public RenderScheduler Scheduler { get; }
    public StockCatalog StockCatalog { get; } = StockCatalog.Shared;
    public ThumbnailLoader Thumbnails { get; } = new();

    public ObservableCollection<LibraryFrameRecord> Frames { get; } = [];
    public ObservableCollection<LibraryFrameRecord> SelectedFrames { get; } = [];

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? ViewportNeedsRefresh;

    public MainViewModel(AppPaths? paths = null, AppLanguage? languageOverride = null)
    {
        Paths = paths ?? new AppPaths();
        Paths.EnsureCreated();
        Settings = new AppSettingsStore(Paths);
        _appliedSettings = Settings.Data;
        if (languageOverride is { } language)
            Localizer.Shared.Current = language;
        else if (!string.IsNullOrWhiteSpace(Settings.Data.LanguageCode))
            Localizer.Shared.Current = AppLanguageExtensions.FromCode(Settings.Data.LanguageCode);
        else
            Localizer.SetSystemDefaultLanguage();

        Catalog = new CatalogStore(Paths);
        PresetStore = new PresetAndMaskStore(Paths);
        FolderSync = new FolderSyncService(Catalog, Settings);
        Engine = new EngineActor();
        Scheduler = new RenderScheduler();

        Scheduler.BusyChanged += busy => RunOnUi(() =>
        {
            _isBusy = busy;
            Notify(nameof(IsBusy));
            UpdateStatusLine();
        });
        Scheduler.BatchExportStateChanged += _ => RunOnUi(() =>
        {
            Notify(nameof(IsBatchExporting));
            Notify(nameof(CanMutateFrame));
            UpdateStatusLine();
        });
        Localizer.Shared.LanguageChanged += OnLanguageChanged;
        Settings.Changed += OnSettingsChanged;

        RefreshLibrary();
        UpdateStatusLine();
    }

    private void OnLanguageChanged(AppLanguage language) => RunOnUi(() =>
    {
        UpdateStatusLine();
        Notify(nameof(WorkspaceTitle));
    });

    private async void OnSettingsChanged(AppSettingsData settings)
    {
        if (_disposed) return;
        var previous = _appliedSettings;
        _appliedSettings = settings;
        if (settings.ProControl != previous.ProControl)
            Notify(nameof(Edit));

        if (settings.PreviewCopiesLimitBytes < previous.PreviewCopiesLimitBytes ||
            settings.FullRenderCacheLimitBytes < previous.FullRenderCacheLimitBytes)
        {
            var paths = Paths;
            _ = Task.Run(() =>
            {
                if (settings.PreviewCopiesLimitBytes < previous.PreviewCopiesLimitBytes)
                    CacheBudgetService.EnforceDirectoryBudget(paths.ThumbnailsDirectory, settings.PreviewCopiesLimitBytes);
                if (settings.FullRenderCacheLimitBytes < previous.FullRenderCacheLimitBytes)
                    CacheBudgetService.EnforceDirectoryBudget(paths.FullRenderCacheDirectory, settings.FullRenderCacheLimitBytes);
            });
        }

        if (settings.FullRenderCacheLimitBytes < previous.FullRenderCacheLimitBytes)
        {
            _ = TrimEnginePoolAsync(settings.FullRenderCacheLimitBytes);
        }

        if (_openSession is not { } session || !CanMutateFrame) return;
        if (settings.BodySeed == previous.BodySeed &&
            settings.CropRemapsFrame == previous.CropRemapsFrame &&
            settings.DiBlueCompensation == previous.DiBlueCompensation &&
            settings.HdrByDefault == previous.HdrByDefault &&
            settings.EdrByDefault == previous.EdrByDefault &&
            settings.PreviewLongEdge == previous.PreviewLongEdge) return;
        try { await session.RenderNowAsync(); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_openSession, session)) ReportError(ex.Message);
        }
    }

    private async Task TrimEnginePoolAsync(long limitBytes)
    {
        try
        {
            await Engine.RunAsync(() => Engine.TrimPool((ulong)Math.Max(0, limitBytes))).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) { }
        catch (EngineException) { }
    }

    public AppWorkspace Workspace
    {
        get => _workspace;
        set
        {
            if (_workspace == value) return;
            _workspace = value;
            Notify();
            Notify(nameof(IsCanvasVisible));
            Notify(nameof(WorkspaceTitle));
            ViewportNeedsRefresh?.Invoke();
        }
    }

    public bool IsCanvasVisible => _workspace is AppWorkspace.Develop or AppWorkspace.Edit;
    public string WorkspaceTitle => Workspace switch
    {
        AppWorkspace.Library => Localizer.L("Library"),
        AppWorkspace.Develop => Localizer.L("Develop"),
        AppWorkspace.Edit => Localizer.L("Edit"),
        AppWorkspace.LightTable => Localizer.L("Light Table"),
        _ => "SpektraLab"
    };

    public LibraryFrameRecord? SelectedFrame => _selectedFrame;
    public OpenFrameSession? OpenSession => _openSession;
    public FrameEdit Edit => _edit;
    public SceneLatitudeResult? LatitudeResult => _latitudeResult;
    public string? LatitudeStatusText { get => _latitudeStatusText; private set { if (_latitudeStatusText != value) { _latitudeStatusText = value; Notify(); } } }
    public uint[] HistogramBins => _openSession?.HistogramBins ?? new uint[1024];

    public CanvasInteractionTool ActiveTool
    {
        get => _activeTool;
        set { if (_activeTool != value) { _activeTool = value; Notify(); ViewportNeedsRefresh?.Invoke(); } }
    }

    public CompareMode CompareMode
    {
        get => _compareMode;
        set { if (_compareMode != value) { _compareMode = value; Notify(); ViewportNeedsRefresh?.Invoke(); } }
    }

    public float SplitPos
    {
        get => _splitPos;
        set { float c = Math.Clamp(value, 0.02f, 0.98f); if (Math.Abs(_splitPos - c) > 1e-4f) { _splitPos = c; Notify(); } }
    }

    public float Zoom
    {
        get => _zoom;
        set { float c = value <= 0 ? 0f : Math.Clamp(value, 0.1f, 8f); if (Math.Abs(_zoom - c) > 1e-4f) { _zoom = c; Notify(); Notify(nameof(ZoomLabel)); ViewportNeedsRefresh?.Invoke(); } }
    }

    public string ZoomLabel => _zoom <= 0f ? Localizer.L("Fit") : $"{Math.Round(_zoom * 100)}%";
    public float PanX { get => _panX; set { _panX = Math.Clamp(value, -2f, 2f); Notify(); } }
    public float PanY { get => _panY; set { _panY = Math.Clamp(value, -2f, 2f); Notify(); } }

    public bool MaskOverlay
    {
        get => _maskOverlay;
        set { if (_maskOverlay != value) { _maskOverlay = value; Notify(); ViewportNeedsRefresh?.Invoke(); } }
    }

    public int SelectedLayerIndex
    {
        get => _selectedLayerIndex;
        set { if (_selectedLayerIndex != value) { _selectedLayerIndex = value; Notify(); ViewportNeedsRefresh?.Invoke(); } }
    }

    public int SelectedWatermarkIndex
    {
        get => _selectedWatermarkIndex;
        set { if (_selectedWatermarkIndex != value) { _selectedWatermarkIndex = value; Notify(); ViewportNeedsRefresh?.Invoke(); } }
    }

    public string StatusText { get => _statusText; private set { _statusText = value; Notify(); } }
    public string? LastError { get => _lastError; private set { _lastError = value; Notify(); } }
    public bool IsBusy => _isBusy;
    public bool IsLoadingFrame { get => _isLoadingFrame; private set { _isLoadingFrame = value; Notify(); } }
    public bool IsBatchExporting => Scheduler.IsBatchExporting;
    public bool CanMutateFrame => !Scheduler.IsBatchExporting;
    public bool HasOpenFrame => _openSession?.DevelopedFrame != null;
    public bool CanUndo => _openSession?.History.CanUndo ?? false;
    public bool CanRedo => _openSession?.History.CanRedo ?? false;
    public SettingsClip? Clipboard { get => _clipboard; private set { _clipboard = value; Notify(); Notify(nameof(HasClipboard)); } }
    public bool HasClipboard => _clipboard != null;
    public string SampledRgbText { get => _sampledRgbText; private set { _sampledRgbText = value; Notify(); } }

    public WireContext BuildWireContext(LibraryFrameRecord? frame = null, FrameEdit? editOverride = null)
    {
        var d = Settings.Data;
        var rec = frame ?? _selectedFrame;
        var ed = editOverride ?? (rec != null ? CatalogStore.DeserializeEdit(rec.EditJson) : _edit);
        var dt = rec?.CapturedAt ?? DateTimeOffset.Now;
        string filmLabel = StockCatalog.Stock(ed.Params.FilmStock)?.ShortName ?? ed.Params.FilmStock;
        string defaultDate = DateBackSettings.FormatDate(dt, ed.DateBack.Order);
        return new WireContext(
            BodySeed: d.BodySeed,
            FNumber: 0.0,
            DiBlueCompensation: d.DiBlueCompensation,
            EdrByDefault: d.EdrByDefault,
            HdrByDefault: d.HdrByDefault,
            CropRemapsFrame: d.CropRemapsFrame,
            DefaultEdgeText: filmLabel,
            DefaultDateText: defaultDate,
            PerforationDataText: "",
            SceneLayersStamp: "");
    }

    public void RefreshLibrary(LibraryQueryFilter? filter = null)
    {
        Frames.Clear();
        foreach (var rec in Catalog.QueryFrames(filter))
            Frames.Add(rec);
        Notify(nameof(Frames));
    }

    public async Task OpenFrameAsync(LibraryFrameRecord frame, AppWorkspace? targetWorkspace = null)
    {
        if (_disposed || Scheduler.IsBatchExporting) return;
        using var request = new CancellationTokenSource();
        _openRequest?.Cancel();
        _openRequest = request;
        LastError = null;
        IsLoadingFrame = true;
        bool entered = false;
        try
        {
            await _openGate.WaitAsync(request.Token);
            entered = true;
            request.Token.ThrowIfCancellationRequested();
            if (Scheduler.IsBatchExporting) return;

            FlushPendingGesturePersistence();
            _editGesture = null;

            if (_openSession is { } previous)
            {
                previous.FrameUpdated -= OnSessionFrameUpdated;
                previous.HistogramUpdated -= OnSessionHistogramUpdated;
                previous.ErrorOccurred -= OnSessionError;
                _openSession = null;
                _latitudeResult = null;
                Notify(nameof(LatitudeResult));
                LatitudeStatusText = null;
                NotifyAllEditBindings();
                await previous.DisposeAsync();
            }

            frame = Catalog.GetFrame(frame.Id) ?? frame;
            var session = await OpenFrameSession.OpenAsync(Engine, Scheduler, Settings, frame, StockCatalog,
                ct: request.Token);
            if (request.IsCancellationRequested || Scheduler.IsBatchExporting)
            {
                await session.DisposeAsync();
                return;
            }

            session.FrameUpdated += OnSessionFrameUpdated;
            session.HistogramUpdated += OnSessionHistogramUpdated;
            session.ErrorOccurred += OnSessionError;
            _openSession = session;
            _selectedFrame = frame;
            _edit = session.Edit;
            _zoom = _panX = _panY = 0f;
            _latitudeResult = null;
            LatitudeStatusText = null;

            if (targetWorkspace.HasValue)
                Workspace = targetWorkspace.Value;

            Notify(nameof(SelectedFrame));
            Notify(nameof(LatitudeResult));
            NotifyAllEditBindings();
            ViewportNeedsRefresh?.Invoke();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_openRequest, request))
            {
                LastError = ex.Message;
                UpdateStatusLine();
            }
        }
        finally
        {
            if (entered) _openGate.Release();
            if (ReferenceEquals(_openRequest, request))
            {
                _openRequest = null;
                IsLoadingFrame = false;
            }
        }
    }

    public async Task OpenFilePathAsync(string path)
    {
        var list = FolderSync.ImportFiles([path]);
        RefreshLibrary();
        if (list.Count > 0)
            await OpenFrameAsync(list[0], AppWorkspace.Develop);
    }

    public Task StepFrameAsync(int offset)
    {
        if (!CanMutateFrame || Frames.Count == 0) return Task.CompletedTask;
        var current = _selectedFrame is { } selected ? Frames.IndexOf(selected) : -1;
        int index = current < 0 ? 0 : Math.Clamp(current + offset, 0, Frames.Count - 1);
        return current != index ? OpenFrameAsync(Frames[index]) : Task.CompletedTask;
    }

    public void BeginEditGesture()
    {
        if (_openSession is { } session && CanMutateFrame)
            _editGesture = (session.Frame.Id, Edit);
    }

    public void EndEditGesture()
    {
        var start = _editGesture;
        _editGesture = null;
        FlushPendingGesturePersistence();
        if (start is { } previous && _openSession is { } session && session.Frame.Id == previous.Frame &&
            previous.Edit != Edit)
        {
            session.History.Record(previous.Edit, Edit);
            Notify(nameof(CanUndo));
            Notify(nameof(CanRedo));
        }
    }

    private void FlushPendingGesturePersistence()
    {
        if (!_dirtyEditDuringGesture || _openSession is not { } session) return;
        _dirtyEditDuringGesture = false;
        Catalog.UpdateEdit(session.Frame.Id, _edit);
        ReplaceFrameInCollection(session.Frame with { EditJson = CatalogStore.SerializeEdit(_edit) });
    }

    public void CommitEdit(Func<FrameEdit, FrameEdit> mutator, bool recordHistory = true, string? label = null)
    {
        if (_openSession == null || Scheduler.IsBatchExporting) return;
        var prev = _edit;
        var next = mutator(prev);
        if (next == prev) return;
        bool deferDbWrite = _editGesture != null && !recordHistory;
        var ctx = _openSession.BuildWireContext();
        var impact = EngineWire.ClassifyChange(prev, next, ctx, ctx, StockCatalog);
        _edit = next;
        if (deferDbWrite)
        {
            _dirtyEditDuringGesture = true;
        }
        else
        {
            _dirtyEditDuringGesture = false;
            Catalog.UpdateEdit(_openSession.Frame.Id, next);
            ReplaceFrameInCollection(_openSession.Frame with { EditJson = CatalogStore.SerializeEdit(next) });
        }
        NotifyAllEditBindings();
        _ = ApplyEditSafeAsync(next, recordHistory, label);
        if (impact == ChangeImpact.Layer2Only)
            ViewportNeedsRefresh?.Invoke();
    }

    private async Task ApplyEditSafeAsync(FrameEdit next, bool recordHistory, string? label)
    {
        if (_openSession == null) return;
        try
        {
            LastError = null;
            await _openSession.ApplyEditAsync(next, recordHistory: recordHistory, historyLabel: label);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            RunOnUi(() =>
            {
                LastError = ex.Message;
                UpdateStatusLine();
            });
        }
    }

    public async Task UndoAsync()
    {
        if (_openSession == null || !CanUndo || !CanMutateFrame) return;
        if (await _openSession.UndoAsync())
        {
            _edit = _openSession.Edit;
            Catalog.UpdateEdit(_openSession.Frame.Id, _edit);
            NotifyAllEditBindings();
            ViewportNeedsRefresh?.Invoke();
        }
    }

    public async Task RedoAsync()
    {
        if (_openSession == null || !CanRedo || !CanMutateFrame) return;
        if (await _openSession.RedoAsync())
        {
            _edit = _openSession.Edit;
            Catalog.UpdateEdit(_openSession.Frame.Id, _edit);
            NotifyAllEditBindings();
            ViewportNeedsRefresh?.Invoke();
        }
    }

    public async Task RefreshSceneLatitudePreviewAsync()
    {
        if (_openSession == null || !Edit.AppliesFilm) return;
        try
        {
            var sl = Edit.Params.SceneLatitude;
            var res = await _openSession.SolveSceneLatitudeAsync(sl.HighlightPullBack, sl.ShadowPullBack);
            _latitudeResult = res;
            Notify(nameof(LatitudeResult));
            LatitudeStatusText = res.CanFit ? null : res.RefusalReason;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LatitudeStatusText = ex.Message;
        }
    }

    public async Task SolveAndApplyScenePlacementAsync(double? highlightPullBack, double? shadowPullBack)
    {
        if (_openSession == null || !CanMutateFrame) return;
        try
        {
            var res = await _openSession.SolveSceneLatitudeAsync(highlightPullBack, shadowPullBack);
            _latitudeResult = res;
            Notify(nameof(LatitudeResult));
            if (res.CanFit)
            {
                bool isAutoFit = !highlightPullBack.HasValue && !shadowPullBack.HasValue;
                LatitudeStatusText = isAutoFit && !res.SolvedActive
                    ? Localizer.L("Scene already fits inside this film/paper window.")
                    : null;
                CommitEdit(e => e with
                {
                    Params = e.Params with
                    {
                        SceneLatitude = e.Params.SceneLatitude with
                        {
                            Active = res.SolvedActive,
                            HighlightPullBack = res.SolvedHighlightPullBack,
                            ShadowPullBack = res.SolvedShadowPullBack,
                            HighlightKnee = res.SolvedHighlightKnee,
                            HighlightRoom = res.SolvedHighlightRoom,
                            ShadowKnee = res.SolvedShadowKnee,
                            ShadowRoom = res.SolvedShadowRoom
                        }
                    }
                }, recordHistory: true, label: Localizer.L("Scene Placement"));
            }
            else
            {
                LatitudeStatusText = res.RefusalReason;
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            UpdateStatusLine();
        }
    }

    public void CopySettings(ClipboardGroups groups = ClipboardGroups.All)
    {
        Clipboard = new SettingsClip(groups, _edit);
    }

    public void PasteSettingsToCurrent()
    {
        if (_clipboard == null || _openSession == null || !CanMutateFrame) return;
        var sz = _openSession.SourceSize;
        CommitEdit(e => e.ApplyClip(_clipboard, sz), recordHistory: true, label: Localizer.L("Paste Settings"));
    }

    public void CopySettingsFrom(LibraryFrameRecord frame, ClipboardGroups groups = ClipboardGroups.All)
    {
        var current = Catalog.GetFrame(frame.Id) ?? frame;
        Clipboard = new SettingsClip(groups, CatalogStore.DeserializeEdit(current.EditJson));
    }

    public void PasteSettingsToSelection()
    {
        if (_clipboard == null || SelectedFrames.Count == 0 || !CanMutateFrame) return;
        foreach (var selected in SelectedFrames.ToList())
        {
            if (_openSession?.Frame.Id == selected.Id)
            {
                PasteSettingsToCurrent();
                continue;
            }
            var frame = Catalog.GetFrame(selected.Id);
            if (frame == null) continue;
            var edit = CatalogStore.DeserializeEdit(frame.EditJson).ApplyClip(_clipboard, frame.Size);
            Catalog.UpdateEdit(frame.Id, edit);
            ReplaceFrameInCollection(frame with { EditJson = CatalogStore.SerializeEdit(edit) });
        }
        Notify(nameof(Frames));
    }

    public async Task SamplePixelAtAsync(double normU, double normV)
    {
        if (_openSession == null) return;
        var rgb = await _openSession.SamplePixelAsync((float)normU, (float)normV);
        RunOnUi(() => SampledRgbText = $"R {(rgb[0] * 100):F0}%  G {(rgb[1] * 100):F0}%  B {(rgb[2] * 100):F0}%");
    }

    public void ToggleFavouriteSelected()
    {
        if (_selectedFrame == null) return;
        bool next = !_selectedFrame.IsFavourite;
        Catalog.UpdateFavouriteAndRating(_selectedFrame.Id, isFav: next);
        _selectedFrame = _selectedFrame with { IsFavourite = next };
        ReplaceFrameInCollection(_selectedFrame);
        Notify(nameof(SelectedFrame));
    }

    public void SetRatingSelected(int rating)
    {
        if (_selectedFrame == null) return;
        int r = rating == _selectedFrame.Rating ? 0 : rating;
        Catalog.UpdateFavouriteAndRating(_selectedFrame.Id, rating: r);
        _selectedFrame = _selectedFrame with { Rating = r };
        ReplaceFrameInCollection(_selectedFrame);
        Notify(nameof(SelectedFrame));
    }

    private void ReplaceFrameInCollection(LibraryFrameRecord updated)
    {
        for (int i = 0; i < Frames.Count; i++)
        {
            if (Frames[i].Id == updated.Id) { Frames[i] = updated; break; }
        }
        for (int i = 0; i < SelectedFrames.Count; i++)
        {
            if (SelectedFrames[i].Id == updated.Id) { SelectedFrames[i] = updated; break; }
        }
        if (_selectedFrame?.Id == updated.Id)
            _selectedFrame = updated;
    }

    private void OnSessionFrameUpdated()
    {
        RunOnUi(() =>
        {
            if (_openSession != null)
            {
                string film = _openSession.Edit.Params.FilmStock;
                string paper = _openSession.Edit.Params.PrintStock;
                if (Settings.Data.LastFilm != film || Settings.Data.LastPaper != paper)
                {
                    Settings.Update(s => s with
                    {
                        LastFilm = film,
                        LastPaper = paper
                    });
                }
            }
            Notify(nameof(HasOpenFrame));
            Notify(nameof(HistogramBins));
            Notify(nameof(CanUndo));
            Notify(nameof(CanRedo));
            UpdateStatusLine();
            ViewportNeedsRefresh?.Invoke();
        });
    }

    private void OnSessionHistogramUpdated()
    {
        RunOnUi(() => Notify(nameof(HistogramBins)));
    }

    private void OnSessionError(string err) => ReportError(err);

    internal void ReportError(string err) =>
        RunOnUi(() => { LastError = err; UpdateStatusLine(); });

    private void NotifyAllEditBindings()
    {
        Notify(nameof(Edit));
        Notify(nameof(HasOpenFrame));
        Notify(nameof(CanUndo));
        Notify(nameof(CanRedo));
        UpdateStatusLine();
    }

    private void UpdateStatusLine()
    {
        if (Scheduler.IsBatchExporting)
        {
            StatusText = Localizer.L("Exporting...") + " · " + Localizer.L("Locked");
            return;
        }
        if (!string.IsNullOrEmpty(LastError))
        {
            StatusText = LastError;
            return;
        }
        if (_openSession == null)
        {
            StatusText = Frames.Count == 0
                ? Localizer.L("No photos yet")
                : $"{Frames.Count} {Localizer.L("frames")}";
            return;
        }

        string verb = IsBusy ? Localizer.L("Developing") : Localizer.L("Developed");
        string pair = StockCatalog.PairText(
            Edit.Params.FilmStock,
            Edit.Params.PrintStock,
            Edit.Params.ScanFilm,
            Edit.Params.DigitalIntermediate);
        string timing = _openSession.LastRenderMs > 0 ? $" · {_openSession.LastRenderMs:F0} ms" : "";
        StatusText = $"{verb}{Fmt.Dot}{pair}{timing}";
    }

    private static void RunOnUi(Action act)
    {
        var disp = Application.Current?.Dispatcher;
        if (disp == null || disp.CheckAccess()) act();
        else disp.BeginInvoke(act);
    }

    private void Notify([CallerMemberName] string? prop = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        Localizer.Shared.LanguageChanged -= OnLanguageChanged;
        Settings.Changed -= OnSettingsChanged;
        _openRequest?.Cancel();
        await _openGate.WaitAsync();
        try
        {
            FlushPendingGesturePersistence();
            if (_openSession is { } session)
            {
                session.FrameUpdated -= OnSessionFrameUpdated;
                session.HistogramUpdated -= OnSessionHistogramUpdated;
                session.ErrorOccurred -= OnSessionError;
                _openSession = null;
                await session.DisposeAsync();
            }
            await Scheduler.DisposeAsync();
            Thumbnails.Clear();
            Catalog.Dispose();
            Engine.Dispose();
        }
        finally
        {
            _openGate.Release();
        }
    }
}
