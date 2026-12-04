using SpektraLab.Core.Localization;

namespace SpektraLab.Core.Model;

public enum WireLayer
{
    Shoot,
    Print
}

public enum LeakKind
{
    Off,
    Back,
    Hinge,
    Corner,
    Wash,
    Spot,
    Baffle,
    Spill,
    Leader
}

public static class LeakKindExtensions
{
    public static string WireCode(this LeakKind k) => k switch
    {
        LeakKind.Off => "off",
        LeakKind.Back => "back",
        LeakKind.Hinge => "hinge",
        LeakKind.Corner => "corner",
        LeakKind.Wash => "wash",
        LeakKind.Spot => "spot",
        LeakKind.Baffle => "baffle",
        LeakKind.Spill => "spill",
        LeakKind.Leader => "leader",
        _ => "off"
    };

    public static string Label(this LeakKind k) => k switch
    {
        LeakKind.Off => Localizer.L("Off"),
        LeakKind.Back => Localizer.L("Door Seal"),
        LeakKind.Hinge => Localizer.L("Hinge"),
        LeakKind.Corner => Localizer.L("Corner"),
        LeakKind.Wash => Localizer.L("Felt Wash"),
        LeakKind.Spot => Localizer.L("Ruby Window"),
        LeakKind.Baffle => Localizer.L("Baffle"),
        LeakKind.Spill => Localizer.L("Spill"),
        LeakKind.Leader => Localizer.L("Leader"),
        _ => Localizer.L("Off")
    };

    public static bool IsMadeOn(this LeakKind k, FilmEdgeFormat cam) => k switch
    {
        LeakKind.Off => false,
        LeakKind.Spot => cam.Is120(),
        LeakKind.Baffle => !cam.IsCine(),
        LeakKind.Spill => cam.IsPerforated(),
        _ => true
    };
}

public sealed record LeakSettings
{
    public const double RateAlone = 1.0;
    public const double Front = 0.0;

    public LeakKind Kind { get; init; } = LeakKind.Off;
    public double Amount { get; init; } = 0.5;
    public int Seed { get; init; }
    public double Edge { get; init; }

    public bool EdgeOn => Edge > 0.0;
    public bool IsAtRest => Kind == LeakKind.Off && Math.Abs(Amount - 0.5) < 1e-6 && Seed == 0 && Edge <= 0.0;

    public List<(string Name, object Value, WireLayer Layer)> ToWire(FilmEdgeSettings edge, int bodySeed, int frameSeed)
    {
        var cam = edge.Effective ? edge.Format : FilmEdgeFormat.F135;
        bool kindDrawn = Kind != LeakKind.Off && Kind.IsMadeOn(cam);
        if (!kindDrawn && !EdgeOn) return [];

        var outList = new List<(string, object, WireLayer)>();
        if (kindDrawn)
        {
            outList.Add(("leak_kind", Kind.WireCode(), WireLayer.Shoot));
            outList.Add(("leak_amount", Amount.Clamp(0.0, 2.0), WireLayer.Shoot));
        }
        outList.Add(("leak_rate", RateAlone, WireLayer.Shoot));
        outList.Add(("leak_front", Front, WireLayer.Shoot));
        if (EdgeOn)
            outList.Add(("leak_edge", Edge.Clamp(0.0, 2.0), WireLayer.Shoot));
        if (Seed != 0)
            outList.Add(("leak_seed", (double)Seed, WireLayer.Shoot));

        if (!edge.Effective)
        {
            int body = edge.CameraSeed == 0 ? bodySeed : edge.CameraSeed;
            outList.Add(("overscan_format", cam.WireCode(), WireLayer.Shoot));
            outList.Add(("overscan_camera_seed", (double)body.Clamp(1, 999_999), WireLayer.Shoot));
            outList.Add(("overscan_frame_seed", (double)frameSeed.Clamp(1, 999_999), WireLayer.Shoot));
            outList.Add(("overscan_frame_number", (double)edge.FrameNumber.Clamp(0, 99), WireLayer.Shoot));
        }
        return outList;
    }
}

public enum SoftFilter
{
    BlackMist,
    WhiteMist,
    Glimmer,
    Bloom
}

public static class SoftFilterExtensions
{
    public static readonly double[] Strengths = [0.125, 0.25, 0.5, 1.0, 2.0];

    public static string WireCode(this SoftFilter f) => f switch
    {
        SoftFilter.BlackMist => "black_pro_mist",
        SoftFilter.WhiteMist => "pro_mist",
        SoftFilter.Glimmer => "glimmerglass",
        SoftFilter.Bloom => "cinebloom",
        _ => "black_pro_mist"
    };

    public static string Label(this SoftFilter f) => f switch
    {
        SoftFilter.BlackMist => Localizer.L("Black Mist"),
        SoftFilter.WhiteMist => Localizer.L("White Mist"),
        SoftFilter.Glimmer => Localizer.L("Glimmer"),
        SoftFilter.Bloom => Localizer.L("Bloom"),
        _ => ""
    };

