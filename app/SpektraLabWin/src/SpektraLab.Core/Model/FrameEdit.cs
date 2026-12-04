using SpektraLab.Core.Catalog;
using SpektraLab.Core.Localization;

namespace SpektraLab.Core.Model;

public enum PageResetScope
{
    FilmExposure,
    Format,
    Light,
    Curve,
    Colour,
    Lut,
    Enlarger,
    Placement,
    Decode,
    SceneCurve,
    Couplers,
    Effects,
    Preflash,
    Crop,
    FilmEdge,
    DateBack,
    Leak,
    Lens
}

/// <summary>
/// Copy/Paste settings clipboard groups matching Mac 2.5.0 SettingsClipboard.
/// </summary>
[Flags]
public enum ClipboardGroups
{
    None = 0,
    Film = 1 << 0,
    Paper = 1 << 1,
    Enlarger = 1 << 2,
    Effects = 1 << 3,
    Decode = 1 << 4,
    Geometry = 1 << 5,
    FilmEdge = 1 << 6,
    Light = 1 << 7,
    Curve = 1 << 8,
    Colour = 1 << 9,
    Lut = 1 << 10,
    Lens = 1 << 11,
    Leak = 1 << 12,
    All = Film | Paper | Enlarger | Effects | Decode | Geometry | FilmEdge | Light | Curve | Colour | Lut | Lens | Leak
}

public sealed record SettingsClip(
    ClipboardGroups Groups,
    FrameEdit SourceEdit);

/// <summary>
/// Complete non-destructive per-frame recipe matching Mac 2.5.0 FrameEdit (schema 5+).
/// </summary>
public sealed record FrameEdit
{
    public const int CurrentSchema = 5;

    public int SchemaVersion { get; init; } = CurrentSchema;
    public DecodeSettings Decode { get; init; } = new();
    public FilmParams Params { get; init; } = new();
    public Geometry Geometry { get; init; } = Model.Geometry.Default;
    public PrintCrop PrintCrop { get; init; } = PrintCrop.Identity;
    public FilmEdgeSettings FilmEdge { get; init; } = new();
    public DateBackSettings DateBack { get; init; } = new();
    public LeakSettings Leak { get; init; } = new();
    public LensSettings Lens { get; init; } = new();
    public Adjustments Adjustments { get; init; } = Model.Adjustments.Default;
    public LocalLayers Layers { get; init; } = LocalLayers.Empty;
    public List<RepairLayer> Repairs { get; init; } = [];
    public List<WatermarkPlacement> Watermarks { get; init; } = [];
    public double? SolvedEv { get; init; }
    public bool PlacementNeedsFit { get; init; }
    public int FrameSeed { get; init; } = 1;
    public bool FilmOff { get; init; }
    public bool? HdrChoice { get; init; }
    public double? HdrPeakStops { get; init; }

    public bool AppliesFilm => !FilmOff;

    public bool EffectiveHdr(bool hdrByDefault, bool edrByDefault, bool isSlide)
    {
        bool edr = Params.ResolveEdr(edrByDefault, false);
        if (HdrChoice.HasValue) return HdrChoice.Value && !edr;
        return hdrByDefault && !edr && (!isSlide || !AppliesFilm);
    }

    public bool HasActiveRepairs => Repairs.Any(r => r.Acts);

    public IReadOnlyList<RepairSpot> ActiveRepairSpots =>
        Repairs.Where(r => r.Acts).SelectMany(r => r.Spots).Take(RepairLayer.MaxRepairs).ToList();

    public static FrameEdit CreateBorn(
        string filmStock,
        string printStock,
        PixelSize photo,
        bool isRaw,
        int frameSeed = 1,
        StockCatalog? catalog = null)
    {
        var p = new FilmParams { PrintStock = printStock }
            .LoadFilm(filmStock, recommendPaper: false, catalog: catalog)
            .HeldToPhoto(photo);
        return new FrameEdit
        {
            Params = p,
            Decode = new DecodeSettings { LensCorrection = isRaw },
            FrameSeed = Math.Max(1, frameSeed)
        };
    }

