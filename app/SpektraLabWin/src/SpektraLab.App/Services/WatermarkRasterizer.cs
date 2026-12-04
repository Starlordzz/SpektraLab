using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SpektraLab.Core.Model;

namespace SpektraLab.App.Services;

/// <summary>
/// Rasterizes active <see cref="WatermarkPlacement"/> items (text with EXIF tokens or logo images)
/// into an RGBA8 buffer passed straight into native <c>spkwin_export_image</c>.
/// </summary>
public static class WatermarkRasterizer
{
    public static byte[]? RenderOverlayRgba8(
        IReadOnlyList<WatermarkPlacement> placements,
        WatermarkExifContext exif,
        int width,
        int height)
    {
        var active = placements.Where(p => p.On).Take(WatermarkPlacement.MaxPerFrame).ToList();
        if (active.Count == 0 || width <= 0 || height <= 0) return null;

        int w = Math.Clamp(width, 1, 4096);
        int h = Math.Clamp(height, 1, 4096);

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            foreach (var p in active)
            {
                var (cx, cy) = WatermarkGeometry.CenterOnCanvas(p, w, h);
                dc.PushOpacity(Math.Clamp(p.Opacity, 0.0, 1.0));
                if (Math.Abs(p.RotationRad) > 1e-5)
                    dc.PushTransform(new RotateTransform(p.RotationRad * 180.0 / Math.PI, cx, cy));

                double shortSide = Math.Min(w, h);
                double targetW = Math.Max(8.0, p.Size * shortSide);

                if (p.Kind == WatermarkKind.Image && !string.IsNullOrEmpty(p.ImagePath) && System.IO.File.Exists(p.ImagePath))
                {
                    try
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.UriSource = new Uri(p.ImagePath, UriKind.Absolute);
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.EndInit();
                        bmp.Freeze();
                        double aspect = bmp.PixelHeight > 0 ? (double)bmp.PixelWidth / bmp.PixelHeight : 1.0;
                        double drawH = targetW / Math.Max(0.1, aspect);
                        dc.DrawImage(bmp, new Rect(cx - targetW * 0.5, cy - drawH * 0.5, targetW, drawH));
                    }
                    catch { }
                }
                else
                {
                    string txt = exif.ExpandTokens(p.Text);
                    if (!string.IsNullOrEmpty(txt))
                    {
                        Color col = Colors.White;
                        try { col = (Color)ColorConverter.ConvertFromString(p.ColorHex); } catch { }
                        var brush = new SolidColorBrush(col);
                        double fontSize = Math.Max(8.0, targetW * 0.14);
                        var tf = new Typeface(new FontFamily(p.FontFamily), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
                        var ft = new FormattedText(txt, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, fontSize, brush, 1.0);
                        dc.DrawText(ft, new Point(cx - ft.Width * 0.5, cy - ft.Height * 0.5));
                    }
                }

                if (Math.Abs(p.RotationRad) > 1e-5) dc.Pop();
                dc.Pop();
            }
        }

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        byte[] bgra = new byte[w * h * 4];
        rtb.CopyPixels(bgra, w * 4, 0);

        // Convert premultiplied BGRA -> straight/RGBA for native export compositor
        for (int i = 0; i < bgra.Length; i += 4)
        {
            byte b = bgra[i + 0];
            byte g = bgra[i + 1];
            byte r = bgra[i + 2];
            byte a = bgra[i + 3];
            if (a > 0 && a < 255)
            {
                r = (byte)Math.Clamp(r * 255 / a, 0, 255);
                g = (byte)Math.Clamp(g * 255 / a, 0, 255);
                b = (byte)Math.Clamp(b * 255 / a, 0, 255);
            }
            bgra[i + 0] = r;
            bgra[i + 1] = g;
            bgra[i + 2] = b;
            bgra[i + 3] = a;
        }
        return bgra;
    }
}
