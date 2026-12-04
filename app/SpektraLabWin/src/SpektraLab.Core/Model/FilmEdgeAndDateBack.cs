using System.Globalization;
using SpektraLab.Core.Localization;

namespace SpektraLab.Core.Model;

public enum FilmEdgeFormat
{
    F135,
    Half,
    F645,
    F6x6,
    F6x7,
    F6x8,
    F6x9,
    Xpan,
    Sprocket135,
    F6x12,
    F6x17,
    Super8,
    Cine16,
    Cine35,
    Cine65,
    Cine65x15
}

public enum FilmEdgeView { Strip, Filed }
public enum FilmEdgeGate { Auto, Square, Rounded, Eared, Kicked, Shouldered }
public enum FilmEdgeHoles { Black, White }
public enum FilmEdgePerforation { None, Ks65 }

public static class FilmEdgeFormatExtensions
{
    public static readonly FilmEdgeFormat[] All =
    [
        FilmEdgeFormat.F135, FilmEdgeFormat.Half, FilmEdgeFormat.F645, FilmEdgeFormat.F6x6,
        FilmEdgeFormat.F6x7, FilmEdgeFormat.F6x8, FilmEdgeFormat.F6x9, FilmEdgeFormat.Xpan,
        FilmEdgeFormat.Sprocket135, FilmEdgeFormat.F6x12, FilmEdgeFormat.F6x17,
        FilmEdgeFormat.Super8, FilmEdgeFormat.Cine16, FilmEdgeFormat.Cine35,
        FilmEdgeFormat.Cine65, FilmEdgeFormat.Cine65x15
    ];

    public static string WireCode(this FilmEdgeFormat f) => f switch
    {
        FilmEdgeFormat.F135 => "135",
        FilmEdgeFormat.Half => "half",
        FilmEdgeFormat.F645 => "645",
        FilmEdgeFormat.F6x6 => "6x6",
        FilmEdgeFormat.F6x7 => "6x7",
        FilmEdgeFormat.F6x8 => "6x8",
        FilmEdgeFormat.F6x9 => "6x9",
        FilmEdgeFormat.Xpan => "xpan",
        FilmEdgeFormat.Sprocket135 => "135_full",
        FilmEdgeFormat.F6x12 => "6x12",
        FilmEdgeFormat.F6x17 => "6x17",
        FilmEdgeFormat.Super8 => "super8",
        FilmEdgeFormat.Cine16 => "16mm",
        FilmEdgeFormat.Cine35 => "35mm",
        FilmEdgeFormat.Cine65 => "65mm",
        FilmEdgeFormat.Cine65x15 => "65mm_15p",
        _ => "135"
    };

    public static string Label(this FilmEdgeFormat f) => f switch
    {
        FilmEdgeFormat.F135 => "135 (35 mm)",
        FilmEdgeFormat.Half => "Half Frame",
        FilmEdgeFormat.F645 => "645",
        FilmEdgeFormat.F6x6 => "6×6",
        FilmEdgeFormat.F6x7 => "6×7",
        FilmEdgeFormat.F6x8 => "6×8",
        FilmEdgeFormat.F6x9 => "6×9",
        FilmEdgeFormat.Xpan => "XPan (65×24)",
        FilmEdgeFormat.Sprocket135 => "135 Full Width",
        FilmEdgeFormat.F6x12 => "6×12",
        FilmEdgeFormat.F6x17 => "6×17",
        FilmEdgeFormat.Super8 => "Super 8",
        FilmEdgeFormat.Cine16 => "16 mm Cine",
        FilmEdgeFormat.Cine35 => "35 mm Cine",
        FilmEdgeFormat.Cine65 => "65 mm 5-perf",
        FilmEdgeFormat.Cine65x15 => "65 mm 15-perf",
        _ => "135"
    };

    public static double AlongMm(this FilmEdgeFormat f) => f switch
    {
        FilmEdgeFormat.F135 => 36.25,
        FilmEdgeFormat.Half => 18.0,
        FilmEdgeFormat.F645 => 41.5,
        FilmEdgeFormat.F6x6 => 56.0,
        FilmEdgeFormat.F6x7 => 69.5,
        FilmEdgeFormat.F6x8 => 76.0,
        FilmEdgeFormat.F6x9 => 84.0,
        FilmEdgeFormat.Xpan => 65.0,
        FilmEdgeFormat.Sprocket135 => 72.0,
        FilmEdgeFormat.F6x12 => 112.0,
        FilmEdgeFormat.F6x17 => 168.0,
        FilmEdgeFormat.Super8 => 4.01,
        FilmEdgeFormat.Cine16 => 7.50,
        FilmEdgeFormat.Cine35 => 18.67,
        FilmEdgeFormat.Cine65 => 23.01,
        FilmEdgeFormat.Cine65x15 => 70.41,
        _ => 36.25
    };

