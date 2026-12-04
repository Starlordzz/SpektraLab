using SpektraLab.Core.Interop;
using SpektraLab.Core.Localization;

namespace SpektraLab.Core.Model;

public enum LayerStage
{
    Scene,
    Edit
}

public enum MaskToolKind
{
    Brush,
    Eraser,
    LinearGradient,
    RadialGradient,
    Subject
}

public sealed record MaskStrokePoint(double X, double Y);

public sealed record BrushStroke(
    Guid Id,
    IReadOnlyList<MaskStrokePoint> Points,
    double Radius,
    double Hardness = 0.65,
    double Opacity = 1.0,
    bool IsEraser = false);

public sealed record LinearGradientMask(
    double StartX,
    double StartY,
    double EndX,
    double EndY);

public sealed record RadialGradientMask(
    double CenterX,
    double CenterY,
    double RadiusX,
    double RadiusY,
    double RotationRad = 0.0,
    double Feather = 0.45);

public sealed record SceneDeltas
{
    public double Exposure { get; init; }
    public double Temperature { get; init; }
    public double Tint { get; init; }

    public bool IsNeutral =>
        Math.Abs(Exposure) < 1e-6 &&
        Math.Abs(Temperature) < 1e-6 &&
        Math.Abs(Tint) < 1e-6;

    public bool IsColour => Math.Abs(Temperature) >= 1e-6 || Math.Abs(Tint) >= 1e-6;
}

public sealed record PrintDeltas
{
    public double Exposure { get; init; }
    public double Contrast { get; init; }
    public double Brightness { get; init; }
    public double Highlights { get; init; }
    public double Shadows { get; init; }
    public double Blacks { get; init; }
    public double Whites { get; init; }
    public double Saturation { get; init; }
    public double Vibrance { get; init; }
    public double Temperature { get; init; }
    public double Tint { get; init; }

    public bool IsNeutral =>
        Math.Abs(Exposure) < 1e-6 &&
        Math.Abs(Contrast) < 1e-6 &&
        Math.Abs(Brightness) < 1e-6 &&
        Math.Abs(Highlights) < 1e-6 &&
        Math.Abs(Shadows) < 1e-6 &&
        Math.Abs(Blacks) < 1e-6 &&
        Math.Abs(Whites) < 1e-6 &&
        Math.Abs(Saturation) < 1e-6 &&
        Math.Abs(Vibrance) < 1e-6 &&
        Math.Abs(Temperature) < 1e-6 &&
        Math.Abs(Tint) < 1e-6;

    public void WriteTo(ref SpkLocalLayer dst)
    {
        unsafe
        {
            // Order and scale match Layer2Kernel/layer2_processor.cpp baseLocal[0..10]:
            // 0:exp(EV), 1..8:UI sliders (-100..100 or -50..50, divided by 100 in C++/HLSL),
            // 9:temperature(-100..100), 10:tint(-100..100)
            dst.Delta[0] = (float)Exposure;
            dst.Delta[1] = (float)Contrast;
            dst.Delta[2] = (float)Brightness;
            dst.Delta[3] = (float)Highlights;
            dst.Delta[4] = (float)Shadows;
            dst.Delta[5] = (float)-Blacks;
            dst.Delta[6] = (float)Whites;
            dst.Delta[7] = (float)Saturation;
            dst.Delta[8] = (float)Vibrance;
            dst.Delta[9] = (float)Temperature;
            dst.Delta[10] = (float)Tint;
        }
    }
}

public sealed record LocalLayer
{
    public const int MaxPerStage = 8;

    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public LayerStage Stage { get; init; } = LayerStage.Edit;
    public bool On { get; init; } = true;
    public double Opacity { get; init; } = 1.0;
    public double Feather { get; init; } = 0.0;
    public bool Invert { get; init; }

    public IReadOnlyList<BrushStroke> Strokes { get; init; } = [];
    public LinearGradientMask? Linear { get; init; }
    public RadialGradientMask? Radial { get; init; }
    public ushort[]? SubjectMask { get; init; }
    public uint SubjectMaskWidth { get; init; }
    public uint SubjectMaskHeight { get; init; }

    public SceneDeltas Scene { get; init; } = new();
    public PrintDeltas Print { get; init; } = new();

    public float Coverage => On ? (float)Opacity.Clamp(0.0, 1.0) : 0.0f;

