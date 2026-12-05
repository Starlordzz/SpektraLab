using System.Text.Json;
using System.Text.Json.Serialization;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Localization;

namespace SpektraLab.Core.Catalog;

public enum StockCategory
{
    All,
    ColourNegative,
    Slide,
    BlackAndWhite,
    Cine
}

public sealed class StockInfo
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("shortName")] public string ShortName { get; init; } = "";
    [JsonPropertyName("kind")] public string Kind { get; init; } = "";
    [JsonPropertyName("stage")] public string Stage { get; init; } = "filming";
    [JsonPropertyName("use")] public string Use { get; init; } = "still";
    [JsonPropertyName("type")] public string Type { get; init; } = "negative";
    [JsonPropertyName("targetPrint")] public string? TargetPrint { get; init; }
    [JsonPropertyName("iso")] public int? Iso { get; init; }
    [JsonPropertyName("swatch")] public string Swatch { get; init; } = "#888888";
    [JsonPropertyName("monochrome")] public bool Monochrome { get; init; }
    [JsonPropertyName("grain")] public double? Grain { get; init; }
    [JsonPropertyName("neutralPack")] public double[]? NeutralPack { get; init; }
    [JsonPropertyName("gauges")] public string[]? Gauges { get; init; }

    public bool IsFilm => Stage == "filming";
    public bool IsPaper => Stage == "printing";
    public bool IsSlide => IsFilm && Type == "positive";
    public bool IsCine => Use == "cine";
    public bool IsBlackAndWhite => Monochrome || Kind.Contains("b&w", StringComparison.OrdinalIgnoreCase);

    public StockCategory FilmCategory =>
        IsSlide ? StockCategory.Slide :
        IsBlackAndWhite ? StockCategory.BlackAndWhite :
        IsCine ? StockCategory.Cine :
        StockCategory.ColourNegative;

    [JsonIgnore]
    public string LocalizedDescription => StockCatalog.Shared.Description(Id);

    [JsonIgnore]
    public string TooltipText =>
        string.IsNullOrEmpty(LocalizedDescription) ? Name : $"{Name}\n{LocalizedDescription}";
}

/// <summary>
/// Full catalogue of films (negative, slide, cine, B&amp;W) and papers matching Mac 2.5.0 StockCatalog.json.
/// </summary>
public sealed class StockCatalog
{
    public static StockCatalog Shared { get; } = LoadDefault();

    public IReadOnlyList<StockInfo> All { get; }
    public IReadOnlyList<StockInfo> Films { get; }
    public IReadOnlyList<StockInfo> Papers { get; }

    private readonly Dictionary<string, StockInfo> _byId;
    private readonly Dictionary<string, Dictionary<string, string>> _descriptions;

    public IReadOnlyCollection<string> DescribedStockIds => _descriptions.Keys;

    public StockCatalog(
        IEnumerable<StockInfo> items,
        Dictionary<string, Dictionary<string, string>>? descriptions = null)
    {
        var list = items.ToList();
        All = list;
        Films = list.Where(s => s.IsFilm).ToList();
        Papers = list.Where(s => s.IsPaper).ToList();
        _byId = list.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        _descriptions = descriptions ?? LoadDescriptions(NativeLocator.FindAppResourceFile("StockDescriptions.json"));
    }

