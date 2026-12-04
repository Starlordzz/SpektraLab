using SpektraLab.Core.Interop;
using SpektraLab.Core.Localization;

namespace SpektraLab.Core.Model;

public readonly record struct ColorBalanceZone(double HueDeg = 0.0, double Saturation = 0.0, double Luminance = 0.0)
{
    public bool IsNeutral => Saturation <= 1e-6 && Math.Abs(Luminance) <= 1e-6;
}

public sealed record ColorBalanceSettings
{
    public ColorBalanceZone Master { get; init; } = new();
    public ColorBalanceZone Shadows { get; init; } = new();
    public ColorBalanceZone Midtones { get; init; } = new();
    public ColorBalanceZone Highlights { get; init; } = new();

    public bool IsIdentity => Master.IsNeutral && Shadows.IsNeutral && Midtones.IsNeutral && Highlights.IsNeutral;
}

public readonly record struct ChannelMixerRow(double RedOffset = 0.0, double GreenOffset = 0.0, double BlueOffset = 0.0)
{
    public bool IsIdentity =>
        Math.Abs(RedOffset) < 1e-6 &&
        Math.Abs(GreenOffset) < 1e-6 &&
        Math.Abs(BlueOffset) < 1e-6;
}

public sealed record ChannelMixerSettings
{
    public ChannelMixerRow Red { get; init; } = new();
    public ChannelMixerRow Green { get; init; } = new();
    public ChannelMixerRow Blue { get; init; } = new();

    public bool IsIdentity => Red.IsIdentity && Green.IsIdentity && Blue.IsIdentity;
}

public enum HslBand
{
    Red = 0,
    Orange = 1,
    Yellow = 2,
    Green = 3,
    Aqua = 4,
    Blue = 5,
    Purple = 6,
    Magenta = 7
}

public readonly record struct HslAdjustment(double Hue = 0.0, double Saturation = 0.0, double Luminance = 0.0)
{
    public bool IsNeutral => Math.Abs(Hue) < 1e-6 && Math.Abs(Saturation) < 1e-6 && Math.Abs(Luminance) < 1e-6;
}

public sealed record HslSettings
{
    public HslAdjustment[] Bands { get; init; } = Enumerable.Repeat(new HslAdjustment(), 8).ToArray();

    public HslAdjustment this[HslBand band] => Bands[(int)band];

    public bool IsIdentity => Bands.All(b => b.IsNeutral);

    public HslSettings WithBand(HslBand band, HslAdjustment adj)
    {
        var copy = (HslAdjustment[])Bands.Clone();
        copy[(int)band] = adj;
        return new HslSettings { Bands = copy };
    }

    public bool ValueEquals(HslSettings? other) =>
        other != null && Bands.SequenceEqual(other.Bands);
}

public enum LutEncoding
{
    DisplayP3 = 0,
    SRgb = 1,
    Rec709 = 2
}

public sealed record LutReference
{
    public Guid? AssetId { get; init; }
    public string Name { get; init; } = "";
    public string? FilePath { get; init; }
    public bool On { get; init; } = true;
    public double Intensity { get; init; } = 1.0;
    public LutEncoding Encoding { get; init; } = LutEncoding.DisplayP3;

    public bool IsActive => On && Intensity > 1e-6 && !string.IsNullOrWhiteSpace(FilePath);
}

public enum AdjustmentTool
{
    Light,
    Curve,
    Colour,
    Lut
}

/// <summary>
/// Non-destructive Layer-2 Display P3 adjustments matching Mac 2.5.0 Adjustments.swift &amp; Layer2Kernel.
/// </summary>
public sealed record Adjustments
{
    public bool Enabled { get; init; } = true;

    // Tone & Light
    public double Temperature { get; init; }       // -100..100
    public double Tint { get; init; }              // -100..100
    public double Exposure { get; init; }          // -3..3
    public double Contrast { get; init; }          // -50..50
    public double Brightness { get; init; }        // -50..50
    public double Highlights { get; init; }        // -100..100
    public double Shadows { get; init; }           // -100..100
    public double Whites { get; init; }            // -50..50
    public double Blacks { get; init; }            // -50..50
    public double Saturation { get; init; }        // -100..100
    public double Vibrance { get; init; }          // -100..100
    public double VignetteAmount { get; init; }    // -100..100
    public double VignetteMidpoint { get; init; } = 50.0; // 0..100

