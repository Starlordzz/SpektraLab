using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SpektraLab.Core.Interop;

namespace SpektraLab.Core.Localization;

public enum AppLanguage
{
    English,
    Simplified,
    Traditional,
    Japanese
}

public static class AppLanguageExtensions
{
    public static string WireCode(this AppLanguage lang) => lang switch
    {
        AppLanguage.English => "en",
        AppLanguage.Simplified => "zh-Hans",
        AppLanguage.Traditional => "zh-Hant",
        AppLanguage.Japanese => "ja",
        _ => "en"
    };

    public static string OwnName(this AppLanguage lang) => lang switch
    {
        AppLanguage.English => "English",
        AppLanguage.Simplified => "简体中文",
        AppLanguage.Traditional => "繁體中文",
        AppLanguage.Japanese => "日本語",
        _ => "English"
    };

    public static bool IsChinese(this AppLanguage lang) =>
        lang is AppLanguage.Simplified or AppLanguage.Traditional;

    public static bool WritesDatesWithYearFirst(this AppLanguage lang) =>
        lang != AppLanguage.English;

    public static CultureInfo ToCulture(this AppLanguage lang) => lang switch
    {
        AppLanguage.Simplified => CultureInfo.GetCultureInfo("zh-Hans"),
        AppLanguage.Traditional => CultureInfo.GetCultureInfo("zh-Hant"),
        AppLanguage.Japanese => CultureInfo.GetCultureInfo("ja-JP"),
        _ => CultureInfo.GetCultureInfo("en-GB")
    };

    public static AppLanguage FromCode(string? code) => code?.ToLowerInvariant() switch
    {
        "zh-hans" or "zh_hans" => AppLanguage.Simplified,
        "zh-hant" or "zh_hant" => AppLanguage.Traditional,
        "ja" or "ja-jp" => AppLanguage.Japanese,
        _ => AppLanguage.English
    };

    public static AppLanguage Derived(IEnumerable<string> preferredTags)
    {
        foreach (string raw in preferredTags)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string[] parts = raw.Replace('_', '-').Split('-', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.ToLowerInvariant()).ToArray();
            if (parts.Length == 0) continue;
            string lang = parts[0];
            if (lang == "en") return AppLanguage.English;
            if (lang == "ja") return AppLanguage.Japanese;
            if (lang is not ("zh" or "yue" or "wuu" or "cmn")) continue;
            if (parts.Contains("hant")) return AppLanguage.Traditional;
            if (parts.Contains("hans")) return AppLanguage.Simplified;
            if (parts.Any(p => p is "tw" or "hk" or "mo")) return AppLanguage.Traditional;
            return lang == "yue" ? AppLanguage.Traditional : AppLanguage.Simplified;
        }
        return AppLanguage.English;
    }
}

/// <summary>
/// Four-language localization hub backed by compiled JSON string tables extracted from Mac 2.5.0.
/// Supports English bypass, disambiguated <c>context</c> keys, and Cocoa printf placeholders.
/// </summary>
public sealed partial class Localizer : INotifyPropertyChanged
{
    public static Localizer Shared { get; } = new();

    private readonly object _lock = new();
    private AppLanguage _current = AppLanguage.English;
    private Dictionary<AppLanguage, Dictionary<string, string>> _tables = new();

    [GeneratedRegex(@"%(?:(?<pos>\d+)\$)?(?<flags>[-+ 0#']*)?(?<width>\d+)?(?:\.(?<prec>\d+))?(?:ll|l|z|h)?(?<spec>[@difsugGxX%])", RegexOptions.Compiled)]
    private static partial Regex PrintfTokenRegex();

    public event Action<AppLanguage>? LanguageChanged;
    public event PropertyChangedEventHandler? PropertyChanged;

