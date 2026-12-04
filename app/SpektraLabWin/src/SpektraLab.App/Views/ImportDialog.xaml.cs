using System.Windows;
using Microsoft.Win32;
using SpektraLab.App.Interop;
using SpektraLab.App.ViewModels;
using SpektraLab.Core.Catalog;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Storage;

namespace SpektraLab.App.Views;

public partial class ImportDialog : Window
{
    private readonly MainViewModel _vm;
    private bool _importing;
    public IReadOnlyList<LibraryFrameRecord> ImportedFrames { get; private set; } = [];

    public ImportDialog(MainViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        DwmHelper.Track(this);

        CmbDefaultFilm.ItemsSource = vm.StockCatalog.Films;
        CmbDefaultFilm.SelectedItem = vm.StockCatalog.Films.FirstOrDefault(s => s.Id == vm.Settings.ResolveNewFrameFilm());
        CmbDefaultPaper.ItemsSource = vm.StockCatalog.Papers;
        CmbDefaultPaper.SelectedItem = vm.StockCatalog.Papers.FirstOrDefault(s => s.Id == vm.Settings.ResolveNewFramePaper());

        Closing += (_, args) =>
        {
            if (_importing) args.Cancel = true;
        };
    }

    private string SelectedFilmId => (CmbDefaultFilm.SelectedItem as StockInfo)?.Id ?? _vm.Settings.ResolveNewFrameFilm();
    private string SelectedPaperId => (CmbDefaultPaper.SelectedItem as StockInfo)?.Id ?? _vm.Settings.ResolveNewFramePaper();

    private async void OnPickFilesClick(object sender, RoutedEventArgs e)
    {
        if (_importing) return;
        var dlg = new OpenFileDialog
        {
            Title = Localizer.L("Import Photographs"),
            Filter = $"{Localizer.L("Images & RAW")}|*.dng;*.cr2;*.cr3;*.nef;*.arw;*.raf;*.orf;*.rw2;*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.heic;*.bmp|{Localizer.L("All Files")}|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog(this) != true || dlg.FileNames.Length == 0) return;

        bool copyIn = ChkCopyIn.IsChecked == true;
        string film = SelectedFilmId, paper = SelectedPaperId;
        await RunBusyAsync(() =>
        {
            ImportedFrames = _vm.FolderSync.ImportFiles(dlg.FileNames, copyIntoLibrary: copyIn, defaultFilm: film, defaultPaper: paper);
            return Localizer.L("Imported %d photograph(s).", ImportedFrames.Count);
        });
    }

    private async void OnLinkFolderClick(object sender, RoutedEventArgs e)
    {
        if (_importing) return;
        var dlg = new OpenFolderDialog { Title = Localizer.L("Link Photograph Folder") };
        if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return;

        bool copyIn = ChkCopyIn.IsChecked == true;
        string film = SelectedFilmId, paper = SelectedPaperId;
        await RunBusyAsync(() =>
        {
            var (_, added, missing) = _vm.FolderSync.LinkAndSyncFolder(dlg.FolderName, copyIn, film, paper);
            return Localizer.L("Linked '%1$@': %2$d added, %3$d missing.", System.IO.Path.GetFileName(dlg.FolderName), added, missing);
        });
    }

    private async void OnLinkCaptureOneClick(object sender, RoutedEventArgs e)
    {
        if (_importing) return;
        var dlg = new OpenFileDialog
        {
            Title = Localizer.L("Select Capture One Catalog or Session Database (Read-Only)"),
            Filter = $"Capture One (*.cocatalogdb;*.cosessiondb)|*.cocatalogdb;*.cosessiondb|{Localizer.L("All Files")}|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        string dirOrDb = dlg.FileName.EndsWith(".cosessiondb", StringComparison.OrdinalIgnoreCase)
            ? (System.IO.Path.GetDirectoryName(dlg.FileName) ?? dlg.FileName)
            : dlg.FileName;
        string film = SelectedFilmId, paper = SelectedPaperId;
        await RunBusyAsync(() =>
        {
            var (_, added, missing) = _vm.FolderSync.LinkAndSyncFolder(dirOrDb, copyOriginals: false, film, paper);
            return Localizer.L("Linked Capture One source (read-only): %1$d photograph(s) indexed, %2$d missing.", added, missing);
        });
    }

    private async Task RunBusyAsync(Func<string> work)
    {
        _importing = true;
        BtnPickFiles.IsEnabled = false;
        BtnLinkFolder.IsEnabled = false;
        BtnLinkCaptureOne.IsEnabled = false;
        BtnDone.IsEnabled = false;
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
            _importing = false;
            BtnPickFiles.IsEnabled = true;
            BtnLinkFolder.IsEnabled = true;
            BtnLinkCaptureOne.IsEnabled = true;
            BtnDone.IsEnabled = true;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_importing) return;
        DialogResult = ImportedFrames.Count > 0;
        Close();
    }
}
