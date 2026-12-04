namespace SpektraLab.Core.Storage;

/// <summary>
/// Injectable storage root layout (Trap 24 &amp; Trap 35: never writes sidecars beside source photos).
/// Defaults to <c>%LOCALAPPDATA%\SpektraLab\</c> in production and isolated temp dirs in tests.
/// </summary>
public sealed class AppPaths
{
    public string RootDirectory { get; }
    public string DatabasePath => Path.Combine(RootDirectory, "spektralab-library.db");
    public string SettingsPath => Path.Combine(RootDirectory, "settings.json");
    public string PresetsDirectory => Path.Combine(RootDirectory, "presets");
    public string OriginalsCopyDirectory => Path.Combine(RootDirectory, "originals");
    public string MasksDirectory => Path.Combine(RootDirectory, "masks");
    public string ThumbnailsDirectory => Path.Combine(RootDirectory, "thumbnails");
    public string FullRenderCacheDirectory => Path.Combine(RootDirectory, "full-renders");
    public string LutsDirectory => Path.Combine(RootDirectory, "luts");

    public AppPaths(string? customRoot = null)
    {
        RootDirectory = string.IsNullOrWhiteSpace(customRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpektraLab")
            : Path.GetFullPath(customRoot);
    }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(PresetsDirectory);
        Directory.CreateDirectory(OriginalsCopyDirectory);
        Directory.CreateDirectory(MasksDirectory);
        Directory.CreateDirectory(ThumbnailsDirectory);
        Directory.CreateDirectory(FullRenderCacheDirectory);
        Directory.CreateDirectory(LutsDirectory);
    }
}
