using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SpektraLab.App.Interop;
using SpektraLab.App.ViewModels;
using SpektraLab.App.Viewport;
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

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        DwmHelper.ApplyDarkTitleBar(this);
        _vm = vm;

        D3DHost.AttachEngine(_vm.Engine);
        D3DHost.ViewportBoundsChanged += () => _overlay.SyncBounds();
        _overlay.AttachTo(this, D3DHost);

        DevelopRail.Bind(_vm);
        EditRail.Bind(_vm);
        LayersRail.Bind(_vm);
        FilmstripList.ItemsSource = _vm.Frames;

        WireOverlayEvents();
        _keyGuard.Attach(this);
        _keyGuard.ShortcutTriggered += OnShortcutTriggered;

        _vm.PropertyChanged += (_, _) => SyncUi();
        _vm.ViewportNeedsRefresh += PushToViewport;
        Closing += (_, _) =>
        {
            _keyGuard.Detach(this);
            _overlay.Close();
        };

        SyncUi();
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
            _vm.CommitEdit(ed => ed with { Layers = new LocalLayers { Items = items } }, true, isEraser ? "Eraser" : "Brush");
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
            if (layers.Count == 0) layers.Add(new RepairLayer { Name = "Repair 1" });
            var cur = layers[0];
            if (cur.Spots.Count >= RepairLayer.MaxRepairs) return;
            var spots = cur.Spots.Append(new RepairSpot(nx, ny, nx, ny, LayersRail.CurrentRepairRadius)).ToList();
            layers[0] = cur with { Spots = spots };
            _vm.CommitEdit(ed => ed with { Repairs = layers }, true, "Repair");
        };
        _overlay.WatermarkMovedNormalized += (wmIdx, nx, ny) =>
        {
            var list = _vm.Edit.Watermarks.ToList();
            if (wmIdx < 0 || wmIdx >= list.Count) return;
            double cw = Math.Max(1.0, _overlay.ActualWidth), ch = Math.Max(1.0, _overlay.ActualHeight);
            list[wmIdx] = WatermarkGeometry.MovedTo(list[wmIdx], nx * cw, ny * ch, cw, ch);
            _vm.CommitEdit(ed => ed with { Watermarks = list }, recordHistory: false);
        };
    }

    private void OnShortcutTriggered(AppShortcutAction act)
    {
        switch (act)
        {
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
        bool canCanvas = _vm.IsCanvasVisible;
        bool hasImg = _vm.HasOpenFrame;

        D3DHost.Visibility = canCanvas && hasImg ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateBox.Visibility = canCanvas && !hasImg && !_vm.IsLoadingFrame ? Visibility.Visible : Visibility.Collapsed;
        LoadingBanner.Visibility = _vm.IsLoadingFrame ? Visibility.Visible : Visibility.Collapsed;
        ErrorBanner.Visibility = string.IsNullOrEmpty(_vm.LastError) ? Visibility.Collapsed : Visibility.Visible;
        TxtErrorBanner.Text = _vm.LastError ?? "";

        LibraryPlaceholder.Visibility = _vm.Workspace == AppWorkspace.Library ? Visibility.Visible : Visibility.Collapsed;
        LightTablePlaceholder.Visibility = _vm.Workspace == AppWorkspace.LightTable ? Visibility.Visible : Visibility.Collapsed;

        bool showLayers = BtnLayers.IsChecked == true;
        InspectorCol.Width = canCanvas ? new GridLength(320) : new GridLength(0);
        InspectorBorder.Visibility = canCanvas ? Visibility.Visible : Visibility.Collapsed;
        DevelopRail.Visibility = !showLayers && _vm.Workspace == AppWorkspace.Develop ? Visibility.Visible : Visibility.Collapsed;
        EditRail.Visibility = !showLayers && _vm.Workspace == AppWorkspace.Edit ? Visibility.Visible : Visibility.Collapsed;
        LayersRail.Visibility = showLayers && canCanvas ? Visibility.Visible : Visibility.Collapsed;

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
        _overlay.SetOverlayActive(canCanvas && hasImg);
    }

    private void PushToViewport()
    {
        if (!D3DHost.HasBridge || _vm.OpenSession?.DevelopedFrame == null) return;
        var ses = _vm.OpenSession;
        var view = ses.BuildViewState(_vm.Zoom, _vm.PanX, _vm.PanY, _vm.CompareMode, _vm.SplitPos,
            _vm.ActiveTool == CanvasInteractionTool.Crop, _vm.MaskOverlay);
        ses.WithLayer2AndLocalLayers((l2, locals) =>
        {
            D3DHost.UpdateAll(ses.DevelopedFrame, ses.OriginalPreviewFrame, locals, _vm.SelectedLayerIndex, l2, view);
            return true;
        });
        _overlay.SyncBounds();
    }

    private void PushViewOnly()
    {
        if (!D3DHost.HasBridge || _vm.OpenSession == null) return;
        var view = _vm.OpenSession.BuildViewState(_vm.Zoom, _vm.PanX, _vm.PanY, _vm.CompareMode, _vm.SplitPos,
            _vm.ActiveTool == CanvasInteractionTool.Crop, _vm.MaskOverlay);
        D3DHost.UpdateViewState(view);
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
        if (dlg.ShowDialog() != true || dlg.ResultPair == null || dlg.ResultFrameA == null || dlg.ResultFrameB == null) return;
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
        if (dlg.ShowDialog() != true || dlg.ResultDouble == null || dlg.ResultFrameA == null || dlg.ResultFrameB == null) return;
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
        var dlg = new OpenFileDialog
        {
            Title = "Open Photo",
            Filter = "Images & RAW|*.dng;*.cr2;*.cr3;*.nef;*.arw;*.raf;*.orf;*.rw2;*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.heic;*.bmp|All Files|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog(this) != true || dlg.FileNames.Length == 0) return;
        var imported = _vm.FolderSync.ImportFiles(dlg.FileNames);
        _vm.RefreshLibrary();
        if (imported.Count > 0)
            await _vm.OpenFrameAsync(imported[0], AppWorkspace.Develop);
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_vm.OpenSession == null)
        {
            MessageBox.Show(this, "Open a frame before exporting.", "SpektraLab");
            return;
        }
        var dlg = new SaveFileDialog
        {
            FileName = System.IO.Path.GetFileNameWithoutExtension(_vm.OpenSession.Frame.FileName) + "_spektra.jpg",
            Filter = "JPEG (*.jpg)|*.jpg|PNG 16-bit (*.png)|*.png|TIFF 16-bit (*.tif)|*.tif|3D LUT (*.cube)|*.cube"
        };
        if (dlg.ShowDialog(this) != true) return;
        ExportFormat fmt = System.IO.Path.GetExtension(dlg.FileName).ToLowerInvariant() switch
        {
            ".png" => ExportFormat.Png16,
            ".tif" or ".tiff" => ExportFormat.Tiff16,
            ".cube" => ExportFormat.Cube,
            _ => ExportFormat.Jpeg
        };
        var recipe = _vm.Settings.Data.DefaultExportRecipe with { Format = fmt, OverwriteExisting = true };
        _ = Task.Run(async () =>
        {
            await using var batchScope = _vm.Scheduler.BeginBatchExport();
            await _vm.OpenSession.ExportAsync(dlg.FileName, recipe);
        });
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        // Replaced cleanly in Milestone 5 by SettingsDialog
        var cur = Core.Localization.Localizer.Shared.Current;
        var next = cur switch
        {
            Core.Localization.AppLanguage.English => Core.Localization.AppLanguage.Simplified,
            Core.Localization.AppLanguage.Simplified => Core.Localization.AppLanguage.Traditional,
            Core.Localization.AppLanguage.Traditional => Core.Localization.AppLanguage.Japanese,
            _ => Core.Localization.AppLanguage.English
        };
        Core.Localization.Localizer.Shared.Current = next;
        _vm.Settings.Update(s => s with { LanguageCode = next.WireCode() });
    }

    private async void OnFilmstripFrameClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: LibraryFrameRecord rec } && _vm.CanMutateFrame)
            await _vm.OpenFrameAsync(rec);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDropFiles(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        var imported = _vm.FolderSync.ImportFiles(files);
        _vm.RefreshLibrary();
        if (imported.Count > 0 && _vm.CanMutateFrame)
            await _vm.OpenFrameAsync(imported[0], AppWorkspace.Develop);
    }
}