    public static double AcrossMm(this FilmEdgeFormat f) => f switch
    {
        FilmEdgeFormat.F135 => 24.0,
        FilmEdgeFormat.Half => 24.0,
        FilmEdgeFormat.F645 => 56.0,
        FilmEdgeFormat.F6x6 => 56.0,
        FilmEdgeFormat.F6x7 => 56.0,
        FilmEdgeFormat.F6x8 => 56.0,
        FilmEdgeFormat.F6x9 => 56.0,
        FilmEdgeFormat.Xpan => 24.0,
        FilmEdgeFormat.Sprocket135 => 36.0,
        FilmEdgeFormat.F6x12 => 56.0,
        FilmEdgeFormat.F6x17 => 56.0,
        FilmEdgeFormat.Super8 => 5.79,
        FilmEdgeFormat.Cine16 => 10.26,
        FilmEdgeFormat.Cine35 => 24.92,
        FilmEdgeFormat.Cine65 => 52.63,
        FilmEdgeFormat.Cine65x15 => 52.63,
        _ => 24.0
    };

    public static bool IsPerforated(this FilmEdgeFormat f) =>
        f is FilmEdgeFormat.F135 or FilmEdgeFormat.Half or FilmEdgeFormat.Xpan or FilmEdgeFormat.Sprocket135;

    public static bool IsCine(this FilmEdgeFormat f) =>
        f is FilmEdgeFormat.Super8 or FilmEdgeFormat.Cine16 or FilmEdgeFormat.Cine35 or FilmEdgeFormat.Cine65 or FilmEdgeFormat.Cine65x15;

    public static bool Is120(this FilmEdgeFormat f) => !f.IsPerforated() && !f.IsCine();

    public static string Gauge(this FilmEdgeFormat f) => f switch
    {
        FilmEdgeFormat.Super8 => "S8",
        FilmEdgeFormat.Cine16 => "16",
        FilmEdgeFormat.Cine35 => "35",
        FilmEdgeFormat.Cine65 or FilmEdgeFormat.Cine65x15 => "65",
        _ => f.IsPerforated() ? "135" : "120"
    };

    public static FilmEdgeView? FixedView(this FilmEdgeFormat f) =>
        f == FilmEdgeFormat.Sprocket135 || f.IsCine() ? FilmEdgeView.Strip : null;

    public static bool RunsDown(this FilmEdgeFormat f, PixelSize frame)
    {
        double w = Math.Max(frame.Width, 1);
        double h = Math.Max(frame.Height, 1);
        double across = f.AcrossMm();
        double px = Math.Max(f.AlongMm(), across) / Math.Max(w, h);
        return Math.Abs(w * px - across) < Math.Abs(h * px - across) && Math.Abs(w - h) * px > 1e-6;
    }

    public static bool DrawsDateFace(this FilmEdgeFormat f, DateBackFace face) => face switch
    {
        DateBackFace.Lcd or DateBackFace.Dots => f is FilmEdgeFormat.F135 or FilmEdgeFormat.Half or FilmEdgeFormat.Xpan or FilmEdgeFormat.F645,
        DateBackFace.Data => f is FilmEdgeFormat.F135 or FilmEdgeFormat.Half or FilmEdgeFormat.F645,
        DateBackFace.Perfs => f is FilmEdgeFormat.F135 or FilmEdgeFormat.Half,
        _ => false
    };
}

public sealed record FilmEdgeSettings
{
    public bool Active { get; init; }
    public FilmEdgeFormat Format { get; init; } = FilmEdgeFormat.F135;
    public FilmEdgeView Mode { get; init; } = FilmEdgeView.Strip;
    public FilmEdgeGate Gate { get; init; } = FilmEdgeGate.Auto;
    public FilmEdgeHoles Holes { get; init; } = FilmEdgeHoles.Black;
    public FilmEdgePerforation Perforation { get; init; } = FilmEdgePerforation.None;
    public int CameraSeed { get; init; } = 19;
    public int FrameNumber { get; init; } = 1;
    public double Fog { get; init; }
    public double Leaks { get; init; }
    public int Turn { get; init; }
    public string? CustomEdgeText { get; init; }