    public bool HasMask =>
        Strokes.Count > 0 || Linear != null || Radial != null || (SubjectMask != null && SubjectMaskWidth > 0 && SubjectMaskHeight > 0);

    public bool Acts => On && Coverage > 0f && HasMask &&
        (Stage == LayerStage.Scene ? !Scene.IsNeutral : !Print.IsNeutral);
}

public sealed record LocalLayers
{
    public IReadOnlyList<LocalLayer> Items { get; init; } = [];

    public static LocalLayers Empty => new();

    public IReadOnlyList<LocalLayer> Active(LayerStage stage) =>
        Items.Where(l => l.Stage == stage && l.Acts).Take(LocalLayer.MaxPerStage).ToList();
}

/// <summary>
/// CIE 1960 Planckian locus + CAT16 cone log-gain solver matching Mac SceneLayerWire.swift 1:1.
/// </summary>
public static class SceneLayerWire
{
    public const double MiredPerUnit = 1.06;
    public const double DuvPerUnit = 0.00034;

    private static readonly double[] RgbToCone =
    [
        0.5073572616, 0.5171122963, -0.0298248472,
        0.1472324484, 0.8235860930, 0.0301120176,
        0.0124397577, 0.0345678480, 0.7861742848
    ];

    private static readonly double[] Cat16 =
    [
        0.401288, 0.650173, -0.051461,
        -0.250268, 1.204414, 0.045854,
        -0.002079, 0.048952, 0.953127
    ];

    private static readonly double[] Cat16Inv = Invert3x3(Cat16);
    private static readonly (double X, double Y, double Z, double Kelvin, double Duv) WorkingWhite = ComputeWorkingWhite();

    public static (float R, float G, float B) LogGain(SceneDeltas d)
    {
        double e = d.Exposure * Math.Log(2.0);
        if (!d.IsColour)
            return ((float)e, (float)e, (float)e);

        var (wx, wy, wz) = WhiteGain(d.Temperature, d.Tint);
        return ((float)(e + Math.Log(wx)), (float)(e + Math.Log(wy)), (float)(e + Math.Log(wz)));
    }

    public static (double R, double G, double B) WhiteGain(double tau, double nu)
    {
        if (tau == 0.0 && nu == 0.0) return (1.0, 1.0, 1.0);
        var ww = WorkingWhite;
        double mired = (1e6 / ww.Kelvin - MiredPerUnit * tau).Clamp(1e6 / 25000.0, 1e6 / 1000.0);
        double t1 = 1e6 / mired;
        var (pu, pv) = Planck(t1);
        var (nuu, nuv) = PlanckNormal(t1);
        double u1 = pu + (ww.Duv + DuvPerUnit * nu) * nuu;
        double v1 = pv + (ww.Duv + DuvPerUnit * nu) * nuv;
        var xyz1 = UvToXyz(u1, v1, ww.Y);
        var xyz0 = (ww.X, ww.Y, ww.Z);

        var cone0 = Mul3(Cat16, xyz0);
        var cone1 = Mul3(Cat16, xyz1);
        double r = cone0.X / cone1.X;
        double g = cone0.Y / cone1.Y;
        double b = cone0.Z / cone1.Z;

        var lit = Mul3(Cat16Inv, (r * cone0.X, g * cone0.Y, b * cone0.Z));
        double scale = ww.Y / lit.Y;
        return (r * scale, g * scale, b * scale);
    }

