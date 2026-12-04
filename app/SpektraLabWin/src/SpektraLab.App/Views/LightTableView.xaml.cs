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
using SpektraLab.Core.Model;
using SpektraLab.Core.Storage;

namespace SpektraLab.App.Views;

public sealed class LightTileItem : INotifyPropertyChanged
{
    private double _tileWidth = 240;
    private BitmapSource? _thumb;
    public LibraryFrameRecord Record { get; }
    public string Caption { get; }

    public BitmapSource? Thumbnail
    {
        get => _thumb;
        set { _thumb = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail))); }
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

    public LightTileItem(LibraryFrameRecord rec, string caption)
    {
        Record = rec;
        Caption = caption;
    }
}

public partial class LightTableView : UserControl
{
    private MainViewModel? _vm;
    private readonly ObservableCollection<LightTileItem> _items = [];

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
        _items.Clear();
        foreach (var f in _vm.Frames)
        {
            var edit = CatalogStore.DeserializeEdit(f.EditJson);
            string stock = _vm.StockCatalog.Stock(edit.Params.FilmStock)?.ShortName ?? edit.Params.FilmStock;
            var item = new LightTileItem(f, $"{f.FileName} · {stock}") { TileWidth = SldTileSize.Value };
            _items.Add(item);
            if (f.OriginalState == OriginalStateKind.Available && System.IO.File.Exists(f.SourcePath))
                LoadThumb(item);
        }
        TxtLightEmpty.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoadThumb(LightTileItem item)
    {
        _ = Task.Run(() =>
        {
            try
            {
                var res = EngineActor.LoadThumbnail(item.Record.SourcePath, 420);
                var bgra = new byte[res.Rgba8.Length];
                for (int i = 0; i < bgra.Length; i += 4)
                {
                    bgra[i + 0] = res.Rgba8[i + 2];
                    bgra[i + 1] = res.Rgba8[i + 1];
                    bgra[i + 2] = res.Rgba8[i + 0];
                    bgra[i + 3] = res.Rgba8[i + 3];
                }
                var bmp = BitmapSource.Create((int)res.Width, (int)res.Height, 96, 96, PixelFormats.Bgra32, null, bgra, checked((int)res.Width * 4));
                bmp.Freeze();
                Dispatcher.BeginInvoke(() => item.Thumbnail = bmp);
            }
            catch { }
        });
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

    private async void OnExportSheetClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null || _items.Count == 0) return;
        var selected = LightBoxList.SelectedItems.Cast<LightTileItem>().Select(t => t.Record).ToList();
        if (selected.Count == 0) selected = _vm.Frames.Take(12).ToList();

        var dlg = new SaveFileDialog { FileName = "ContactSheet.jpg", Filter = "JPEG (*.jpg)|*.jpg|PNG (*.png)|*.png|TIFF 16-bit (*.tif)|*.tif" };
        if (dlg.ShowDialog() != true) return;

        int cols = CmbCols.SelectedItem is int c ? c : 4;
        int rows = Math.Max(1, (int)Math.Ceiling(selected.Count / (double)cols));
        string hdr = TxtHeader.Text ?? "";
        bool marks = ChkCropMarks.IsChecked == true;
        string fmt = System.IO.Path.GetExtension(dlg.FileName).ToLowerInvariant() switch
        {
            ".png" => "png8",
            ".tif" or ".tiff" => "tiff16",
            _ => "jpeg"
        };

        await using var batch = _vm.Scheduler.BeginBatchExport();
        await Task.Run(() =>
        {
            var ownedFrames = new List<SpkRgba16FrameHandle>(selected.Count);
            var allocStrings = new List<nint>();
            try
            {
                var items = new SpkSheetItem[selected.Count];
                for (int i = 0; i < selected.Count; i++)
                {
                    var f = selected[i];
                    var ed = CatalogStore.DeserializeEdit(f.EditJson);
                    using var dec = EngineActor.DecodeFrame(f.SourcePath);
                    var initMap = EngineWire.BuildMap(ed, _vm.BuildWireContext());
                    var (ses, _) = _vm.Engine.OpenSession(dec.Frame, EngineWire.SerializeMap(initMap));
                    using (ses)
                    {
                        var ren = _vm.Engine.RenderSession(ses, "preview", false);
                        ownedFrames.Add(ren.Frame);
                        nint capPtr = Marshal.StringToCoTaskMemUTF8(f.FileName);
                        allocStrings.Add(capPtr);
                        items[i] = new SpkSheetItem
                        {
                            Frame = ren.Frame.DangerousGetHandle(),
                            Layer2 = ed.Adjustments.ToNative(),
                            CropX = (float)ed.PrintCrop.Crop.X,
                            CropY = (float)ed.PrintCrop.Crop.Y,
                            CropW = (float)ed.PrintCrop.Crop.W,
                            CropH = (float)ed.PrintCrop.Crop.H,
                            RotateSteps = ed.PrintCrop.NormalizedTurns,
                            FlipH = ed.PrintCrop.FlipH ? 1 : 0,
                            FlipV = ed.PrintCrop.FlipV ? 1 : 0,
                            CaptionUtf8 = capPtr
                        };
                    }
                }

                nint pOut = Marshal.StringToCoTaskMemUTF8(dlg.FileName);
                nint pFmt = Marshal.StringToCoTaskMemUTF8(fmt);
                nint pSpc = Marshal.StringToCoTaskMemUTF8("srgb");
                nint pHdr = Marshal.StringToCoTaskMemUTF8(hdr);
                allocStrings.AddRange([pOut, pFmt, pSpc, pHdr]);

                var opts = new SpkSheetOptions
                {
                    OutputPathUtf8 = pOut,
                    Format = pFmt,
                    TargetSpace = pSpc,
                    PageW = 2480,
                    PageH = 3508,
                    Cols = (uint)cols,
                    Rows = (uint)rows,
                    MarginPx = 100,
                    GapPx = 40,
                    Dpi = 300,
                    JpegQuality = 92,
                    CropMarks = marks ? 1 : 0,
                    Overwrite = 1,
                    HeaderUtf8 = pHdr
                };
                unsafe
                {
                    opts.BgRgb[0] = 24; opts.BgRgb[1] = 24; opts.BgRgb[2] = 26;
                    opts.TextRgb[0] = 228; opts.TextRgb[1] = 226; opts.TextRgb[2] = 221;
                }
                _vm.Engine.ExportSheet(items, opts);
            }
            finally
            {
                foreach (var p in allocStrings) Marshal.ZeroFreeCoTaskMemUTF8(p);
                foreach (var h in ownedFrames) h.Dispose();
            }
        });
        MessageBox.Show($"Exported Contact Sheet to {dlg.FileName}", "Light Table");
    }
}