    // Colour
    public ColorBalanceSettings ColorBalance { get; init; } = new();
    public ChannelMixerSettings ChannelMixer { get; init; } = new();
    public HslSettings Hsl { get; init; } = new();

    // Curve & LUT
    public CurveSet Curves { get; init; } = new();
    public LutReference? Lut { get; init; }

    // Output polish (export sharpen)
    public double SharpenAmount { get; init; }
    public double SharpenRadius { get; init; } = 1.0;

    public static Adjustments Default => new();

    public bool IsLightActive =>
        Math.Abs(Temperature) >= 1e-4 ||
        Math.Abs(Tint) >= 1e-4 ||
        Math.Abs(Exposure) >= 1e-4 ||
        Math.Abs(Contrast) >= 1e-4 ||
        Math.Abs(Brightness) >= 1e-4 ||
        Math.Abs(Highlights) >= 1e-4 ||
        Math.Abs(Shadows) >= 1e-4 ||
        Math.Abs(Whites) >= 1e-4 ||
        Math.Abs(Blacks) >= 1e-4 ||
        Math.Abs(Saturation) >= 1e-4 ||
        Math.Abs(Vibrance) >= 1e-4 ||
        Math.Abs(VignetteAmount) >= 1e-4;

    public bool IsColourActive =>
        !ColorBalance.IsIdentity || !ChannelMixer.IsIdentity || !Hsl.IsIdentity;

    public bool IsCurveActive => !Curves.IsIdentity;

    public bool IsLutActive => Lut?.IsActive ?? false;

    public bool IsActive => Enabled && (IsLightActive || IsCurveActive || IsColourActive || IsLutActive);

    public IReadOnlyList<AdjustmentTool> ChangedTools
    {
        get
        {
            var list = new List<AdjustmentTool>(4);
            if (IsLightActive) list.Add(AdjustmentTool.Light);
            if (IsCurveActive) list.Add(AdjustmentTool.Curve);
            if (IsColourActive) list.Add(AdjustmentTool.Colour);
            if (IsLutActive) list.Add(AdjustmentTool.Lut);
            return list;
        }
    }

