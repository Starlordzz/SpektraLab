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

    public StockCatalog(IEnumerable<StockInfo> items)
    {
        var list = items.ToList();
        All = list;
        Films = list.Where(s => s.IsFilm).ToList();
        Papers = list.Where(s => s.IsPaper).ToList();
        _byId = list.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
    }

    public static StockCatalog LoadFromFile(string path)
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
        return new StockCatalog(items);
    }

    private static StockCatalog LoadDefault()
    {
        string? path = NativeLocator.FindAppResourceFile("StockCatalog.json");
        return path != null && File.Exists(path) ? LoadFromFile(path) : new StockCatalog([]);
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
                f.Id.Contains(term, StringComparison.OrdinalIgnoreCase));
        }
        return q.ToList();
    }
}
