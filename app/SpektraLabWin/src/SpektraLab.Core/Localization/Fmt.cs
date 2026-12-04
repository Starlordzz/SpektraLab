using System.Globalization;

namespace SpektraLab.Core.Localization;

public static class Fmt
{
    public const string Dot = "  ·  ";

    public static string Signed(double value, int decimals = 1, bool plusAtZero = false)
    {
        string body = Math.Abs(value).ToString($"F{decimals}", CultureInfo.InvariantCulture);
        if (double.TryParse(body, NumberStyles.Float, CultureInfo.InvariantCulture, out double rounded) && rounded == 0.0)
            return plusAtZero ? "±" + body : body;
        return (value < 0 ? "−" : "+") + body;
    }

    public static string Thousands(int n) => n.ToString("#,##0", CultureInfo.InvariantCulture);

    public static string Megapixels(double mp) => string.Create(CultureInfo.InvariantCulture, $"{mp:F1} MP");

    public static string Gigabytes(long bytes) =>
        string.Create(CultureInfo.InvariantCulture, $"{bytes / 1_073_741_824.0:F1} GB");

    public static string FileSize(long bytes)
    {
        double b = Math.Max(bytes, 0);
        if (b >= 1e9) return string.Create(CultureInfo.InvariantCulture, $"{b / 1e9:F1} GB");
        if (b >= 1e8) return string.Create(CultureInfo.InvariantCulture, $"{b / 1e6:F0} MB");
        if (b >= 1e6) return string.Create(CultureInfo.InvariantCulture, $"{b / 1e6:F1} MB");
        return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(b / 1e3, 1):F0} KB");
    }

    public static string Micrometres(double v) => string.Create(CultureInfo.InvariantCulture, $"{v:F1} µm");
    public static string Times(double v) => string.Create(CultureInfo.InvariantCulture, $"{v:F2}×");

    public static string Stamp(DateTimeOffset dt)
    {
        var local = dt.ToLocalTime();
        var lang = Localizer.Shared.Current;
        var culture = lang.ToCulture();
        string date = lang.WritesDatesWithYearFirst()
            ? local.ToString("yyyy年M月d日", culture)
            : local.ToString("d MMM yyyy", CultureInfo.GetCultureInfo("en-GB"));
        return $"{date} · {local:HH:mm}";
    }

    public static string LongStamp(DateTimeOffset dt)
    {
        var local = dt.ToLocalTime();
        var lang = Localizer.Shared.Current;
        var culture = lang.ToCulture();
        string date = lang.WritesDatesWithYearFirst()
            ? local.ToString("yyyy年M月d日 dddd", culture)
            : local.ToString("dddd d MMM yyyy", CultureInfo.GetCultureInfo("en-GB"));
        return $"{date} · {local:HH:mm}";
    }

    public static string DayName(DateTimeOffset dt, DateTimeOffset? nowOverride = null)
    {
        var now = (nowOverride ?? DateTimeOffset.Now).LocalDateTime.Date;
        var date = dt.ToLocalTime().DateTime.Date;
        if (date == now) return Localizer.L("Today");
        if (date == now.AddDays(-1)) return Localizer.L("Yesterday");
        return dt.ToLocalTime().ToString("dddd", Localizer.Shared.Current.ToCulture());
    }
}
