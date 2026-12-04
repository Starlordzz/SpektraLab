namespace SpektraLab.Core.Model;

public readonly record struct CropRect(double X, double Y, double W, double H)
{
    public static readonly CropRect Identity = new(0.0, 0.0, 1.0, 1.0);

    public bool IsIdentity =>
        Math.Abs(X) < 1e-6 &&
        Math.Abs(Y) < 1e-6 &&
        Math.Abs(W - 1.0) < 1e-6 &&
        Math.Abs(H - 1.0) < 1e-6;

    public CropRect Clamped()
    {
        double w = W.Clamp(0.05, 1.0);
        double h = H.Clamp(0.05, 1.0);
        double x = X.Clamp(0.0, 1.0 - w);
        double y = Y.Clamp(0.0, 1.0 - h);
        return new CropRect(x, y, w, h);
    }

    public bool ApproximatelyEquals(CropRect other, double eps = 1e-6) =>
        Math.Abs(X - other.X) <= eps &&
        Math.Abs(Y - other.Y) <= eps &&
        Math.Abs(W - other.W) <= eps &&
        Math.Abs(H - other.H) <= eps;
}

public enum CropAspect
{
    Free,
    Original,
    Ratio1x1,
    Ratio3x2,
    Ratio2x3,
    Ratio4x3,
    Ratio3x4,
    Ratio5x4,
    Ratio4x5,
    Ratio16x9,
    Ratio9x16,
    Ratio65x24
}

public static class CropAspectExtensions
{
    public static double? Value(this CropAspect aspect, double originalAspect = 1.5) => aspect switch
    {
        CropAspect.Free => null,
        CropAspect.Original => originalAspect,
        CropAspect.Ratio1x1 => 1.0,
        CropAspect.Ratio3x2 => 1.5,
        CropAspect.Ratio2x3 => 2.0 / 3.0,
        CropAspect.Ratio4x3 => 4.0 / 3.0,
        CropAspect.Ratio3x4 => 0.75,
        CropAspect.Ratio5x4 => 1.25,
        CropAspect.Ratio4x5 => 0.8,
        CropAspect.Ratio16x9 => 16.0 / 9.0,
        CropAspect.Ratio9x16 => 9.0 / 16.0,
        CropAspect.Ratio65x24 => 65.0 / 24.0,
        _ => null
    };

    public static string Label(this CropAspect aspect) => aspect switch
    {
        CropAspect.Free => "Free",
        CropAspect.Original => "Original",
        CropAspect.Ratio1x1 => "1:1",
        CropAspect.Ratio3x2 => "3:2",
        CropAspect.Ratio2x3 => "2:3",
        CropAspect.Ratio4x3 => "4:3",
        CropAspect.Ratio3x4 => "3:4",
        CropAspect.Ratio5x4 => "5:4",
        CropAspect.Ratio4x5 => "4:5",
        CropAspect.Ratio16x9 => "16:9",
        CropAspect.Ratio9x16 => "9:16",
        CropAspect.Ratio65x24 => "65:24",
        _ => "Free"
    };
}

/// <summary>
/// Develops' and Edit's crop, straighten, quarter-turns, flips, and perspective keystone geometry.
/// </summary>
public sealed record Geometry
{
    public CropRect Crop { get; init; } = CropRect.Identity;
    public CropAspect? LockedAspect { get; init; }
    public double RotationDeg { get; init; }
    public int QuarterTurns { get; init; }
    public bool FlipH { get; init; }
    public bool FlipV { get; init; }
    public double VerticalKeystone { get; init; }
    public double HorizontalKeystone { get; init; }

    public static Geometry Default => new();

    public bool IsIdentity =>
        Crop.IsIdentity &&
        Math.Abs(RotationDeg) < 1e-6 &&
        (((QuarterTurns % 4) + 4) % 4) == 0 &&
        !FlipH &&
        !FlipV &&
        !HasPerspective;

    public bool HasPerspective =>
        Math.Abs(VerticalKeystone) > 1e-6 || Math.Abs(HorizontalKeystone) > 1e-6;

    public int NormalizedTurns => ((QuarterTurns % 4) + 4) % 4;

    public PixelSize OutputDimensions(PixelSize source)
    {
        var crop = Crop.Clamped();
        int width = Math.Max(1, (int)Math.Round(source.Width * crop.W, MidpointRounding.AwayFromZero));
        int height = Math.Max(1, (int)Math.Round(source.Height * crop.H, MidpointRounding.AwayFromZero));
        return NormalizedTurns % 2 == 0 ? new(width, height) : new(height, width);
    }

    public MaskMatrix OutputToSource(PixelSize source)
    {
        double width = Math.Max(1, source.Width), height = Math.Max(1, source.Height);
        var crop = Crop.Clamped();
        double angle = RotationDeg.Clamp(-45, 45) * Math.PI / 180.0;
        double sin = Math.Sin(angle), cos = Math.Cos(angle);

        (double X, double Y) Map(double u, double v)
        {
            if (FlipH) u = 1 - u;
            if (FlipV) v = 1 - v;
            (u, v) = NormalizedTurns switch
            {
                1 => (v, 1 - u),
                2 => (1 - u, 1 - v),
                3 => (1 - v, u),
                _ => (u, v)
            };
            double x = (u - 0.5) * crop.W * width, y = (v - 0.5) * crop.H * height;
            return ((x * cos - y * sin) / width + crop.X + crop.W / 2,
                    (x * sin + y * cos) / height + crop.Y + crop.H / 2);
        }

        var p = Map(0, 0);
        var xAxis = Map(1, 0);
        var yAxis = Map(0, 1);
        return new MaskMatrix([xAxis.X - p.X, yAxis.X - p.X, p.X,
            xAxis.Y - p.Y, yAxis.Y - p.Y, p.Y, 0, 0, 1]);
    }

