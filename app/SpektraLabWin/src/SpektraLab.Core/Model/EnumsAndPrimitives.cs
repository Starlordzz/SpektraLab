namespace SpektraLab.Core.Model;

public readonly record struct PixelSize(int Width, int Height)
{
    public double Megapixels => (double)Width * Height / 1_000_000.0;
    public double Aspect => Height > 0 ? (double)Width / Height : 1.0;
    public int LongEdge => Math.Max(Width, Height);
    public int ShortEdge => Math.Min(Width, Height);

    public PixelSize ScaledToMegapixels(double mp)
    {
        if (Megapixels <= mp || mp <= 0) return this;
        double s = Math.Sqrt(mp / Megapixels);
        return new PixelSize((int)Math.Round(Width * s), (int)Math.Round(Height * s));
    }

    public PixelSize ScaledToLongEdge(int maxLong)
    {
        if (maxLong <= 0 || LongEdge <= maxLong) return this;
        double s = (double)maxLong / LongEdge;
        return new PixelSize(Math.Max(1, (int)Math.Round(Width * s)), Math.Max(1, (int)Math.Round(Height * s)));
    }
}

public enum RawHeadroom
{
    Compatible16,
    Headroom
}

public enum CanvasGamut
{
    ProPhoto,
    DisplayP3,
    SRgb
}

public enum CompareMode
{
    Off = 0,
    SplitWipe = 1,
    SideBySide = 2,
    HoldOriginal = 3
}

public enum FilmSide
{
    Short,
    Long
}

public enum AppTheme
{
    Darkroom,
    Light
}

public static class FeatureFlags
{
    public static bool FilmEdge => true;
    public static bool DateBack => true;
    public static bool HalfFramePair => true;
    public static bool LensCharacter => true;
    public static bool MaskLayers => true;
    public static bool Luts => true;
}

internal static class MathUtil
{
    public static double Clamp(this double v, double min, double max) => v < min ? min : (v > max ? max : v);
    public static float Clamp(this float v, float min, float max) => v < min ? min : (v > max ? max : v);
    public static int Clamp(this int v, int min, int max) => v < min ? min : (v > max ? max : v);
}
