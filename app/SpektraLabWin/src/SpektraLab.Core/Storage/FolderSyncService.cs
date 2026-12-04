using SpektraLab.Core.Catalog;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Model;

namespace SpektraLab.Core.Storage;

/// <summary>
/// Imports files, synchronizes linked folders and Capture One catalogs/sessions,
/// relocates missing originals, and never writes sidecars beside user originals (Trap 35).
/// </summary>
public sealed class FolderSyncService
{
    public static readonly IReadOnlySet<string> SupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".heic", ".heif",
        ".dng", ".cr2", ".cr3", ".nef", ".arw", ".raf", ".orf", ".rw2", ".pef", ".3fr", ".iiq", ".srw",
        ".webp", ".bmp"
    };

    private readonly CatalogStore _catalog;
    private readonly AppSettingsStore _settings;
    private readonly Random _rng = new();

    public FolderSyncService(CatalogStore catalog, AppSettingsStore settings)
    {
        _catalog = catalog;
        _settings = settings;
    }

    public static bool IsSupportedImage(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path));

    public IReadOnlyList<LibraryFrameRecord> ImportFiles(
        IEnumerable<string> paths,
        bool copyIntoLibrary = false,
        Guid? linkedFolderId = null,
        FrameOriginKind origin = FrameOriginKind.LinkedFolder,
        string? defaultFilm = null,
        string? defaultPaper = null)
    {
        var imported = new List<LibraryFrameRecord>();
        string film = defaultFilm ?? _settings.ResolveNewFrameFilm();
        string paper = defaultPaper ?? _settings.ResolveNewFramePaper();

        foreach (string rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath) || !IsSupportedImage(rawPath))
                continue;

            string sourcePath = Path.GetFullPath(rawPath);
            var existing = _catalog.FindFrameByPath(sourcePath);
            if (existing != null)
            {
                imported.Add(existing);
                continue;
            }

            SpkProbeInfo probe;
            try
            {
                probe = EngineActor.ProbeFile(sourcePath);
            }
            catch (EngineException)
            {
                continue;
            }

            string effectivePath = sourcePath;
            if (copyIntoLibrary)
            {
                _catalog.Paths.EnsureCreated();
                effectivePath = Path.Combine(_catalog.Paths.OriginalsCopyDirectory,
                    $"{Guid.NewGuid():N}_{Path.GetFileName(sourcePath)}");
                File.Copy(sourcePath, effectivePath, overwrite: false);
            }

            var edit = FrameEdit.CreateBorn(
                film,
                paper,
                new PixelSize((int)probe.Width, (int)probe.Height),
                probe.IsRaw != 0,
                frameSeed: _rng.Next(1, 999_999));

            var rec = new LibraryFrameRecord
            {
                Id = Guid.NewGuid(),
                Kind = FrameKind.Single,
                Origin = copyIntoLibrary ? FrameOriginKind.CopiedIn : origin,
                LinkedFolderId = linkedFolderId,
                SourcePath = effectivePath,
                ImportSourcePath = copyIntoLibrary ? sourcePath : null,
                FileName = Path.GetFileName(sourcePath),
                OriginalState = OriginalStateKind.Available,
                DevelopState = DevelopStateKind.Developed,
                Width = (int)probe.Width,
                Height = (int)probe.Height,
                Orientation = probe.Orientation,
                IsRaw = probe.IsRaw != 0,
                FileKind = probe.GetKind(),
                CameraMake = probe.GetMake(),
                CameraModel = probe.GetModel(),
                LensModel = probe.GetLens(),
                Iso = probe.Iso,
                ShutterSeconds = probe.ShutterS,
                Aperture = probe.Aperture,
                FocalMm = probe.FocalMm,
                DatetimeOriginal = probe.GetDatetimeOriginal(),
                ImportedAt = DateTimeOffset.UtcNow,
                CapturedAt = TryParseExifDate(probe.GetDatetimeOriginal()),
                EditJson = CatalogStore.SerializeEdit(edit)
            };

            try
            {
                _catalog.UpsertFrame(rec);
                imported.Add(rec);
            }
            catch
            {
                if (copyIntoLibrary) File.Delete(effectivePath);
                throw;
            }
        }

        return imported;
    }

    public (LinkedFolderRecord Folder, int AddedCount, int MissingCount) LinkAndSyncFolder(
        string path, bool copyOriginals = false, string? defaultFilm = null, string? defaultPaper = null)
    {
        var c1Kind = CaptureOneReader.DetectKind(path);
        var folder = new LinkedFolderRecord
        {
            Id = Guid.NewGuid(),
            RootPath = Path.GetFullPath(path),
            DisplayName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            IsCaptureOne = c1Kind != null,
            KeepsLocalCopy = copyOriginals,
            AddedAt = DateTimeOffset.UtcNow
        };
        _catalog.UpsertLinkedFolder(folder);
        var (added, missing) = SyncFolder(folder.Id, defaultFilm, defaultPaper);
        return (folder with { LastSyncedAt = DateTimeOffset.UtcNow }, added, missing);
    }

    public (int AddedCount, int MissingCount) SyncFolder(Guid folderId, string? defaultFilm = null, string? defaultPaper = null)
    {
        var folder = _catalog.ListLinkedFolders().FirstOrDefault(f => f.Id == folderId);
        if (folder == null) return (0, 0);

        List<string> discovered;
        FrameOriginKind origin;
        if (folder.IsCaptureOne && CaptureOneReader.DetectKind(folder.RootPath) == CaptureOneSourceKind.Catalog)
        {
            discovered = CaptureOneReader.ReadCatalogPictures(folder.RootPath).Select(p => p.FilePath).ToList();
            origin = FrameOriginKind.CaptureOneCatalog;
        }
        else
        {
            discovered = EnumerateImagesRecursive(folder.RootPath, skipCaptureOneDirs: true).ToList();
            origin = FrameOriginKind.LinkedFolder;
        }

        var existingInFolder = _catalog.QueryFrames(new LibraryQueryFilter(LinkedFolderId: folderId));
        var uniqueByName = discovered.GroupBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var missingCount = 0;
        var existingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in existingInFolder)
        {
            string? importSource = f.ImportSourcePath;
            // Old catalogs recorded the GUID-prefixed local filename for a copied original.
            if (importSource == null && f.Origin == FrameOriginKind.CopiedIn &&
                f.FileName.Length > 33 && f.FileName[32] == '_' &&
                Guid.TryParseExact(f.FileName[..32], "N", out _) &&
                uniqueByName.TryGetValue(f.FileName[33..], out var legacySource))
                importSource = legacySource;

            existingPaths.Add(importSource ?? f.SourcePath);
            bool exists = File.Exists(f.SourcePath);
            var desiredState = exists ? OriginalStateKind.Available : OriginalStateKind.Missing;
            if (!exists) missingCount++;
            if (f.OriginalState != desiredState || importSource != f.ImportSourcePath)
                _catalog.UpsertFrame(f with { OriginalState = desiredState, ImportSourcePath = importSource });
        }

        var newFiles = discovered.Where(p => !existingPaths.Contains(p)).ToList();
        var added = ImportFiles(newFiles, folder.KeepsLocalCopy, folder.Id, origin, defaultFilm, defaultPaper);
        _catalog.UpsertLinkedFolder(folder with { LastSyncedAt = DateTimeOffset.UtcNow });
        return (added.Count, missingCount);
    }

    public int LocateMissingOriginals(string searchRoot)
    {
        if (!Directory.Exists(searchRoot)) return 0;
        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string p in EnumerateImagesRecursive(searchRoot, skipCaptureOneDirs: true))
            index.TryAdd(Path.GetFileName(p), p);

        int relinked = 0;
        var missing = _catalog.QueryFrames(new LibraryQueryFilter(SmartFilterKind.Missing));
        foreach (var frame in missing)
        {
            if (index.TryGetValue(frame.FileName, out string? found) && File.Exists(found))
            {
                _catalog.UpsertFrame(frame with
                {
                    SourcePath = Path.GetFullPath(found),
                    OriginalState = OriginalStateKind.Available
                });
                relinked++;
            }
        }
        return relinked;
    }

    public LibraryFrameRecord? ReadMetadataAgain(Guid frameId)
    {
        var rec = _catalog.GetFrame(frameId);
        if (rec == null || !File.Exists(rec.SourcePath)) return rec;
        var probe = EngineActor.ProbeFile(rec.SourcePath);
        var updated = rec with
        {
            OriginalState = OriginalStateKind.Available,
            Width = (int)probe.Width,
            Height = (int)probe.Height,
            Orientation = probe.Orientation,
            IsRaw = probe.IsRaw != 0,
            FileKind = probe.GetKind(),
            CameraMake = probe.GetMake(),
            CameraModel = probe.GetModel(),
            LensModel = probe.GetLens(),
            Iso = probe.Iso,
            ShutterSeconds = probe.ShutterS,
            Aperture = probe.Aperture,
            FocalMm = probe.FocalMm,
            DatetimeOriginal = probe.GetDatetimeOriginal(),
            CapturedAt = TryParseExifDate(probe.GetDatetimeOriginal())
        };
        _catalog.UpsertFrame(updated);
        return updated;
    }

    private static IEnumerable<string> EnumerateImagesRecursive(string root, bool skipCaptureOneDirs)
    {
        if (!Directory.Exists(root)) yield break;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            IEnumerable<string> files = [];
            try { files = Directory.EnumerateFiles(dir); } catch { }
            foreach (string f in files)
            {
                if (IsSupportedImage(f)) yield return Path.GetFullPath(f);
            }

            IEnumerable<string> subdirs = [];
            try { subdirs = Directory.EnumerateDirectories(dir); } catch { }
            foreach (string sub in subdirs)
            {
                string name = Path.GetFileName(sub);
                if (skipCaptureOneDirs && CaptureOneReader.SessionSkipDirectories.Contains(name))
                    continue;
                pending.Push(sub);
            }
        }
    }

    private static DateTimeOffset? TryParseExifDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        string normalized = s.Length >= 10 ? s[..10].Replace(':', '-') + s[10..] : s;
        return DateTimeOffset.TryParse(normalized, out var dt) ? dt : null;
    }
}
