using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SpektraLab.App.Interop;
using SpektraLab.App.Services;
using SpektraLab.App.ViewModels;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Localization;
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
    private BitmapSource? _printPicture;
    private readonly CancellationTokenSource _printPreviewCancellation = new();

    public ExportDialog(MainViewModel vm)
    {
        _vm = vm;
        _syncingPrint = true;
        InitializeComponent();
        DwmHelper.Track(this);

        InitExportControls();
        InitPrintControls();
        SyncScopeAvailability();
        Loaded += async (_, _) => await LoadPrintPictureAsync();
        Closed += (_, _) =>
        {
            _printPreviewCancellation.Cancel();
            _printPreviewCancellation.Dispose();
        };
        Closing += (_, args) =>
        {
            if (_exportCts == null) return;
            args.Cancel = true;
            _exportCts.Cancel();
        };
    }

    private async Task LoadPrintPictureAsync()
    {
        if (_vm.OpenSession is not { } session) return;
        var token = _printPreviewCancellation.Token;
        try
        {
            var bitmap = await _vm.Engine.RunAsync(() =>
            {
                if (session.DevelopedFrame is not { } frame) return null;
                var picture = session.Edit.PrintCrop.OutputDimensions(session.DevelopedSize);
                double ratio = Math.Min(1, 512.0 / Math.Max(picture.Width, picture.Height));
                int width = Math.Max(1, (int)Math.Round(picture.Width * ratio));
                int height = Math.Max(1, (int)Math.Round(picture.Height * ratio));
                return session.WithLayer2AndLocalLayers((layer2, locals) =>
                {
                    using var view = NativeViewportBridge.Create(0, _vm.Engine, width, height);
                    view.SetSource(frame, null, locals);
                    view.SetLayer2(layer2);
                    view.SetViewState(session.BuildViewState());
                    var pixels = view.ReadbackRgba8(width, height);
                    for (int i = 0; i < pixels.Length; i += 4)
                        (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
                    var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
                    image.Freeze();
                    return image;
                });
            }, token);
            if (token.IsCancellationRequested) return;
            _printPicture = bitmap;
            RedrawPrintPreview();
        }
        catch (OperationCanceledException) { }
        catch (EngineException ex)
        {
            if (token.IsCancellationRequested) return;
            BannerPrintNotice.Visibility = Visibility.Visible;
            TxtPrintNotice.Text = ex.Message;
        }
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
            RadScopeCurrent.Content = Localizer.L("Current Frame (%@)", _vm.OpenSession.Frame.FileName);
            RadScopeCurrent.IsEnabled = true;
        }
        else
        {
            TxtFrameHeader.Text = Localizer.L("No open frame");
            RadScopeCurrent.Content = Localizer.L("Current Frame (none open)");
            RadScopeCurrent.IsEnabled = false;
        }

        RadScopeSelected.Content = Localizer.L("Selected Frames (%d)", selCount);
        RadScopeSelected.IsEnabled = selCount > 0;
        if (!hasCurrent && selCount > 0)
            RadScopeSelected.IsChecked = true;

        UpdateActionButtons();
    }

    private void UpdateActionButtons()
    {
        if (BtnRunExport == null || BtnExportPrintSheet == null || RadScopeSelected == null) return;
        bool isExportTab = TabExport.IsChecked == true;
        bool busy = _exportCts != null;
        bool canRunExport = (RadScopeCurrent.IsChecked == true && _vm.OpenSession != null)
                            || (RadScopeSelected.IsChecked == true && _vm.SelectedFrames.Count > 0);
        BtnRunExport.Visibility = isExportTab ? Visibility.Visible : Visibility.Collapsed;
        BtnRunExport.IsEnabled = isExportTab && canRunExport && !busy;

        var plan = PrintSheetPlan.Compute(_printLayout, GetActivePictureSize());
        BtnExportPrintSheet.Visibility = !isExportTab ? Visibility.Visible : Visibility.Collapsed;
        BtnExportPrintSheet.IsEnabled = !isExportTab && !busy && _vm.OpenSession != null && plan.Refusal == null;

        if (ChkOverwrite != null)
            ChkOverwrite.Visibility = RadScopeSelected.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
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

        string title = string.IsNullOrWhiteSpace(TxtRecipeName.Text) ? Localizer.L("Custom Export") : TxtRecipeName.Text.Trim();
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
        if (_exportCts != null) return;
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
            OverwritePrompt = true,
            Filter = $"{recipe.Format} (*{ext})|*{ext}|{Localizer.L("All Files")}|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        // Native SaveFileDialog already asked the user to replace any existing destination file.
        var confirmedRecipe = recipe.WithConfirmedOverwrite();

        _exportCts = new CancellationTokenSource();
        BtnCancelExport.IsEnabled = true;
        BtnClose.IsEnabled = false;
        UpdateActionButtons();
        PrgExport.IsIndeterminate = true;
        TxtExportStatus.Text = Localizer.L("Exporting %@…", System.IO.Path.GetFileName(dlg.FileName));

        try
        {
            await using var batchScope = await _vm.Scheduler.BeginBatchExportAsync(_exportCts.Token);
            byte[]? wmBytes = null;
            uint wmW = 0, wmH = 0;
            if (confirmedRecipe.IncludeWatermarks)
            {
                int w = session.DevelopedSize.Width > 0 ? session.DevelopedSize.Width : Math.Max(1, session.SourceSize.Width);
                int h = session.DevelopedSize.Height > 0 ? session.DevelopedSize.Height : Math.Max(1, session.SourceSize.Height);
                (wmBytes, wmW, wmH) = RasterizeWatermarksOnUi(session.Edit, session.Probe, w, h);
            }

            await session.ExportAsync(dlg.FileName, confirmedRecipe, wmBytes, wmW, wmH, fullResolution: true, _exportCts.Token);
            PrgExport.IsIndeterminate = false;
            PrgExport.Value = 100;
            TxtExportStatus.Text = Localizer.L("Exported to %@.", dlg.FileName);
        }
        catch (OperationCanceledException)
        {
            PrgExport.IsIndeterminate = false;
            TxtExportStatus.Text = Localizer.L("Export cancelled.");
        }
        catch (Exception ex)
        {
            PrgExport.IsIndeterminate = false;
            TxtExportStatus.Text = Localizer.L("Export failed. %@", ex.Message);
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
        var folderDlg = new OpenFolderDialog { Title = Localizer.L("Select Batch Export Destination Folder") };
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
        var failures = new List<string>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string ext = recipe.Format.DefaultExtension();
        var token = _exportCts.Token;

        try
        {
            await using var batchScope = await _vm.Scheduler.BeginBatchExportAsync(token);
            await using var batchScheduler = new RenderScheduler();

            var sources = frames.Select(frame => _vm.Catalog.GetFrame(frame.Id) ?? frame).ToList();
            for (int i = 0; i < sources.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var f = sources[i];
                TxtExportStatus.Text = $"[{i + 1}/{sources.Count}] " + Localizer.L("Exporting %@…", f.FileName);

                try
                {
                    if (f.OriginalState != OriginalStateKind.Available || !System.IO.File.Exists(f.SourcePath))
                    {
                        skipped++;
                        continue;
                    }

                    string stem = System.IO.Path.GetFileNameWithoutExtension(f.FileName) + recipe.FilenameSuffix;
                    string output = ReserveBatchPath(folderDlg.FolderName, stem, ext, recipe.OverwriteExisting, reserved);
                    await using var session = await OpenFrameSession.OpenAsync(
                        _vm.Engine, batchScheduler, _vm.Settings, f, _vm.StockCatalog, tier: "preview", ct: token);

                    byte[]? watermark = null;
                    uint width = 0, height = 0;
                    if (recipe.IncludeWatermarks && session.Edit.Watermarks.Any(mark => mark.On))
                    {
                        int w = session.DevelopedSize.Width > 0 ? session.DevelopedSize.Width : Math.Max(1, session.SourceSize.Width);
                        int h = session.DevelopedSize.Height > 0 ? session.DevelopedSize.Height : Math.Max(1, session.SourceSize.Height);
                        (watermark, width, height) = RasterizeWatermarksOnUi(session.Edit, session.Probe, w, h);
                    }
                    await session.ExportAsync(output, recipe, watermark, width, height, fullResolution: true, token);
                    succeeded++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add($"{f.FileName}: {ex.Message}");
                }
                finally
                {
                    PrgExport.Value = i + 1;
                }
            }

            TxtExportStatus.Text = Localizer.L("Batch complete. Exported %1$d, skipped %2$d, failed %3$d.",
                succeeded, skipped, failures.Count);
            if (failures.Count > 0)
                TxtExportStatus.Text += Environment.NewLine + string.Join(Environment.NewLine, failures);
        }
        catch (OperationCanceledException)
        {
            TxtExportStatus.Text = Localizer.L("Batch cancelled after %d files.", succeeded);
        }
        catch (Exception ex)
        {
            TxtExportStatus.Text = Localizer.L("Export failed. %@", ex.Message);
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

    private static string ReserveBatchPath(string directory, string stem, string extension, bool overwrite,
        ISet<string> reserved)
    {
        string path = System.IO.Path.Combine(directory, stem + extension);
        for (int index = 2; reserved.Contains(path) || (!overwrite && System.IO.File.Exists(path)); index++)
            path = System.IO.Path.Combine(directory, $"{stem} ({index}){extension}");
        reserved.Add(path);
        return path;
    }

    private void OnCancelExportClick(object sender, RoutedEventArgs e) => _exportCts?.Cancel();

    // ---------------- PRINT LAYOUT SHEET COMPOSER ----------------

    private PixelSize GetActivePictureSize()
    {
        if (_vm.OpenSession == null) return new PixelSize(0, 0);
        var sz = _vm.OpenSession.DevelopedSize.Width > 0 ? _vm.OpenSession.DevelopedSize : _vm.OpenSession.SourceSize;
        return _vm.Edit.PrintCrop.OutputDimensions(sz);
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

        TxtPrintMeta.Text = Localizer.L("Sheet: %1$@ × %2$@ mm (%3$d × %4$d px · %5$@ MP @ %6$d PPI)",
            plan.SheetMm.W.ToString("0.#", CultureInfo.InvariantCulture),
            plan.SheetMm.H.ToString("0.#", CultureInfo.InvariantCulture),
            plan.SheetPixels.Width,
            plan.SheetPixels.Height,
            plan.SheetPixels.Megapixels.ToString("0.0", CultureInfo.InvariantCulture),
            plan.Layout.Ppi);

        if (plan.Refusal.HasValue)
        {
            BannerPrintNotice.Visibility = Visibility.Visible;
            BannerPrintNotice.Background = TryFindResource("BrushBgElevated") as Brush;
            BannerPrintNotice.BorderBrush = (Brush)FindResource("BrushDanger");
            TxtPrintNotice.Text = plan.Refusal.Value switch
            {
                PrintRefusalReason.NoPicture => Localizer.L("Open a photograph in Develop or Edit to compose a print sheet."),
                PrintRefusalReason.NoRoom => Localizer.L("Margins and border leave no printable space on this paper."),
                PrintRefusalReason.TooLarge => Localizer.L("Sheet exceeds %@ MP limit; lower PPI or paper size.", PrintLayout.LimitMegapixels.ToString("0", CultureInfo.InvariantCulture)),
                PrintRefusalReason.FillTooLarge => Localizer.L("Fill image region exceeds memory ceiling; lower PPI or margin."),
                _ => Localizer.L("Invalid print layout.")
            };
        }
        else if (plan.EffectivePpi.HasValue)
        {
            BannerPrintNotice.Visibility = Visibility.Visible;
            BannerPrintNotice.Background = TryFindResource("BrushAccentSoft") as Brush;
            BannerPrintNotice.BorderBrush = (Brush)FindResource("BrushAccent");
            TxtPrintNotice.Text = Localizer.L("Low source resolution: placed photograph prints at %1$d effective PPI (requested %2$d PPI).",
                plan.EffectivePpi.Value, plan.Layout.Ppi);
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
            Fill = (Brush)FindResource("BrushPaper"),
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
                Stroke = (Brush)FindResource("BrushBorderStrong"),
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

            Brush pictureBrush = (Brush)FindResource("BrushPlot");
            if (_printPicture is { } photograph && !plan.PlacedPixels.IsEmpty)
            {
                var placed = plan.PlacedPixels;
                var clipped = plan.PicturePixels;
                pictureBrush = new ImageBrush(photograph)
                {
                    Stretch = Stretch.Fill,
                    ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                    Viewbox = new Rect((clipped.MinX - placed.MinX) / (double)placed.Width,
                        (clipped.MinY - placed.MinY) / (double)placed.Height,
                        clipped.Width / (double)placed.Width, clipped.Height / (double)placed.Height)
                };
            }
            var picRect = new WpfRect
            {
                Width = Math.Max(2, picW),
                Height = Math.Max(2, picH),
                Fill = pictureBrush,
                Stroke = (Brush)FindResource("BrushAccent"),
                StrokeThickness = 1.5
            };
            WpfCanvas.SetLeft(picRect, picX);
            WpfCanvas.SetTop(picRect, picY);
            PrintPreviewCanvas.Children.Add(picRect);

            if (_printLayout.CropMarks)
            {
                double mark = 3 * scale;
                var markBrush = (Brush)FindResource("BrushPaperText");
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
        if (_exportCts != null || _vm.OpenSession == null) return;
        var ses = _vm.OpenSession;
        var plan = PrintSheetPlan.Compute(_printLayout, GetActivePictureSize());
        if (plan.Refusal != null) return;

        var fmt = CmbPrintFormat.SelectedItem is ExportFormat ef ? ef : ExportFormat.Jpeg;
        string ext = fmt.DefaultExtension();
        var dlg = new SaveFileDialog
        {
            FileName = $"{System.IO.Path.GetFileNameWithoutExtension(ses.Frame.FileName)}_{plan.Layout.Paper}{ext}",
            DefaultExt = ext,
            OverwritePrompt = true,
            Filter = $"{fmt} (*{ext})|*{ext}|{Localizer.L("All Files")}|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        _exportCts = new CancellationTokenSource();
        var token = _exportCts.Token;
        BtnCancelExport.IsEnabled = true;
        BtnClose.IsEnabled = false;
        UpdateActionButtons();
        BannerPrintNotice.Visibility = Visibility.Visible;
        TxtPrintNotice.Text = Localizer.L("Exporting print sheet…");
        try
        {
            await using var batchScope = await _vm.Scheduler.BeginBatchExportAsync(token);
            await ses.ExportPrintSheetAsync(dlg.FileName, fmt, plan.Layout, token);
            TxtPrintNotice.Text = Localizer.L("Exported to %@.", dlg.FileName);
        }
        catch (OperationCanceledException)
        {
            TxtPrintNotice.Text = Localizer.L("Print sheet export cancelled.");
        }
        catch (Exception ex)
        {
            TxtPrintNotice.Text = Localizer.L("Print sheet export failed. %@", ex.Message);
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

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_exportCts != null) return;
        Close();
    }
}
