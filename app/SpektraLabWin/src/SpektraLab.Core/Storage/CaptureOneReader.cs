using Microsoft.Data.Sqlite;
using System.Security.Cryptography;

namespace SpektraLab.Core.Storage;

public enum CaptureOneSourceKind
{
    Catalog,
    Session
}

public sealed record CaptureOnePicture(string FilePath, string FolderLabel);

/// <summary>
/// Read-only Capture One catalog (<c>.cocatalog</c> / <c>.cocatalogdb</c>) and session
/// (<c>.cosessiondb</c>) inspector matching Mac CaptureOneSource.swift. Never writes back to Capture One.
/// </summary>
public static class CaptureOneReader
{
    public static readonly IReadOnlySet<string> SessionSkipDirectories =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CaptureOne", "Trash" };

    public static CaptureOneSourceKind? DetectKind(string path)
    {
        if (File.Exists(path))
        {
            string ext = Path.GetExtension(path);
            if (ext.Equals(".cocatalogdb", StringComparison.OrdinalIgnoreCase)) return CaptureOneSourceKind.Catalog;
            if (ext.Equals(".cosessiondb", StringComparison.OrdinalIgnoreCase)) return CaptureOneSourceKind.Session;
            return null;
        }
        if (!Directory.Exists(path)) return null;

        string dirExt = Path.GetExtension(path);
        if (dirExt.Equals(".cocatalog", StringComparison.OrdinalIgnoreCase)) return CaptureOneSourceKind.Catalog;
        if (Directory.EnumerateFiles(path, "*.cocatalogdb", SearchOption.TopDirectoryOnly).Any())
            return CaptureOneSourceKind.Catalog;
        if (Directory.EnumerateFiles(path, "*.cosessiondb", SearchOption.TopDirectoryOnly).Any())
            return CaptureOneSourceKind.Session;
        return null;
    }

