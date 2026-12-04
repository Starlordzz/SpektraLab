using System.Globalization;
using SpektraLab.Core.Catalog;
using SpektraLab.Core.Localization;

namespace SpektraLab.Core.Model;

public enum ExposureMethod
{
    Balanced,
    Center,
    ProtectHighlights,
    ProtectShadows
}

public static class ExposureMethodExtensions
{
    public static string WireCode(this ExposureMethod m) => m switch
    {
        ExposureMethod.Balanced => "balanced",
        ExposureMethod.Center => "center",
        ExposureMethod.ProtectHighlights => "protect_highlights",
        ExposureMethod.ProtectShadows => "protect_shadows",
        _ => "balanced"
    };

    public static string Title(this ExposureMethod m) => m switch
    {
        ExposureMethod.Balanced => Localizer.L("Balanced"),
        ExposureMethod.Center => Localizer.L("Centre"),
        ExposureMethod.ProtectHighlights => Localizer.L("Protect highlights"),
        ExposureMethod.ProtectShadows => Localizer.L("Protect shadows"),
        _ => Localizer.L("Balanced")
    };

    public static ExposureMethod? FromWire(string? wire) => wire switch
    {
        "balanced" => ExposureMethod.Balanced,
        "center" => ExposureMethod.Center,
        "protect_highlights" => ExposureMethod.ProtectHighlights,
        "protect_shadows" => ExposureMethod.ProtectShadows,
        _ => null
    };
}

public sealed record ContrastMaskSettings
{
    public bool Active { get; init; }
    public double Highlights { get; init; }
    public double Shadows { get; init; }
    public double Core { get; init; } = 1.0;
    public double Scale { get; init; } = 0.03;
    public string Scheme { get; init; } = "gaussian";
}

public sealed record SceneLatitudeSettings
{
    public double HighlightPullBack { get; init; }
    public double ShadowPullBack { get; init; }
    public double ShadowPercentile { get; init; } = 0.1;
    public double HighlightPercentile { get; init; } = 99.9;

    public bool Active { get; init; }
    public string Norm { get; init; } = "power";
    public double HighlightKnee { get; init; } = 2.0;
    public double HighlightRoom { get; init; }
    public double ShadowKnee { get; init; } = -2.0;
    public double ShadowRoom { get; init; }
    public double Rolloff { get; init; } = 2.0;
    public double MaxLift { get; init; } = 4.0;
}

public sealed record EffectStrengths
{
    public double Grain { get; init; } = 1.0;
    public double GrainSoftnessUm { get; init; }
    public bool GrainLayered { get; init; } = true;
    public double Halation { get; init; } = 1.0;
    public double Scatter { get; init; } = 1.0;
    public bool CouplersActive { get; init; } = true;
    public double Couplers { get; init; } = 1.0;
    public double Glare { get; init; } = 1.0;

    public static EffectStrengths Default => new();
}

/// <summary>
/// Film and paper parameters sent to the SpektraLab engine matching Mac 2.5.0 FilmParams.swift &amp; params.cpp.
/// </summary>
public sealed record FilmParams
{
    public const double FilterShiftCC = 40.0;
    public const double PreflashMax = 0.2;
    public const double SceneCurveStops = 8.0;
    public const int SceneCurveSamples = 129;

    public string FilmStock { get; init; } = "kodak_portra_400";
    public string PrintStock { get; init; } = "kodak_supra_endura";

    public double ExposureCompensationEv { get; init; }
    public string? AutoExposureMethod { get; init; } = "balanced";
    public bool AutoExposure { get; init; }

    public double FilmFormatMm { get; init; } = 36.0;
    public string FilmFrame { get; init; } = "135";
    public FilmSide FilmSide { get; init; } = FilmSide.Short;
    public double SideLengthMm { get; init; } = 24.0;

    public bool GrainActive { get; init; } = true;
    public bool HalationActive { get; init; } = true;
    public bool AntihalationRemoved { get; init; }

    public double PrintBrightnessStops { get; init; }
    public double YFilterShift { get; init; }
    public double MFilterShift { get; init; }
    public bool GlareActive { get; init; } = true;
    public bool ScanFilm { get; init; }
    public bool DigitalIntermediate { get; init; }

    public bool? EdrChoice { get; init; }
    public double PreflashExposure { get; init; }
    public ContrastMaskSettings ContrastMask { get; init; } = new();
    public SceneLatitudeSettings SceneLatitude { get; init; } = new();
    public SceneLatitudeSettings SceneLatitudeOther { get; init; } = new();
    public bool PlacementIsRight { get; init; }
    public double PairSplit { get; init; }
    public CurveSet SceneCurve { get; init; } = new();
    public EffectStrengths Effects { get; init; } = EffectStrengths.Default;
    public bool PrintEffects { get; init; } = true;

    public bool ResolveEdr(bool edrByDefault, bool hdrActive) =>
        EdrChoice ?? (edrByDefault && !hdrActive);

    public bool EffectiveExtendedDynamicRange(bool edrByDefault, bool hdrActive, bool isSlide) =>
        ResolveEdr(edrByDefault, hdrActive) && !EffectiveScanFilm(isSlide) && !DigitalIntermediate;

    public bool EffectiveScanFilm(bool isSlide) => ScanFilm || isSlide;

    public static double PrintExposureWire(double stops) =>
        Math.Pow(2.0, -stops).Clamp(0.05, 20.0);

    public string SceneCurveWire
    {
        get
        {
            if (SceneCurve.IsIdentity) return string.Empty;
            var all = new List<string>(5 * SceneCurveSamples);
            foreach (var ch in new[] { CurveChannel.Rgb, CurveChannel.Luma, CurveChannel.R, CurveChannel.G, CurveChannel.B })
            {
                foreach (double v in SceneCurve.Table(ch, SceneCurveSamples))
                    all.Add(v.ToString("F5", CultureInfo.InvariantCulture));
            }
            return string.Join(",", all);
        }
    }

    public FilmParams LoadFilm(string newFilmId, bool recommendPaper = false, StockCatalog? catalog = null)
    {
        var cat = catalog ?? StockCatalog.Shared;
        bool slide = cat.IsSlide(newFilmId);
        string print = recommendPaper && !slide ? cat.RecommendedPaper(newFilmId, PrintStock) : PrintStock;
        return this with
        {
            FilmStock = newFilmId,
            PrintStock = print,
            ScanFilm = slide ? false : ScanFilm
        };
    }

    public FilmParams HeldToPhoto(PixelSize photo)
    {
        double aspect = photo.Width > 0 && photo.Height > 0
            ? Math.Max(photo.Width, photo.Height) / (double)Math.Min(photo.Width, photo.Height)
            : 1.5;
        double longMm = FilmSide == FilmSide.Short
            ? SideLengthMm * aspect
            : SideLengthMm;
        return this with { FilmFormatMm = longMm.Clamp(3.0, 300.0) };
    }
}