    public AppLanguage Current
    {
        get { lock (_lock) return _current; }
        set
        {
            bool changed;
            lock (_lock)
            {
                changed = _current != value;
                _current = value;
                if (changed && value != AppLanguage.English && !_tables.ContainsKey(value))
                    LoadTableUnsafe(value);
            }
            if (changed)
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Current)));
                LanguageChanged?.Invoke(value);
            }
        }
    }

    public static void SetSystemDefaultLanguage()
    {
        Shared.Current = AppLanguageExtensions.Derived([
            CultureInfo.CurrentUICulture.Name,
            CultureInfo.InstalledUICulture.Name
        ]);
    }

    public string Get(string key, string? context = null, params object?[] args)
    {
        AppLanguage lang;
        Dictionary<string, string>? table = null;
        lock (_lock)
        {
            lang = _current;
            if (lang != AppLanguage.English || key.StartsWith("Windows.", StringComparison.Ordinal))
            {
                if (!_tables.TryGetValue(lang, out table))
                {
                    LoadTableUnsafe(lang);
                    _tables.TryGetValue(lang, out table);
                }
            }
        }

        string template = key;
        if (table != null)
        {
            if (context != null && table.TryGetValue($"{key} {{{context}}}", out string? ctxVal) && !string.IsNullOrEmpty(ctxVal))
                template = ctxVal;
            else if (table.TryGetValue(key, out string? plainVal) && !string.IsNullOrEmpty(plainVal))
                template = plainVal;
        }

        return args.Length == 0 ? template : FormatCocoaPrintf(template, args);
    }

    public static string L(string key, params object?[] args) => Shared.Get(key, null, args);
    public static string LAs(string key, string context, params object?[] args) => Shared.Get(key, context, args);

    public IReadOnlyDictionary<string, string> TableFor(AppLanguage lang)
    {
        lock (_lock)
        {
            if (!_tables.TryGetValue(lang, out var t))
            {
                LoadTableUnsafe(lang);
                _tables.TryGetValue(lang, out t);
            }
            return t ?? new Dictionary<string, string>();
        }
    }

    private void LoadTableUnsafe(AppLanguage lang)
    {
        string file = $"Strings.{lang.WireCode()}.json";
        string? path = NativeLocator.FindAppResourceFile(file);
        if (path == null)
        {
            _tables[lang] = new Dictionary<string, string>();
            return;
        }
        try
        {
            using var stream = File.OpenRead(path);
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
            _tables[lang] = dict ?? new Dictionary<string, string>();
        }
        catch
        {
            _tables[lang] = new Dictionary<string, string>();
        }
    }

    private static string FormatCocoaPrintf(string template, object?[] args)
    {
        int nextIndex = 0;
        return PrintfTokenRegex().Replace(template, m =>
        {
            string spec = m.Groups["spec"].Value;
            if (spec == "%") return "%";

            int idx = m.Groups["pos"].Success
                ? int.Parse(m.Groups["pos"].Value, CultureInfo.InvariantCulture) - 1
                : nextIndex++;

            if (idx < 0 || idx >= args.Length) return m.Value;
            object? val = args[idx];

            switch (spec)
            {
                case "@":
                case "s":
                    return val switch
                    {
                        null => string.Empty,
                        IFormattable f when val is double or float or int or long => f.ToString(null, CultureInfo.InvariantCulture),
                        _ => val.ToString() ?? string.Empty
                    };
                case "d":
                case "i":
                    return Convert.ToInt64(val ?? 0, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                case "u":
                    return Convert.ToUInt64(val ?? 0, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                case "x":
                    return Convert.ToUInt64(val ?? 0, CultureInfo.InvariantCulture).ToString("x", CultureInfo.InvariantCulture);
                case "X":
                    return Convert.ToUInt64(val ?? 0, CultureInfo.InvariantCulture).ToString("X", CultureInfo.InvariantCulture);
                case "f":
                case "g":
                case "G":
                    double d = Convert.ToDouble(val ?? 0.0, CultureInfo.InvariantCulture);
                    if (m.Groups["prec"].Success && int.TryParse(m.Groups["prec"].Value, CultureInfo.InvariantCulture, out int prec))
                    {
                        string fmt = (spec == "g" ? "G" : "F") + prec.ToString(CultureInfo.InvariantCulture);
                        return d.ToString(fmt, CultureInfo.InvariantCulture);
                    }
                    return d.ToString(spec == "g" ? "G6" : "F6", CultureInfo.InvariantCulture);
                default:
                    return val?.ToString() ?? string.Empty;
            }
        });
    }
}
