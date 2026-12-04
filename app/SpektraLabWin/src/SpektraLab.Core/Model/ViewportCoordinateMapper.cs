using SpektraLab.Core.Interop;

namespace SpektraLab.Core.Model;

/// <summary>
/// Bidirectional UV projection between displayed crop-rect UV and canonical developed-frame UV,
/// matching the GPU viewport shader (<c>d3d11_viewport.cpp</c> crop -> straighten -> flip -> rotate).
/// </summary>
public static class ViewportCoordinateMapper
{
    public static bool TryCropUvToFrameUv(
        double cropU,
        double cropV,
        in SpkViewState view,
        PixelSize pictureSize,
        out double frameU,
        out double frameV)
    {
        int rot = ((view.RotateSteps % 4) + 4) % 4;
        double oriW = (rot & 1) != 0 ? pictureSize.Height : pictureSize.Width;
        double oriH = (rot & 1) != 0 ? pictureSize.Width : pictureSize.Height;
        if (oriW <= 0) oriW = 1.0;
        if (oriH <= 0) oriH = 1.0;

        double cw = view.CropW > 0 ? view.CropW : 1.0;
        double ch = view.CropH > 0 ? view.CropH : 1.0;
        double u = view.CropX + cropU * cw;
        double v = view.CropY + cropV * ch;

        if (Math.Abs(view.StraightenDeg) > 1e-6f)
        {
            double px = (u - 0.5) * oriW;
            double py = (v - 0.5) * oriH;
            double radians = -view.StraightenDeg * (Math.PI / 180.0);
            double c = Math.Cos(radians);
            double s = Math.Sin(radians);
            u = (c * px - s * py) / oriW + 0.5;
            v = (s * px + c * py) / oriH + 0.5;
        }

        if (view.FlipH != 0) u = 1.0 - u;
        if (view.FlipV != 0) v = 1.0 - v;

        (u, v) = rot switch
        {
            1 => (v, 1.0 - u),
            2 => (1.0 - u, 1.0 - v),
            3 => (1.0 - v, u),
            _ => (u, v)
        };

        frameU = u;
        frameV = v;
        return u is >= 0.0 and <= 1.0 && v is >= 0.0 and <= 1.0;
    }

    public static (double CropU, double CropV) FrameUvToCropUv(
        double frameU,
        double frameV,
        in SpkViewState view,
        PixelSize pictureSize)
    {
        int rot = ((view.RotateSteps % 4) + 4) % 4;
        double oriW = (rot & 1) != 0 ? pictureSize.Height : pictureSize.Width;
        double oriH = (rot & 1) != 0 ? pictureSize.Width : pictureSize.Height;
        if (oriW <= 0) oriW = 1.0;
        if (oriH <= 0) oriH = 1.0;

        double cw = view.CropW > 0 ? view.CropW : 1.0;
        double ch = view.CropH > 0 ? view.CropH : 1.0;

        var (u, v) = rot switch
        {
            1 => (1.0 - frameV, frameU),
            2 => (1.0 - frameU, 1.0 - frameV),
            3 => (frameV, 1.0 - frameU),
            _ => (frameU, frameV)
        };

        if (view.FlipV != 0) v = 1.0 - v;
        if (view.FlipH != 0) u = 1.0 - u;

        if (Math.Abs(view.StraightenDeg) > 1e-6f)
        {
            double qx = (u - 0.5) * oriW;
            double qy = (v - 0.5) * oriH;
            double radians = view.StraightenDeg * (Math.PI / 180.0);
            double c = Math.Cos(radians);
            double s = Math.Sin(radians);
            u = (c * qx - s * qy) / oriW + 0.5;
            v = (s * qx + c * qy) / oriH + 0.5;
        }

        return ((u - view.CropX) / cw, (v - view.CropY) / ch);
    }
}