    public bool Effective => FeatureFlags.FilmEdge && Active;
    public FilmEdgeView EffectiveView => Format.FixedView() ?? Mode;

    public string GateWire => Gate switch
    {
        FilmEdgeGate.Auto => "auto",
        FilmEdgeGate.Square => "square",
        FilmEdgeGate.Rounded => "rounded",
        FilmEdgeGate.Eared => "eared",
        FilmEdgeGate.Kicked => "kicked",
        FilmEdgeGate.Shouldered => "shouldered",
        _ => "auto"
    };

    public List<(string Name, object Value, WireLayer Layer)> ToWire(string defaultEdgeText, int frameSeed, double fNumber)
    {
        var list = new List<(string, object, WireLayer)>
        {
            ("overscan_active", Effective, WireLayer.Shoot)
        };
        if (!Effective) return list;

        string edgeText = string.IsNullOrWhiteSpace(CustomEdgeText) ? defaultEdgeText : CustomEdgeText;
        list.Add(("overscan_format", Format.WireCode(), WireLayer.Shoot));
        list.Add(("overscan_mode", EffectiveView == FilmEdgeView.Filed ? "filed" : "strip", WireLayer.Shoot));
        list.Add(("overscan_gate", GateWire, WireLayer.Shoot));
        list.Add(("overscan_holes", Holes == FilmEdgeHoles.White ? "white" : "black", WireLayer.Shoot));
        list.Add(("overscan_camera_seed", (double)CameraSeed.Clamp(1, 999_999), WireLayer.Shoot));
        list.Add(("overscan_frame_seed", (double)frameSeed.Clamp(1, 999_999), WireLayer.Shoot));
        list.Add(("overscan_frame_number", (double)FrameNumber.Clamp(0, 99), WireLayer.Shoot));
        list.Add(("overscan_fog", Fog.Clamp(0.0, 1.0), WireLayer.Shoot));
        list.Add(("overscan_leaks", Leaks.Clamp(0.0, 1.0), WireLayer.Shoot));
        list.Add(("overscan_edge_text", edgeText, WireLayer.Shoot));
        list.Add(("overscan_f_number", fNumber.Clamp(0.0, 64.0), WireLayer.Shoot));
        list.Add(("overscan_falloff", 0.0, WireLayer.Shoot));
        list.Add(("overscan_perforation", Format.Is120() && Perforation == FilmEdgePerforation.Ks65 ? "ks65" : "none", WireLayer.Shoot));
        return list;
    }
}

public enum DateBackFace { Lcd, Dots, Data, Perfs }
public enum DateBackOrder { Japan, Us }
public enum DateBackPlacement { Frame, Rebate }
public enum DateBackCorner { BottomRight, BottomLeft, TopRight, TopLeft }

public sealed record DateBackSettings
{
    public const double GlowBaseEv = 5.5;

    public bool Active { get; init; }
    public DateBackFace Style { get; init; } = DateBackFace.Lcd;
    public DateBackOrder Order { get; init; } = DateBackOrder.Japan;
    public DateBackPlacement Placement { get; init; } = DateBackPlacement.Frame;
    public DateBackCorner Corner { get; init; } = DateBackCorner.BottomRight;
    public double InsetXMm { get; init; } = 1.8;
    public double InsetYMm { get; init; } = 1.6;
    public double Size { get; init; } = 1.0;
    public double BrightnessEv { get; init; } = GlowBaseEv;
    public double Brightness { get; init; } = 1.0;
    public string? CustomText { get; init; }
    public bool AlsoData { get; init; }

    public static string FormatDate(DateTimeOffset date, DateBackOrder order)
    {
        int yy = ((date.Year % 100) + 100) % 100;
        return order == DateBackOrder.Us
            ? $"{date.Month} {date.Day} '{yy:D2}"
            : $"'{yy:D2} {date.Month} {date.Day}";
    }

    public FilmEdgeFormat Camera(FilmEdgeSettings edge) => edge.Effective ? edge.Format : FilmEdgeFormat.F135;

    public bool Prints(DateBackFace face, FilmEdgeSettings edge)
    {
        if (!Camera(edge).DrawsDateFace(face)) return false;
        if (face == DateBackFace.Perfs) return edge.Effective;
        return face != DateBackFace.Data || edge.Effective;
    }

    public bool Effective(FilmEdgeSettings edge) =>
        FeatureFlags.DateBack && Active && Prints(Style, edge) &&
        (Style is DateBackFace.Data or DateBackFace.Perfs || Placement == DateBackPlacement.Frame || edge.Effective);

