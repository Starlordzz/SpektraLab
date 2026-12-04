using System.Text.Json.Serialization;

namespace SpektraLab.Core.Model;

public readonly record struct CurvePoint(double X, double Y);

public enum CurveChannel
{
    Rgb = 0,
    Luma = 1,
    R = 2,
    G = 3,
    B = 4
}

/// <summary>
/// Monotonic cubic Hermite spline (Fritsch-Carlson) and 5-channel CurveSet matching Mac 2.5.0 CurveMath.swift.
/// </summary>
public static class CurveMath
{
    public static readonly IReadOnlyList<CurvePoint> IdentityPoints =
    [
        new(0.0, 0.0),
        new(1.0, 1.0)
    ];

    public static bool IsIdentity(IReadOnlyList<CurvePoint> points)
    {
        if (points.Count < 2) return true;
        foreach (var p in points)
        {
            if (Math.Abs(p.X - p.Y) > 1e-4) return false;
        }
        return true;
    }

    public static List<CurvePoint> Normalized(IEnumerable<CurvePoint> raw)
    {
        var list = raw
            .Select(p => new CurvePoint(p.X.Clamp(0.0, 1.0), p.Y.Clamp(0.0, 1.0)))
            .OrderBy(p => p.X)
            .ToList();

        if (list.Count == 0) return [new(0, 0), new(1, 1)];
        var dedup = new List<CurvePoint>(list.Count) { list[0] };
        for (int i = 1; i < list.Count; i++)
        {
            if (list[i].X - dedup[^1].X >= 1e-4)
                dedup.Add(list[i]);
            else
                dedup[^1] = list[i];
        }
        if (dedup.Count == 1)
        {
            var only = dedup[0];
            return only.X > 0.5 ? [new(0, 0), only] : [only, new(1, 1)];
        }
        return dedup;
    }

    public static double[] SampleTable(IReadOnlyList<CurvePoint> rawPoints, int size = 256)
    {
        var pts = Normalized(rawPoints);
        int n = pts.Count;
        var table = new double[size];
        if (size <= 1) return table;

        // Precompute secant slopes & Fritsch-Carlson tangents
        var h = new double[n - 1];
        var d = new double[n - 1];
        for (int i = 0; i < n - 1; i++)
        {
            h[i] = Math.Max(1e-9, pts[i + 1].X - pts[i].X);
            d[i] = (pts[i + 1].Y - pts[i].Y) / h[i];
        }

        var m = new double[n];
        m[0] = d[0];
        m[n - 1] = d[n - 2];
        for (int i = 1; i < n - 1; i++)
        {
            if (d[i - 1] * d[i] <= 0.0)
                m[i] = 0.0;
            else
            {
                double w1 = 2.0 * h[i] + h[i - 1];
                double w2 = h[i] + 2.0 * h[i - 1];
                m[i] = (w1 + w2) / (w1 / d[i - 1] + w2 / d[i]);
            }
        }

        for (int i = 0; i < n - 1; i++)
        {
            if (Math.Abs(d[i]) < 1e-12)
            {
                m[i] = 0.0;
                m[i + 1] = 0.0;
            }
            else
            {
                double alpha = m[i] / d[i];
                double beta = m[i + 1] / d[i];
                double sumSq = alpha * alpha + beta * beta;
                if (sumSq > 9.0)
                {
                    double tau = 3.0 / Math.Sqrt(sumSq);
                    m[i] = tau * alpha * d[i];
                    m[i + 1] = tau * beta * d[i];
                }
            }
        }

        for (int k = 0; k < size; k++)
        {
            double x = (double)k / (size - 1);
            if (x <= pts[0].X)
            {
                table[k] = pts[0].Y.Clamp(0.0, 1.0);
                continue;
            }
            if (x >= pts[n - 1].X)
            {
                table[k] = pts[n - 1].Y.Clamp(0.0, 1.0);
                continue;
            }

            int seg = 0;
            for (int i = 0; i < n - 1; i++)
            {
                if (x >= pts[i].X && x <= pts[i + 1].X) { seg = i; break; }
            }

            double t = (x - pts[seg].X) / h[seg];
            double t2 = t * t;
            double t3 = t2 * t;
            double h00 = 2.0 * t3 - 3.0 * t2 + 1.0;
            double h10 = t3 - 2.0 * t2 + t;
            double h01 = -2.0 * t3 + 3.0 * t2;
            double h11 = t3 - t2;

            double y = h00 * pts[seg].Y + h10 * h[seg] * m[seg] + h01 * pts[seg + 1].Y + h11 * h[seg] * m[seg + 1];
            table[k] = y.Clamp(0.0, 1.0);
        }

        return table;
    }
}

public sealed record CurveSet
{
    public List<CurvePoint> Rgb { get; init; } = [.. CurveMath.IdentityPoints];
    public List<CurvePoint> Luma { get; init; } = [.. CurveMath.IdentityPoints];
    public List<CurvePoint> R { get; init; } = [.. CurveMath.IdentityPoints];
    public List<CurvePoint> G { get; init; } = [.. CurveMath.IdentityPoints];
    public List<CurvePoint> B { get; init; } = [.. CurveMath.IdentityPoints];

    [JsonIgnore]
    public bool IsIdentity =>
        CurveMath.IsIdentity(Rgb) &&
        CurveMath.IsIdentity(Luma) &&
        CurveMath.IsIdentity(R) &&
        CurveMath.IsIdentity(G) &&
        CurveMath.IsIdentity(B);

    public IReadOnlyList<CurvePoint> Points(CurveChannel ch) => ch switch
    {
        CurveChannel.Rgb => Rgb,
        CurveChannel.Luma => Luma,
        CurveChannel.R => R,
        CurveChannel.G => G,
        CurveChannel.B => B,
        _ => Rgb
    };

    public CurveSet WithPoints(CurveChannel ch, IReadOnlyList<CurvePoint> points) => ch switch
    {
        CurveChannel.Rgb => this with { Rgb = [.. points] },
        CurveChannel.Luma => this with { Luma = [.. points] },
        CurveChannel.R => this with { R = [.. points] },
        CurveChannel.G => this with { G = [.. points] },
        CurveChannel.B => this with { B = [.. points] },
        _ => this
    };

    public double[] Table(CurveChannel ch, int size = 256) => CurveMath.SampleTable(Points(ch), size);

    public bool ValueEquals(CurveSet? other)
    {
        if (other is null) return false;
        return Rgb.SequenceEqual(other.Rgb) &&
               Luma.SequenceEqual(other.Luma) &&
               R.SequenceEqual(other.R) &&
               G.SequenceEqual(other.G) &&
               B.SequenceEqual(other.B);
    }
}
