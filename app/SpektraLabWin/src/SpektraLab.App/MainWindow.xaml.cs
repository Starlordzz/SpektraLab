using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SpektraLab.App.Interop;
using SpektraLab.App.Themes;
using SpektraLab.App.ViewModels;
using SpektraLab.App.Viewport;
using SpektraLab.Core.Catalog;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;
using SpektraLab.Core.Session;
using SpektraLab.Core.Storage;

namespace SpektraLab.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly CanvasOverlayWindow _overlay = new();
    private readonly TypingKeyGuard _keyGuard = new();
    private readonly ObservableCollection<FilmstripTileItem> _filmstripItems = [];
    private int _filmstripThumbGen;
    private bool _closing;
    private bool _showingModal;
    private bool _refreshingViewport;
    private bool _viewportRefreshRequested;
    private double _inspectorWidth = 320;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        DwmHelper.Track(this);
        _vm = vm;

        Appearance.Apply(_vm.Settings.Data);
        _vm.Settings.Changed += OnSettingsChanged;

        D3DHost.AttachEngine(_vm.Engine);
        D3DHost.ViewportBoundsChanged += () => _overlay.SyncBounds();
        D3DHost.ViewportError += OnViewportError;
        _overlay.AttachTo(this, D3DHost);

        DevelopRail.Bind(_vm);
        EditRail.Bind(_vm);
        LayersRail.Bind(_vm);
        LibraryPanel.Bind(_vm);
        LightTablePanel.Bind(_vm);
        FilmstripList.ItemsSource = _filmstripItems;

        WireOverlayEvents();
        _keyGuard.Attach(this);
        _keyGuard.ShortcutTriggered += OnShortcutTriggered;

        _vm.Frames.CollectionChanged += OnFramesCollectionChanged;
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _vm.ViewportNeedsRefresh += PushToViewport;
        Closed += (_, _) => PrepareForShutdown();

        SyncFilmstripItems();
        SyncUi();
    }

    internal void PrepareForShutdown()
    {
        if (_closing) return;
        _closing = true;
        Interlocked.Increment(ref _filmstripThumbGen);
        _vm.Frames.CollectionChanged -= OnFramesCollectionChanged;
        _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _vm.ViewportNeedsRefresh -= PushToViewport;
        _vm.Settings.Changed -= OnSettingsChanged;
        D3DHost.ViewportError -= OnViewportError;
        _keyGuard.Detach(this);
        D3DHost.Dispose();
        _overlay.Close();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closing) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnViewModelPropertyChanged(sender, e));
            return;
        }
        SyncUi();
        if (e.PropertyName == nameof(MainViewModel.SelectedFrame))
            SyncFilmstripSelection();
        else if (e.PropertyName == nameof(MainViewModel.Frames))
            SyncFilmstripItems();
    }

    private void OnFramesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncFilmstripItems();

    private string FilmLabelFor(LibraryFrameRecord rec)
    {
        var edit = CatalogStore.DeserializeEdit(rec.EditJson);
        return _vm.StockCatalog.Stock(edit.Params.FilmStock)?.ShortName ?? edit.Params.FilmStock;
    }

    private void SyncFilmstripItems()
    {
        if (_closing) return;
        Guid? selectedId = _vm.SelectedFrame?.Id;

        bool sameOrder = _filmstripItems.Count == _vm.Frames.Count;
        if (sameOrder)
        {
            for (int i = 0; i < _vm.Frames.Count; i++)
            {
                if (_filmstripItems[i].Record.Id != _vm.Frames[i].Id)
                {
                    sameOrder = false;
                    break;
                }
            }
        }

        if (sameOrder)
        {
            for (int i = 0; i < _vm.Frames.Count; i++)
            {
                var rec = _vm.Frames[i];
                _filmstripItems[i].UpdateRecord(rec, FilmLabelFor(rec));
            }
            SyncFilmstripSelection();
            return;
        }

        var existingThumbs = new Dictionary<Guid, System.Windows.Media.Imaging.BitmapSource>();
        foreach (var item in _filmstripItems)
        {
            if (item.Thumbnail != null)
                existingThumbs[item.Record.Id] = item.Thumbnail;
        }

        int generation = Interlocked.Increment(ref _filmstripThumbGen);
        _filmstripItems.Clear();
        foreach (var rec in _vm.Frames)
        {
            var cached = existingThumbs.GetValueOrDefault(rec.Id) ?? _vm.Thumbnails.TryGetCached(rec.Id);
            var tile = new FilmstripTileItem(rec, FilmLabelFor(rec), cached, selectedId == rec.Id);
            _filmstripItems.Add(tile);
            if (cached == null && rec.OriginalState == OriginalStateKind.Available && System.IO.File.Exists(rec.SourcePath))
                _ = LoadFilmstripThumbnailAsync(tile, generation);
        }
        SyncFilmstripSelection();
    }

    private async Task LoadFilmstripThumbnailAsync(FilmstripTileItem tile, int generation)
    {
        if (_closing || generation != _filmstripThumbGen) return;
        var res = await _vm.Thumbnails.GetOrLoadAsync(tile.Record, 240);
        if (_closing || generation != _filmstripThumbGen) return;
        if (res.Image != null)
            tile.Thumbnail = res.Image;
        else if (res.Error != null)
            tile.SetThumbnailError(res.Error);
    }

    private void SyncFilmstripSelection()
    {
        Guid? selectedId = _vm.SelectedFrame?.Id;
        FilmstripTileItem? selectedTile = null;
        foreach (var item in _filmstripItems)
        {
            bool match = selectedId == item.Record.Id;
            item.IsSelected = match;
            if (match) selectedTile = item;
        }

        if (selectedTile != null &&
            FilmstripList.ItemContainerGenerator.ContainerFromItem(selectedTile) is FrameworkElement container)
        {
            container.BringIntoView();
        }
    }

    private void OnViewportError(string message) => _vm.ReportError(message);

    private void OnSettingsChanged(AppSettingsData settings)
    {
        if (Appearance.Apply(settings))
        {
            PushViewOnly();
            _overlay.SyncBounds();
        }
    }

    private void WireOverlayEvents()
    {
        _overlay.PanDelta += (dx, dy) =>
        {
            _vm.PanX += (float)dx;
            _vm.PanY += (float)dy;
            PushViewOnly();
        };
        _overlay.ZoomDelta += factor =>
        {
            float next = _vm.Zoom <= 0f ? (float)factor : _vm.Zoom * (float)factor;
            if (next < 0.25f && factor < 1.0) next = 0f;
            _vm.Zoom = next;
        };
        _overlay.DoubleClickedCanvas += () =>
        {
            _vm.Zoom = _vm.Zoom <= 0f ? 1.0f : 0f;
            _vm.PanX = 0;
            _vm.PanY = 0;
        };
        _overlay.SplitPosChanged += pos =>
        {
            _vm.SplitPos = (float)pos;
            PushViewOnly();
        };
        _overlay.EditGestureStarted += _vm.BeginEditGesture;
        _overlay.EditGestureEnded += _vm.EndEditGesture;
        _overlay.CropChanged += crop =>
        {
            if (_vm.Workspace == AppWorkspace.Edit)
                _vm.CommitEdit(e => e with { PrintCrop = e.PrintCrop with { Crop = crop } }, recordHistory: false);
            else
                _vm.CommitEdit(e => e with { Geometry = e.Geometry with { Crop = crop } }, recordHistory: false);
        };
        _overlay.EyedropperSampled += (nx, ny) => _ = _vm.SamplePixelAtAsync(nx, ny);
        _overlay.BrushStrokeCompleted += (pts, isEraser) =>
        {
            int idx = _vm.SelectedLayerIndex;
            var items = _vm.Edit.Layers.Items.ToList();
            if (idx < 0 || idx >= items.Count) return;
            var stroke = new BrushStroke(Guid.NewGuid(), pts, LayersRail.CurrentBrushRadius, IsEraser: isEraser);
            var strokes = items[idx].Strokes.Append(stroke).ToList();
            items[idx] = items[idx] with { Strokes = strokes };
            _vm.CommitEdit(ed => ed with { Layers = new LocalLayers { Items = items } }, true, Localizer.L(isEraser ? "Eraser" : "Brush"));
        };
        _overlay.LinearGradientUpdated += lg =>
        {
            int idx = _vm.SelectedLayerIndex;
            var items = _vm.Edit.Layers.Items.ToList();
            if (idx < 0 || idx >= items.Count) return;
            items[idx] = items[idx] with { Linear = lg, Radial = null };
            _vm.CommitEdit(ed => ed with { Layers = new LocalLayers { Items = items } }, recordHistory: false);
        };
        _overlay.RadialGradientUpdated += rg =>
        {
            int idx = _vm.SelectedLayerIndex;
            var items = _vm.Edit.Layers.Items.ToList();
            if (idx < 0 || idx >= items.Count) return;
            items[idx] = items[idx] with { Radial = rg, Linear = null };
            _vm.CommitEdit(ed => ed with { Layers = new LocalLayers { Items = items } }, recordHistory: false);
        };
        _overlay.RepairSpotPlaced += (nx, ny) =>
        {
            var layers = _vm.Edit.Repairs.ToList();
            if (layers.Count == 0) layers.Add(new RepairLayer { Name = Localizer.L("Repair %d", 1) });
            var cur = layers[0];
            if (cur.Spots.Count >= RepairLayer.MaxRepairs) return;
            var spots = cur.Spots.Append(new RepairSpot(nx, ny, nx, ny, LayersRail.CurrentRepairRadius)).ToList();
            layers[0] = cur with { Spots = spots };
            _vm.CommitEdit(ed => ed with { Repairs = layers }, true, Localizer.L("Repair"));
        };
        _overlay.WatermarkMovedNormalized += (wmIdx, nx, ny) =>
        {
            var list = _vm.Edit.Watermarks.ToList();
            if (wmIdx < 0 || wmIdx >= list.Count) return;
            var photo = _overlay.CurrentPhotoBounds;
            double cw = Math.Max(1.0, photo.Width), ch = Math.Max(1.0, photo.Height);
            list[wmIdx] = WatermarkGeometry.MovedTo(list[wmIdx], nx * cw, ny * ch, cw, ch);
            _vm.CommitEdit(ed => ed with { Watermarks = list }, recordHistory: false);
        };
    }

    private void OnShortcutTriggered(AppShortcutAction act)
    {
        switch (act)
        {
            case AppShortcutAction.PreviousFrame: _ = _vm.StepFrameAsync(-1); break;
            case AppShortcutAction.NextFrame: _ = _vm.StepFrameAsync(1); break;
            case AppShortcutAction.Undo: _ = _vm.UndoAsync(); break;
            case AppShortcutAction.Redo: _ = _vm.RedoAsync(); break;
            case AppShortcutAction.CompareHold:
                _vm.CompareMode = _vm.CompareMode switch
                {
                    CompareMode.Off => CompareMode.SplitWipe,
                    CompareMode.SplitWipe => CompareMode.SideBySide,
                    _ => CompareMode.Off
                };
                break;
            case AppShortcutAction.ToggleCrop:
                _vm.ActiveTool = _vm.ActiveTool == CanvasInteractionTool.Crop ? CanvasInteractionTool.Navigate : CanvasInteractionTool.Crop;
                break;
            case AppShortcutAction.ToggleMaskOverlay:
                _vm.MaskOverlay = !_vm.MaskOverlay;
                break;
            case AppShortcutAction.ToggleFitZoom:
                _vm.Zoom = _vm.Zoom <= 0f ? 1.0f : 0f;
                break;
            case AppShortcutAction.ToggleFavourite:
                _vm.ToggleFavouriteSelected();
                break;
            case AppShortcutAction.SetRating1: _vm.SetRatingSelected(1); break;
            case AppShortcutAction.SetRating2: _vm.SetRatingSelected(2); break;
            case AppShortcutAction.SetRating3: _vm.SetRatingSelected(3); break;
            case AppShortcutAction.SetRating4: _vm.SetRatingSelected(4); break;
            case AppShortcutAction.SetRating5: _vm.SetRatingSelected(5); break;
            case AppShortcutAction.Import: OnImportFileClick(this, new RoutedEventArgs()); break;
            case AppShortcutAction.Export: OnExportClick(this, new RoutedEventArgs()); break;
            case AppShortcutAction.Settings: OnSettingsClick(this, new RoutedEventArgs()); break;
        }
    }

    private void SyncUi()
    {
        if (_closing) return;
        bool canCanvas = _vm.IsCanvasVisible;
        bool hasImg = _vm.HasOpenFrame;

        D3DHost.Visibility = canCanvas && hasImg ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateBox.Visibility = canCanvas && !hasImg && !_vm.IsLoadingFrame ? Visibility.Visible : Visibility.Collapsed;
        LoadingBanner.Visibility = _vm.IsLoadingFrame && !hasImg ? Visibility.Visible : Visibility.Collapsed;
        ErrorBanner.Visibility = !string.IsNullOrEmpty(_vm.LastError) && !(canCanvas && hasImg)
            ? Visibility.Visible : Visibility.Collapsed;
        TxtErrorBanner.Text = _vm.LastError ?? "";

        NavLibrary.IsChecked = _vm.Workspace == AppWorkspace.Library;
        NavDevelop.IsChecked = _vm.Workspace == AppWorkspace.Develop;
        NavEdit.IsChecked = _vm.Workspace == AppWorkspace.Edit;
        NavLightTable.IsChecked = _vm.Workspace == AppWorkspace.LightTable;

        LibraryPanel.Visibility = _vm.Workspace == AppWorkspace.Library ? Visibility.Visible : Visibility.Collapsed;
        LightTablePanel.Visibility = _vm.Workspace == AppWorkspace.LightTable ? Visibility.Visible : Visibility.Collapsed;

        bool showLayers = BtnLayers.IsChecked == true;
        if (canCanvas && InspectorCol.Width.Value == 0)
        {
            InspectorCol.Width = new GridLength(_inspectorWidth);
            InspectorCol.MinWidth = 260;
        }
        else if (!canCanvas && InspectorCol.Width.Value > 0)
        {
            _inspectorWidth = InspectorCol.ActualWidth >= 260 ? InspectorCol.ActualWidth : _inspectorWidth;
            InspectorCol.MinWidth = 0;
            InspectorCol.Width = new GridLength(0);
        }
        InspectorCol.MaxWidth = Math.Max(320, ActualWidth / 2);
        InspectorDividerCol.Width = new GridLength(canCanvas ? 4 : 0);
        InspectorDivider.Visibility = canCanvas ? Visibility.Visible : Visibility.Collapsed;
        InspectorBorder.Visibility = canCanvas ? Visibility.Visible : Visibility.Collapsed;
        DevelopRail.Visibility = !showLayers && _vm.Workspace == AppWorkspace.Develop ? Visibility.Visible : Visibility.Collapsed;
        EditRail.Visibility = !showLayers && _vm.Workspace == AppWorkspace.Edit ? Visibility.Visible : Visibility.Collapsed;
        LayersRail.Visibility = showLayers && canCanvas ? Visibility.Visible : Visibility.Collapsed;

        BtnExport.IsEnabled = !_vm.IsLoadingFrame && _vm.CanMutateFrame;
        BtnUndo.IsEnabled = _vm.CanUndo && _vm.CanMutateFrame;
        BtnRedo.IsEnabled = _vm.CanRedo && _vm.CanMutateFrame;
        BtnCompare.IsChecked = _vm.CompareMode != CompareMode.Off;
        TxtZoomLabel.Text = _vm.ZoomLabel;
        TxtStatusLine.Text = _vm.StatusText;

        _overlay.Tool = _vm.ActiveTool;
        _overlay.CompareMode = _vm.CompareMode;
        _overlay.SplitPos = _vm.SplitPos;
        _overlay.BrushRadiusNorm = LayersRail.CurrentBrushRadius;
        int selIdx = _vm.SelectedLayerIndex;
        var selLayer = selIdx >= 0 && selIdx < _vm.Edit.Layers.Items.Count ? _vm.Edit.Layers.Items[selIdx] : null;
        _overlay.ActiveLinear = selLayer?.Linear;
        _overlay.ActiveRadial = selLayer?.Radial;
        _overlay.RepairSpots = _vm.Edit.ActiveRepairSpots;
        _overlay.Watermarks = _vm.Edit.Watermarks;
        _overlay.SelectedWatermarkIdx = _vm.SelectedWatermarkIndex;
        _overlay.CropRect = _vm.Workspace == AppWorkspace.Edit ? _vm.Edit.PrintCrop.Crop : _vm.Edit.Geometry.Crop;
        string? notice = _vm.LastError ?? (_vm.IsLoadingFrame ? Localizer.L("Decoding & developing...") : null);
        _overlay.SetNotice(notice, _vm.LastError != null);
        _overlay.SetOverlayActive(canCanvas && hasImg && !_showingModal);
    }

    private async void PushToViewport()
    {
        if (_closing || !D3DHost.HasBridge || _vm.OpenSession?.DevelopedFrame == null) return;
        _viewportRefreshRequested = true;
        if (_refreshingViewport) return;
        _refreshingViewport = true;
        try
        {
            while (_viewportRefreshRequested && !_closing)
            {
                _viewportRefreshRequested = false;
                await _vm.Engine.RunOnCallerAsync(() =>
                {
                    if (_closing || !D3DHost.HasBridge || _vm.OpenSession is not { DevelopedFrame: { } frame } session)
                        return;
                    var view = session.BuildViewState(_vm.Zoom, _vm.PanX, _vm.PanY, _vm.CompareMode, _vm.SplitPos,
                        _vm.ActiveTool == CanvasInteractionTool.Crop, _vm.MaskOverlay);
                    UseCanvasColor(ref view);
                    ConfigureCanvasView(session, ref view);
                    session.WithLayer2AndLocalLayers((layer2, locals) =>
                    {
                        var original = _vm.CompareMode == CompareMode.Off ? null : session.OriginalForCompare();
                        D3DHost.UpdateAll(frame, original, locals, _vm.SelectedLayerIndex, layer2, view);
                        return true;
                    });
                    _overlay.SyncBounds();
                });
            }
        }
        catch (Exception ex)
        {
            if (!_closing) _vm.ReportError(ex.Message);
        }
        finally
        {
            _refreshingViewport = false;
        }
    }

    private void PushViewOnly()
    {
        if (!D3DHost.HasBridge || _vm.OpenSession == null) return;
        var view = _vm.OpenSession.BuildViewState(_vm.Zoom, _vm.PanX, _vm.PanY, _vm.CompareMode, _vm.SplitPos,
            _vm.ActiveTool == CanvasInteractionTool.Crop, _vm.MaskOverlay);
        UseCanvasColor(ref view);
        ConfigureCanvasView(_vm.OpenSession, ref view);
        try { D3DHost.UpdateViewState(view); }
        catch (EngineException ex) { _vm.ReportError(ex.Message); }
        _overlay.RedrawOverlays();
    }

    private void ConfigureCanvasView(OpenFrameSession session, ref SpkViewState view)
    {
        if (_vm.ActiveTool == CanvasInteractionTool.Crop && _vm.Workspace == AppWorkspace.Edit)
        {
            view.CropX = view.CropY = 0;
            view.CropW = view.CropH = 1;
            view.ShowCropGrid = 0;
        }
        _overlay.PictureView = view;
        _overlay.PictureSize = session.DevelopedSize;
    }

    private static void UseCanvasColor(ref SpkViewState state)
    {
        var color = Appearance.CanvasColor;
        state.BgR = color.R / 255f;
        state.BgG = color.G / 255f;
        state.BgB = color.B / 255f;
    }

    private bool? ShowModal(Window dialog)
    {
        _showingModal = true;
        _overlay.SetOverlayActive(false);
        try { return dialog.ShowDialog(); }
        finally
        {
            _showingModal = false;
            SyncUi();
        }
    }

    private void OnWorkspaceTabClick(object sender, RoutedEventArgs e)
    {
        if (NavLibrary.IsChecked == true) _vm.Workspace = AppWorkspace.Library;
        else if (NavEdit.IsChecked == true) _vm.Workspace = AppWorkspace.Edit;
        else if (NavLightTable.IsChecked == true) _vm.Workspace = AppWorkspace.LightTable;
        else _vm.Workspace = AppWorkspace.Develop;
        SyncUi();
    }

    private void OnLayersToggle(object sender, RoutedEventArgs e) => SyncUi();

    private async void OnCreatePairClick(object sender, RoutedEventArgs e)
    {
        if (!_vm.CanMutateFrame) return;
        var dlg = new Views.HalfFramePairDialog(_vm.Frames) { Owner = this };
        if (ShowModal(dlg) != true || dlg.ResultPair == null || dlg.ResultFrameA == null || dlg.ResultFrameB == null) return;
        var edit = FrameEdit.CreateBorn(_vm.Settings.ResolveNewFrameFilm(), _vm.Settings.ResolveNewFramePaper(),
            dlg.ResultFrameA.Size, false) with
        {
            FilmEdge = new FilmEdgeSettings { Active = dlg.ResultPair.WearsFilmEdge, Format = FilmEdgeFormat.Half },
            Params = new FilmParams { PairSplit = dlg.ResultPair.PairSplit, FilmStock = _vm.Settings.ResolveNewFrameFilm(), PrintStock = _vm.Settings.ResolveNewFramePaper() }
        };
        var rec = new LibraryFrameRecord
        {
            Id = Guid.NewGuid(),
            Kind = FrameKind.HalfFramePair,
            FileName = $"Pair · {dlg.ResultFrameA.FileName} + {dlg.ResultFrameB.FileName}",
            SourcePath = dlg.ResultFrameA.SourcePath,
            Width = dlg.ResultFrameA.Width,
            Height = dlg.ResultFrameA.Height,
            Pair = dlg.ResultPair,
            EditJson = CatalogStore.SerializeEdit(edit)
        };
        _vm.Catalog.UpsertFrame(rec);
        _vm.RefreshLibrary();
        await _vm.OpenFrameAsync(rec, AppWorkspace.Develop);
    }

    private async void OnCreateDoubleClick(object sender, RoutedEventArgs e)
    {
        if (!_vm.CanMutateFrame) return;
        var dlg = new Views.DoubleExposureDialog(_vm.Frames) { Owner = this };
        if (ShowModal(dlg) != true || dlg.ResultDouble == null || dlg.ResultFrameA == null || dlg.ResultFrameB == null) return;
        var edit = FrameEdit.CreateBorn(_vm.Settings.ResolveNewFrameFilm(), _vm.Settings.ResolveNewFramePaper(),
            dlg.ResultFrameA.Size, false);
        var rec = new LibraryFrameRecord
        {
            Id = Guid.NewGuid(),
            Kind = FrameKind.DoubleExposure,
            FileName = $"Double · {dlg.ResultFrameA.FileName} + {dlg.ResultFrameB.FileName}",
            SourcePath = dlg.ResultFrameA.SourcePath,
            Width = dlg.ResultFrameA.Width,
            Height = dlg.ResultFrameA.Height,
            DoubleExposure = dlg.ResultDouble,
            EditJson = CatalogStore.SerializeEdit(edit)
        };
        _vm.Catalog.UpsertFrame(rec);
        _vm.RefreshLibrary();
        await _vm.OpenFrameAsync(rec, AppWorkspace.Develop);
    }

    private void OnUndoClick(object sender, RoutedEventArgs e) => _ = _vm.UndoAsync();
    private void OnRedoClick(object sender, RoutedEventArgs e) => _ = _vm.RedoAsync();

    private void OnCompareToggle(object sender, RoutedEventArgs e)
    {
        _vm.CompareMode = BtnCompare.IsChecked == true ? CompareMode.SplitWipe : CompareMode.Off;
    }

    private void OnZoomFitClick(object sender, RoutedEventArgs e) =>
        _vm.Zoom = _vm.Zoom <= 0f ? 1.0f : 0f;

    private async void OnImportFileClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Views.ImportDialog(_vm) { Owner = this };
        ShowModal(dlg);
        _vm.RefreshLibrary();
        if (dlg.ImportedFrames.Count > 0 && _vm.CanMutateFrame)
            await _vm.OpenFrameAsync(dlg.ImportedFrames[0], AppWorkspace.Develop);
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsLoadingFrame || !_vm.CanMutateFrame) return;
        if (_vm.OpenSession == null && _vm.SelectedFrames.Count == 0)
        {
            _vm.ReportError(Localizer.L("Open or select a frame before exporting."));
            return;
        }
        var dlg = new Views.ExportDialog(_vm) { Owner = this };
        ShowModal(dlg);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Views.SettingsDialog(_vm) { Owner = this };
        ShowModal(dlg);
    }

    private void OnFilmstripPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0) return;
        FilmstripScroll.ScrollToHorizontalOffset(FilmstripScroll.HorizontalOffset - e.Delta * 0.5);
        e.Handled = true;
    }

    private async void OnFilmstripFrameClick(object sender, RoutedEventArgs e)
    {
        if (!_vm.CanMutateFrame || sender is not Button button) return;
        var rec = button.Tag switch
        {
            FilmstripTileItem item => item.Record,
            LibraryFrameRecord frame => frame,
            _ => null
        };
        if (rec != null)
            await _vm.OpenFrameAsync(rec);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = _vm.CanMutateFrame && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDropFiles(object sender, DragEventArgs e)
    {
        if (!_vm.CanMutateFrame) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        var imported = _vm.FolderSync.ImportFiles(files);
        _vm.RefreshLibrary();
        if (imported.Count > 0 && _vm.CanMutateFrame)
            await _vm.OpenFrameAsync(imported[0], AppWorkspace.Develop);
    }
}
