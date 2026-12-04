using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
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

public sealed class LibraryTileItem : INotifyPropertyChanged
{
    private BitmapSource? _thumb;
    public LibraryFrameRecord Record { get; }
    public string FileName => Record.FileName;
    public string FilmLabel { get; }
    public string StateBadge => Record.OriginalState == OriginalStateKind.Missing
        ? "Missing"
        : (Record.IsFavourite ? "★ " : "") + (Record.Rating > 0 ? $"{Record.Rating}★" : $"{Record.Width}×{Record.Height}");

    public BitmapSource? Thumbnail
    {
        get => _thumb;
        set { _thumb = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public LibraryTileItem(LibraryFrameRecord rec, string filmLabel, BitmapSource? cached)
    {
        Record = rec;
        FilmLabel = filmLabel;
        _thumb = cached;
    }
}

public partial class LibraryView : UserControl
{
    private MainViewModel? _vm;
    private readonly ConcurrentDictionary<Guid, BitmapSource> _thumbCache = new();
    private readonly ObservableCollection<LibraryTileItem> _tiles = [];
    private SmartFilterKind _smartFilter = SmartFilterKind.All;
    private Guid? _selectedFolderId;
    private Guid? _selectedAlbumId;

    public LibraryView()
    {
        InitializeComponent();
        LstSmartFilters.ItemsSource = Enum.GetValues<SmartFilterKind>();
        LstSmartFilters.SelectedIndex = 0;
        GridFrames.ItemsSource = _tiles;
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.Frames) or nameof(MainViewModel.HasClipboard) or nameof(MainViewModel.Workspace))
                RefreshView();
        };
        RefreshView();
    }

    public void RefreshView()
    {
        if (_vm == null) return;
        BtnPasteLib.IsEnabled = _vm.HasClipboard && _vm.CanMutateFrame;
        BtnPasteLib.ToolTip = _vm.HasClipboard ? "Paste settings onto selected photographs" : "Copy settings first";

        LstFolders.ItemsSource = _vm.Catalog.ListLinkedFolders();
        LstAlbums.ItemsSource = _vm.Catalog.ListAlbums();

        var filter = new LibraryQueryFilter(
            SmartFilter: _smartFilter,
            LinkedFolderId: _selectedFolderId,
            AlbumId: _selectedAlbumId,
            SearchText: TxtSearch.Text,
            OldestFirst: BtnOldestFirst.IsChecked == true);

        var rows = _vm.Catalog.QueryFrames(filter);
        _tiles.Clear();
        foreach (var r in rows)
        {
            var edit = CatalogStore.DeserializeEdit(r.EditJson);
            string filmName = _vm.StockCatalog.Stock(edit.Params.FilmStock)?.ShortName ?? edit.Params.FilmStock;
            _thumbCache.TryGetValue(r.Id, out var cached);
            var tile = new LibraryTileItem(r, filmName, cached);
            _tiles.Add(tile);
            if (cached == null && r.OriginalState == OriginalStateKind.Available && System.IO.File.Exists(r.SourcePath))
                LoadThumbnailAsync(tile);
        }

        EmptyLibState.Visibility = _tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoadThumbnailAsync(LibraryTileItem tile)
    {
        var rec = tile.Record;
        _ = Task.Run(() =>
        {
            try
            {
                var res = EngineActor.LoadThumbnail(rec.SourcePath, 320);
                int stride = checked((int)res.Width * 4);
                var wb = BitmapSource.Create((int)res.Width, (int)res.Height, 96, 96, PixelFormats.Bgra32, null, ConvertRgbaToBgra(res.Rgba8), stride);
                wb.Freeze();
                _thumbCache[rec.Id] = wb;
                Dispatcher.BeginInvoke(() => tile.Thumbnail = wb);
            }
            catch { }
        });
    }

    private static byte[] ConvertRgbaToBgra(byte[] rgba)
    {
        var bgra = new byte[rgba.Length];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            bgra[i + 0] = rgba[i + 2];
            bgra[i + 1] = rgba[i + 1];
            bgra[i + 2] = rgba[i + 0];
            bgra[i + 3] = rgba[i + 3];
        }
        return bgra;
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LstSmartFilters.SelectedItem is SmartFilterKind k)
        {
            _smartFilter = k;
            _selectedFolderId = null;
            _selectedAlbumId = null;
            RefreshView();
        }
    }

    private void OnFolderSelected(object sender, SelectionChangedEventArgs e)
    {
        if (LstFolders.SelectedItem is LinkedFolderRecord f)
        {
            _selectedFolderId = f.Id;
            _selectedAlbumId = null;
            RefreshView();
        }
    }

    private void OnAlbumSelected(object sender, SelectionChangedEventArgs e)
    {
        if (LstAlbums.SelectedItem is AlbumRecord a)
        {
            _selectedAlbumId = a.Id;
            _selectedFolderId = null;
            RefreshView();
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => RefreshView();
    private void OnSortChanged(object sender, RoutedEventArgs e) => RefreshView();

    private void OnNewAlbumClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        string name = string.IsNullOrWhiteSpace(TxtNewAlbumName.Text) ? $"Roll {DateTime.Now:HHmm}" : TxtNewAlbumName.Text.Trim();
        _vm.Catalog.CreateAlbum(name);
        TxtNewAlbumName.Clear();
        RefreshView();
    }

    private void OnAddSelectedToAlbumClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null || LstAlbums.SelectedItem is not AlbumRecord a) return;
        foreach (LibraryTileItem t in GridFrames.SelectedItems)
            _vm.Catalog.AddFrameToAlbum(a.Id, t.Record.Id);
        RefreshView();
    }

    private void OnSyncFoldersClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        foreach (var f in _vm.Catalog.ListLinkedFolders())
            _vm.FolderSync.SyncFolder(f.Id);
        _vm.RefreshLibrary();
    }

    private void OnLocateMissingClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        var dlg = new OpenFolderDialog { Title = "Locate Missing Originals Folder" };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return;
        int n = _vm.FolderSync.LocateMissingOriginals(dlg.FolderName);
        _vm.RefreshLibrary();
        MessageBox.Show($"Reconnected {n} missing original(s).", "Locate Missing");
    }

    private void OnReadAgainClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        foreach (LibraryTileItem t in GridFrames.SelectedItems)
            _vm.FolderSync.ReadMetadataAgain(t.Record.Id);
        _vm.RefreshLibrary();
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null || GridFrames.SelectedItem is not LibraryTileItem t) return;
        var edit = CatalogStore.DeserializeEdit(t.Record.EditJson);
        _vm.CommitEdit(_ => _, recordHistory: false); // keep history clear
        _vm.CopySettings();
        if (_vm.SelectedFrame?.Id != t.Record.Id)
            _ = _vm.OpenFrameAsync(t.Record);
    }

    private void OnPasteClick(object sender, RoutedEventArgs e) => _vm?.PasteSettingsToSelection();

    private void OnImportClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        var dlg = new ImportDialog(_vm) { Owner = Window.GetWindow(this) };
        dlg.ShowDialog();
    }

    private void OnFrameSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_vm == null) return;
        _vm.SelectedFrames.Clear();
        foreach (LibraryTileItem t in GridFrames.SelectedItems)
            _vm.SelectedFrames.Add(t.Record);
    }

    private async void OnFrameDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm == null || !_vm.CanMutateFrame) return;
        if (GridFrames.SelectedItem is LibraryTileItem t)
            await _vm.OpenFrameAsync(t.Record, AppWorkspace.Develop);
    }
}
