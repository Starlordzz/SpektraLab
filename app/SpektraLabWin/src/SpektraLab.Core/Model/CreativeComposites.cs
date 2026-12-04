using SpektraLab.Core.Interop;
using SpektraLab.Core.Localization;

namespace SpektraLab.Core.Model;

public enum PairOrientation
{
    SideBySide = 0,
    Stacked = 1
}

public sealed record HalfFramePair
{
    public Guid LeftFrameId { get; init; }
    public Guid RightFrameId { get; init; }
    public string? LeftPath { get; init; }
    public string? RightPath { get; init; }
    public PairOrientation Orientation { get; init; } = PairOrientation.SideBySide;
    public double GapRatio { get; init; } = 0.04;
    public double ExposureAEv { get; init; }
    public double ExposureBEv { get; init; }
    public double SeptumLevel { get; init; }
    public double PairSplit { get; init; } = 0.5;
    public bool WearsFilmEdge { get; init; } = true;

    public SpkHalfFrameOptions ToNative() => new()
    {
        Vertical = Orientation == PairOrientation.Stacked ? 1 : 0,
        GapRatio = (float)GapRatio.Clamp(0.0, 0.25),
        ExposureAEv = (float)ExposureAEv.Clamp(-8.0, 8.0),
        ExposureBEv = (float)ExposureBEv.Clamp(-8.0, 8.0),
        SeptumLevel = (float)SeptumLevel.Clamp(0.0, 1.0)
    };
}

public sealed record DoubleExposure
{
    public Guid FrameAId { get; init; }
    public Guid FrameBId { get; init; }
    public string? FrameAPath { get; init; }
    public string? FrameBPath { get; init; }
    public SpkDoubleBlendMode BlendMode { get; init; } = SpkDoubleBlendMode.Weighted;
    public double Balance { get; init; } = 0.5;
    public double OffsetX { get; init; }
    public double OffsetY { get; init; }
    public double ScaleB { get; init; } = 1.0;

    public SpkDoubleExposureOptions ToNative() => new()
    {
        BlendMode = (int)BlendMode,
        Balance = (float)Balance.Clamp(0.0, 1.0),
        OffsetX = (float)OffsetX.Clamp(-1.0, 1.0),
        OffsetY = (float)OffsetY.Clamp(-1.0, 1.0),
        ScaleB = (float)ScaleB.Clamp(0.25, 4.0)
    };
}

public enum WatermarkKind
{
    Text,
    Image
}

public sealed record WatermarkExifContext(
    string Camera = "",
    string Lens = "",
    string Film = "",
    string Paper = "",
    string Date = "",
    string Iso = "",
    string Shutter = "",
    string Aperture = "",
    string Focal = "")
{
    public string ExpandTokens(string template)
    {
        if (string.IsNullOrEmpty(template)) return string.Empty;
        return template
            .Replace("{camera}", Camera, StringComparison.OrdinalIgnoreCase)
            .Replace("{lens}", Lens, StringComparison.OrdinalIgnoreCase)
            .Replace("{film}", Film, StringComparison.OrdinalIgnoreCase)
            .Replace("{paper}", Paper, StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", Date, StringComparison.OrdinalIgnoreCase)
            .Replace("{iso}", Iso, StringComparison.OrdinalIgnoreCase)
            .Replace("{shutter}", Shutter, StringComparison.OrdinalIgnoreCase)
            .Replace("{aperture}", Aperture, StringComparison.OrdinalIgnoreCase)
            .Replace("{focal}", Focal, StringComparison.OrdinalIgnoreCase)
            .Trim();
    }
}

public sealed record WatermarkPlacement
{
    public const int MaxPerFrame = 4;

    public Guid Id { get; init; } = Guid.NewGuid();
    public WatermarkKind Kind { get; init; } = WatermarkKind.Text;
    public string Text { get; init; } = "{camera} · {film}";
    public string? ImagePath { get; init; }
    public DateBackCorner Anchor { get; init; } = DateBackCorner.BottomRight;
    public double Dx { get; init; } = 0.04;
    public double Dy { get; init; } = 0.04;
    public double Size { get; init; } = 0.28;
    public double RotationRad { get; init; }
    public double Opacity { get; init; } = 0.85;
    public string ColorHex { get; init; } = "#FFFFFF";
    public string FontFamily { get; init; } = "Segoe UI";
    public bool On { get; init; } = true;
}

public static class WatermarkGeometry
{
    public static (double Cx, double Cy) CenterOnCanvas(WatermarkPlacement p, double canvasW, double canvasH)
    {
        double s = Math.Min(canvasW, canvasH);
        double ox = p.Anchor is DateBackCorner.BottomRight or DateBackCorner.TopRight ? canvasW : 0.0;
        double oy = p.Anchor is DateBackCorner.BottomRight or DateBackCorner.BottomLeft ? canvasH : 0.0;
        double sx = p.Anchor is DateBackCorner.BottomRight or DateBackCorner.TopRight ? -1.0 : 1.0;
        double sy = p.Anchor is DateBackCorner.BottomRight or DateBackCorner.BottomLeft ? -1.0 : 1.0;
        double cx = (ox + sx * p.Dx * s).Clamp(0.0, canvasW);
        double cy = (oy + sy * p.Dy * s).Clamp(0.0, canvasH);
        return (cx, cy);
    }

    public static WatermarkPlacement MovedTo(WatermarkPlacement p, double cx, double cy, double canvasW, double canvasH)
    {
        double s = Math.Min(canvasW, canvasH);
        if (s <= 0) return p;
        double ox = p.Anchor is DateBackCorner.BottomRight or DateBackCorner.TopRight ? canvasW : 0.0;
        double oy = p.Anchor is DateBackCorner.BottomRight or DateBackCorner.BottomLeft ? canvasH : 0.0;
        bool right = p.Anchor is DateBackCorner.BottomRight or DateBackCorner.TopRight;
        bool bottom = p.Anchor is DateBackCorner.BottomRight or DateBackCorner.BottomLeft;
        return p with
        {
            Dx = (right ? ox - cx : cx - ox) / s,
            Dy = (bottom ? oy - cy : cy - oy) / s
        };
    }
}
