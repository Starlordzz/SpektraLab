using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SpektraLab.App.ViewModels;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;
using SpektraLab.Core.Storage;

namespace SpektraLab.App.Views;

public sealed class LightTileItem : INotifyPropertyChanged
{
    private double _tileWidth = 240;
    private BitmapSource? _thumb;
    public LibraryFrameRecord Record { get; }
    public string Caption { get; }
    public string? ThumbnailError { get; private set; }
    public string StateBadge => ThumbnailError != null ? Localizer.L("Preview failed") :
        Record.OriginalState != OriginalStateKind.Available ? Localizer.L("Missing") :
        Thumbnail == null ? Localizer.L("Loading") : "";

    public void SetThumbnailError(string error)
    {
        ThumbnailError = error;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThumbnailError)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StateBadge)));
    }

    public BitmapSource? Thumbnail
    {
        get => _thumb;
        set
        {
            _thumb = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StateBadge)));
        }
    }

    public double TileWidth
    {
        get => _tileWidth;
        set
        {
            _tileWidth = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TileWidth)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TileHeight)));
        }
    }

    public double TileHeight => _tileWidth * 0.72;
    public event PropertyChangedEventHandler? PropertyChanged;

    public LightTileItem(LibraryFrameRecord rec, string caption, BitmapSource? thumb = null)
    {
        Record = rec;
        Caption = caption;
        _thumb = thumb;
    }
}

public partial class LightTableView : UserControl
{
    private const int PageSize = 120;
    private MainViewModel? _vm;
    private int _page;
    private int _thumbnailGeneration;
    private readonly SemaphoreSlim _thumbnailWorkers = new(4);
    private readonly ConcurrentDictionary<Guid, BitmapSource> _thumbCache = new();
    private readonly ObservableCollection<LightTileItem> _items = [];
    private CancellationTokenSource? _sheetCts;