    public static string ComputeStamp(IReadOnlyList<(LocalLayer Layer, uint W, uint H, (float R, float G, float B) Gain)> baked, MaskMatrix frameToSource)
    {
        if (baked.Count == 0) return "";
        var sb = new System.Text.StringBuilder();
        sb.Append(string.Join(",", frameToSource.ToFloat9().Select(f => f.ToString("G9", System.Globalization.CultureInfo.InvariantCulture))));
        foreach (var (l, w, h, g) in baked)
        {
            sb.Append('|').Append(l.Id.ToString("N"))
              .Append(':').Append(w).Append('x').Append(h)
              .Append(':').Append(l.Coverage.ToString("G9", System.Globalization.CultureInfo.InvariantCulture))
              .Append(':').Append(g.R.ToString("G9", System.Globalization.CultureInfo.InvariantCulture))
              .Append(',').Append(g.G.ToString("G9", System.Globalization.CultureInfo.InvariantCulture))
              .Append(',').Append(g.B.ToString("G9", System.Globalization.CultureInfo.InvariantCulture))
              .Append(':').Append(l.Strokes.Count).Append(',').Append(l.Invert ? 1 : 0)
              .Append(',').Append(l.Feather.ToString("G5", System.Globalization.CultureInfo.InvariantCulture));
        }
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private static (double X, double Y, double Z, double Kelvin, double Duv) ComputeWorkingWhite()
    {
        var rgbToXyz = MulMat(Cat16Inv, RgbToCone);
        var w = Mul3(rgbToXyz, (1.0, 1.0, 1.0));
        var (uvU, uvV) = XyzToUv(w);
        var (kelvin, duv) = CctDuv(uvU, uvV);
        return (w.X, w.Y, w.Z, kelvin, duv);
    }

    private static (double U, double V) Planck(double t)
    {
        double u = (0.860117757 + 1.54118254e-4 * t + 1.28641212e-7 * t * t) /
                   (1.0 + 8.42420235e-4 * t + 7.08145163e-7 * t * t);
        double v = (0.317398726 + 4.22806245e-5 * t + 4.20481691e-8 * t * t) /
                   (1.0 - 2.89741816e-5 * t + 1.61456053e-7 * t * t);
        return (u, v);
    }

    private static (double U, double V) PlanckNormal(double t)
    {
        var a = Planck(t * 1.0001);
        var b = Planck(t * 0.9999);
        double dx = a.U - b.U, dy = a.V - b.V;
        double nx = -dy, ny = dx;
        double len = Math.Sqrt(nx * nx + ny * ny);
        nx /= len; ny /= len;
        return ny > 0 ? (nx, ny) : (-nx, -ny);
    }

    private static (double U, double V) XyzToUv((double X, double Y, double Z) c)
    {
        double d = c.X + 15.0 * c.Y + 3.0 * c.Z;
        return (4.0 * c.X / d, 6.0 * c.Y / d);
    }

    private static (double X, double Y, double Z) UvToXyz(double u, double v, double y)
    {
        double d = 2.0 * u - 8.0 * v + 4.0;
        double x = 3.0 * u / d, yy = 2.0 * v / d;
        return (x / yy * y, y, (1.0 - x - yy) / yy * y);
    }

    private static (double Kelvin, double Duv) CctDuv(double u, double v)
    {
        double Dist(double mired)
        {
            var p = Planck(1e6 / mired);
            double du = p.U - u, dv = p.V - v;
            return du * du + dv * dv;
        }
        double lo = 1e6 / 25000.0, hi = 1e6 / 1000.0;
        double g = (Math.Sqrt(5.0) - 1.0) / 2.0;
        double a = hi - g * (hi - lo), b = lo + g * (hi - lo);
        for (int i = 0; i < 100; i++)
        {
            if (Dist(a) < Dist(b)) hi = b; else lo = a;
            a = hi - g * (hi - lo);
            b = lo + g * (hi - lo);
        }
        double t = 1e6 / ((lo + hi) * 0.5);
        var pt = Planck(t);
        var nt = PlanckNormal(t);
        double duv = (u - pt.U) * nt.U + (v - pt.V) * nt.V;
        return (t, duv);
    }

    private static (double X, double Y, double Z) Mul3(double[] m, (double X, double Y, double Z) v) =>
        (m[0] * v.X + m[1] * v.Y + m[2] * v.Z,
         m[3] * v.X + m[4] * v.Y + m[5] * v.Z,
         m[6] * v.X + m[7] * v.Y + m[8] * v.Z);

    private static double[] MulMat(double[] a, double[] b)
    {
        var o = new double[9];
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                o[r * 3 + c] = a[r * 3 + 0] * b[0 * 3 + c] + a[r * 3 + 1] * b[1 * 3 + c] + a[r * 3 + 2] * b[2 * 3 + c];
        return o;
    }

    private static double[] Invert3x3(double[] m)
    {
        double a = m[0], b = m[1], c = m[2], d = m[3], e = m[4], f = m[5], g = m[6], h = m[7], i = m[8];
        double A = e * i - f * h, B = -(d * i - f * g), C = d * h - e * g;
        double D = -(b * i - c * h), E = a * i - c * g, F = -(a * h - b * g);
        double G = b * f - c * e, H = -(a * f - c * d), I = a * e - b * d;
        double det = a * A + b * B + c * C;
        return [A / det, D / det, G / det, B / det, E / det, H / det, C / det, F / det, I / det];
    }
}

/// <summary>
/// CPU rasterizer producing 16-bit canonical mask planes matching Mac MaskBaker.
/// </summary>
public static class MaskBaker
{
    public static PixelSize CanonicalPlaneSize(PixelSize source, int maxLongEdge = 2560) =>
        source.LongEdge > 0 ? source.ScaledToLongEdge(maxLongEdge) : new PixelSize(512, 512);

