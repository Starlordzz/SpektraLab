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
    private FrameEdit _edit = new();
    private SceneLatitudeResult? _latitudeResult;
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

    public ObservableCollection<LibraryFrameRecord> Frames { get; } = [];
    public ObservableCollection<LibraryFrameRecord> SelectedFrames { get; } = [];

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? ViewportNeedsRefresh;

    public MainViewModel(AppPaths? paths = null)
    {
        Paths = paths ?? new AppPaths();
        Paths.EnsureCreated();
        Settings = new AppSettingsStore(Paths);
        if (!string.IsNullOrWhiteSpace(Settings.Data.LanguageCode))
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
        Localizer.Shared.LanguageChanged += _ => RunOnUi(() =>
        {
            UpdateStatusLine();
            Notify(nameof(WorkspaceTitle));
        });

        RefreshLibrary();
        UpdateStatusLine();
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
        Scheduler.EnsureFrameMutationAllowed();
        LastError = null;
        IsLoadingFrame = true;
        try
        {
            if (_openSession != null)
            {
                _openSession.FrameUpdated -= OnSessionFrameUpdated;
                _openSession.ErrorOccurred -= OnSessionError;
                await _openSession.DisposeAsync();
            }

            _selectedFrame = frame;
            Notify(nameof(SelectedFrame));

            var ses = await OpenFrameSession.OpenAsync(Engine, Scheduler, Settings, frame, StockCatalog);
            ses.FrameUpdated += OnSessionFrameUpdated;
            ses.ErrorOccurred += OnSessionError;
            _openSession = ses;
            _edit = ses.Edit;
            _zoom = 0f;
            _panX = 0f;
            _panY = 0f;

            if (targetWorkspace.HasValue)
                Workspace = targetWorkspace.Value;

            NotifyAllEditBindings();
            UpdateStatusLine();
            ViewportNeedsRefresh?.Invoke();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            UpdateStatusLine();
        }
        finally
        {
            IsLoadingFrame = false;
        }
    }

    public async Task OpenFilePathAsync(string path)
    {
        var list = FolderSync.ImportFiles([path]);
        RefreshLibrary();
        if (list.Count > 0)
            await OpenFrameAsync(list[0], AppWorkspace.Develop);
    }

    public void CommitEdit(Func<FrameEdit, FrameEdit> mutator, bool recordHistory = true, string? label = null)
    {
        if (_openSession == null || Scheduler.IsBatchExporting) return;
        var next = mutator(_edit);
        if (next == _edit) return;
        _edit = next;
        Catalog.UpdateEdit(_openSession.Frame.Id, next);
        ReplaceFrameInCollection(_openSession.Frame with { EditJson = CatalogStore.SerializeEdit(next) });
        NotifyAllEditBindings();
        _ = ApplyEditSafeAsync(next, recordHistory, label);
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
                CommitEdit(e => e with
                {
                    Params = e.Params with
                    {
                        SceneLatitude = e.Params.SceneLatitude with
                        {
                            Active = (highlightPullBack ?? 0) > 0 || (shadowPullBack ?? 0) > 0,
                            HighlightPullBack = highlightPullBack ?? e.Params.SceneLatitude.HighlightPullBack,
                            ShadowPullBack = shadowPullBack ?? e.Params.SceneLatitude.ShadowPullBack,
                            HighlightKnee = res.SolvedHighlightKnee,
                            HighlightRoom = res.SolvedHighlightRoom,
                            ShadowKnee = res.SolvedShadowKnee,
                            ShadowRoom = res.SolvedShadowRoom
                        }
                    }
                }, recordHistory: true, label: Localizer.L("Scene Placement"));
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

    public void PasteSettingsToSelection()
    {
        if (_clipboard == null || SelectedFrames.Count == 0 || !CanMutateFrame) return;
        foreach (var rec in SelectedFrames.ToList())
        {
            var ed = CatalogStore.DeserializeEdit(rec.EditJson).ApplyClip(_clipboard, rec.Size);
            Catalog.UpdateEdit(rec.Id, ed);
            ReplaceFrameInCollection(rec with { EditJson = CatalogStore.SerializeEdit(ed) });
        }
        if (_openSession != null && SelectedFrames.Any(f => f.Id == _openSession.Frame.Id))
            PasteSettingsToCurrent();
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
    }

    private void OnSessionFrameUpdated()
    {
        RunOnUi(() =>
        {
            if (_openSession != null)
            {
                Settings.Update(s => s with
                {
                    LastFilm = _openSession.Edit.Params.FilmStock,
                    LastPaper = _openSession.Edit.Params.PrintStock
                });
            }
            Notify(nameof(HasOpenFrame));
            Notify(nameof(HistogramBins));
            Notify(nameof(CanUndo));
            Notify(nameof(CanRedo));
            UpdateStatusLine();
            ViewportNeedsRefresh?.Invoke();
        });
    }

    private void OnSessionError(string err) =>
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
        if (_openSession != null) await _openSession.DisposeAsync();
        Scheduler.Dispose();
        Catalog.Dispose();
        Engine.Dispose();
    }
}