    public LightTableView()
    {
        InitializeComponent();
        CmbCols.ItemsSource = new[] { 2, 3, 4, 5, 6 };
        CmbCols.SelectedItem = 4;
        LightBoxList.ItemsSource = _items;
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.Frames) or nameof(MainViewModel.Workspace))
                Refresh();
        };
        Refresh();
    }

    public void Refresh()
    {
        if (_vm == null) return;
        var rows = _vm.Frames;
        int pages = Math.Max(1, (rows.Count + PageSize - 1) / PageSize);
        _page = Math.Clamp(_page, 0, pages - 1);
        PageBar.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        BtnPreviousPage.IsEnabled = _page > 0;
        BtnNextPage.IsEnabled = _page + 1 < pages;
        PageCount.Text = $"{_page + 1} / {pages}";

        int generation = Interlocked.Increment(ref _thumbnailGeneration);
        if (_thumbCache.Count >= 3 * PageSize) _thumbCache.Clear();
        var selectedIds = LightBoxList.SelectedItems.Cast<LightTileItem>().Select(t => t.Record.Id).ToHashSet();

        _items.Clear();
        foreach (var f in rows.Skip(_page * PageSize).Take(PageSize))
        {
            var edit = CatalogStore.DeserializeEdit(f.EditJson);
            string stock = _vm.StockCatalog.Stock(edit.Params.FilmStock)?.ShortName ?? edit.Params.FilmStock;
            _thumbCache.TryGetValue(f.Id, out var cached);
            var item = new LightTileItem(f, $"{f.FileName} · {stock}", cached) { TileWidth = SldTileSize.Value };
            _items.Add(item);
            if (selectedIds.Contains(f.Id)) LightBoxList.SelectedItems.Add(item);
            if (cached == null && f.OriginalState == OriginalStateKind.Available && System.IO.File.Exists(f.SourcePath))
                _ = LoadThumbAsync(item, generation);
        }
        TxtLightEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPreviousPage(object sender, RoutedEventArgs e) { _page--; Refresh(); }
    private void OnNextPage(object sender, RoutedEventArgs e) { _page++; Refresh(); }

    private async Task LoadThumbAsync(LightTileItem item, int generation)
    {
        await _thumbnailWorkers.WaitAsync();
        try
        {
            if (generation != _thumbnailGeneration) return;
            var rec = item.Record;
            var bmp = await Task.Run(() =>
            {
                var res = EngineActor.LoadThumbnail(rec.SourcePath, 420);
                var bgra = new byte[res.Rgba8.Length];
                for (int i = 0; i < bgra.Length; i += 4)
                {
                    bgra[i + 0] = res.Rgba8[i + 2];
                    bgra[i + 1] = res.Rgba8[i + 1];
                    bgra[i + 2] = res.Rgba8[i + 0];
                    bgra[i + 3] = res.Rgba8[i + 3];
                }
                var image = BitmapSource.Create((int)res.Width, (int)res.Height, 96, 96, PixelFormats.Bgra32, null, bgra, checked((int)res.Width * 4));
                image.Freeze();
                return image;
            });
            if (generation != _thumbnailGeneration) return;
            _thumbCache[rec.Id] = bmp;
            item.Thumbnail = bmp;
        }
        catch (EngineException ex) { item.SetThumbnailError(ex.Message); }
        finally { _thumbnailWorkers.Release(); }
    }

    private void OnTileSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        foreach (var item in _items) item.TileWidth = e.NewValue;
    }

    private async void OnOpenInDevelopClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm == null || !_vm.CanMutateFrame) return;
        if (LightBoxList.SelectedItem is LightTileItem t)
            await _vm.OpenFrameAsync(t.Record, AppWorkspace.Develop);
    }

    private void OnCancelSheetClick(object sender, RoutedEventArgs e)
    {
        _sheetCts?.Cancel();
        if (TxtSheetStatus.Visibility == Visibility.Visible)
            TxtSheetStatus.Text = Localizer.L("Cancelling...");
    }

    private async void OnExportSheetClick(object sender, RoutedEventArgs e)
    {
        if (_vm is not { } vm || _items.Count == 0 || !vm.CanMutateFrame || _sheetCts != null) return;
        var selected = LightBoxList.SelectedItems.Cast<LightTileItem>().Select(t => t.Record).ToList();
        if (selected.Count == 0) selected = vm.Frames.Take(12).ToList();

        var dlg = new SaveFileDialog
        {
            FileName = "ContactSheet.jpg",
            OverwritePrompt = true,
            Filter = $"{Localizer.L("JPEG")} (*.jpg)|*.jpg|{Localizer.L("PNG")} (*.png)|*.png|{Localizer.L("16-bit TIFF")} (*.tif)|*.tif"
        };
        if (dlg.ShowDialog() != true) return;

        int cols = CmbCols.SelectedItem is int c ? c : 4;
        string hdr = TxtHeader.Text ?? "";
        bool marks = ChkCropMarks.IsChecked == true;
        string fmt = System.IO.Path.GetExtension(dlg.FileName).ToLowerInvariant() switch
        {
            ".png" => "png8",
            ".tif" or ".tiff" => "tiff16",
            _ => "jpeg"
        };

        _sheetCts = new CancellationTokenSource();
        var token = _sheetCts.Token;
        BtnExportSheet.IsEnabled = false;
        BtnCancelSheet.IsEnabled = true;
        TxtSheetStatus.Visibility = Visibility.Visible;
        TxtSheetStatus.Text = Localizer.L("Exporting contact sheet…");
        try
        {
            await using var batch = await vm.Scheduler.BeginBatchExportAsync(token);
            var context = vm.BuildWireContext();
            string[] failures = await vm.Engine.RunAsync(() =>
                WriteContactSheet(vm.Engine, selected, context, dlg.FileName, fmt, hdr, cols, marks, token), token);
            TxtSheetStatus.Text = failures.Length == 0
                ? Localizer.L("Contact sheet exported to %@.", dlg.FileName)
                : Localizer.L("Contact sheet exported with %d skipped photographs.", failures.Length);
            if (failures.Length > 0)
                TxtSheetStatus.Text += Environment.NewLine + string.Join(Environment.NewLine, failures);
        }
        catch (OperationCanceledException)
        {
            TxtSheetStatus.Text = Localizer.L("Contact sheet export cancelled.");
        }
        catch (Exception ex)
        {
            TxtSheetStatus.Text = Localizer.L("Contact sheet export failed. %@", ex.Message);
        }
        finally
        {
            _sheetCts.Dispose();
            _sheetCts = null;
            BtnCancelSheet.IsEnabled = false;
            BtnExportSheet.IsEnabled = true;
        }
    }

    private static string[] WriteContactSheet(
        EngineActor engine, IReadOnlyList<LibraryFrameRecord> frames, WireContext context,
        string path, string format, string header, int columns, bool cropMarks, CancellationToken ct)
    {
        var ownedFrames = new List<SpkRgba16FrameHandle>(frames.Count);
        var strings = new List<nint>();
        var items = new List<SpkSheetItem>(frames.Count);
        var failures = new List<string>();
        nint Utf8(string text)
        {
            var pointer = Marshal.StringToCoTaskMemUTF8(text);
            strings.Add(pointer);
            return pointer;
        }

        try
        {
            foreach (var frame in frames)
            {
                ct.ThrowIfCancellationRequested();
                if (!System.IO.File.Exists(frame.SourcePath))
                {
                    failures.Add(frame.FileName);
                    continue;
                }

                try
                {
                    var edit = CatalogStore.DeserializeEdit(frame.EditJson);
                    using var decoded = EngineActor.DecodeFrame(frame.SourcePath);
                    var wire = EngineWire.BuildMap(edit, context);
                    var (session, _) = engine.OpenSession(decoded.Frame, EngineWire.SerializeMap(wire));
                    using (session)
                    {
                        var rendered = engine.RenderSession(session, "preview", false);
                        ownedFrames.Add(rendered.Frame);
                        var crop = edit.PrintCrop;
                        items.Add(new SpkSheetItem
                        {
                            Frame = rendered.Frame.DangerousGetHandle(),
                            Layer2 = edit.Adjustments.ToNative(),
                            CropX = (float)crop.Crop.X,
                            CropY = (float)crop.Crop.Y,
                            CropW = (float)crop.Crop.W,
                            CropH = (float)crop.Crop.H,
                            RotateSteps = crop.NormalizedTurns,
                            FlipH = crop.FlipH ? 1 : 0,
                            FlipV = crop.FlipV ? 1 : 0,
                            CaptionUtf8 = Utf8(frame.FileName)
                        });
                    }
                }
                catch (EngineException ex)
                {
                    failures.Add($"{frame.FileName}: {ex.Message}");
                }
            }

            ct.ThrowIfCancellationRequested();
            if (items.Count == 0)
                throw new InvalidOperationException(Localizer.L("No photographs could be developed for the contact sheet.")
                    + Environment.NewLine + string.Join(Environment.NewLine, failures));

            var options = new SpkSheetOptions
            {
                OutputPathUtf8 = Utf8(path),
                Format = Utf8(format),
                TargetSpace = Utf8("srgb"),
                PageW = 2480,
                PageH = 3508,
                Cols = (uint)columns,
                Rows = (uint)((items.Count + columns - 1) / columns),
                MarginPx = 100,
                GapPx = 40,
                Dpi = 300,
                JpegQuality = 92,
                CropMarks = cropMarks ? 1 : 0,
                Overwrite = 1,
                HeaderUtf8 = Utf8(header)
            };
            unsafe
            {
                options.BgRgb[0] = 24; options.BgRgb[1] = 24; options.BgRgb[2] = 26;
                options.TextRgb[0] = 228; options.TextRgb[1] = 226; options.TextRgb[2] = 221;
            }
            engine.ExportSheet(CollectionsMarshal.AsSpan(items), options);
            return failures.ToArray();
        }
        finally
        {
            foreach (var pointer in strings) Marshal.ZeroFreeCoTaskMemUTF8(pointer);
            foreach (var frame in ownedFrames) frame.Dispose();
        }
    }
}