    public static ushort[] Bake(LocalLayer layer, uint width, uint height)
    {
        int w = Math.Max(1, (int)width);
        int h = Math.Max(1, (int)height);
        var buf = new float[w * h];

        if (layer.SubjectMask is { Length: > 0 } subj && layer.SubjectMaskWidth > 0 && layer.SubjectMaskHeight > 0)
        {
            SampleSubject(subj, (int)layer.SubjectMaskWidth, (int)layer.SubjectMaskHeight, buf, w, h);
        }

        if (layer.Linear is { } lin)
            RasterizeLinear(lin, buf, w, h);

        if (layer.Radial is { } rad)
            RasterizeRadial(rad, buf, w, h);

        foreach (var stroke in layer.Strokes)
            RasterizeStroke(stroke, buf, w, h);

        if (layer.Feather > 0.0)
            BoxBlur(buf, w, h, Math.Max(1, (int)Math.Round(layer.Feather * Math.Max(w, h) * 0.03)));

        var outU16 = new ushort[w * h];
        for (int i = 0; i < outU16.Length; i++)
        {
            float v = buf[i].Clamp(0.0f, 1.0f);
            if (layer.Invert) v = 1.0f - v;
            outU16[i] = (ushort)Math.Clamp((int)Math.Round(v * 65535.0f), 0, 65535);
        }
        return outU16;
    }

    private static void SampleSubject(ushort[] src, int sw, int sh, float[] dst, int dw, int dh)
    {
        for (int y = 0; y < dh; y++)
        {
            float sy = (y + 0.5f) / dh * sh - 0.5f;
            int y0 = Math.Clamp((int)Math.Floor(sy), 0, sh - 1);
            int y1 = Math.Clamp(y0 + 1, 0, sh - 1);
            float fy = Math.Clamp(sy - y0, 0f, 1f);
            for (int x = 0; x < dw; x++)
            {
                float sx = (x + 0.5f) / dw * sw - 0.5f;
                int x0 = Math.Clamp((int)Math.Floor(sx), 0, sw - 1);
                int x1 = Math.Clamp(x0 + 1, 0, sw - 1);
                float fx = Math.Clamp(sx - x0, 0f, 1f);
                float a = src[y0 * sw + x0] * (1f - fx) + src[y0 * sw + x1] * fx;
                float b = src[y1 * sw + x0] * (1f - fx) + src[y1 * sw + x1] * fx;
                dst[y * dw + x] = Math.Max(dst[y * dw + x], (a * (1f - fy) + b * fy) / 65535.0f);
            }
        }
    }

    private static void RasterizeLinear(LinearGradientMask g, float[] dst, int w, int h)
    {
        double dx = g.EndX - g.StartX, dy = g.EndY - g.StartY;
        double len2 = dx * dx + dy * dy;
        if (len2 < 1e-9) return;
        for (int y = 0; y < h; y++)
        {
            double ny = (y + 0.5) / h;
            for (int x = 0; x < w; x++)
            {
                double nx = (x + 0.5) / w;
                double t = ((nx - g.StartX) * dx + (ny - g.StartY) * dy) / len2;
                float alpha = (float)(1.0 - t.Clamp(0.0, 1.0));
                alpha = alpha * alpha * (3.0f - 2.0f * alpha);
                dst[y * w + x] = Math.Max(dst[y * w + x], alpha);
            }
        }
    }