    public static StockCatalog LoadFromFile(string path, string? descriptionsPath = null)
    {
        using var fs = File.OpenRead(path);
        using var doc = JsonDocument.Parse(fs);
        JsonElement arrayEl = default;
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            arrayEl = doc.RootElement;
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Array)
                {
                    arrayEl = prop.Value;
                    break;
                }
            }
        }
        var items = arrayEl.ValueKind == JsonValueKind.Array
            ? JsonSerializer.Deserialize<List<StockInfo>>(arrayEl.GetRawText()) ?? []
            : [];
        var descs = descriptionsPath != null
            ? LoadDescriptions(descriptionsPath)
            : LoadDescriptions(NativeLocator.FindAppResourceFile("StockDescriptions.json"));
        return new StockCatalog(items, descs);
    }

    private static Dictionary<string, Dictionary<string, string>> LoadDescriptions(string? path)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return result;
        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(
                File.ReadAllText(path));
            if (raw != null)
            {
                foreach (var (id, langs) in raw)
                {
                    result[id] = new Dictionary<string, string>(langs, StringComparer.OrdinalIgnoreCase);
                }
            }
        }
        catch
        {
            // Keep catalog usable even if an external descriptions file is malformed.
        }
        return result;
    }

    private static StockCatalog LoadDefault()
    {
        string? path = NativeLocator.FindAppResourceFile("StockCatalog.json");
        string? descPath = NativeLocator.FindAppResourceFile("StockDescriptions.json");
        return path != null && File.Exists(path)
            ? LoadFromFile(path, descPath)
            : new StockCatalog([], LoadDescriptions(descPath));
    }

    public bool HasDescription(string id, AppLanguage language)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        return _descriptions.TryGetValue(id, out var langs) &&
               langs.TryGetValue(language.WireCode(), out var txt) &&
               !string.IsNullOrWhiteSpace(txt);
    }

    public string Description(string? id, AppLanguage? language = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return "";
        if (_descriptions.TryGetValue(id, out var langs))
        {
            string code = (language ?? Localizer.Shared.Current).WireCode();
            if (langs.TryGetValue(code, out var localized) && !string.IsNullOrWhiteSpace(localized))
                return localized;
            if (langs.TryGetValue("en", out var enText) && !string.IsNullOrWhiteSpace(enText))
                return enText;
        }
        if (Stock(id) is { } stock)
        {
            return stock.Iso is { } iso ? $"ISO {iso} · {stock.Kind}" : stock.Kind;
        }
        return "";
    }

    public StockInfo? Stock(string? id) =>
        id != null && _byId.TryGetValue(id, out var s) ? s : null;

    public bool IsSlide(string? filmId) => Stock(filmId)?.IsSlide ?? false;
    public bool IsBlackAndWhite(string? filmId) => Stock(filmId)?.IsBlackAndWhite ?? false;
    public bool IsSilverPair(string? filmId, string? printId) =>
        IsBlackAndWhite(filmId) && (Stock(printId)?.Monochrome ?? false);

    public string RecommendedPaper(string? filmId, string fallback = "kodak_supra_endura")
    {
        var film = Stock(filmId);
        if (film == null || film.IsSlide) return fallback;
        return !string.IsNullOrEmpty(film.TargetPrint) && _byId.ContainsKey(film.TargetPrint)
            ? film.TargetPrint
            : fallback;
    }

    public string? WhyNotPrinted(string? filmId, bool scanFilm, bool digitalIntermediate)
    {
        if (IsSlide(filmId))
            return Localizer.L("Slide film has a positive image and is scanned directly rather than printed.");
        if (scanFilm)
            return Localizer.L("Positive / No print profile scans the developed film directly.");
        if (digitalIntermediate)
            return Localizer.L("Digital Intermediate reads negative printing density directly into Cineon log.");
        return null;
    }

    public string PairText(string filmId, string printId, bool scanFilm, bool digitalIntermediate)
    {
        string filmName = Stock(filmId)?.ShortName ?? filmId;
        if (IsSlide(filmId) || scanFilm)
            return $"{filmName} · {Localizer.L("scanned")}";
        if (digitalIntermediate)
            return $"{filmName} · {Localizer.L("Digital Intermediate")}";
        string paperName = Stock(printId)?.ShortName ?? printId;
        return $"{filmName} · {paperName}";
    }

    public IReadOnlyList<StockInfo> SearchFilms(string? query, StockCategory category = StockCategory.All)
    {
        IEnumerable<StockInfo> q = Films;
        if (category != StockCategory.All)
            q = q.Where(f => f.FilmCategory == category);
        if (!string.IsNullOrWhiteSpace(query))
        {
            string term = query.Trim();
            q = q.Where(f =>
                f.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                f.ShortName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                f.Id.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                Description(f.Id).Contains(term, StringComparison.OrdinalIgnoreCase));
        }
        return q.ToList();
    }
}
