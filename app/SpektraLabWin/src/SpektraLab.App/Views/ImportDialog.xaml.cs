using System.Windows;
using Microsoft.Win32;
using SpektraLab.App.Interop;
using SpektraLab.App.ViewModels;
using SpektraLab.Core.Catalog;
using SpektraLab.Core.Storage;

namespace SpektraLab.App.Views;

public partial class ImportDialog : Window
{
    private readonly MainViewModel _vm;
    public IReadOnlyList<LibraryFrameRecord> ImportedFrames { get; private set; } = [];

    public ImportDialog(MainViewModel vm)
    {
        InitializeComponent();
        DwmHelper.ApplyDarkTitleBar(this);
        _vm = vm;

        CmbDefaultFilm.ItemsSource = vm.StockCatalog.Films;
        CmbDefaultFilm.SelectedItem = vm.StockCatalog.Films.FirstOrDefault(s => s.Id == vm.Settings.ResolveNewFrameFilm());
        CmbDefaultPaper.ItemsSource = vm.StockCatalog.Papers;
        CmbDefaultPaper.SelectedItem = vm.StockCatalog.Papers.FirstOrDefault(s => s.Id == vm.Settings.ResolveNewFramePaper());
    }

    private string SelectedFilmId => (CmbDefaultFilm.SelectedItem as StockInfo)?.Id ?? _vm.Settings.ResolveNewFrameFilm();
    private string SelectedPaperId => (CmbDefaultPaper.SelectedItem as StockInfo)?.Id ?? _vm.Settings.ResolveNewFramePaper();

    private async void OnPickFilesClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Import Photographs",
            Filter = "Images & RAW|*.dng;*.cr2;*.cr3;*.nef;*.arw;*.raf;*.orf;*.rw2;*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.heic;*.bmp|All Files|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog(this) != true || dlg.FileNames.Length == 0) return;

        bool copyIn = ChkCopyIn.IsChecked == true;
        string film = SelectedFilmId, paper = SelectedPaperId;
        await RunBusyAsync(() =>
        {
            ImportedFrames = _vm.FolderSync.ImportFiles(dlg.FileNames, copyIntoLibrary: copyIn, defaultFilm: film, defaultPaper: paper);
            return $"Imported {ImportedFrames.Count} photograph(s).";
        });
    }

    private async void OnLinkFolderClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Link Photograph Folder" };
        if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return;

        bool copyIn = ChkCopyIn.IsChecked == true;
        await RunBusyAsync(() =>
        {
            var (_, added, missing) = _vm.FolderSync.LinkAndSyncFolder(dlg.FolderName, copyIn);
            return $"Linked '{System.IO.Path.GetFileName(dlg.FolderName)}': {added} added, {missing} missing.";
        });
    }

    private async void OnLinkCaptureOneClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select Capture One Catalog or Session Database (Read-Only)",
            Filter = "Capture One (*.cocatalogdb;*.cosessiondb)|*.cocatalogdb;*.cosessiondb|All Files|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        string dirOrDb = dlg.FileName.EndsWith(".cosessiondb", StringComparison.OrdinalIgnoreCase)
            ? (System.IO.Path.GetDirectoryName(dlg.FileName) ?? dlg.FileName)
            : dlg.FileName;
        await RunBusyAsync(() =>
        {
            var (_, added, missing) = _vm.FolderSync.LinkAndSyncFolder(dirOrDb, copyOriginals: false);
            return $"Linked Capture One source (read-only): {added} photograph(s) indexed, {missing} missing.";
        });
    }

    private async Task RunBusyAsync(Func<string> work)
    {
        PrgImport.Visibility = Visibility.Visible;
        try
        {
            string msg = await Task.Run(work);
            TxtSummary.Text = msg;
            _vm.RefreshLibrary();
        }
        catch (Exception ex)
        {
            TxtSummary.Text = ex.Message;
        }
        finally
        {
            PrgImport.Visibility = Visibility.Collapsed;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        DialogResult = ImportedFrames.Count > 0;
        Close();
    }
}