    private static void RasterizeRadial(RadialGradientMask r, float[] dst, int w, int h)
    {
        double rx = Math.Max(r.RadiusX, 1e-4), ry = Math.Max(r.RadiusY, 1e-4);
        double cos = Math.Cos(-r.RotationRad), sin = Math.Sin(-r.RotationRad);
        double inner = (1.0 - r.Feather.Clamp(0.05, 0.99));
        for (int y = 0; y < h; y++)
        {
            double dy = (y + 0.5) / h - r.CenterY;
            for (int x = 0; x < w; x++)
            {
                double dx = (x + 0.5) / w - r.CenterX;
                double lx = (dx * cos - dy * sin) / rx;
                double ly = (dx * sin + dy * cos) / ry;
                double d = Math.Sqrt(lx * lx + ly * ly);
                float alpha;
                if (d >= 1.0) alpha = 0f;
                else if (d <= inner) alpha = 1f;
                else
                {
                    double t = (1.0 - d) / Math.Max(1e-4, 1.0 - inner);
                    alpha = (float)(t * t * (3.0 - 2.0 * t));
                }
                dst[y * w + x] = Math.Max(dst[y * w + x], alpha);
            }
        }
    }

    private static void RasterizeStroke(BrushStroke s, float[] dst, int w, int h)
    {
        if (s.Points.Count == 0 || s.Radius <= 0) return;
        float rPx = (float)(s.Radius * Math.Max(w, h));
        float hard = (float)s.Hardness.Clamp(0.0, 0.99);
        float inner = rPx * hard;
        float opacity = (float)s.Opacity.Clamp(0.0, 1.0);

        for (int p = 0; p < s.Points.Count; p++)
        {
            var a = s.Points[p];
            var b = p + 1 < s.Points.Count ? s.Points[p + 1] : a;
            float ax = (float)(a.X * w), ay = (float)(a.Y * h);
            float bx = (float)(b.X * w), by = (float)(b.Y * h);

            int minX = Math.Max(0, (int)Math.Floor(Math.Min(ax, bx) - rPx - 1));
            int maxX = Math.Min(w - 1, (int)Math.Ceiling(Math.Max(ax, bx) + rPx + 1));
            int minY = Math.Max(0, (int)Math.Floor(Math.Min(ay, by) - rPx - 1));
            int maxY = Math.Min(h - 1, (int)Math.Ceiling(Math.Max(ay, by) + rPx + 1));
            float vx = bx - ax, vy = by - ay;
            float len2 = vx * vx + vy * vy;

            for (int y = minY; y <= maxY; y++)
            {
                float py = y + 0.5f;
                for (int x = minX; x <= maxX; x++)
                {
                    float px = x + 0.5f;
                    float t = len2 > 1e-6f ? Math.Clamp(((px - ax) * vx + (py - ay) * vy) / len2, 0f, 1f) : 0f;
                    float dx = px - (ax + t * vx), dy = py - (ay + t * vy);
                    float d = MathF.Sqrt(dx * dx + dy * dy);
                    if (d >= rPx) continue;
                    float fall = d <= inner ? 1f : (1f - (d - inner) / Math.Max(1e-3f, rPx - inner));
                    float brush = fall * fall * (3f - 2f * fall) * opacity;
                    int idx = y * w + x;
                    dst[idx] = s.IsEraser ? dst[idx] * (1f - brush) : Math.Max(dst[idx], brush);
                }
            }
        }
    }

    private static void BoxBlur(float[] buf, int w, int h, int radius)
    {
        if (radius <= 0) return;
        var tmp = new float[buf.Length];
        float inv = 1.0f / (2 * radius + 1);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float s = 0;
                for (int k = -radius; k <= radius; k++)
                    s += buf[y * w + Math.Clamp(x + k, 0, w - 1)];
                tmp[y * w + x] = s * inv;
            }
        }
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float s = 0;
                for (int k = -radius; k <= radius; k++)
                    s += tmp[Math.Clamp(y + k, 0, h - 1) * w + x];
                buf[y * w + x] = s * inv;
            }
        }
    }
}

public sealed record RepairSpot(
    double X0,
    double Y0,
    double X1,
    double Y1,
    double Radius,
    bool HasShift = false,
    double ShiftX = 0,
    double ShiftY = 0);

public sealed record RepairLayer
{
    public const int MaxRepairs = 1000;
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public bool On { get; init; } = true;
    public List<RepairSpot> Spots { get; init; } = [];

    public bool Acts => On && Spots.Count > 0;
}
