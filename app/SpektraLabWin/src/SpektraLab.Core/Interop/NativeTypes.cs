using System.Runtime.InteropServices;
using System.Text;

namespace SpektraLab.Core.Interop;

public enum SpkStatus : int
{
    Ok = 0,
    ErrUser = -1,
    ErrFile = -2,
    ErrEngine = -3,
    ErrGpu = -4,
    ErrCancelled = -5,
    ErrUnsupported = -6,
    ErrInternal = -7
}

public enum SpkDoubleBlendMode : int
{
    Additive = 0,
    Weighted = 1,
    Screen = 2,
    Multiply = 3
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct SpkProbeInfo
{
    public uint Width;
    public uint Height;
    public int Orientation;
    public int IsRaw;
    public int HasAsShotWb;
    public double AsShotTempK;
    public double AsShotTint;
    public double Iso;
    public double ShutterS;
    public double Aperture;
    public double FocalMm;
    public fixed byte Make[128];
    public fixed byte Model[128];
    public fixed byte Lens[256];
    public fixed byte DatetimeOriginal[64];
    public fixed byte Kind[32];

    public string GetMake() { fixed (byte* p = Make) return ReadUtf8(p, 128); }
    public string GetModel() { fixed (byte* p = Model) return ReadUtf8(p, 128); }
    public string GetLens() { fixed (byte* p = Lens) return ReadUtf8(p, 256); }
    public string GetDatetimeOriginal() { fixed (byte* p = DatetimeOriginal) return ReadUtf8(p, 64); }
    public string GetKind() { fixed (byte* p = Kind) return ReadUtf8(p, 32); }

    public void SetMake(string? s) { fixed (byte* p = Make) WriteUtf8(p, 128, s); }
    public void SetModel(string? s) { fixed (byte* p = Model) WriteUtf8(p, 128, s); }
    public void SetLens(string? s) { fixed (byte* p = Lens) WriteUtf8(p, 256, s); }
    public void SetDatetimeOriginal(string? s) { fixed (byte* p = DatetimeOriginal) WriteUtf8(p, 64, s); }
    public void SetKind(string? s) { fixed (byte* p = Kind) WriteUtf8(p, 32, s); }

    internal static string ReadUtf8(byte* ptr, int maxLen)
    {
        int len = 0;
        while (len < maxLen && ptr[len] != 0) len++;
        return len == 0 ? string.Empty : Encoding.UTF8.GetString(ptr, len);
    }

    internal static void WriteUtf8(byte* ptr, int maxLen, string? value)
    {
        for (int i = 0; i < maxLen; i++) ptr[i] = 0;
        if (string.IsNullOrEmpty(value) || maxLen <= 1) return;
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        int copy = Math.Min(utf8.Length, maxLen - 1);
        for (int i = 0; i < copy; i++) ptr[i] = utf8[i];
        ptr[copy] = 0;
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct SpkDecodeOptions
{
    public int RawHeadroom;
    public int HasCustomWb;
    public double TemperatureK;
    public double Tint;
    public int ApplyLensCustom;
    public double LensDistortionK1;
    public double LensVignettingK1;
    public double LensTcaR;
    public double LensTcaB;
    public int HasCut;
    public double CutX;
    public double CutY;
    public double CutW;
    public double CutH;
}

[StructLayout(LayoutKind.Sequential)]
public struct SpkRepairSpot
{
    public float X0;
    public float Y0;
    public float X1;
    public float Y1;
    public float Radius;
    public int HasShift;
    public float ShiftX;
    public float ShiftY;
}

[StructLayout(LayoutKind.Sequential)]
public struct SpkDoubleExposureOptions
{
    public int BlendMode;
    public float Balance;
    public float OffsetX;
    public float OffsetY;
    public float ScaleB;
}

[StructLayout(LayoutKind.Sequential)]
public struct SpkHalfFrameOptions
{
    public int Vertical;
    public float GapRatio;
    public float ExposureAEv;
    public float ExposureBEv;
    public float SeptumLevel;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct SpkLayer2Params
{
    public int Enabled;
    public float Temperature;
    public float Tint;
    public float Exposure;
    public float Contrast;
    public float Brightness;
    public float Highlights;
    public float Shadows;
    public float Whites;
    public float Blacks;
    public float Saturation;
    public float Vibrance;
    public float VignetteAmount;
    public float VignetteMidpoint;

    public fixed float CbMaster[4];
    public fixed float CbShadows[4];
    public fixed float CbMidtones[4];
    public fixed float CbHighlights[4];

    public int MixerActive;
    public fixed float MixR[3];
    public fixed float MixG[3];
    public fixed float MixB[3];

    public int HslActive;
    public fixed float HslHue[8];
    public fixed float HslSat[8];
    public fixed float HslLum[8];

    public int CurvesActive;
    public fixed float Curves[5 * 256];

    public int LutEnabled;
    public float LutIntensity;
    public uint LutSize;
    public uint LutEncoding;
    public fixed float LutDmin[3];
    public fixed float LutDmax[3];
    public nint LutTable;

    public float SharpenAmount;
    public float SharpenRadius;

    public static SpkLayer2Params CreateDefault()
    {
        SpkLayer2Params p = default;
        NativeMethods.spkwin_layer2_default_params(out p);
        return p;
    }
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct SpkLocalLayer
{
    public int Enabled;
    public float Coverage;
    public uint Width;
    public uint Height;
    public nint MaskU16;
    public fixed float Delta[11];
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct SpkSceneLayerDesc
{
    public nint MaskU16;
    public uint Width;
    public uint Height;
    public fixed float LogGain[3];
    public float Coverage;
}

[StructLayout(LayoutKind.Sequential)]
public struct SpkViewState
{
    public float Zoom;
    public float PanX;
    public float PanY;
    public float CropX;
    public float CropY;
    public float CropW;
    public float CropH;
    public float StraightenDeg;
    public int RotateSteps;
    public int FlipH;
    public int FlipV;
    public int CompareMode;
    public float SplitPos;
    public int ShowCropGrid;
    public int MaskOverlay;
    public float BgR;
    public float BgG;
    public float BgB;

    public static SpkViewState CreateDefault()
    {
        NativeMethods.spkwin_view_default_state(out SpkViewState v);
        return v;
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct SpkExportOptions
{
    public nint OutputPathUtf8;
    public nint Format;
    public nint TargetSpace;
    public int JpegQuality;
    public uint MaxLongEdge;
    public uint Dpi;
    public int Overwrite;
    public int IncludeMetadata;
    public int HasExif;
    public SpkProbeInfo Exif;
    public float CropX;
    public float CropY;
    public float CropW;
    public float CropH;
    public float StraightenDeg;
    public int RotateSteps;
    public int FlipH;
    public int FlipV;
    public nint WatermarkRgba8;
    public uint WatermarkW;
    public uint WatermarkH;
}

[StructLayout(LayoutKind.Sequential)]
public struct SpkSheetItem
{
    public nint Frame;
    public SpkLayer2Params Layer2;
    public nint LocalLayers;
    public uint LocalLayerCount;
    public float CropX;
    public float CropY;
    public float CropW;
    public float CropH;
    public int RotateSteps;
    public int FlipH;
    public int FlipV;
    public nint CaptionUtf8;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct SpkSheetOptions
{
    public nint OutputPathUtf8;
    public nint Format;
    public nint TargetSpace;
    public uint PageW;
    public uint PageH;
    public uint Cols;
    public uint Rows;
    public uint MarginPx;
    public uint GapPx;
    public uint Dpi;
    public int JpegQuality;
    public int CropMarks;
    public fixed byte BgRgb[3];
    public fixed byte TextRgb[3];
    public int Overwrite;
    public nint HeaderUtf8;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SpkPrintSheetPlacement
{
    public int AreaX0;
    public int AreaY0;
    public int AreaX1;
    public int AreaY1;
    public int PlacedX0;
    public int PlacedY0;
    public int PlacedX1;
    public int PlacedY1;
    public float StraightenDeg;
}
