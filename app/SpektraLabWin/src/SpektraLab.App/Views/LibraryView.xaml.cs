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
using SpektraLab.Core.Catalog;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;
using SpektraLab.Core.Storage;

namespace SpektraLab.App.Views;

public sealed class LibraryTileItem : INotifyPropertyChanged
{
    private BitmapSource? _thumb;
    public LibraryFrameRecord Record { get; }
    public string FileName => Record.FileName;
    public string FilmLabel { get; }
    public string StateBadge => ThumbnailError != null ? Localizer.L("Preview failed") :
        Record.OriginalState != OriginalStateKind.Available ? Localizer.L("Missing") :
        Thumbnail == null ? Localizer.L("Loading") :
        (Record.IsFavourite ? "★ " : "") + (Record.Rating > 0 ? $"{Record.Rating}★" : $"{Record.Width}×{Record.Height}");

    public string? ThumbnailError { get; private set; }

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
    private const int PageSize = 120;
    private int _page;
    private int _thumbnailGeneration;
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
        CmbFilmFilter.ItemsSource = vm.StockCatalog.Films;
        CmbFilmFilter.SelectedIndex = 0;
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
        BtnPasteLib.ToolTip = Localizer.L(_vm.HasClipboard ? "Paste settings onto selected photographs" : "Copy settings first");

        LstFolders.ItemsSource = _vm.Catalog.ListLinkedFolders();
        LstAlbums.ItemsSource = _vm.Catalog.ListAlbums();

        var filter = new LibraryQueryFilter(
            SmartFilter: _smartFilter,
            LinkedFolderId: _selectedFolderId,
            AlbumId: _selectedAlbumId,
            SearchText: TxtSearch.Text,
            OldestFirst: BtnOldestFirst.IsChecked == true,
            FilmStockFilter: (CmbFilmFilter.SelectedItem as StockInfo)?.Id);

        var rows = _vm.Catalog.QueryFrames(filter);
        int pages = Math.Max(1, (rows.Count + PageSize - 1) / PageSize);
        _page = Math.Clamp(_page, 0, pages - 1);
        PageBar.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        BtnPreviousPage.IsEnabled = _page > 0;
        BtnNextPage.IsEnabled = _page + 1 < pages;
        PageCount.Text = $"{_page + 1} / {pages}";
        int generation = Interlocked.Increment(ref _thumbnailGeneration);
        var selectedIds = GridFrames.SelectedItems.Cast<LibraryTileItem>().Select(tile => tile.Record.Id).ToHashSet();
        _tiles.Clear();
        foreach (var r in rows.Skip(_page * PageSize).Take(PageSize))
        {
            var edit = CatalogStore.DeserializeEdit(r.EditJson);
            string filmName = _vm.StockCatalog.Stock(edit.Params.FilmStock)?.ShortName ?? edit.Params.FilmStock;
            var cached = _vm.Thumbnails.TryGetCached(r.Id);
            var tile = new LibraryTileItem(r, filmName, cached);
            _tiles.Add(tile);
            if (selectedIds.Contains(r.Id)) GridFrames.SelectedItems.Add(tile);
            if (cached == null && r.OriginalState == OriginalStateKind.Available && System.IO.File.Exists(r.SourcePath))
                _ = LoadThumbnailAsync(tile, generation);
        }

        EmptyLibState.Visibility = _tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task LoadThumbnailAsync(LibraryTileItem tile, int generation)
    {
        if (_vm == null || generation != _thumbnailGeneration) return;
        var res = await _vm.Thumbnails.GetOrLoadAsync(tile.Record, 320);
        if (generation != _thumbnailGeneration) return;
        if (res.Image != null)
            tile.Thumbnail = res.Image;
        else if (res.Error != null)
            tile.SetThumbnailError(res.Error);
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LstSmartFilters.SelectedItem is SmartFilterKind k)
        {
            _smartFilter = k;
            _page = 0;
            CmbFilmFilter.Visibility = k == SmartFilterKind.ByFilmStock ? Visibility.Visible : Visibility.Collapsed;
            _selectedFolderId = null;
            _selectedAlbumId = null;
            TxtLibraryStatus.Visibility = Visibility.Collapsed;
            RefreshView();
        }
    }

    private void OnFolderSelected(object sender, SelectionChangedEventArgs e)
    {
        if (LstFolders.SelectedItem is LinkedFolderRecord f)
        {
            _page = 0;
            _selectedFolderId = f.Id;
            _selectedAlbumId = null;
            TxtLibraryStatus.Visibility = Visibility.Collapsed;
            RefreshView();
        }
    }

    private void OnAlbumSelected(object sender, SelectionChangedEventArgs e)
    {
        if (LstAlbums.SelectedItem is AlbumRecord a)
        {
            _page = 0;
            _selectedAlbumId = a.Id;
            _selectedFolderId = null;
            TxtLibraryStatus.Visibility = Visibility.Collapsed;
            RefreshView();
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) { _page = 0; RefreshView(); }
    private void OnFilmFilterChanged(object sender, SelectionChangedEventArgs e) { _page = 0; RefreshView(); }
    private void OnPreviousPage(object sender, RoutedEventArgs e) { _page--; RefreshView(); }
    private void OnNextPage(object sender, RoutedEventArgs e) { _page++; RefreshView(); }
    private void OnSortChanged(object sender, RoutedEventArgs e) => RefreshView();

    private void OnNewAlbumClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        string name = string.IsNullOrWhiteSpace(TxtNewAlbumName.Text)
            ? Localizer.L("Roll %@", DateTime.Now.ToString("HHmm"))
            : TxtNewAlbumName.Text.Trim();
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
        TxtLibraryStatus.Visibility = Visibility.Collapsed;
        foreach (var f in _vm.Catalog.ListLinkedFolders())
            _vm.FolderSync.SyncFolder(f.Id);
        _vm.RefreshLibrary();
    }

    private void OnLocateMissingClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        var dlg = new OpenFolderDialog { Title = Localizer.L("Locate Missing Originals Folder") };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return;
        int n = _vm.FolderSync.LocateMissingOriginals(dlg.FolderName);
        _vm.RefreshLibrary();
        TxtLibraryStatus.Text = Localizer.L("Reconnected %d missing original(s).", n);
        TxtLibraryStatus.Visibility = Visibility.Visible;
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
        _vm.CopySettingsFrom(t.Record);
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