    public static IReadOnlyList<CaptureOnePicture> ReadCatalogPictures(string catalogPath)
    {
        string dbPath = ResolveCatalogDbPath(catalogPath)
            ?? throw new FileNotFoundException("Capture One .cocatalogdb database was not found.", catalogPath);

        string catalogDir = Path.GetDirectoryName(dbPath) ?? catalogPath;
        string snapshotDirectory = Directory.CreateTempSubdirectory("spk_c1_").FullName;
        try
        {
            string snapshotPath = Path.Combine(snapshotDirectory, "catalog.sqlite");
            CopyStableSnapshot(dbPath, snapshotPath);
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = snapshotPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString());
            conn.Open();

            var tables = ListTables(conn);
            var outList = new List<CaptureOnePicture>();

            if (tables.Contains("ZIMAGE") && tables.Contains("ZPATHLOCATION"))
            {
                ReadCoreDataCatalog(conn, catalogDir, outList);
            }
            else if (tables.Contains("images"))
            {
                ReadFlatCatalog(conn, catalogDir, outList);
            }

            return outList
                .Where(p => !string.IsNullOrWhiteSpace(p.FilePath) && File.Exists(p.FilePath))
                .DistinctBy(p => p.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        finally
        {
            try { Directory.Delete(snapshotDirectory, recursive: true); } catch (IOException) { }
        }
    }

    private static void CopyStableSnapshot(string source, string snapshot)
    {
        // Read the original and its WAL as files so SQLite can only create a wal-index
        // in our temporary directory. Verify the copy against the live bytes before opening it.
        string[] suffixes = ["", "-wal"];
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                foreach (string suffix in suffixes)
                {
                    string input = source + suffix, output = snapshot + suffix;
                    if (suffix.Length > 0 && !File.Exists(input))
                    {
                        File.Delete(output);
                        continue;
                    }

                    using var from = OpenShared(input);
                    using var to = File.Create(output);
                    from.CopyTo(to);
                }
                if (suffixes.All(suffix => SameContents(source + suffix, snapshot + suffix)))
                    return;
            }
            catch (IOException) when (attempt < 2) { }
        }
        throw new IOException("The Capture One catalog changed during the read. Finish any writes and retry.");
    }

    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static bool SameContents(string livePath, string snapshotPath)
    {
        if (!File.Exists(snapshotPath)) return !File.Exists(livePath);
        using var live = OpenShared(livePath);
        using var snapshot = File.OpenRead(snapshotPath);
        return live.Length == snapshot.Length &&
            SHA256.HashData(live).AsSpan().SequenceEqual(SHA256.HashData(snapshot));
    }

    private static string? ResolveCatalogDbPath(string catalogPath)
    {
        if (File.Exists(catalogPath) && catalogPath.EndsWith(".cocatalogdb", StringComparison.OrdinalIgnoreCase))
            return catalogPath;
        if (!Directory.Exists(catalogPath)) return null;
        return Directory.EnumerateFiles(catalogPath, "*.cocatalogdb", SearchOption.TopDirectoryOnly).FirstOrDefault();
    }

    private static HashSet<string> ListTables(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table';";
        using var r = cmd.ExecuteReader();
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (r.Read()) set.Add(r.GetString(0));
        return set;
    }

    private static HashSet<string> ListColumns(SqliteConnection conn, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{table}\");";
        using var r = cmd.ExecuteReader();
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (r.Read()) set.Add(r.GetString(1));
        return set;
    }

    private static void ReadCoreDataCatalog(SqliteConnection conn, string catalogDir, List<CaptureOnePicture> outList)
    {
        var imgCols = ListColumns(conn, "ZIMAGE");
        var locCols = ListColumns(conn, "ZPATHLOCATION");

        string? fileCol = new[] { "ZIMAGEFILENAME", "ZFILENAME" }.FirstOrDefault(imgCols.Contains);
        string? fkCol = new[] { "ZIMAGELOCATION", "ZPATHLOCATION" }.FirstOrDefault(imgCols.Contains);
        string? trashCol = imgCols.Contains("ZISTRASHED") ? "ZISTRASHED" : null;
        string? macPathCol = locCols.Contains("ZMACROOT") ? "ZMACROOT" : null;
        string? winPathCol = locCols.Contains("ZWINROOT") ? "ZWINROOT" : null;
        string? relCol = locCols.Contains("ZRELATIVEPATH") ? "ZRELATIVEPATH" : (locCols.Contains("ZSUBPATH") ? "ZSUBPATH" : null);
        string? isRelCol = locCols.Contains("ZISRELATIVE") ? "ZISRELATIVE" : null;

        if (fileCol == null || fkCol == null) return;

        using var cmd = conn.CreateCommand();
        string selTrash = trashCol != null ? $"i.{trashCol}" : "0";
        string selMac = macPathCol != null ? $"l.{macPathCol}" : "''";
        string selWin = winPathCol != null ? $"l.{winPathCol}" : "''";
        string selRel = relCol != null ? $"l.{relCol}" : "''";
        string selIsRel = isRelCol != null ? $"l.{isRelCol}" : "0";

        cmd.CommandText = $"""
            SELECT i.{fileCol}, {selTrash}, {selWin}, {selMac}, {selRel}, {selIsRel}
            FROM ZIMAGE i
            LEFT JOIN ZPATHLOCATION l ON i.{fkCol} = l.Z_PK;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(0)) continue;
            string fname = r.GetString(0);
            bool trashed = !r.IsDBNull(1) && r.GetInt32(1) != 0;
            if (trashed) continue;

            string winRoot = r.IsDBNull(2) ? "" : r.GetString(2);
            string macRoot = r.IsDBNull(3) ? "" : r.GetString(3);
            string rel = r.IsDBNull(4) ? "" : r.GetString(4);
            bool isRel = !r.IsDBNull(5) && r.GetInt32(5) != 0;

            string root = !string.IsNullOrWhiteSpace(winRoot) ? winRoot : macRoot;
            string baseDir = isRel && !string.IsNullOrWhiteSpace(rel)
                ? Path.Combine(catalogDir, rel)
                : (!string.IsNullOrWhiteSpace(root) ? Path.Combine(root, rel) : rel);

            if (string.IsNullOrWhiteSpace(baseDir)) continue;
            string full = Path.GetFullPath(Path.Combine(baseDir, fname));
            if (full.Contains($"{Path.DirectorySeparatorChar}Trash{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                continue;
            outList.Add(new CaptureOnePicture(full, Path.GetFileName(Path.GetDirectoryName(full) ?? "")));
        }
    }

    private static void ReadFlatCatalog(SqliteConnection conn, string catalogDir, List<CaptureOnePicture> outList)
    {
        var cols = ListColumns(conn, "images");
        if (!cols.Contains("path")) return;
        string trashClause = cols.Contains("trashed") ? "WHERE COALESCE(trashed, 0) = 0" : "";
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT path FROM images {trashClause};";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(0)) continue;
            string raw = r.GetString(0);
            string full = Path.IsPathRooted(raw) ? Path.GetFullPath(raw) : Path.GetFullPath(Path.Combine(catalogDir, raw));
            outList.Add(new CaptureOnePicture(full, Path.GetFileName(Path.GetDirectoryName(full) ?? "")));
        }
    }
}
