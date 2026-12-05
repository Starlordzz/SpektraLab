using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SpektraLab.Core.Catalog;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Storage;

namespace SpektraLab.App.ViewModels;

public readonly record struct ThumbnailResult(BitmapSource? Image, string? Error);

/// <summary>
/// Thread-safe shared thumbnail cache and bounded worker pool reused across LibraryView and the Develop/Edit filmstrip.
/// </summary>
public sealed class ThumbnailLoader
{
    private const int MaxCachedItems = 480;

    private readonly SemaphoreSlim _workers = new(4);
    private readonly ConcurrentDictionary<Guid, BitmapSource> _cache = new();
    private readonly ConcurrentDictionary<Guid, Task<ThumbnailResult>> _inFlight = new();

    public BitmapSource? TryGetCached(Guid frameId) =>
        _cache.TryGetValue(frameId, out var img) ? img : null;

    public async Task<ThumbnailResult> GetOrLoadAsync(
        LibraryFrameRecord rec,
        int maxLongEdge = 320,
        CancellationToken ct = default)
    {
        if (_cache.TryGetValue(rec.Id, out var cached))
            return new ThumbnailResult(cached, null);

        if (rec.OriginalState != OriginalStateKind.Available ||
            string.IsNullOrWhiteSpace(rec.SourcePath) ||
            !File.Exists(rec.SourcePath))
        {
            return new ThumbnailResult(null, null);
        }

        ct.ThrowIfCancellationRequested();
        var task = _inFlight.GetOrAdd(rec.Id, _ => LoadCoreAsync(rec, maxLongEdge));
        return await task.WaitAsync(ct).ConfigureAwait(false);
    }

    public void Clear() => _cache.Clear();

    private async Task<ThumbnailResult> LoadCoreAsync(LibraryFrameRecord rec, int maxLongEdge)
    {
        try
        {
            await _workers.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_cache.TryGetValue(rec.Id, out var already))
                    return new ThumbnailResult(already, null);

                var image = await Task.Run(() =>
                {
                    var res = EngineActor.LoadThumbnail(rec.SourcePath, (uint)Math.Max(64, maxLongEdge));
                    int stride = checked((int)res.Width * 4);
                    var bmp = BitmapSource.Create(
                        (int)res.Width,
                        (int)res.Height,
                        96,
                        96,
                        PixelFormats.Bgra32,
                        null,
                        ConvertRgbaToBgra(res.Rgba8),
                        stride);
                    bmp.Freeze();
                    return bmp;
                }).ConfigureAwait(false);

                if (_cache.Count >= MaxCachedItems)
                    _cache.Clear();
                _cache[rec.Id] = image;
                return new ThumbnailResult(image, null);
            }
            catch (EngineException ex)
            {
                return new ThumbnailResult(null, ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new ThumbnailResult(null, ex.Message);
            }
            finally
            {
                _workers.Release();
            }
        }
        finally
        {
            _inFlight.TryRemove(rec.Id, out _);
        }
    }

    private static byte[] ConvertRgbaToBgra(byte[] rgba)
    {
        var bgra = new byte[rgba.Length];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            bgra[i + 0] = rgba[i + 2];
            bgra[i + 1] = rgba[i + 1];
            bgra[i + 2] = rgba[i + 0];
            bgra[i + 3] = rgba[i + 3];
        }
        return bgra;
    }
}