    public static CropRect FitAspect(CropRect current, double targetAspect, PixelSize sourceSize)
    {
        if (sourceSize.Width <= 0 || sourceSize.Height <= 0 || targetAspect <= 0)
            return current;
        double imgAspect = (double)sourceSize.Width / sourceSize.Height;
        double normAspect = targetAspect / imgAspect; // w / h in normalized units
        double cx = current.X + current.W * 0.5;
        double cy = current.Y + current.H * 0.5;
        double w = current.W;
        double h = w / normAspect;
        if (h > 1.0) { h = 1.0; w = h * normAspect; }
        if (w > 1.0) { w = 1.0; h = w / normAspect; }
        w = w.Clamp(0.05, 1.0);
        h = h.Clamp(0.05, 1.0);
        double x = (cx - w * 0.5).Clamp(0.0, 1.0 - w);
        double y = (cy - h * 0.5).Clamp(0.0, 1.0 - h);
        return new CropRect(x, y, w, h);
    }

    public bool ValueEquals(Geometry? other)
    {
        if (other is null) return false;
        return Crop.ApproximatelyEquals(other.Crop) &&
               LockedAspect == other.LockedAspect &&
               Math.Abs(RotationDeg - other.RotationDeg) < 1e-6 &&
               NormalizedTurns == other.NormalizedTurns &&
               FlipH == other.FlipH &&
               FlipV == other.FlipV &&
               Math.Abs(VerticalKeystone - other.VerticalKeystone) < 1e-6 &&
               Math.Abs(HorizontalKeystone - other.HorizontalKeystone) < 1e-6;
    }
}

/// <summary>
/// Layer-2 / Print crop, rotate, straighten and flip applied cleanly on top of the developed image.
/// </summary>
public sealed record PrintCrop
{
    public CropRect Crop { get; init; } = CropRect.Identity;
    public CropAspect? LockedAspect { get; init; }
    public double StraightenDeg { get; init; }
    public int QuarterTurns { get; init; }
    public bool FlipH { get; init; }
    public bool FlipV { get; init; }

    public static PrintCrop Identity => new();

    public int NormalizedTurns => ((QuarterTurns % 4) + 4) % 4;

    public bool IsIdentity =>
        Crop.IsIdentity &&
        Math.Abs(StraightenDeg) < 1e-6 &&
        NormalizedTurns == 0 &&
        !FlipH &&
        !FlipV;

    public PixelSize OutputDimensions(PixelSize developed)
    {
        bool oddTurn = NormalizedTurns % 2 == 1;
        double rw = Math.Max(1.0, (oddTurn ? developed.Height : developed.Width) * Crop.W);
        double rh = Math.Max(1.0, (oddTurn ? developed.Width : developed.Height) * Crop.H);
        return new PixelSize(Math.Max(1, (int)Math.Round(rw)), Math.Max(1, (int)Math.Round(rh)));
    }

    public bool ValueEquals(PrintCrop? other)
    {
        if (other is null) return false;
        return Crop.ApproximatelyEquals(other.Crop) &&
               LockedAspect == other.LockedAspect &&
               Math.Abs(StraightenDeg - other.StraightenDeg) < 1e-6 &&
               NormalizedTurns == other.NormalizedTurns &&
               FlipH == other.FlipH &&
               FlipV == other.FlipV;
    }
}

/// <summary>
/// 3x3 row-major projective mapping matrix between normalized coordinate frames (MaskFrame).
/// </summary>
public readonly struct MaskMatrix : IEquatable<MaskMatrix>
{
    private readonly double[] _m;

    public MaskMatrix(double[] m)
    {
        if (m.Length != 9) throw new ArgumentException("MaskMatrix requires 9 elements.", nameof(m));
        _m = [.. m];
    }

    public static readonly MaskMatrix Identity = new([1, 0, 0, 0, 1, 0, 0, 0, 1]);

    public double[] Elements => _m ?? Identity._m;

    public float[] ToFloat9()
    {
        var src = Elements;
        var out9 = new float[9];
        for (int i = 0; i < 9; i++) out9[i] = (float)src[i];
        return out9;
    }

    public (double X, double Y) Apply(double x, double y)
    {
        var m = Elements;
        double sx = m[0] * x + m[1] * y + m[2];
        double sy = m[3] * x + m[4] * y + m[5];
        double w = m[6] * x + m[7] * y + m[8];
        if (Math.Abs(w) > 1e-12 && Math.Abs(w - 1.0) > 1e-12)
        {
            sx /= w;
            sy /= w;
        }
        return (sx, sy);
    }

    public bool Equals(MaskMatrix other) => Elements.SequenceEqual(other.Elements);
    public override bool Equals(object? obj) => obj is MaskMatrix mm && Equals(mm);
    public override int GetHashCode() => Elements[0].GetHashCode();
}