    public string StyleWire => Style switch
    {
        DateBackFace.Dots => "dots",
        DateBackFace.Data or DateBackFace.Perfs => "data",
        _ => "lcd"
    };

    public string CornerWire => Corner switch
    {
        DateBackCorner.BottomLeft => "bl",
        DateBackCorner.TopRight => "tr",
        DateBackCorner.TopLeft => "tl",
        _ => "br"
    };

    public double WireEv => (BrightnessEv + Math.Log2(Brightness.Clamp(0.25, 4.0))).Clamp(1.0, 9.0);

    public List<(string Name, object Value, WireLayer Layer)> ToWire(string defaultText, FilmEdgeSettings edge, string dataText = "")
    {
        string txt = string.IsNullOrWhiteSpace(CustomText) ? defaultText : CustomText;
        bool on = Effective(edge) && !string.IsNullOrWhiteSpace(txt);
        var list = new List<(string, object, WireLayer)>
        {
            ("date_imprint_active", on, WireLayer.Shoot)
        };
        if (!on) return list;

        var cam = Camera(edge);
        if (!edge.Effective)
            list.Add(("overscan_format", cam.WireCode(), WireLayer.Shoot));

        double sz = Size.Clamp(0.5, 2.0);
        bool printsDataLine = AlsoData && Style != DateBackFace.Data && Style != DateBackFace.Perfs && Prints(DateBackFace.Data, edge) && !string.IsNullOrEmpty(dataText);
        if ((Style == DateBackFace.Data || printsDataLine) && cam == FilmEdgeFormat.Half)
            sz = Math.Min(sz, 0.85);

        list.Add(("date_imprint_style", StyleWire, WireLayer.Shoot));
        list.Add(("date_imprint_text", txt, WireLayer.Shoot));
        list.Add(("date_imprint_placement", Placement == DateBackPlacement.Rebate ? "rebate" : "frame", WireLayer.Shoot));
        list.Add(("date_imprint_corner", CornerWire, WireLayer.Shoot));
        list.Add(("date_imprint_inset_x", InsetXMm.Clamp(0.5, 8.0), WireLayer.Shoot));
        list.Add(("date_imprint_inset_y", InsetYMm.Clamp(0.5, 8.0), WireLayer.Shoot));
        list.Add(("date_imprint_size", sz, WireLayer.Shoot));
        list.Add(("date_imprint_ev", WireEv, WireLayer.Shoot));
        list.Add(("date_imprint_data_text", printsDataLine ? dataText : "", WireLayer.Shoot));
        if (Style == DateBackFace.Perfs)
            list.Add(("date_imprint_data_placement", "perfs", WireLayer.Shoot));
        return list;
    }
}

public readonly record struct PerforationLine(int? ExposureProgram, int? MeteringMode, double? Seconds, double? FNumber, double? BiasEv)
{
    public string BuildText()
    {
        var fields = new List<string>(5);
        switch (ExposureProgram)
        {
            case 1: fields.Add("M"); break;
            case 2: fields.Add("P"); break;
            case 3: fields.Add("Av"); break;
            case 4: fields.Add("Tv"); break;
        }
        switch (MeteringMode)
        {
            case 5: fields.Add("{meter:multi}"); break;
            case 2: fields.Add("{meter:center}"); break;
            case 3: fields.Add("{meter:spot}"); break;
        }
        if (Seconds is > 0 && double.IsFinite(Seconds.Value))
        {
            fields.Add(Seconds.Value < 1.0
                ? ((int)Math.Round(1.0 / Seconds.Value)).ToString(CultureInfo.InvariantCulture)
                : TrimTenth(Seconds.Value) + "\"");
        }
        if (FNumber is > 0 && double.IsFinite(FNumber.Value))
            fields.Add("F" + TrimTenth(FNumber.Value));
        if (BiasEv is not null && double.IsFinite(BiasEv.Value))
        {
            double tenth = Math.Round(BiasEv.Value * 10.0) / 10.0;
            fields.Add(tenth == 0.0
                ? "±0.0"
                : string.Create(CultureInfo.InvariantCulture, $"{(tenth > 0 ? "+" : "-")}{Math.Abs(tenth):F1}"));
        }
        return string.Join("|", fields);
    }

    private static string TrimTenth(double x)
    {
        double r = Math.Round(x * 10.0) / 10.0;
        return r == Math.Floor(r)
            ? ((int)r).ToString(CultureInfo.InvariantCulture)
            : r.ToString("F1", CultureInfo.InvariantCulture);
    }
}
