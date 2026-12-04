using SpektraLab.Core.Model;

namespace SpektraLab.Core.Storage;

public enum FrameOriginKind
{
    LinkedFolder,
    CopiedIn,
    CaptureOneCatalog
}

public enum OriginalStateKind
{
    Available,
    Missing,
    Offline
}

public enum DevelopStateKind
{
    Developed,
    Queued,
    Developing,
    Failed
}

public enum FrameKind
{
    Single,
    HalfFramePair,
    DoubleExposure
}

public sealed record LinkedFolderRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string RootPath { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public bool IsCaptureOne { get; init; }
    public bool KeepsLocalCopy { get; init; }
    public DateTimeOffset AddedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastSyncedAt { get; init; }
}

public sealed record AlbumRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record LibraryFrameRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public FrameKind Kind { get; init; } = FrameKind.Single;
    public FrameOriginKind Origin { get; init; } = FrameOriginKind.LinkedFolder;
    public Guid? LinkedFolderId { get; init; }
    public string SourcePath { get; init; } = "";
    public string? ImportSourcePath { get; init; }
    public string FileName { get; init; } = "";
    public OriginalStateKind OriginalState { get; init; } = OriginalStateKind.Available;
    public DevelopStateKind DevelopState { get; init; } = DevelopStateKind.Developed;
    public string? DevelopError { get; init; }

    public int Width { get; init; }
    public int Height { get; init; }
    public int Orientation { get; init; } = 1;
    public bool IsRaw { get; init; }
    public string FileKind { get; init; } = "";
    public string CameraMake { get; init; } = "";
    public string CameraModel { get; init; } = "";
    public string LensModel { get; init; } = "";
    public double Iso { get; init; }
    public double ShutterSeconds { get; init; }
    public double Aperture { get; init; }
    public double FocalMm { get; init; }
    public string DatetimeOriginal { get; init; } = "";

    public bool IsFavourite { get; init; }
    public int Rating { get; init; } // 0..5
    public string ColorTag { get; init; } = "";
    public DateTimeOffset ImportedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CapturedAt { get; init; }

    public string? ThumbnailPath { get; init; }
    public string EditJson { get; init; } = "{}";
    public HalfFramePair? Pair { get; init; }
    public DoubleExposure? DoubleExposure { get; init; }

    public PixelSize Size => new(Width, Height);
}

public enum SmartFilterKind
{
    All,
    Favourites,
    Developing,
    Missing,
    RawOnly,
    FilmPairsAndDoubles,
    Rated3Plus,
    ByFilmStock
}

public sealed record LibraryQueryFilter(
    SmartFilterKind SmartFilter = SmartFilterKind.All,
    Guid? LinkedFolderId = null,
    Guid? AlbumId = null,
    string? FilmStockFilter = null,
    string? SearchText = null,
    bool OldestFirst = false);
