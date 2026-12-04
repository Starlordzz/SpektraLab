using Microsoft.Data.Sqlite;
using SpektraLab.Core.Model;
using SpektraLab.Core.Storage;
using Xunit;

namespace SpektraLab.Tests;

public sealed class CatalogStoreTests
{
    [Fact]
    public void CopiedFolderDoesNotImportTheSameOriginalAgain()
    {
        using var scope = new TempDirScope();
        string photos = Path.Combine(scope.Root, "照片");
        Directory.CreateDirectory(photos);
        string path = Path.Combine(photos, "original.bmp");
        SyntheticFrames.WriteBmpRgb24(path, 8, 8, 80, 90, 100);
        using var catalog = new CatalogStore(scope.Paths);
        var sync = new FolderSyncService(catalog, new AppSettingsStore(scope.Paths));

        var (folder, added, _) = sync.LinkAndSyncFolder(photos, copyOriginals: true);
        Assert.Equal(1, added);
        Assert.Equal(0, sync.SyncFolder(folder.Id).AddedCount);
        Assert.Single(catalog.QueryFrames());
        Assert.Single(Directory.GetFiles(scope.Paths.OriginalsCopyDirectory));
        Assert.Equal(new[] { path }, Directory.GetFiles(photos));
    }

    [Fact]
    public void CaptureOneSnapshotIncludesUncheckpointedRows()
    {
        using var scope = new TempDirScope();
        string path = Path.Combine(scope.Root, "目录 01.cocatalogdb");
        string photo = Path.Combine(scope.Root, "photo.bmp");
        SyntheticFrames.WriteBmpRgb24(photo, 8, 8, 80, 90, 100);
        using var writer = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false
        }.ToString());
        writer.Open();
        using var cmd = writer.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA wal_autocheckpoint=0;
            CREATE TABLE images (path TEXT, trashed INTEGER);
            INSERT INTO images VALUES ($photo, 0);
            """;
        cmd.Parameters.AddWithValue("$photo", photo);
        cmd.ExecuteNonQuery();

        string wal = path + "-wal";
        Assert.True(File.Exists(wal));
        static byte[] ReadShared(string file)
        {
            using var source = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var copy = new MemoryStream();
            source.CopyTo(copy);
            return copy.ToArray();
        }

        var before = ReadShared(wal);
        var entries = Directory.GetFiles(scope.Root).Order().ToArray();
        Assert.Equal(photo, Assert.Single(CaptureOneReader.ReadCatalogPictures(path)).FilePath);
        Assert.Equal(before, ReadShared(wal));
        Assert.Equal(entries, Directory.GetFiles(scope.Root).Order().ToArray());
    }

    [Fact]
    public void LinkedFolderSyncLocateMissingAndZeroSidecarsWritten()
    {
        using var scope = new TempDirScope();
        string photoDir = Path.Combine(scope.Root, "photos");
        string altDir = Path.Combine(scope.Root, "moved_photos");
        Directory.CreateDirectory(photoDir);
        Directory.CreateDirectory(altDir);

        string img1 = Path.Combine(photoDir, "roll01_01.bmp");
        string img2 = Path.Combine(photoDir, "roll01_02.bmp");
        SyntheticFrames.WriteBmpRgb24(img1, 48, 32, 180, 90, 60);
        SyntheticFrames.WriteBmpRgb24(img2, 48, 32, 60, 120, 200);

        using var store = new CatalogStore(scope.Paths);
        var settings = new AppSettingsStore(scope.Paths);
        var sync = new FolderSyncService(store, settings);

        var (folder, added, missing) = sync.LinkAndSyncFolder(photoDir);
        Assert.Equal(2, added);
        Assert.Equal(0, missing);

        // Verify Trap 35: ZERO sidecar files written inside source folder!
        Assert.Equal(2, Directory.GetFiles(photoDir).Length);

        var frames = store.QueryFrames();
        Assert.Equal(2, frames.Count);

        // Album + rating + favourite + edit persistence
        var album = store.CreateAlbum("Test Roll");
        store.AddFrameToAlbum(album.Id, frames[0].Id);
        store.UpdateFavouriteAndRating(frames[0].Id, isFav: true, rating: 4);
        var updatedEdit = CatalogStore.DeserializeEdit(frames[0].EditJson) with
        {
            Params = new FilmParams { FilmStock = "kodak_tri_x_400", PrintStock = "ilford_multigrade_iv_rc" }
        };
        store.UpdateEdit(frames[0].Id, updatedEdit);

        Assert.Single(store.QueryFrames(new LibraryQueryFilter(AlbumId: album.Id)));
        Assert.Single(store.QueryFrames(new LibraryQueryFilter(SmartFilterKind.Favourites)));
        Assert.Single(store.QueryFrames(new LibraryQueryFilter(SmartFilterKind.Rated3Plus)));
        Assert.Equal("kodak_tri_x_400", CatalogStore.DeserializeEdit(store.GetFrame(frames[0].Id)!.EditJson).Params.FilmStock);

        // Move img2 to altDir -> sync marks missing -> LocateMissingOriginals relinks cleanly
        string movedImg2 = Path.Combine(altDir, "roll01_02.bmp");
        File.Move(img2, movedImg2);
        var (_, missingCount) = sync.SyncFolder(folder.Id);
        Assert.Equal(1, missingCount);
        Assert.Single(store.QueryFrames(new LibraryQueryFilter(SmartFilterKind.Missing)));

        int relinked = sync.LocateMissingOriginals(altDir);
        Assert.Equal(1, relinked);
        Assert.Empty(store.QueryFrames(new LibraryQueryFilter(SmartFilterKind.Missing)));
        Assert.Equal(Path.GetFullPath(movedImg2), store.FindFrameByPath(movedImg2)!.SourcePath);
    }

    [Fact]
    public void CaptureOneCatalogReaderReadsNonTrashedImagesReadOnly()
    {
        using var scope = new TempDirScope();
        string c1Pkg = Path.Combine(scope.Root, "Sample.cocatalog");
        string imgDir = Path.Combine(scope.Root, "RawFiles");
        string trashDir = Path.Combine(c1Pkg, "Trash");
        Directory.CreateDirectory(c1Pkg);
        Directory.CreateDirectory(imgDir);
        Directory.CreateDirectory(trashDir);

        string livePhoto = Path.Combine(imgDir, "DSC0001.bmp");
        string trashedPhoto = Path.Combine(trashDir, "DSC0002.bmp");
        SyntheticFrames.WriteBmpRgb24(livePhoto, 32, 24, 128, 128, 128);
        SyntheticFrames.WriteBmpRgb24(trashedPhoto, 32, 24, 255, 0, 0);

        string dbPath = Path.Combine(c1Pkg, "Sample.cocatalogdb");
        DateTime mtimeBefore;
        using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE ZPATHLOCATION (Z_PK INTEGER PRIMARY KEY, ZWINROOT TEXT, ZMACROOT TEXT, ZRELATIVEPATH TEXT, ZISRELATIVE INTEGER);
                CREATE TABLE ZIMAGE (Z_PK INTEGER PRIMARY KEY, ZIMAGEFILENAME TEXT, ZIMAGELOCATION INTEGER, ZISTRASHED INTEGER);
                INSERT INTO ZPATHLOCATION VALUES (1, $dir, '', '', 0), (2, $tdir, '', '', 0);
                INSERT INTO ZIMAGE VALUES (1, 'DSC0001.bmp', 1, 0), (2, 'DSC0002.bmp', 1, 1);
                """;
            cmd.Parameters.AddWithValue("$dir", imgDir);
            cmd.Parameters.AddWithValue("$tdir", trashDir);
            cmd.ExecuteNonQuery();
        }
        mtimeBefore = File.GetLastWriteTimeUtc(dbPath);

        Assert.Equal(CaptureOneSourceKind.Catalog, CaptureOneReader.DetectKind(c1Pkg));
        var pics = CaptureOneReader.ReadCatalogPictures(c1Pkg);
        Assert.Single(pics);
        Assert.Equal(Path.GetFullPath(livePhoto), pics[0].FilePath);
        Assert.Equal(mtimeBefore, File.GetLastWriteTimeUtc(dbPath));
    }

    [Fact]
    public void CatalogStoreDisposeReleasesDatabaseFileLockImmediately()
    {
        string root = Path.Combine(Path.GetTempPath(), $"spk_lock_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var paths = new AppPaths(root);
            paths.EnsureCreated();
            using (var store = new CatalogStore(paths))
            {
                store.UpsertFrame(new LibraryFrameRecord
                {
                    FileName = "lock_test.bmp",
                    SourcePath = Path.Combine(root, "lock_test.bmp"),
                    Width = 32,
                    Height = 24
                });
            }

            Directory.Delete(root, recursive: true);
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CacheBudgetServiceEvictsOldestFilesDownToLimit()
    {
        using var scope = new TempDirScope();
        string cacheDir = Path.Combine(scope.Root, "cache_budget");
        Directory.CreateDirectory(cacheDir);

        byte[] payload = new byte[10_000];
        DateTime now = DateTime.UtcNow;
        var names = new[] { "f0_oldest.bin", "f1_old.bin", "f2_newer.bin", "f3_newest.bin" };
        for (int i = 0; i < names.Length; i++)
        {
            string p = Path.Combine(cacheDir, names[i]);
            File.WriteAllBytes(p, payload);
            File.SetLastWriteTimeUtc(p, now.AddMinutes(-40 + i * 10));
        }

        Assert.Equal(40_000, CacheBudgetService.DirectoryBytes(cacheDir));
        long freed = CacheBudgetService.EnforceDirectoryBudget(cacheDir, 22_000);

        Assert.True(freed >= 18_000);
        Assert.True(CacheBudgetService.DirectoryBytes(cacheDir) <= 22_000);
        Assert.False(File.Exists(Path.Combine(cacheDir, names[0])));
        Assert.False(File.Exists(Path.Combine(cacheDir, names[1])));
        Assert.True(File.Exists(Path.Combine(cacheDir, names[2])));
        Assert.True(File.Exists(Path.Combine(cacheDir, names[3])));
    }
}
