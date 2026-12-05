using System.Text.Json;
using System.Text.Json.Serialization;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;

namespace SpektraLab.Core.Storage;

public sealed record AppSettingsData
{
    public string? LanguageCode { get; init; }
    public AppTheme Theme { get; init; } = AppTheme.Darkroom;
    public double UiScale { get; init; } = 1.0;

    public string? NewFrameFilm { get; init; }
    public string? NewFramePaper { get; init; }
    public string LastFilm { get; init; } = "kodak_portra_400";
    public string LastPaper { get; init; } = "kodak_supra_endura";

    public int BodySeed { get; init; } = 19;
    public bool ProControl { get; init; }
    public bool CropRemapsFrame { get; init; }
    public bool HdrByDefault { get; init; }
    public bool EdrByDefault { get; init; }
    public bool DiBlueCompensation { get; init; }
    public CanvasGamut CanvasGamut { get; init; } = CanvasGamut.ProPhoto;

    public int PreviewLongEdge { get; init; } = 1600;
    public long WorkingCopiesLimitBytes { get; init; } = 5L << 30;
    public long PreviewCopiesLimitBytes { get; init; } = 10L << 30;
    public long FullRenderCacheLimitBytes { get; init; } = 8L << 30;
    public ExportRecipe DefaultExportRecipe { get; init; } = new();
}

/// <summary>
/// Observable settings persistence backed by atomic JSON under an injectable <see cref="AppPaths"/>.
/// Enforces mutual exclusivity between HDR-by-default and EDR-by-default matching Mac AppSettings.swift.
/// </summary>
public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly AppPaths _paths;
    private AppSettingsData _data;

    public event Action<AppSettingsData>? Changed;

    public AppSettingsData Data => _data;

    public AppSettingsStore(AppPaths? paths = null)
    {
        _paths = paths ?? new AppPaths();
        _data = LoadOrDefault(_paths.SettingsPath);
    }

    public void Update(Func<AppSettingsData, AppSettingsData> transform)
    {
        var prev = _data;
        var next = transform(_data);
        // Exclusive HDR / EDR defaults rule
        if (next.HdrByDefault && !prev.HdrByDefault && next.EdrByDefault)
            next = next with { EdrByDefault = false };
        else if (next.EdrByDefault && !prev.EdrByDefault && next.HdrByDefault)
            next = next with { HdrByDefault = false };

        next = next with
        {
            UiScale = next.UiScale.Clamp(0.8, 1.5),
            PreviewLongEdge = next.PreviewLongEdge.Clamp(1024, 4096),
            BodySeed = Math.Max(1, next.BodySeed)
        };

        if (next == prev) return;
        SaveAtomic(_paths.SettingsPath, next);
        _data = next;
        Changed?.Invoke(next);
    }

    public string ResolveNewFrameFilm() => _data.NewFrameFilm ?? _data.LastFilm;
    public string ResolveNewFramePaper() => _data.NewFramePaper ?? _data.LastPaper;

    private static AppSettingsData LoadOrDefault(string path)
    {
        if (!File.Exists(path)) return new AppSettingsData();
        try
        {
            using var fs = File.OpenRead(path);
            return JsonSerializer.Deserialize<AppSettingsData>(fs, JsonOpts) ?? new AppSettingsData();
        }
        catch
        {
            return new AppSettingsData();
        }
    }

    internal static void SaveAtomic<T>(string path, T value)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        string json = JsonSerializer.Serialize(value, JsonOpts);
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }
}
