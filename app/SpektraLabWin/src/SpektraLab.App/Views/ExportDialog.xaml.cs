using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using SpektraLab.App.Interop;
using SpektraLab.App.Services;
using SpektraLab.App.ViewModels;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Model;
using SpektraLab.Core.Session;
using SpektraLab.Core.Storage;
using WpfCanvas = System.Windows.Controls.Canvas;
using WpfLine = System.Windows.Shapes.Line;
using WpfRect = System.Windows.Shapes.Rectangle;

namespace SpektraLab.App.Views;

public partial class ExportDialog : Window
{
    private readonly MainViewModel _vm;
    private readonly List<ExportRecipe> _exportRecipes = [];
    private readonly List<PrintRecipe> _printRecipes = [];
    private PrintLayout _printLayout = new();
    private CancellationTokenSource? _exportCts;
    private bool _syncingPrint;

    public ExportDialog(MainViewModel vm)
    {
        InitializeComponent();
        DwmHelper.ApplyDarkTitleBar(this);
        _vm = vm;

        InitExportControls();
        InitPrintControls();
        SyncScopeAvailability();
    }

    private void InitExportControls()
    {
        CmbExportFormat.ItemsSource = Enum.GetValues<ExportFormat>();
        CmbTargetSpace.ItemsSource = Enum.GetValues<ExportTargetSpace>();
        ApplyRecipeToUi(_vm.Settings.Data.DefaultExportRecipe);

        _exportRecipes.Clear();
        _exportRecipes.AddRange(_vm.PresetStore.LoadExportRecipes());
        LstExportRecipes.ItemsSource = _exportRecipes;
    }

    private void InitPrintControls()
    {
        _syncingPrint = true;
        try
        {
            CmbPaper.ItemsSource = Enum.GetValues<PrintPaper>();
            CmbOrientation.ItemsSource = Enum.GetValues<PrintOrientation>();
            CmbPlacement.ItemsSource = Enum.GetValues<PrintPlacement>();
            CmbPrintFormat.ItemsSource = new[] { ExportFormat.Jpeg, ExportFormat.Png16, ExportFormat.Tiff16 };
            CmbPrintFormat.SelectedItem = ExportFormat.Jpeg;

            _printRecipes.Clear();
            _printRecipes.AddRange(_vm.PresetStore.LoadPrintRecipes());
            CmbPrintRecipes.ItemsSource = _printRecipes;
            CmbPrintRecipes.SelectedIndex = _printRecipes.Count > 0 ? 0 : -1;
            _printLayout = _printRecipes.Count > 0 ? _printRecipes[0].Layout : new PrintLayout();
            SyncPrintUiFromModel();
        }
        finally
        {
            _syncingPrint = false;
        }
        RedrawPrintPreview();
    }

    private void SyncScopeAvailability()
    {
        bool hasCurrent = _vm.OpenSession != null;
        int selCount = _vm.SelectedFrames.Count;

        if (hasCurrent)
        {
            var sz = _vm.OpenSession!.DevelopedSize.Width > 0
                ? _vm.OpenSession.DevelopedSize
                : _vm.OpenSession.SourceSize;
            TxtFrameHeader.Text = $"{_vm.OpenSession.Frame.FileName} · {sz.Width}×{sz.Height}";
            RadScopeCurrent.Content = $"Current Frame ({_vm.OpenSession.Frame.FileName})";
            RadScopeCurrent.IsEnabled = true;
        }
        else
        {
            TxtFrameHeader.Text = "No open frame";
            RadScopeCurrent.Content = "Current Frame (none open)";
            RadScopeCurrent.IsEnabled = false;
        }

        RadScopeSelected.Content = $"Selected Frames ({selCount})";
        RadScopeSelected.IsEnabled = selCount > 0;
        if (!hasCurrent && selCount > 0)
            RadScopeSelected.IsChecked = true;

        UpdateActionButtons();
    }

    private void UpdateActionButtons()
    {
        bool isExportTab = TabExport.IsChecked == true;
        bool busy = _exportCts != null;
        bool canRunExport = (RadScopeCurrent.IsChecked == true && _vm.OpenSession != null)
                            || (RadScopeSelected.IsChecked == true && _vm.SelectedFrames.Count > 0);
        BtnRunExport.Visibility = isExportTab ? Visibility.Visible : Visibility.Collapsed;
        BtnRunExport.IsEnabled = isExportTab && canRunExport && !busy;

        var plan = PrintSheetPlan.Compute(_printLayout, GetActivePictureSize());
        BtnExportPrintSheet.Visibility = !isExportTab ? Visibility.Visible : Visibility.Collapsed;
        BtnExportPrintSheet.IsEnabled = !isExportTab && !busy && _vm.OpenSession != null && plan.Refusal == null;
    }