    public FrameEdit ResetScope(PageResetScope scope, PixelSize photo, StockCatalog? catalog = null)
    {
        var def = new FrameEdit();
        return scope switch
        {
            PageResetScope.FilmExposure => this with { Params = Params with { ExposureCompensationEv = def.Params.ExposureCompensationEv, AutoExposure = def.Params.AutoExposure, AutoExposureMethod = def.Params.AutoExposureMethod } },
            PageResetScope.Format => this with { Params = Params.HeldToPhoto(photo) with { FilmFrame = def.Params.FilmFrame, FilmSide = def.Params.FilmSide, SideLengthMm = def.Params.SideLengthMm } },
            PageResetScope.Light => this with
            {
                Adjustments = Adjustments with
                {
                    Temperature = 0, Tint = 0, Exposure = 0, Contrast = 0, Brightness = 0,
                    Highlights = 0, Shadows = 0, Whites = 0, Blacks = 0, Saturation = 0, Vibrance = 0
                }
            },
            PageResetScope.Curve => this with { Adjustments = Adjustments with { Curves = new CurveSet() } },
            PageResetScope.Colour => this with
            {
                Adjustments = Adjustments with
                {
                    ColorBalance = new ColorBalanceSettings(),
                    ChannelMixer = new ChannelMixerSettings(),
                    Hsl = new HslSettings()
                }
            },
            PageResetScope.Lut => this with { Adjustments = Adjustments with { Lut = null } },
            PageResetScope.Enlarger => this with { Params = Params with { PrintBrightnessStops = 0, YFilterShift = 0, MFilterShift = 0, PreflashExposure = 0, PrintEffects = true, GlareActive = true } },
            PageResetScope.Placement => this with { Params = Params with { SceneLatitude = new SceneLatitudeSettings() } },
            PageResetScope.Decode => this with { Decode = Decode with { TemperatureAsShot = true, TintAsShot = true, Temperature = 5500, Tint = 0 } },
            PageResetScope.SceneCurve => this with { Params = Params with { SceneCurve = new CurveSet() } },
            PageResetScope.Couplers => this with { Params = Params with { Effects = Params.Effects with { CouplersActive = true, Couplers = 1.0 } } },
            PageResetScope.Effects => this with { Params = Params with { GrainActive = true, HalationActive = true, AntihalationRemoved = false, GlareActive = true, Effects = EffectStrengths.Default } },
            PageResetScope.Preflash => this with { Params = Params with { PreflashExposure = 0 } },
            PageResetScope.Crop => this with { Geometry = Model.Geometry.Default, PrintCrop = PrintCrop.Identity },
            PageResetScope.FilmEdge => this with { FilmEdge = def.FilmEdge with { CameraSeed = FilmEdge.CameraSeed } },
            PageResetScope.DateBack => this with { DateBack = def.DateBack },
            PageResetScope.Leak => this with { Leak = def.Leak },
            PageResetScope.Lens => this with { Lens = def.Lens, Adjustments = Adjustments with { VignetteAmount = 0, VignetteMidpoint = 50 } },
            _ => this
        };
    }

    public FrameEdit ApplyClip(SettingsClip clip, PixelSize photo)
    {
        var g = clip.Groups;
        var s = clip.SourceEdit;
        var next = this;
        if (g.HasFlag(ClipboardGroups.Film))
            next = next with { FilmOff = s.FilmOff, Params = next.Params with { FilmStock = s.Params.FilmStock, ExposureCompensationEv = s.Params.ExposureCompensationEv, AutoExposure = s.Params.AutoExposure, AutoExposureMethod = s.Params.AutoExposureMethod, SceneLatitude = s.Params.SceneLatitude, SceneCurve = s.Params.SceneCurve } };
        if (g.HasFlag(ClipboardGroups.Paper))
            next = next with { Params = next.Params with { PrintStock = s.Params.PrintStock, ScanFilm = s.Params.ScanFilm, DigitalIntermediate = s.Params.DigitalIntermediate, EdrChoice = s.Params.EdrChoice } };
        if (g.HasFlag(ClipboardGroups.Enlarger))
            next = next with { Params = next.Params with { PrintBrightnessStops = s.Params.PrintBrightnessStops, YFilterShift = s.Params.YFilterShift, MFilterShift = s.Params.MFilterShift, PreflashExposure = s.Params.PreflashExposure, PrintEffects = s.Params.PrintEffects } };
        if (g.HasFlag(ClipboardGroups.Effects))
            next = next with { Params = next.Params with { GrainActive = s.Params.GrainActive, HalationActive = s.Params.HalationActive, AntihalationRemoved = s.Params.AntihalationRemoved, GlareActive = s.Params.GlareActive, Effects = s.Params.Effects } };
        if (g.HasFlag(ClipboardGroups.Decode))
            next = next with { Decode = s.Decode };
        if (g.HasFlag(ClipboardGroups.Geometry))
            next = next with { Geometry = s.Geometry, PrintCrop = s.PrintCrop };
        if (g.HasFlag(ClipboardGroups.FilmEdge))
            next = next with { FilmEdge = s.FilmEdge, DateBack = s.DateBack };
        if (g.HasFlag(ClipboardGroups.Light))
            next = next with { Adjustments = next.Adjustments with { Temperature = s.Adjustments.Temperature, Tint = s.Adjustments.Tint, Exposure = s.Adjustments.Exposure, Contrast = s.Adjustments.Contrast, Brightness = s.Adjustments.Brightness, Highlights = s.Adjustments.Highlights, Shadows = s.Adjustments.Shadows, Whites = s.Adjustments.Whites, Blacks = s.Adjustments.Blacks, Saturation = s.Adjustments.Saturation, Vibrance = s.Adjustments.Vibrance } };
        if (g.HasFlag(ClipboardGroups.Curve))
            next = next with { Adjustments = next.Adjustments with { Curves = s.Adjustments.Curves } };
        if (g.HasFlag(ClipboardGroups.Colour))
            next = next with { Adjustments = next.Adjustments with { ColorBalance = s.Adjustments.ColorBalance, ChannelMixer = s.Adjustments.ChannelMixer, Hsl = s.Adjustments.Hsl } };
        if (g.HasFlag(ClipboardGroups.Lut))
            next = next with { Adjustments = next.Adjustments with { Lut = s.Adjustments.Lut } };
        if (g.HasFlag(ClipboardGroups.Lens))
            next = next with { Lens = s.Lens, Adjustments = next.Adjustments with { VignetteAmount = s.Adjustments.VignetteAmount, VignetteMidpoint = s.Adjustments.VignetteMidpoint } };
        if (g.HasFlag(ClipboardGroups.Leak))
            next = next with { Leak = s.Leak };
        return next with { Params = next.Params.HeldToPhoto(photo) };
    }
}
