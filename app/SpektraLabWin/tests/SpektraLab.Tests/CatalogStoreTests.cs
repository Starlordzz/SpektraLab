using Microsoft.Data.Sqlite;
using SpektraLab.Core.Model;
using SpektraLab.Core.Storage;
using Xunit;

namespace SpektraLab.Tests;

public sealed class CatalogStoreTests
{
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
}