    private void OnTabSwitchClick(object sender, RoutedEventArgs e)
    {
        bool isExport = TabExport.IsChecked == true;
        PanelExport.Visibility = isExport ? Visibility.Visible : Visibility.Collapsed;
        PanelPrint.Visibility = isExport ? Visibility.Collapsed : Visibility.Visible;
        UpdateActionButtons();
        if (!isExport) RedrawPrintPreview();
    }

    private void OnExportScopeChanged(object sender, RoutedEventArgs e) => UpdateActionButtons();

    private void OnFormatChanged(object sender, SelectionChangedEventArgs e)
    {
        var fmt = CmbExportFormat.SelectedItem is ExportFormat f ? f : ExportFormat.Jpeg;
        bool hasQuality = fmt is ExportFormat.Jpeg or ExportFormat.Heif;
        SldJpegQuality.IsEnabled = hasQuality;
        CmbTargetSpace.IsEnabled = fmt is not (ExportFormat.Cube or ExportFormat.TiffDi);
    }

    private void OnQualitySliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtQualityVal != null)
            TxtQualityVal.Text = ((int)Math.Round(e.NewValue)).ToString(CultureInfo.InvariantCulture);
    }

    private void ApplyRecipeToUi(ExportRecipe r)
    {
        CmbExportFormat.SelectedItem = r.Format;
        CmbTargetSpace.SelectedItem = r.TargetSpace;
        SldJpegQuality.Value = Math.Clamp(r.JpegQuality, 50, 100);
        TxtQualityVal.Text = Math.Clamp(r.JpegQuality, 50, 100).ToString(CultureInfo.InvariantCulture);
        TxtMaxLongEdge.Text = Math.Max(0, r.MaxLongEdge).ToString(CultureInfo.InvariantCulture);
        TxtExportDpi.Text = Math.Clamp(r.Dpi, 72, 1200).ToString(CultureInfo.InvariantCulture);
        TxtFilenameSuffix.Text = r.FilenameSuffix;
        ChkIncludeMetadata.IsChecked = r.IncludeMetadata;
        ChkIncludeWatermarks.IsChecked = r.IncludeWatermarks;
        ChkOverwrite.IsChecked = r.OverwriteExisting;
        TxtRecipeName.Text = r.Title;
    }

    private ExportRecipe ReadRecipeFromUi()
    {
        int.TryParse(TxtMaxLongEdge.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int longEdge);
        if (!int.TryParse(TxtExportDpi.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int dpi))
            dpi = 300;

        string title = string.IsNullOrWhiteSpace(TxtRecipeName.Text) ? "Custom Export" : TxtRecipeName.Text.Trim();
        return new ExportRecipe
        {
            Title = title,
            Format = CmbExportFormat.SelectedItem is ExportFormat fmt ? fmt : ExportFormat.Jpeg,
            TargetSpace = CmbTargetSpace.SelectedItem is ExportTargetSpace sp ? sp : ExportTargetSpace.SRgb,
            JpegQuality = Math.Clamp((int)Math.Round(SldJpegQuality.Value), 50, 100),
            MaxLongEdge = Math.Max(0, longEdge),
            Dpi = Math.Clamp(dpi, 72, 1200),
            IncludeMetadata = ChkIncludeMetadata.IsChecked == true,
            IncludeWatermarks = ChkIncludeWatermarks.IsChecked == true,
            FilenameSuffix = TxtFilenameSuffix.Text ?? "",
            OverwriteExisting = ChkOverwrite.IsChecked == true
        };
    }

    private void OnRecipeSelected(object sender, SelectionChangedEventArgs e)
    {
        if (LstExportRecipes.SelectedItem is ExportRecipe r)
            ApplyRecipeToUi(r);
    }

    private void OnSaveRecipeClick(object sender, RoutedEventArgs e)
    {
        var recipe = ReadRecipeFromUi();
        int idx = _exportRecipes.FindIndex(r => string.Equals(r.Title, recipe.Title, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) _exportRecipes[idx] = recipe with { Id = _exportRecipes[idx].Id };
        else _exportRecipes.Add(recipe);

        _vm.PresetStore.SaveExportRecipes(_exportRecipes);
        LstExportRecipes.ItemsSource = null;
        LstExportRecipes.ItemsSource = _exportRecipes;
    }

    private void OnDeleteRecipeClick(object sender, RoutedEventArgs e)
    {
        if (LstExportRecipes.SelectedItem is not ExportRecipe r) return;
        _exportRecipes.Remove(r);
        _vm.PresetStore.SaveExportRecipes(_exportRecipes);
        LstExportRecipes.ItemsSource = null;
        LstExportRecipes.ItemsSource = _exportRecipes;
    }

    private WatermarkExifContext BuildWatermarkExif(FrameEdit edit, SpkProbeInfo probe)
    {
        string camera = $"{probe.GetMake()} {probe.GetModel()}".Trim();
        string lens = probe.GetLens();
        string film = _vm.StockCatalog.Stock(edit.Params.FilmStock)?.ShortName ?? edit.Params.FilmStock;
        string paper = _vm.StockCatalog.Stock(edit.Params.PrintStock)?.ShortName ?? edit.Params.PrintStock;
        string date = probe.GetDatetimeOriginal();
        string iso = probe.Iso > 0 ? $"ISO {probe.Iso:F0}" : "";
        string shutter = probe.ShutterS > 0
            ? (probe.ShutterS >= 1.0 ? $"{probe.ShutterS:F1}s" : $"1/{Math.Round(1.0 / probe.ShutterS):F0}")
            : "";
        string aperture = probe.Aperture > 0 ? $"f/{probe.Aperture:F1}" : "";
        string focal = probe.FocalMm > 0 ? $"{probe.FocalMm:F0}mm" : "";
        return new WatermarkExifContext(camera, lens, film, paper, date, iso, shutter, aperture, focal);
    }

    private (byte[]? Rgba8, uint Width, uint Height) RasterizeWatermarksOnUi(FrameEdit edit, SpkProbeInfo probe, int w, int h)
    {
        if (!edit.Watermarks.Any(wm => wm.On)) return (null, 0, 0);
        int targetW = Math.Clamp(w, 1, 4096);
        int targetH = Math.Clamp(h, 1, 4096);
        byte[]? bytes = WatermarkRasterizer.RenderOverlayRgba8(edit.Watermarks, BuildWatermarkExif(edit, probe), targetW, targetH);
        return bytes != null ? (bytes, (uint)targetW, (uint)targetH) : (null, 0, 0);
    }

    private async void OnRunExportClick(object sender, RoutedEventArgs e)
    {
        var recipe = ReadRecipeFromUi();
        _vm.Settings.Update(s => s with { DefaultExportRecipe = recipe });

        if (RadScopeSelected.IsChecked == true && _vm.SelectedFrames.Count > 0)
            await RunBatchExportAsync(_vm.SelectedFrames.ToList(), recipe);
        else if (_vm.OpenSession != null)
            await RunSingleExportAsync(_vm.OpenSession, recipe);
    }

    private async Task RunSingleExportAsync(OpenFrameSession session, ExportRecipe recipe)
    {
        string ext = recipe.Format.DefaultExtension();
        string baseName = System.IO.Path.GetFileNameWithoutExtension(session.Frame.FileName) + recipe.FilenameSuffix + ext;
        var dlg = new SaveFileDialog
        {
            FileName = baseName,
            DefaultExt = ext,
            Filter = $"{recipe.Format} (*{ext})|*{ext}|All Files|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        _exportCts = new CancellationTokenSource();
        BtnCancelExport.IsEnabled = true;
        BtnClose.IsEnabled = false;
        UpdateActionButtons();
        PrgExport.IsIndeterminate = true;
        TxtExportStatus.Text = $"Exporting {System.IO.Path.GetFileName(dlg.FileName)}...";

        try
        {
            await using var batchScope = _vm.Scheduler.BeginBatchExport();
            byte[]? wmBytes = null;
            uint wmW = 0, wmH = 0;
            if (recipe.IncludeWatermarks)
            {
                int w = session.DevelopedSize.Width > 0 ? session.DevelopedSize.Width : Math.Max(1, session.SourceSize.Width);
                int h = session.DevelopedSize.Height > 0 ? session.DevelopedSize.Height : Math.Max(1, session.SourceSize.Height);
                (wmBytes, wmW, wmH) = RasterizeWatermarksOnUi(session.Edit, session.Probe, w, h);
            }

            await session.ExportAsync(dlg.FileName, recipe, wmBytes, wmW, wmH, fullResolution: true, _exportCts.Token);
            PrgExport.IsIndeterminate = false;
            PrgExport.Value = 100;
            TxtExportStatus.Text = $"Exported: {dlg.FileName}";
        }
        catch (OperationCanceledException)
        {
            PrgExport.IsIndeterminate = false;
            TxtExportStatus.Text = "Export cancelled.";
        }
        catch (Exception ex)
        {
            PrgExport.IsIndeterminate = false;
            TxtExportStatus.Text = $"Export failed: {ex.Message}";
        }
        finally
        {
            _exportCts.Dispose();
            _exportCts = null;
            BtnCancelExport.IsEnabled = false;
            BtnClose.IsEnabled = true;
            UpdateActionButtons();
        }
    }

    private async Task RunBatchExportAsync(List<LibraryFrameRecord> frames, ExportRecipe recipe)
    {
        var folderDlg = new OpenFolderDialog { Title = "Select Batch Export Destination Folder" };
        if (folderDlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(folderDlg.FolderName)) return;

        _exportCts = new CancellationTokenSource();
        BtnCancelExport.IsEnabled = true;
        BtnClose.IsEnabled = false;
        UpdateActionButtons();
        PrgExport.IsIndeterminate = false;
        PrgExport.Minimum = 0;
        PrgExport.Maximum = Math.Max(1, frames.Count);
        PrgExport.Value = 0;

        int succeeded = 0, skipped = 0;
        string ext = recipe.Format.DefaultExtension();

        try
        {
            await using var batchScope = _vm.Scheduler.BeginBatchExport();
            using var batchScheduler = new RenderScheduler();

            for (int i = 0; i < frames.Count; i++)
            {
                _exportCts.Token.ThrowIfCancellationRequested();
                var f = frames[i];
                string stem = System.IO.Path.GetFileNameWithoutExtension(f.FileName);
                string outPath = System.IO.Path.Combine(folderDlg.FolderName, stem + recipe.FilenameSuffix + ext);
                TxtExportStatus.Text = $"[{i + 1}/{frames.Count}] Exporting {f.FileName}...";

                if (f.OriginalState != OriginalStateKind.Available || !System.IO.File.Exists(f.SourcePath))
                {
                    skipped++;
                    PrgExport.Value = i + 1;
                    continue;
                }

                await using var ses = await OpenFrameSession.OpenAsync(
                    _vm.Engine, batchScheduler, _vm.Settings, f, _vm.StockCatalog, tier: "preview", ct: _exportCts.Token);

                byte[]? wmBytes = null;
                uint wmW = 0, wmH = 0;
                if (recipe.IncludeWatermarks && ses.Edit.Watermarks.Any(wm => wm.On))
                {
                    int w = ses.DevelopedSize.Width > 0 ? ses.DevelopedSize.Width : Math.Max(1, ses.SourceSize.Width);
                    int h = ses.DevelopedSize.Height > 0 ? ses.DevelopedSize.Height : Math.Max(1, ses.SourceSize.Height);
                    (wmBytes, wmW, wmH) = RasterizeWatermarksOnUi(ses.Edit, ses.Probe, w, h);
                }

                await ses.ExportAsync(outPath, recipe, wmBytes, wmW, wmH, fullResolution: true, _exportCts.Token);
                succeeded++;
                PrgExport.Value = i + 1;
            }

            TxtExportStatus.Text = $"Batch complete: {succeeded} exported" +
                                   (skipped > 0 ? $", {skipped} skipped (missing source)." : ".");
        }
        catch (OperationCanceledException)
        {
            TxtExportStatus.Text = $"Batch cancelled after {succeeded} file(s).";
        }
        catch (Exception ex)
        {
            TxtExportStatus.Text = $"Batch stopped ({succeeded} completed): {ex.Message}";
        }
        finally
        {
            _exportCts.Dispose();
            _exportCts = null;
            BtnCancelExport.IsEnabled = false;
            BtnClose.IsEnabled = true;
            UpdateActionButtons();
        }
    }

    private void OnCancelExportClick(object sender, RoutedEventArgs e) => _exportCts?.Cancel();

    // ---------------- PRINT LAYOUT SHEET COMPOSER ----------------

    private PixelSize GetActivePictureSize()
    {
        if (_vm.OpenSession == null) return new PixelSize(0, 0);
        var sz = _vm.OpenSession.DevelopedSize.Width > 0 ? _vm.OpenSession.DevelopedSize : _vm.OpenSession.SourceSize;
        var crop = _vm.Edit.PrintCrop.Crop;
        int cw = Math.Max(1, (int)Math.Round(sz.Width * crop.W));
        int ch = Math.Max(1, (int)Math.Round(sz.Height * crop.H));
        return _vm.Edit.PrintCrop.NormalizedTurns % 2 == 1 ? new PixelSize(ch, cw) : new PixelSize(cw, ch);
    }

    private void SyncPrintUiFromModel()
    {
        _syncingPrint = true;
        try
        {
            CmbPaper.SelectedItem = _printLayout.Paper;
            PanelCustomPaper.Visibility = _printLayout.Paper == PrintPaper.Custom ? Visibility.Visible : Visibility.Collapsed;
            TxtCustomW.Text = _printLayout.CustomWidthMm.ToString("0.#", CultureInfo.InvariantCulture);
            TxtCustomH.Text = _printLayout.CustomHeightMm.ToString("0.#", CultureInfo.InvariantCulture);
            CmbOrientation.SelectedItem = _printLayout.Orientation;
            CmbPlacement.SelectedItem = _printLayout.Placement;
            ChkLinkedMargins.IsChecked = _printLayout.LinkedMargins;

            TxtMarginT.Text = _printLayout.Margins.TopMm.ToString("0.#", CultureInfo.InvariantCulture);
            TxtMarginR.Text = _printLayout.Margins.RightMm.ToString("0.#", CultureInfo.InvariantCulture);
            TxtMarginB.Text = _printLayout.Margins.BottomMm.ToString("0.#", CultureInfo.InvariantCulture);
            TxtMarginL.Text = _printLayout.Margins.LeftMm.ToString("0.#", CultureInfo.InvariantCulture);
            TxtMarginR.IsEnabled = !_printLayout.LinkedMargins;
            TxtMarginB.IsEnabled = !_printLayout.LinkedMargins;
            TxtMarginL.IsEnabled = !_printLayout.LinkedMargins;

            TxtBorderMm.Text = _printLayout.BorderMm.ToString("0.#", CultureInfo.InvariantCulture);
            SldPrintPpi.Value = _printLayout.Ppi;
            TxtPrintPpiVal.Text = _printLayout.Ppi.ToString(CultureInfo.InvariantCulture);
            ChkPrintCropMarks.IsChecked = _printLayout.CropMarks;

            foreach (var child in GridPrintPos.Children)
            {
                if (child is ToggleButton tb && TryParseGridTag(tb.Tag, out int col, out int row))
                    tb.IsChecked = col == _printLayout.Position.Column && row == _printLayout.Position.Row;
            }
        }
        finally
        {
            _syncingPrint = false;
        }
    }

    private void ReadPrintModelFromUi()
    {
        double ParseDouble(TextBox tb, double fallback) =>
            double.TryParse(tb.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;

        bool linked = ChkLinkedMargins.IsChecked == true;
        double top = ParseDouble(TxtMarginT, _printLayout.Margins.TopMm);
        double right = linked ? top : ParseDouble(TxtMarginR, _printLayout.Margins.RightMm);
        double bottom = linked ? top : ParseDouble(TxtMarginB, _printLayout.Margins.BottomMm);
        double left = linked ? top : ParseDouble(TxtMarginL, _printLayout.Margins.LeftMm);

        if (linked)
        {
            _syncingPrint = true;
            string sTop = top.ToString("0.#", CultureInfo.InvariantCulture);
            TxtMarginR.Text = sTop;
            TxtMarginB.Text = sTop;
            TxtMarginL.Text = sTop;
            TxtMarginR.IsEnabled = false;
            TxtMarginB.IsEnabled = false;
            TxtMarginL.IsEnabled = false;
            _syncingPrint = false;
        }
        else
        {
            TxtMarginR.IsEnabled = true;
            TxtMarginB.IsEnabled = true;
            TxtMarginL.IsEnabled = true;
        }

        _printLayout = (_printLayout with
        {
            Paper = CmbPaper.SelectedItem is PrintPaper pp ? pp : PrintPaper.A4,
            CustomWidthMm = ParseDouble(TxtCustomW, _printLayout.CustomWidthMm),
            CustomHeightMm = ParseDouble(TxtCustomH, _printLayout.CustomHeightMm),
            Orientation = CmbOrientation.SelectedItem is PrintOrientation po ? po : PrintOrientation.Portrait,
            Placement = CmbPlacement.SelectedItem is PrintPlacement pl ? pl : PrintPlacement.Fit,
            LinkedMargins = linked,
            Margins = new PrintMargins(top, right, bottom, left),
            BorderMm = ParseDouble(TxtBorderMm, _printLayout.BorderMm),
            Ppi = (int)Math.Round(SldPrintPpi.Value),
            CropMarks = ChkPrintCropMarks.IsChecked == true
        }).Held();

        PanelCustomPaper.Visibility = _printLayout.Paper == PrintPaper.Custom ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPrintRecipeSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingPrint || CmbPrintRecipes.SelectedItem is not PrintRecipe r) return;
        _printLayout = r.Layout.Held();
        SyncPrintUiFromModel();
        RedrawPrintPreview();
    }

    private void OnSavePrintRecipeClick(object sender, RoutedEventArgs e)
    {
        string name = $"{_printLayout.Paper.Title()} · {_printLayout.Orientation}";
        var recipe = new PrintRecipe { Name = name, Layout = _printLayout };
        _printRecipes.Add(recipe);
        _vm.PresetStore.SavePrintRecipes(_printRecipes);
        CmbPrintRecipes.ItemsSource = null;
        CmbPrintRecipes.ItemsSource = _printRecipes;
        CmbPrintRecipes.SelectedItem = recipe;
    }

    private void OnDeletePrintRecipeClick(object sender, RoutedEventArgs e)
    {
        if (CmbPrintRecipes.SelectedItem is not PrintRecipe r) return;
        _printRecipes.Remove(r);
        if (_printRecipes.Count == 0) _printRecipes.AddRange(PrintRecipe.BuiltIn);
        _vm.PresetStore.SavePrintRecipes(_printRecipes);
        CmbPrintRecipes.ItemsSource = null;
        CmbPrintRecipes.ItemsSource = _printRecipes;
        CmbPrintRecipes.SelectedIndex = 0;
    }

    private void OnPrintControlChanged(object sender, EventArgs e)
    {
        if (_syncingPrint) return;
        ReadPrintModelFromUi();
        RedrawPrintPreview();
    }

    private void OnPrintTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingPrint) return;
        ReadPrintModelFromUi();
        RedrawPrintPreview();
    }

    private void OnPrintPpiChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingPrint) return;
        TxtPrintPpiVal.Text = ((int)Math.Round(e.NewValue)).ToString(CultureInfo.InvariantCulture);
        ReadPrintModelFromUi();
        RedrawPrintPreview();
    }

    private void OnPosCellClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked || !TryParseGridTag(clicked.Tag, out int col, out int row)) return;
        _printLayout = _printLayout with { Position = new PrintPosition(col, row) };
        SyncPrintUiFromModel();
        RedrawPrintPreview();
    }

    private static bool TryParseGridTag(object? tag, out int col, out int row)
    {
        col = 1; row = 1;
        if (tag is not string s) return false;
        var parts = s.Split(',');
        return parts.Length == 2 && int.TryParse(parts[0], out col) && int.TryParse(parts[1], out row);
    }

    private void OnPrintPreviewSizeChanged(object sender, SizeChangedEventArgs e) => RedrawPrintPreview();

    private void RedrawPrintPreview()
    {
        if (PrintPreviewCanvas == null || TxtPrintMeta == null || BannerPrintNotice == null) return;
        PrintPreviewCanvas.Children.Clear();

        var picSize = GetActivePictureSize();
        var plan = PrintSheetPlan.Compute(_printLayout, picSize);

        TxtPrintMeta.Text =
            $"Sheet: {plan.SheetMm.W:0.#} × {plan.SheetMm.H:0.#} mm ({plan.SheetPixels.Width} × {plan.SheetPixels.Height} px · {plan.SheetPixels.Megapixels:0.0} MP @ {plan.Layout.Ppi} PPI)";

        if (plan.Refusal.HasValue)
        {
            BannerPrintNotice.Visibility = Visibility.Visible;
            BannerPrintNotice.Background = new SolidColorBrush(Color.FromArgb(48, 217, 83, 79));
            BannerPrintNotice.BorderBrush = (Brush)FindResource("BrushDanger");
            TxtPrintNotice.Text = plan.Refusal.Value switch
            {
                PrintRefusalReason.NoPicture => "Open a photograph in Develop or Edit to compose a print sheet.",
                PrintRefusalReason.NoRoom => "Margins and border leave no printable space on this paper.",
                PrintRefusalReason.TooLarge => $"Sheet exceeds {PrintLayout.LimitMegapixels:0} MP limit; lower PPI or paper size.",
                PrintRefusalReason.FillTooLarge => "Fill image region exceeds memory ceiling; lower PPI or margin.",
                _ => "Invalid print layout."
            };
        }
        else if (plan.EffectivePpi.HasValue)
        {
            BannerPrintNotice.Visibility = Visibility.Visible;
            BannerPrintNotice.Background = new SolidColorBrush(Color.FromArgb(44, 224, 138, 60));
            BannerPrintNotice.BorderBrush = (Brush)FindResource("BrushAccent");
            TxtPrintNotice.Text = $"Low source resolution: placed photograph prints at {plan.EffectivePpi.Value} effective PPI (requested {plan.Layout.Ppi} PPI).";
        }
        else
        {
            BannerPrintNotice.Visibility = Visibility.Collapsed;
        }

        UpdateActionButtons();

        double cw = PrintPreviewCanvas.ActualWidth, ch = PrintPreviewCanvas.ActualHeight;
        if (cw < 40 || ch < 40 || plan.SheetMm.W <= 0 || plan.SheetMm.H <= 0) return;

        double pad = 20.0;
        double scale = Math.Min((cw - 2 * pad) / plan.SheetMm.W, (ch - 2 * pad) / plan.SheetMm.H);
        double sw = plan.SheetMm.W * scale, sh = plan.SheetMm.H * scale;
        double ox = (cw - sw) * 0.5, oy = (ch - sh) * 0.5;

        // White paper sheet
        var sheetRect = new WpfRect
        {
            Width = sw,
            Height = sh,
            Fill = new SolidColorBrush(Color.FromRgb(244, 242, 237)),
            Stroke = (Brush)FindResource("BrushBorderStrong"),
            StrokeThickness = 1
        };
        WpfCanvas.SetLeft(sheetRect, ox);
        WpfCanvas.SetTop(sheetRect, oy);
        PrintPreviewCanvas.Children.Add(sheetRect);

        // Printable area inside margins + border
        double pxToMm = plan.SheetMm.W / Math.Max(1, plan.SheetPixels.Width);
        if (!plan.AreaPixels.IsEmpty)
        {
            var areaRect = new WpfRect
            {
                Width = plan.AreaPixels.Width * pxToMm * scale,
                Height = plan.AreaPixels.Height * pxToMm * scale,
                Stroke = new SolidColorBrush(Color.FromRgb(180, 176, 168)),
                StrokeThickness = 1,
                StrokeDashArray = [4, 3]
            };
            WpfCanvas.SetLeft(areaRect, ox + plan.AreaPixels.MinX * pxToMm * scale);
            WpfCanvas.SetTop(areaRect, oy + plan.AreaPixels.MinY * pxToMm * scale);
            PrintPreviewCanvas.Children.Add(areaRect);
        }

        // Clipped placed photograph footprint
        if (!plan.PicturePixels.IsEmpty)
        {
            double picX = ox + plan.PicturePixels.MinX * pxToMm * scale;
            double picY = oy + plan.PicturePixels.MinY * pxToMm * scale;
            double picW = plan.PicturePixels.Width * pxToMm * scale;
            double picH = plan.PicturePixels.Height * pxToMm * scale;

            var picRect = new WpfRect
            {
                Width = Math.Max(2, picW),
                Height = Math.Max(2, picH),
                Fill = new SolidColorBrush(Color.FromRgb(42, 43, 48)),
                Stroke = (Brush)FindResource("BrushAccent"),
                StrokeThickness = 1.5
            };
            WpfCanvas.SetLeft(picRect, picX);
            WpfCanvas.SetTop(picRect, picY);
            PrintPreviewCanvas.Children.Add(picRect);

            if (_printLayout.CropMarks)
            {
                double mark = 7.0;
                var markBrush = new SolidColorBrush(Color.FromRgb(60, 60, 65));
                void AddTick(double x1, double y1, double x2, double y2) =>
                    PrintPreviewCanvas.Children.Add(new WpfLine
                    {
                        X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
                        Stroke = markBrush, StrokeThickness = 1
                    });
                AddTick(picX - mark, picY, picX - 2, picY);
                AddTick(picX, picY - mark, picX, picY - 2);
                AddTick(picX + picW + 2, picY, picX + picW + mark, picY);
                AddTick(picX + picW, picY - mark, picX + picW, picY - 2);
                AddTick(picX - mark, picY + picH, picX - 2, picY + picH);
                AddTick(picX, picY + picH + 2, picX, picY + picH + mark);
                AddTick(picX + picW + 2, picY + picH, picX + picW + mark, picY + picH);
                AddTick(picX + picW, picY + picH + 2, picX + picW, picY + picH + mark);
            }
        }
    }

    private async void OnExportPrintSheetClick(object sender, RoutedEventArgs e)
    {
        if (_vm.OpenSession == null) return;
        var ses = _vm.OpenSession;
        var plan = PrintSheetPlan.Compute(_printLayout, GetActivePictureSize());
        if (plan.Refusal != null) return;

        var fmt = CmbPrintFormat.SelectedItem is ExportFormat ef ? ef : ExportFormat.Jpeg;
        string ext = fmt.DefaultExtension();
        var dlg = new SaveFileDialog
        {
            FileName = $"{System.IO.Path.GetFileNameWithoutExtension(ses.Frame.FileName)}_{plan.Layout.Paper}{ext}",
            DefaultExt = ext,
            Filter = $"{fmt} (*{ext})|*{ext}|All Files|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        BtnExportPrintSheet.IsEnabled = false;
        BtnClose.IsEnabled = false;
        try
        {
            await using var batchScope = _vm.Scheduler.BeginBatchExport();
            await _vm.Engine.RunAsync(() =>
            {
                if (ses.DevelopedFrame == null)
                    throw new InvalidOperationException("No developed frame available for print sheet.");

                ses.WithLayer2AndLocalLayers((l2, locals) =>
                {
                    unsafe
                    {
                        fixed (SpkLocalLayer* lp = locals)
                        {
                            nint pOut = Marshal.StringToCoTaskMemUTF8(dlg.FileName);
                            nint pFmt = Marshal.StringToCoTaskMemUTF8(fmt.WireCode());
                            nint pSpc = Marshal.StringToCoTaskMemUTF8("srgb");
                            try
                            {
                                var item = new SpkSheetItem
                                {
                                    Frame = ses.DevelopedFrame.DangerousGetHandle(),
                                    Layer2 = l2,
                                    LocalLayers = (nint)lp,
                                    LocalLayerCount = (uint)locals.Length,
                                    CropX = (float)ses.Edit.PrintCrop.Crop.X,
                                    CropY = (float)ses.Edit.PrintCrop.Crop.Y,
                                    CropW = (float)ses.Edit.PrintCrop.Crop.W,
                                    CropH = (float)ses.Edit.PrintCrop.Crop.H,
                                    RotateSteps = ses.Edit.PrintCrop.NormalizedTurns,
                                    FlipH = ses.Edit.PrintCrop.FlipH ? 1 : 0,
                                    FlipV = ses.Edit.PrintCrop.FlipV ? 1 : 0,
                                    CaptionUtf8 = 0
                                };

                                var opts = new SpkSheetOptions
                                {
                                    OutputPathUtf8 = pOut,
                                    Format = pFmt,
                                    TargetSpace = pSpc,
                                    PageW = (uint)plan.SheetPixels.Width,
                                    PageH = (uint)plan.SheetPixels.Height,
                                    Cols = 1,
                                    Rows = 1,
                                    MarginPx = (uint)Math.Max(0, Math.Min(plan.AreaPixels.MinX, plan.AreaPixels.MinY)),
                                    GapPx = 0,
                                    Dpi = (uint)plan.Layout.Ppi,
                                    JpegQuality = 95,
                                    CropMarks = plan.Layout.CropMarks ? 1 : 0,
                                    Overwrite = 1,
                                    HeaderUtf8 = 0
                                };
                                opts.BgRgb[0] = 255; opts.BgRgb[1] = 255; opts.BgRgb[2] = 255;
                                opts.TextRgb[0] = 40; opts.TextRgb[1] = 40; opts.TextRgb[2] = 40;

                                _vm.Engine.ExportSheet([item], opts);
                            }
                            finally
                            {
                                Marshal.ZeroFreeCoTaskMemUTF8(pOut);
                                Marshal.ZeroFreeCoTaskMemUTF8(pFmt);
                                Marshal.ZeroFreeCoTaskMemUTF8(pSpc);
                            }
                        }
                    }
                    return true;
                });
            });
            MessageBox.Show(this, $"Exported Print Sheet to:\n{dlg.FileName}", "Print Layout");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Print Sheet export failed: {ex.Message}", "Print Layout", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BtnClose.IsEnabled = true;
            UpdateActionButtons();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_exportCts != null) return;
        Close();
    }
}