    public static string StrengthText(double s) => s switch
    {
        0.125 => "1/8",
        0.25 => "1/4",
        0.5 => "1/2",
        _ => Math.Abs(s - Math.Round(s)) < 1e-6 ? ((int)Math.Round(s)).ToString() : $"{s:G2}"
    };
}

public enum LensCharacter
{
    Swirl,
    Petzval,
    Vintage,
    Toy
}

public readonly record struct LensPreset(
    double FieldCurvatureUm = 0,
    double AstigmatismUm = 0,
    double FieldExponent = 2.0,
    double SharpRadius = 0,
    double ComaUm = 0,
    double SphericalAmount = 0,
    double SphericalUm = 60.0,
    double LateralCaR = 0,
    double LateralCaB = 0,
    double LocaUm = 0,
    string LocaSign = "purple",
    double LocaHighlightGate = 1.0)
{
    public List<(string Name, object Value, WireLayer Layer)> ToWire(double amount)
    {
        double a = amount.Clamp(0.0, 1.0);
        return
        [
            ("lens_aberrations_active", true, WireLayer.Shoot),
            ("lens_field_curvature_um", (FieldCurvatureUm * a).Clamp(0.0, 120.0), WireLayer.Shoot),
            ("lens_astigmatism_um", (AstigmatismUm * a).Clamp(-120.0, 120.0), WireLayer.Shoot),
            ("lens_field_exponent", FieldExponent.Clamp(1.0, 4.0), WireLayer.Shoot),
            ("lens_sharp_radius", SharpRadius.Clamp(0.0, 0.8), WireLayer.Shoot),
            ("lens_coma_um", (ComaUm * a).Clamp(-150.0, 150.0), WireLayer.Shoot),
            ("lens_spherical_amount", (SphericalAmount * a).Clamp(0.0, 0.6), WireLayer.Shoot),
            ("lens_spherical_um", SphericalUm.Clamp(10.0, 400.0), WireLayer.Shoot),
            ("lens_lateral_ca_r", (LateralCaR * a).Clamp(-3.0, 3.0), WireLayer.Shoot),
            ("lens_lateral_ca_b", (LateralCaB * a).Clamp(-3.0, 3.0), WireLayer.Shoot),
            ("lens_loca_um", (LocaUm * a).Clamp(0.0, 30.0), WireLayer.Shoot),
            ("lens_loca_sign", LocaSign, WireLayer.Shoot),
            ("lens_loca_highlight_gate", LocaHighlightGate.Clamp(0.0, 1.0), WireLayer.Shoot)
        ];
    }
}

public static class LensCharacterExtensions
{
    public static LensPreset Preset(this LensCharacter ch) => ch switch
    {
        LensCharacter.Swirl => new(FieldCurvatureUm: 45, AstigmatismUm: 70, FieldExponent: 2, ComaUm: 25, SphericalAmount: 0.08, SphericalUm: 60),
        LensCharacter.Petzval => new(FieldCurvatureUm: 70, AstigmatismUm: 100, FieldExponent: 3, SharpRadius: 0.3),
        LensCharacter.Vintage => new(FieldCurvatureUm: 25, ComaUm: 60, SphericalAmount: 0.2, SphericalUm: 80),
        LensCharacter.Toy => new(FieldCurvatureUm: 35, SphericalAmount: 0.25, SphericalUm: 120, LateralCaR: 1.5, LateralCaB: -1.5, LocaUm: 10, LocaSign: "purple"),
        _ => default
    };

    public static string Label(this LensCharacter ch) => ch switch
    {
        LensCharacter.Swirl => Localizer.LAs("Swirl", "a lens"),
        LensCharacter.Petzval => Localizer.L("Petzval"),
        LensCharacter.Vintage => Localizer.LAs("Vintage", "a lens"),
        LensCharacter.Toy => Localizer.LAs("Toy", "a lens"),
        _ => ""
    };
}

public sealed record LensSettings
{
    public SoftFilter? Filter { get; init; }
    public double Strength { get; init; } = 0.5;
    public LensCharacter? Character { get; init; }
    public double Amount { get; init; } = 1.0;

    public bool IsOn => Filter != null || (FeatureFlags.LensCharacter && Character != null);
    public bool IsAtRest => Filter == null && Math.Abs(Strength - 0.5) < 1e-6 && Character == null && Math.Abs(Amount - 1.0) < 1e-6;

    public List<(string Name, object Value, WireLayer Layer)> ToWire()
    {
        var list = new List<(string, object, WireLayer)>();
        if (Filter.HasValue)
        {
            list.Add(("diffusion_filter_active", true, WireLayer.Shoot));
            list.Add(("diffusion_filter_family", Filter.Value.WireCode(), WireLayer.Shoot));
            list.Add(("diffusion_filter_strength", Strength.Clamp(0.0, 2.0), WireLayer.Shoot));
        }
        if (FeatureFlags.LensCharacter && Character.HasValue)
            list.AddRange(Character.Value.Preset().ToWire(Amount));
        return list;
    }
}
