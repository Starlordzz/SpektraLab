using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Imaging;
using SpektraLab.Core.Catalog;
using SpektraLab.Core.Storage;

namespace SpektraLab.App.ViewModels;

public sealed class FilmstripTileItem : INotifyPropertyChanged
{
    private BitmapSource? _thumbnail;
    private bool _isSelected;
    private string? _thumbnailError;
    private string _filmLabel;

    public LibraryFrameRecord Record { get; private set; }
    public string FileName => Record.FileName;

    public string FilmLabel
    {
        get => _filmLabel;
        private set
        {
            if (_filmLabel == value) return;
            _filmLabel = value;
            Notify(nameof(FilmLabel));
            Notify(nameof(TooltipText));
        }
    }

    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (ReferenceEquals(_thumbnail, value)) return;
            _thumbnail = value;
            Notify(nameof(Thumbnail));
            Notify(nameof(PlaceholderText));
            Notify(nameof(PlaceholderVisibility));
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            Notify(nameof(IsSelected));
        }
    }

    public string? ThumbnailError
    {
        get => _thumbnailError;
        private set
        {
            if (_thumbnailError == value) return;
            _thumbnailError = value;
            Notify(nameof(ThumbnailError));
            Notify(nameof(PlaceholderText));
            Notify(nameof(TooltipText));
        }
    }

    public string PlaceholderText =>
        ThumbnailError != null || Record.OriginalState != OriginalStateKind.Available ? "!" : "…";

    public Visibility PlaceholderVisibility => Thumbnail == null ? Visibility.Visible : Visibility.Collapsed;

    public string TooltipText
    {
        get
        {
            string header = string.IsNullOrEmpty(FilmLabel)
                ? Record.FileName
                : $"{Record.FileName} · {FilmLabel}";
            string dims = Record.Width > 0 && Record.Height > 0 ? $"{Record.Width}×{Record.Height}" : "";
            string baseText = string.IsNullOrEmpty(dims) ? header : $"{header} ({dims})";
            return string.IsNullOrEmpty(ThumbnailError) ? baseText : $"{baseText}\n{ThumbnailError}";
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public FilmstripTileItem(LibraryFrameRecord rec, string filmLabel, BitmapSource? cached, bool isSelected)
    {
        Record = rec;
        _filmLabel = filmLabel;
        _thumbnail = cached;
        _isSelected = isSelected;
    }

    public void UpdateRecord(LibraryFrameRecord rec, string filmLabel)
    {
        Record = rec;
        FilmLabel = filmLabel;
        Notify(nameof(Record));
        Notify(nameof(FileName));
        Notify(nameof(PlaceholderText));
        Notify(nameof(TooltipText));
    }

    public void SetThumbnailError(string error) => ThumbnailError = error;

    private void Notify(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