    public unsafe SpkLayer2Params ToNative(CubeLutData? loadedLut = null, nint pinnedLutPtr = 0)
    {
        var p = SpkLayer2Params.CreateDefault();
        p.Enabled = Enabled ? 1 : 0;
        p.Temperature = (float)Temperature.Clamp(-100, 100);
        p.Tint = (float)Tint.Clamp(-100, 100);
        p.Exposure = (float)Exposure.Clamp(-3, 3);
        p.Contrast = (float)Contrast.Clamp(-50, 50);
        p.Brightness = (float)Brightness.Clamp(-50, 50);
        p.Highlights = (float)Highlights.Clamp(-100, 100);
        p.Shadows = (float)Shadows.Clamp(-100, 100);
        p.Whites = (float)Whites.Clamp(-50, 50);
        p.Blacks = (float)Blacks.Clamp(-50, 50);
        p.Saturation = (float)Saturation.Clamp(-100, 100);
        p.Vibrance = (float)Vibrance.Clamp(-100, 100);
        p.VignetteAmount = (float)VignetteAmount.Clamp(-100, 100);
        p.VignetteMidpoint = (float)VignetteMidpoint.Clamp(0, 100);

        WriteZone(ColorBalance.Master, p.CbMaster);
        WriteZone(ColorBalance.Shadows, p.CbShadows);
        WriteZone(ColorBalance.Midtones, p.CbMidtones);
        WriteZone(ColorBalance.Highlights, p.CbHighlights);

        p.MixerActive = !ChannelMixer.IsIdentity ? 1 : 0;
        p.MixR[0] = (float)(1.0 + ChannelMixer.Red.RedOffset / 100.0);
        p.MixR[1] = (float)(ChannelMixer.Red.GreenOffset / 100.0);
        p.MixR[2] = (float)(ChannelMixer.Red.BlueOffset / 100.0);
        p.MixG[0] = (float)(ChannelMixer.Green.RedOffset / 100.0);
        p.MixG[1] = (float)(1.0 + ChannelMixer.Green.GreenOffset / 100.0);
        p.MixG[2] = (float)(ChannelMixer.Green.BlueOffset / 100.0);
        p.MixB[0] = (float)(ChannelMixer.Blue.RedOffset / 100.0);
        p.MixB[1] = (float)(ChannelMixer.Blue.GreenOffset / 100.0);
        p.MixB[2] = (float)(1.0 + ChannelMixer.Blue.BlueOffset / 100.0);

        p.HslActive = !Hsl.IsIdentity ? 1 : 0;
        for (int i = 0; i < 8; i++)
        {
            var b = Hsl.Bands[i];
            p.HslHue[i] = (float)b.Hue.Clamp(-100, 100);
            p.HslSat[i] = (float)b.Saturation.Clamp(-100, 100);
            p.HslLum[i] = (float)b.Luminance.Clamp(-100, 100);
        }

        p.CurvesActive = !Curves.IsIdentity ? 1 : 0;
        if (p.CurvesActive != 0)
        {
            ReadOnlySpan<CurveChannel> channels =
            [
                CurveChannel.Rgb, CurveChannel.Luma, CurveChannel.R, CurveChannel.G, CurveChannel.B
            ];
            for (int r = 0; r < 5; r++)
            {
                double[] tbl = Curves.Table(channels[r], 256);
                for (int c = 0; c < 256; c++)
                    p.Curves[r * 256 + c] = (float)tbl[c];
            }
        }

        if (Lut is { On: true } lutRef && loadedLut != null && pinnedLutPtr != 0)
        {
            p.LutEnabled = 1;
            p.LutIntensity = (float)lutRef.Intensity.Clamp(0, 1);
            p.LutSize = (uint)loadedLut.Size;
            p.LutEncoding = (uint)lutRef.Encoding;
            for (int i = 0; i < 3; i++)
            {
                p.LutDmin[i] = loadedLut.DomainMin[i];
                p.LutDmax[i] = loadedLut.DomainMax[i];
            }
            p.LutTable = pinnedLutPtr;
        }

        p.SharpenAmount = (float)SharpenAmount.Clamp(0, 2);
        p.SharpenRadius = (float)SharpenRadius.Clamp(0.5, 3);
        return p;
    }

    private static unsafe void WriteZone(ColorBalanceZone z, float* dst)
    {
        dst[0] = (float)z.HueDeg;
        dst[1] = (float)z.Saturation.Clamp(0, 1);
        dst[2] = (float)z.Luminance.Clamp(-1, 1);
        dst[3] = 0f;
    }

    public bool ValueEquals(Adjustments? other)
    {
        if (other is null) return false;
        return Enabled == other.Enabled &&
               Math.Abs(Temperature - other.Temperature) < 1e-6 &&
               Math.Abs(Tint - other.Tint) < 1e-6 &&
               Math.Abs(Exposure - other.Exposure) < 1e-6 &&
               Math.Abs(Contrast - other.Contrast) < 1e-6 &&
               Math.Abs(Brightness - other.Brightness) < 1e-6 &&
               Math.Abs(Highlights - other.Highlights) < 1e-6 &&
               Math.Abs(Shadows - other.Shadows) < 1e-6 &&
               Math.Abs(Whites - other.Whites) < 1e-6 &&
               Math.Abs(Blacks - other.Blacks) < 1e-6 &&
               Math.Abs(Saturation - other.Saturation) < 1e-6 &&
               Math.Abs(Vibrance - other.Vibrance) < 1e-6 &&
               Math.Abs(VignetteAmount - other.VignetteAmount) < 1e-6 &&
               Math.Abs(VignetteMidpoint - other.VignetteMidpoint) < 1e-6 &&
               ColorBalance == other.ColorBalance &&
               ChannelMixer == other.ChannelMixer &&
               Hsl.ValueEquals(other.Hsl) &&
               Curves.ValueEquals(other.Curves) &&
               Lut == other.Lut &&
               Math.Abs(SharpenAmount - other.SharpenAmount) < 1e-6 &&
               Math.Abs(SharpenRadius - other.SharpenRadius) < 1e-6;
    }
}
