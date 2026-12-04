using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using SpektraLab.Core.Model;

namespace SpektraLab.Core.Storage;

/// <summary>
/// SQLite catalog store keeping library frames, edits, history, linked folders, and albums
/// completely inside <see cref="AppPaths.DatabasePath"/> (never sidecars beside source photos).
/// </summary>
public sealed class CatalogStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly AppPaths _paths;
    private readonly SqliteConnection _conn;
    private readonly object _lock = new();

    public CatalogStore(AppPaths? paths = null)
    {
        _paths = paths ?? new AppPaths();
        _paths.EnsureCreated();
        _conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _paths.DatabasePath,
            Pooling = false
        }.ToString());
        _conn.Open();
        InitSchema();
    }

    public AppPaths Paths => _paths;

    private void InitSchema()
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA foreign_keys=ON;

            CREATE TABLE IF NOT EXISTS linked_folders (
                id TEXT PRIMARY KEY,
                root_path TEXT NOT NULL,
                display_name TEXT NOT NULL,
                is_capture_one INTEGER NOT NULL DEFAULT 0,
                keeps_local_copy INTEGER NOT NULL DEFAULT 0,
                added_at TEXT NOT NULL,
                last_synced_at TEXT
            );

            CREATE TABLE IF NOT EXISTS frames (
                id TEXT PRIMARY KEY,
                kind INTEGER NOT NULL DEFAULT 0,
                origin INTEGER NOT NULL DEFAULT 0,
                linked_folder_id TEXT REFERENCES linked_folders(id) ON DELETE SET NULL,
                source_path TEXT NOT NULL,
                file_name TEXT NOT NULL,
                original_state INTEGER NOT NULL DEFAULT 0,
                develop_state INTEGER NOT NULL DEFAULT 0,
                develop_error TEXT,
                width INTEGER NOT NULL DEFAULT 0,
                height INTEGER NOT NULL DEFAULT 0,
                orientation INTEGER NOT NULL DEFAULT 1,
                is_raw INTEGER NOT NULL DEFAULT 0,
                file_kind TEXT NOT NULL DEFAULT '',
                camera_make TEXT NOT NULL DEFAULT '',
                camera_model TEXT NOT NULL DEFAULT '',
                lens_model TEXT NOT NULL DEFAULT '',
                iso REAL NOT NULL DEFAULT 0,
                shutter_s REAL NOT NULL DEFAULT 0,
                aperture REAL NOT NULL DEFAULT 0,
                focal_mm REAL NOT NULL DEFAULT 0,
                datetime_original TEXT NOT NULL DEFAULT '',
                is_favourite INTEGER NOT NULL DEFAULT 0,
                rating INTEGER NOT NULL DEFAULT 0,
                color_tag TEXT NOT NULL DEFAULT '',
                imported_at TEXT NOT NULL,
                captured_at TEXT,
                thumbnail_path TEXT,
                edit_json TEXT NOT NULL,
                pair_json TEXT,
                double_json TEXT,
                import_source_path TEXT
            );

            CREATE INDEX IF NOT EXISTS idx_frames_source ON frames(source_path);
            CREATE INDEX IF NOT EXISTS idx_frames_folder ON frames(linked_folder_id);

            CREATE TABLE IF NOT EXISTS albums (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                created_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS album_frames (
                album_id TEXT NOT NULL REFERENCES albums(id) ON DELETE CASCADE,
                frame_id TEXT NOT NULL REFERENCES frames(id) ON DELETE CASCADE,
                PRIMARY KEY (album_id, frame_id)
            );
            """;
        cmd.ExecuteNonQuery();
        cmd.CommandText = "SELECT 1 FROM pragma_table_info('frames') WHERE name='import_source_path';";
        if (cmd.ExecuteScalar() == null)
        {
            cmd.CommandText = "ALTER TABLE frames ADD COLUMN import_source_path TEXT;";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "CREATE INDEX IF NOT EXISTS idx_frames_import_source ON frames(import_source_path COLLATE NOCASE);";
        cmd.ExecuteNonQuery();
    }

    public static string SerializeEdit(FrameEdit edit) => JsonSerializer.Serialize(edit, JsonOpts);

    public static FrameEdit DeserializeEdit(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new FrameEdit();
        try { return JsonSerializer.Deserialize<FrameEdit>(json, JsonOpts) ?? new FrameEdit(); }
        catch { return new FrameEdit(); }
    }

    public void UpsertLinkedFolder(LinkedFolderRecord folder)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO linked_folders (id, root_path, display_name, is_capture_one, keeps_local_copy, added_at, last_synced_at)
                VALUES ($id, $root, $name, $c1, $copy, $added, $synced)
                ON CONFLICT(id) DO UPDATE SET
                    root_path=excluded.root_path,
                    display_name=excluded.display_name,
                    is_capture_one=excluded.is_capture_one,
                    keeps_local_copy=excluded.keeps_local_copy,
                    last_synced_at=excluded.last_synced_at;
                """;
            cmd.Parameters.AddWithValue("$id", folder.Id.ToString("D"));
            cmd.Parameters.AddWithValue("$root", folder.RootPath);
            cmd.Parameters.AddWithValue("$name", folder.DisplayName);
            cmd.Parameters.AddWithValue("$c1", folder.IsCaptureOne ? 1 : 0);
            cmd.Parameters.AddWithValue("$copy", folder.KeepsLocalCopy ? 1 : 0);
            cmd.Parameters.AddWithValue("$added", folder.AddedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$synced", (object?)folder.LastSyncedAt?.ToString("O") ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<LinkedFolderRecord> ListLinkedFolders()
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT id, root_path, display_name, is_capture_one, keeps_local_copy, added_at, last_synced_at FROM linked_folders ORDER BY added_at ASC;";
            using var r = cmd.ExecuteReader();
            var list = new List<LinkedFolderRecord>();
            while (r.Read())
            {
                list.Add(new LinkedFolderRecord
                {
                    Id = Guid.Parse(r.GetString(0)),
                    RootPath = r.GetString(1),
                    DisplayName = r.GetString(2),
                    IsCaptureOne = r.GetInt32(3) != 0,
                    KeepsLocalCopy = r.GetInt32(4) != 0,
                    AddedAt = DateTimeOffset.Parse(r.GetString(5)),
                    LastSyncedAt = r.IsDBNull(6) ? null : DateTimeOffset.Parse(r.GetString(6))
                });
            }
            return list;
        }
    }

    public void DeleteLinkedFolder(Guid id)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM linked_folders WHERE id=$id;";
            cmd.Parameters.AddWithValue("$id", id.ToString("D"));
            cmd.ExecuteNonQuery();
        }
    }

    public void UpsertFrame(LibraryFrameRecord frame)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO frames (
                    id, kind, origin, linked_folder_id, source_path, file_name, original_state,
                    develop_state, develop_error, width, height, orientation, is_raw, file_kind,
                    camera_make, camera_model, lens_model, iso, shutter_s, aperture, focal_mm, datetime_original,
                    is_favourite, rating, color_tag, imported_at, captured_at, thumbnail_path, edit_json, pair_json, double_json, import_source_path
                ) VALUES (
                    $id, $kind, $orig, $lfid, $src, $fname, $ostate,
                    $dstate, $derr, $w, $h, $ori, $raw, $fkind,
                    $make, $model, $lens, $iso, $shutter, $ap, $focal, $dt,
                    $fav, $rat, $tag, $imp, $cap, $thumb, $edit, $pair, $dbl, $importSource
                )
                ON CONFLICT(id) DO UPDATE SET
                    source_path=excluded.source_path,
                    file_name=excluded.file_name,
                    original_state=excluded.original_state,
                    develop_state=excluded.develop_state,
                    develop_error=excluded.develop_error,
                    width=excluded.width,
                    height=excluded.height,
                    orientation=excluded.orientation,
                    is_raw=excluded.is_raw,
                    file_kind=excluded.file_kind,
                    camera_make=excluded.camera_make,
                    camera_model=excluded.camera_model,
                    lens_model=excluded.lens_model,
                    iso=excluded.iso,
                    shutter_s=excluded.shutter_s,
                    aperture=excluded.aperture,
                    focal_mm=excluded.focal_mm,
                    datetime_original=excluded.datetime_original,
                    captured_at=excluded.captured_at,
                    import_source_path=excluded.import_source_path,
                    is_favourite=excluded.is_favourite,
                    rating=excluded.rating,
                    color_tag=excluded.color_tag,
                    thumbnail_path=excluded.thumbnail_path,
                    edit_json=excluded.edit_json,
                    pair_json=excluded.pair_json,
                    double_json=excluded.double_json;
                """;
            cmd.Parameters.AddWithValue("$id", frame.Id.ToString("D"));
            cmd.Parameters.AddWithValue("$kind", (int)frame.Kind);
            cmd.Parameters.AddWithValue("$orig", (int)frame.Origin);
            cmd.Parameters.AddWithValue("$lfid", (object?)frame.LinkedFolderId?.ToString("D") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$src", frame.SourcePath);
            cmd.Parameters.AddWithValue("$importSource", (object?)frame.ImportSourcePath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$fname", frame.FileName);
            cmd.Parameters.AddWithValue("$ostate", (int)frame.OriginalState);
            cmd.Parameters.AddWithValue("$dstate", (int)frame.DevelopState);
            cmd.Parameters.AddWithValue("$derr", (object?)frame.DevelopError ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$w", frame.Width);
            cmd.Parameters.AddWithValue("$h", frame.Height);
            cmd.Parameters.AddWithValue("$ori", frame.Orientation);
            cmd.Parameters.AddWithValue("$raw", frame.IsRaw ? 1 : 0);
            cmd.Parameters.AddWithValue("$fkind", frame.FileKind);
            cmd.Parameters.AddWithValue("$make", frame.CameraMake);
            cmd.Parameters.AddWithValue("$model", frame.CameraModel);
            cmd.Parameters.AddWithValue("$lens", frame.LensModel);
            cmd.Parameters.AddWithValue("$iso", frame.Iso);
            cmd.Parameters.AddWithValue("$shutter", frame.ShutterSeconds);
            cmd.Parameters.AddWithValue("$ap", frame.Aperture);
            cmd.Parameters.AddWithValue("$focal", frame.FocalMm);
            cmd.Parameters.AddWithValue("$dt", frame.DatetimeOriginal);
            cmd.Parameters.AddWithValue("$fav", frame.IsFavourite ? 1 : 0);
            cmd.Parameters.AddWithValue("$rat", frame.Rating);
            cmd.Parameters.AddWithValue("$tag", frame.ColorTag);
            cmd.Parameters.AddWithValue("$imp", frame.ImportedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$cap", (object?)frame.CapturedAt?.ToString("O") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$thumb", (object?)frame.ThumbnailPath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$edit", frame.EditJson);
            cmd.Parameters.AddWithValue("$pair", frame.Pair != null ? JsonSerializer.Serialize(frame.Pair, JsonOpts) : DBNull.Value);
            cmd.Parameters.AddWithValue("$dbl", frame.DoubleExposure != null ? JsonSerializer.Serialize(frame.DoubleExposure, JsonOpts) : DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public LibraryFrameRecord? GetFrame(Guid id)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM frames WHERE id=$id;";
            cmd.Parameters.AddWithValue("$id", id.ToString("D"));
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadFrame(r) : null;
        }
    }

    public LibraryFrameRecord? FindFrameByPath(string path)
    {
        string norm = Path.GetFullPath(path);
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT * FROM frames WHERE source_path=$p COLLATE NOCASE OR import_source_path=$p COLLATE NOCASE LIMIT 1;";
            cmd.Parameters.AddWithValue("$p", norm);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadFrame(r) : null;
        }
    }

    public IReadOnlyList<LibraryFrameRecord> QueryFrames(LibraryQueryFilter? filter = null)
    {
        filter ??= new LibraryQueryFilter();
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            string join = filter.AlbumId.HasValue
                ? "JOIN album_frames af ON af.frame_id = f.id AND af.album_id = $aid"
                : "";
            string order = filter.OldestFirst ? "COALESCE(f.captured_at, f.imported_at) ASC" : "COALESCE(f.captured_at, f.imported_at) DESC";
            cmd.CommandText = $"SELECT f.* FROM frames f {join} ORDER BY {order};";
            if (filter.AlbumId.HasValue)
                cmd.Parameters.AddWithValue("$aid", filter.AlbumId.Value.ToString("D"));

            using var r = cmd.ExecuteReader();
            var list = new List<LibraryFrameRecord>();
            while (r.Read())
            {
                var rec = ReadFrame(r);
                if (!Matches(rec, filter)) continue;
                list.Add(rec);
            }
            return list;
        }
    }

    public void UpdateEdit(Guid frameId, FrameEdit edit)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE frames SET edit_json=$json WHERE id=$id;";
            cmd.Parameters.AddWithValue("$json", SerializeEdit(edit));
            cmd.Parameters.AddWithValue("$id", frameId.ToString("D"));
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateFavouriteAndRating(Guid frameId, bool? isFav = null, int? rating = null)
    {
        lock (_lock)
        {
            if (isFav.HasValue)
            {
                using var c = _conn.CreateCommand();
                c.CommandText = "UPDATE frames SET is_favourite=$v WHERE id=$id;";
                c.Parameters.AddWithValue("$v", isFav.Value ? 1 : 0);
                c.Parameters.AddWithValue("$id", frameId.ToString("D"));
                c.ExecuteNonQuery();
            }
            if (rating.HasValue)
            {
                using var c = _conn.CreateCommand();
                c.CommandText = "UPDATE frames SET rating=$r WHERE id=$id;";
                c.Parameters.AddWithValue("$r", rating.Value.Clamp(0, 5));
                c.Parameters.AddWithValue("$id", frameId.ToString("D"));
                c.ExecuteNonQuery();
            }
        }
    }

    public void DeleteFrame(Guid frameId)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM frames WHERE id=$id;";
            cmd.Parameters.AddWithValue("$id", frameId.ToString("D"));
            cmd.ExecuteNonQuery();
        }
    }

    public AlbumRecord CreateAlbum(string name)
    {
        var album = new AlbumRecord { Id = Guid.NewGuid(), Name = name.Trim(), CreatedAt = DateTimeOffset.UtcNow };
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "INSERT INTO albums (id, name, created_at) VALUES ($id, $n, $c);";
            cmd.Parameters.AddWithValue("$id", album.Id.ToString("D"));
            cmd.Parameters.AddWithValue("$n", album.Name);
            cmd.Parameters.AddWithValue("$c", album.CreatedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
        return album;
    }

    public IReadOnlyList<AlbumRecord> ListAlbums()
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, created_at FROM albums ORDER BY created_at ASC;";
            using var r = cmd.ExecuteReader();
            var list = new List<AlbumRecord>();
            while (r.Read())
            {
                list.Add(new AlbumRecord
                {
                    Id = Guid.Parse(r.GetString(0)),
                    Name = r.GetString(1),
                    CreatedAt = DateTimeOffset.Parse(r.GetString(2))
                });
            }
            return list;
        }
    }

    public void AddFrameToAlbum(Guid albumId, Guid frameId)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO album_frames (album_id, frame_id) VALUES ($a, $f);";
            cmd.Parameters.AddWithValue("$a", albumId.ToString("D"));
            cmd.Parameters.AddWithValue("$f", frameId.ToString("D"));
            cmd.ExecuteNonQuery();
        }
    }

    public void RemoveFrameFromAlbum(Guid albumId, Guid frameId)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM album_frames WHERE album_id=$a AND frame_id=$f;";
            cmd.Parameters.AddWithValue("$a", albumId.ToString("D"));
            cmd.Parameters.AddWithValue("$f", frameId.ToString("D"));
            cmd.ExecuteNonQuery();
        }
    }

    private static bool Matches(LibraryFrameRecord rec, LibraryQueryFilter f)
    {
        if (f.LinkedFolderId.HasValue && rec.LinkedFolderId != f.LinkedFolderId.Value)
            return false;

        switch (f.SmartFilter)
        {
            case SmartFilterKind.Favourites:
                if (!rec.IsFavourite) return false;
                break;
            case SmartFilterKind.Developing:
                if (rec.DevelopState is not (DevelopStateKind.Queued or DevelopStateKind.Developing)) return false;
                break;
            case SmartFilterKind.Missing:
                if (rec.OriginalState != OriginalStateKind.Missing) return false;
                break;
            case SmartFilterKind.RawOnly:
                if (!rec.IsRaw) return false;
                break;
            case SmartFilterKind.FilmPairsAndDoubles:
                if (rec.Kind == FrameKind.Single) return false;
                break;
            case SmartFilterKind.Rated3Plus:
                if (rec.Rating < 3) return false;
                break;
            case SmartFilterKind.ByFilmStock:
                if (!string.IsNullOrEmpty(f.FilmStockFilter))
                {
                    var edit = DeserializeEdit(rec.EditJson);
                    if (!string.Equals(edit.Params.FilmStock, f.FilmStockFilter, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                break;
        }

        if (!string.IsNullOrWhiteSpace(f.SearchText))
        {
            string q = f.SearchText.Trim();
            bool hit = rec.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                       rec.CameraModel.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                       rec.LensModel.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                       rec.EditJson.Contains(q, StringComparison.OrdinalIgnoreCase);
            if (!hit) return false;
        }
        return true;
    }

    private static LibraryFrameRecord ReadFrame(SqliteDataReader r)
    {
        string? pairJson = r.IsDBNull(29) ? null : r.GetString(29);
        string? dblJson = r.IsDBNull(30) ? null : r.GetString(30);
        return new LibraryFrameRecord
        {
            Id = Guid.Parse(r.GetString(0)),
            Kind = (FrameKind)r.GetInt32(1),
            Origin = (FrameOriginKind)r.GetInt32(2),
            LinkedFolderId = r.IsDBNull(3) ? null : Guid.Parse(r.GetString(3)),
            SourcePath = r.GetString(4),
            ImportSourcePath = r.IsDBNull(31) ? null : r.GetString(31),
            FileName = r.GetString(5),
            OriginalState = (OriginalStateKind)r.GetInt32(6),
            DevelopState = (DevelopStateKind)r.GetInt32(7),
            DevelopError = r.IsDBNull(8) ? null : r.GetString(8),
            Width = r.GetInt32(9),
            Height = r.GetInt32(10),
            Orientation = r.GetInt32(11),
            IsRaw = r.GetInt32(12) != 0,
            FileKind = r.GetString(13),
            CameraMake = r.GetString(14),
            CameraModel = r.GetString(15),
            LensModel = r.GetString(16),
            Iso = r.GetDouble(17),
            ShutterSeconds = r.GetDouble(18),
            Aperture = r.GetDouble(19),
            FocalMm = r.GetDouble(20),
            DatetimeOriginal = r.GetString(21),
            IsFavourite = r.GetInt32(22) != 0,
            Rating = r.GetInt32(23),
            ColorTag = r.GetString(24),
            ImportedAt = DateTimeOffset.Parse(r.GetString(25)),
            CapturedAt = r.IsDBNull(26) ? null : DateTimeOffset.Parse(r.GetString(26)),
            ThumbnailPath = r.IsDBNull(27) ? null : r.GetString(27),
            EditJson = r.GetString(28),
            Pair = pairJson != null ? JsonSerializer.Deserialize<HalfFramePair>(pairJson, JsonOpts) : null,
            DoubleExposure = dblJson != null ? JsonSerializer.Deserialize<DoubleExposure>(dblJson, JsonOpts) : null
        };
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _conn.Close();
            SqliteConnection.ClearPool(_conn);
            _conn.Dispose();
        }
    }
}
