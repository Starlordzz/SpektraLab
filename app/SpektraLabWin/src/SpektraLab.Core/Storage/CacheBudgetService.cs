namespace SpektraLab.Core.Storage;

/// <summary>
/// Enforces disk cache size budgets by evicting oldest files first.
/// </summary>
public static class CacheBudgetService
{
    public static long DirectoryBytes(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return 0;

        long total = 0;
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            try { total += new FileInfo(path).Length; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return total;
    }

    public static long EnforceDirectoryBudget(string directory, long maxBytes)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return 0;

        long limit = Math.Max(0, maxBytes);
        var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(p =>
            {
                try
                {
                    var fi = new FileInfo(p);
                    return (Exists: true, Info: fi, Size: fi.Length, ModifiedUtc: fi.LastWriteTimeUtc);
                }
                catch (IOException)
                {
                    return (Exists: false, Info: (FileInfo?)null, Size: 0L, ModifiedUtc: DateTime.MinValue);
                }
                catch (UnauthorizedAccessException)
                {
                    return (Exists: false, Info: (FileInfo?)null, Size: 0L, ModifiedUtc: DateTime.MinValue);
                }
            })
            .Where(x => x.Exists && x.Info != null)
            .OrderBy(x => x.ModifiedUtc)
            .ToList();

        long total = files.Sum(x => x.Size);
        long freed = 0;
        foreach (var item in files)
        {
            if (total <= limit) break;
            try
            {
                item.Info!.Delete();
                total -= item.Size;
                freed += item.Size;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return freed;
    }
}
