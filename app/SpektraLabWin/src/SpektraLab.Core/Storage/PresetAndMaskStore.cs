using System.Text.Json;
using System.Text.Json.Serialization;
using SpektraLab.Core.Model;

namespace SpektraLab.Core.Storage;

public sealed record LookPreset
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public SettingsClip Clip { get; init; } = new(ClipboardGroups.All, new FrameEdit());
}

[Flags]
public enum EditPresetGroups
{
    Light = 1 << 0,
    Curve = 1 << 1,
    Colour = 1 << 2,
    Lut = 1 << 3,
    All = Light | Curve | Colour | Lut
}

public sealed record EditPreset
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public EditPresetGroups Groups { get; init; } = EditPresetGroups.All;
    public Adjustments Adjustments { get; init; } = Adjustments.Default;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public bool IsFavourite { get; init; }

    public Adjustments ApplyTo(Adjustments target)
    {
        var a = target;
        if (Groups.HasFlag(EditPresetGroups.Light))
        {
            a = a with
            {
                Temperature = Adjustments.Temperature,
                Tint = Adjustments.Tint,
                Exposure = Adjustments.Exposure,
                Contrast = Adjustments.Contrast,
                Brightness = Adjustments.Brightness,
                Highlights = Adjustments.Highlights,
                Shadows = Adjustments.Shadows,
                Whites = Adjustments.Whites,
                Blacks = Adjustments.Blacks,
                Saturation = Adjustments.Saturation,
                Vibrance = Adjustments.Vibrance,
                VignetteAmount = Adjustments.VignetteAmount,
                VignetteMidpoint = Adjustments.VignetteMidpoint
            };
        }
        if (Groups.HasFlag(EditPresetGroups.Curve))
            a = a with { Curves = Adjustments.Curves };
        if (Groups.HasFlag(EditPresetGroups.Colour))
            a = a with
            {
                ColorBalance = Adjustments.ColorBalance,
                ChannelMixer = Adjustments.ChannelMixer,
                Hsl = Adjustments.Hsl
            };
        if (Groups.HasFlag(EditPresetGroups.Lut))
            a = a with { Lut = Adjustments.Lut };
        return a;
    }
}

public sealed record ImportedLutAsset
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public string StoredFilePath { get; init; } = "";
    public LutEncoding Encoding { get; init; } = LutEncoding.DisplayP3;
    public DateTimeOffset AddedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Atomic JSON stores for Edit Combinations, Edit Presets, Export Recipes, Print Recipes,
/// Imported LUTs, and Watermarks under <see cref="AppPaths.PresetsDirectory"/>.
/// </summary>
public sealed class PresetAndMaskStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly AppPaths _paths;

    public PresetAndMaskStore(AppPaths? paths = null)
    {
        _paths = paths ?? new AppPaths();
        _paths.EnsureCreated();
    }

    public List<LookPreset> LoadLookPresets() =>
        LoadList<LookPreset>(Path.Combine(_paths.PresetsDirectory, "look-presets.json"));

    public void SaveLookPresets(IReadOnlyList<LookPreset> items) =>
        AppSettingsStore.SaveAtomic(Path.Combine(_paths.PresetsDirectory, "look-presets.json"), items);

    public List<EditPreset> LoadEditPresets() =>
        LoadList<EditPreset>(Path.Combine(_paths.PresetsDirectory, "edit-presets.json"));

    public void SaveEditPresets(IReadOnlyList<EditPreset> items) =>
        AppSettingsStore.SaveAtomic(Path.Combine(_paths.PresetsDirectory, "edit-presets.json"), items);

    public List<ExportRecipe> LoadExportRecipes() =>
        LoadList<ExportRecipe>(Path.Combine(_paths.PresetsDirectory, "export-recipes.json"));

    public void SaveExportRecipes(IReadOnlyList<ExportRecipe> items) =>
        AppSettingsStore.SaveAtomic(Path.Combine(_paths.PresetsDirectory, "export-recipes.json"), items);

    public List<PrintRecipe> LoadPrintRecipes()
    {
        var saved = LoadList<PrintRecipe>(Path.Combine(_paths.PresetsDirectory, "print-recipes.json"));
        return saved.Count > 0 ? saved : [.. PrintRecipe.BuiltIn];
    }

    public void SavePrintRecipes(IReadOnlyList<PrintRecipe> items) =>
        AppSettingsStore.SaveAtomic(Path.Combine(_paths.PresetsDirectory, "print-recipes.json"), items);

    public List<ImportedLutAsset> LoadLuts() =>
        LoadList<ImportedLutAsset>(Path.Combine(_paths.LutsDirectory, "luts.json"));

    public ImportedLutAsset ImportLutFile(string sourceCubePath, LutEncoding encoding = LutEncoding.DisplayP3)
    {
        var data = CubeLutParser.ParseFile(sourceCubePath);
        _paths.EnsureCreated();
        Guid id = Guid.NewGuid();
        string dst = Path.Combine(_paths.LutsDirectory, $"{id:N}_{Path.GetFileName(sourceCubePath)}");
        File.Copy(sourceCubePath, dst, overwrite: true);
        var asset = new ImportedLutAsset
        {
            Id = id,
            Name = data.Title,
            StoredFilePath = dst,
            Encoding = encoding,
            AddedAt = DateTimeOffset.UtcNow
        };
        var all = LoadLuts();
        all.Add(asset);
        AppSettingsStore.SaveAtomic(Path.Combine(_paths.LutsDirectory, "luts.json"), all);
        return asset;
    }

    public void DeleteLut(Guid id)
    {
        var all = LoadLuts();
        var item = all.FirstOrDefault(x => x.Id == id);
        if (item == null) return;
        all.Remove(item);
        AppSettingsStore.SaveAtomic(Path.Combine(_paths.LutsDirectory, "luts.json"), all);
        try { if (File.Exists(item.StoredFilePath)) File.Delete(item.StoredFilePath); } catch { }
    }

    public string SaveMaskPlaneU16(Guid layerId, ushort[] data)
    {
        _paths.EnsureCreated();
        string file = Path.Combine(_paths.MasksDirectory, $"{layerId:N}.u16");
        byte[] bytes = new byte[data.Length * sizeof(ushort)];
        Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
        string tmp = $"{file}.{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, file, overwrite: true);
        return file;
    }

    public ushort[]? LoadMaskPlaneU16(Guid layerId)
    {
        string file = Path.Combine(_paths.MasksDirectory, $"{layerId:N}.u16");
        if (!File.Exists(file)) return null;
        byte[] bytes = File.ReadAllBytes(file);
        var arr = new ushort[bytes.Length / sizeof(ushort)];
        Buffer.BlockCopy(bytes, 0, arr, 0, arr.Length * sizeof(ushort));
        return arr;
    }

    private static List<T> LoadList<T>(string path)
    {
        if (!File.Exists(path)) return [];
        try
        {
            using var fs = File.OpenRead(path);
            return JsonSerializer.Deserialize<List<T>>(fs, JsonOpts) ?? [];
        }
        catch
        {
            return [];
        }
    }
}
