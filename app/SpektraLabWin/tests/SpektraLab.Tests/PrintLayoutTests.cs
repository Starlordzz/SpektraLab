using System.Buffers.Binary;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Session;
using SpektraLab.Core.Storage;
using SpektraLab.Core.Model;
using Xunit;

namespace SpektraLab.Tests;

public sealed class PrintLayoutTests
{
    [Theory]
    [InlineData(PrintPlacement.Fit)]
    [InlineData(PrintPlacement.Fill)]
    public async Task ExportedPixelsRespectThePlannedRectangleAndDensity(PrintPlacement placement)
    {
        using var scope = new TempDirScope();
        using var engine = new EngineActor();
        using var scheduler = new RenderScheduler();
        using var source = SyntheticFrames.CreateColorCheckerFrame(128, 96);
        var edit = FrameEdit.CreateBorn("kodak_portra_400", "kodak_supra_endura", new PixelSize(128, 96), false) with
        {
            FilmOff = true,
            PrintCrop = new PrintCrop { QuarterTurns = 1, Crop = new CropRect(0.05, 0.04, 0.8, 0.5) }
        };
        await using var session = await OpenFrameSession.OpenSyntheticAsync(engine, scheduler,
            new AppSettingsStore(scope.Paths), source, edit, new PixelSize(128, 96));
        var layout = new PrintLayout
        {
            Paper = PrintPaper.Custom,
            CustomWidthMm = 48,
            CustomHeightMm = 58,
            Orientation = PrintOrientation.Portrait,
            Margins = new PrintMargins(4, 5, 6, 8),
            LinkedMargins = false,
            BorderMm = 2,
            Placement = placement,
            Position = new PrintPosition(2, 2),
            Ppi = 96,
            CropMarks = false
        };

        var plan = PrintSheetPlan.Compute(layout, edit.PrintCrop.OutputDimensions(new PixelSize(128, 96)));
        Assert.Null(plan.Refusal);
        string path = Path.Combine(scope.Root, "排版 校验.png");
        await session.ExportPrintSheetAsync(path, ExportFormat.Png8, layout);
        var picture = SyntheticFrames.DecodePng8(path);
        Assert.Equal(plan.SheetPixels.Width, picture.Width);
        Assert.Equal(plan.SheetPixels.Height, picture.Height);
        var pixels = picture.Pixels;
        bool IsWhite(int x, int y)
        {
            int offset = (y * picture.Width + x) * picture.Channels;
            return pixels[offset] == 255 && pixels[offset + 1] == 255 && pixels[offset + 2] == 255;
        }
        var box = plan.PicturePixels;
        Assert.True(IsWhite(box.MinX - 1, box.MinY));
        Assert.True(IsWhite(box.MinX, box.MinY - 1));
        Assert.True(IsWhite(box.MaxX, box.MaxY - 1));
        Assert.True(IsWhite(box.MaxX - 1, box.MaxY));
        Assert.False(IsWhite(box.MinX + box.Width / 2, box.MinY + box.Height / 2));
        var bytes = File.ReadAllBytes(path);
        Assert.Equal("pHYs", System.Text.Encoding.ASCII.GetString(bytes, 37, 4));
        Assert.Equal(3780, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(41, 4)));
        Assert.Equal(3780, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(45, 4)));
        Assert.Equal(1, bytes[49]);
    }

    [Fact]
    public void FitAndFillRespectMarginsBordersPositionAndLowPpiWarning()
    {
        var layout = new PrintLayout
        {
            Paper = PrintPaper.A4,
            Orientation = PrintOrientation.Portrait,
            Margins = new PrintMargins(10, 10, 10, 10),
            BorderMm = 5,
            Placement = PrintPlacement.Fit,
            Position = new PrintPosition(1, 1),
            Ppi = 300
        };

        // A4 portrait at 300 DPI = 2480 x 3508 px; printable area = 180 x 267 mm
        var highRes = PrintSheetPlan.Compute(layout, new PixelSize(4500, 3000));
        Assert.Null(highRes.Refusal);
        Assert.Equal(2480, highRes.SheetPixels.Width);
        Assert.Equal(3508, highRes.SheetPixels.Height);
        Assert.Null(highRes.EffectivePpi);

        // 800x600 picture blown up onto 180mm area triggers low-PPI warning
        var lowRes = PrintSheetPlan.Compute(layout, new PixelSize(800, 600));
        Assert.NotNull(lowRes.EffectivePpi);
        Assert.True(lowRes.EffectivePpi < 300);

        // Excessively large sheet refuses cleanly
        var huge = PrintSheetPlan.Compute(layout with { Ppi = 1200, Paper = PrintPaper.Custom, CustomWidthMm = 500, CustomHeightMm = 500 }, new PixelSize(2000, 2000));
        Assert.Equal(PrintRefusalReason.TooLarge, huge.Refusal);
    }

    [Theory]
    [InlineData(300)]
    [InlineData(600)]
    public async Task PrintSheetEmbedsRequestedDensityInJpegPng16AndTiff16(int ppi)
    {
        using var scope = new TempDirScope();
        using var engine = new EngineActor();
        using var scheduler = new RenderScheduler();
        using var source = SyntheticFrames.CreateColorCheckerFrame(64, 48);
        var edit = FrameEdit.CreateBorn("kodak_portra_400", "kodak_supra_endura", new PixelSize(64, 48), false) with
        {
            FilmOff = true
        };
        await using var session = await OpenFrameSession.OpenSyntheticAsync(engine, scheduler,
            new AppSettingsStore(scope.Paths), source, edit, new PixelSize(64, 48));

        var layout = new PrintLayout
        {
            Paper = PrintPaper.Custom,
            CustomWidthMm = 20,
            CustomHeightMm = 20,
            Orientation = PrintOrientation.Portrait,
            Margins = new PrintMargins(2, 2, 2, 2),
            BorderMm = 1,
            Placement = PrintPlacement.Fit,
            Ppi = ppi,
            CropMarks = false
        };

        // 1. JPEG APP0 JFIF density (units=1 DPI)
        string jpgPath = Path.Combine(scope.Root, $"sheet_{ppi}.jpg");
        await session.ExportPrintSheetAsync(jpgPath, ExportFormat.Jpeg, layout);
        byte[] jpg = File.ReadAllBytes(jpgPath);
        int jfifPos = FindJpegApp0Jfif(jpg);
        Assert.True(jfifPos >= 0, "Expected APP0 JFIF segment in exported JPEG");
        Assert.Equal(1, jpg[jfifPos + 7]); // units = dots per inch
        Assert.Equal(ppi, BinaryPrimitives.ReadUInt16BigEndian(jpg.AsSpan(jfifPos + 8, 2)));
        Assert.Equal(ppi, BinaryPrimitives.ReadUInt16BigEndian(jpg.AsSpan(jfifPos + 10, 2)));

        // 2. PNG16 pHYs chunk
        string pngPath = Path.Combine(scope.Root, $"sheet_{ppi}_16.png");
        await session.ExportPrintSheetAsync(pngPath, ExportFormat.Png16, layout);
        byte[] png = File.ReadAllBytes(pngPath);
        int physOff = FindPngChunkData(png, "pHYs");
        Assert.True(physOff >= 0, "Expected pHYs chunk in exported 16-bit PNG");
        int expectedPpm = (int)Math.Round(ppi / 0.0254);
        Assert.Equal(expectedPpm, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(physOff, 4)));
        Assert.Equal(expectedPpm, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(physOff + 4, 4)));
        Assert.Equal(1, png[physOff + 8]);

        // 3. TIFF16 IFD0 XResolution (0x011A), YResolution (0x011B), ResolutionUnit (0x0128 == 2)
        string tifPath = Path.Combine(scope.Root, $"sheet_{ppi}_16.tif");
        await session.ExportPrintSheetAsync(tifPath, ExportFormat.Tiff16, layout);
        byte[] tif = File.ReadAllBytes(tifPath);
        var (xDpi, yDpi, resUnit) = ReadTiffDensity(tif);
        Assert.Equal(2, resUnit);
        Assert.True(Math.Abs(xDpi - ppi) < 1e-2, $"Expected TIFF XResolution {ppi}, got {xDpi}");
        Assert.True(Math.Abs(yDpi - ppi) < 1e-2, $"Expected TIFF YResolution {ppi}, got {yDpi}");
    }

    [Fact]
    public void ViewportCoordinateMapperRoundTripsCropRotateFlipStraighten()
    {
        var pictureSize = new PixelSize(1200, 800);
        var crop = new CropRect(0.1, 0.15, 0.7, 0.65);

        foreach (int turns in new[] { 0, 1, 2, 3 })
        foreach (bool flipH in new[] { false, true })
        foreach (bool flipV in new[] { false, true })
        foreach (double deg in new[] { -12.0, 0.0, 7.5 })
        {
            var view = new SpkViewState
            {
                CropX = (float)crop.X,
                CropY = (float)crop.Y,
                CropW = (float)crop.W,
                CropH = (float)crop.H,
                RotateSteps = turns,
                FlipH = flipH ? 1 : 0,
                FlipV = flipV ? 1 : 0,
                StraightenDeg = (float)deg
            };

            foreach (var (u, v) in new[] { (0.25, 0.35), (0.72, 0.61) })
            {
                bool inside = ViewportCoordinateMapper.TryCropUvToFrameUv(u, v, view, pictureSize, out double fu, out double fv);
                Assert.True(inside);
                var (rtU, rtV) = ViewportCoordinateMapper.FrameUvToCropUv(fu, fv, view, pictureSize);
                Assert.True(Math.Abs(rtU - u) < 1e-6 && Math.Abs(rtV - v) < 1e-6,
                    $"Round-trip failed for turns={turns}, flipH={flipH}, flipV={flipV}, deg={deg}: ({u},{v}) -> ({fu},{fv}) -> ({rtU},{rtV})");
            }
        }
    }

    private static int FindJpegApp0Jfif(byte[] jpg)
    {
        if (jpg.Length < 4 || jpg[0] != 0xFF || jpg[1] != 0xD8) return -1;
        int pos = 2;
        while (pos + 4 <= jpg.Length)
        {
            if (jpg[pos] != 0xFF) break;
            byte marker = jpg[pos + 1];
            if (marker == 0xDA || marker == 0xD9) break;
            if (marker == 0x00 || (marker >= 0xD0 && marker <= 0xD7) || marker == 0x01) { pos += 2; continue; }
            int segLen = BinaryPrimitives.ReadUInt16BigEndian(jpg.AsSpan(pos + 2, 2));
            int dataStart = pos + 4;
            if (marker == 0xE0 && segLen >= 14 && dataStart + 5 <= jpg.Length &&
                jpg[dataStart] == 'J' && jpg[dataStart + 1] == 'F' && jpg[dataStart + 2] == 'I' && jpg[dataStart + 3] == 'F' && jpg[dataStart + 4] == 0)
            {
                return dataStart;
            }
            pos += 2 + segLen;
        }
        return -1;
    }

    private static int FindPngChunkData(byte[] png, string chunkType)
    {
        int pos = 8;
        while (pos + 12 <= png.Length)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(pos, 4));
            string type = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4);
            if (type == chunkType) return pos + 8;
            if (type == "IEND") break;
            pos += 12 + len;
        }
        return -1;
    }

    private static (double X, double Y, int Unit) ReadTiffDensity(byte[] tif)
    {
        bool le = tif[0] == (byte)'I' && tif[1] == (byte)'I';
        ushort U16(int o) => le ? BinaryPrimitives.ReadUInt16LittleEndian(tif.AsSpan(o, 2)) : BinaryPrimitives.ReadUInt16BigEndian(tif.AsSpan(o, 2));
        uint U32(int o) => le ? BinaryPrimitives.ReadUInt32LittleEndian(tif.AsSpan(o, 4)) : BinaryPrimitives.ReadUInt32BigEndian(tif.AsSpan(o, 4));

        Assert.Equal(42, U16(2));
        int ifdOffset = (int)U32(4);
        int count = U16(ifdOffset);
        double x = 0, y = 0;
        int unit = 0;
        for (int i = 0; i < count; i++)
        {
            int e = ifdOffset + 2 + i * 12;
            ushort tag = U16(e);
            uint valOrOff = U32(e + 8);
            if (tag == 0x011A) x = (double)U32((int)valOrOff) / U32((int)valOrOff + 4);
            else if (tag == 0x011B) y = (double)U32((int)valOrOff) / U32((int)valOrOff + 4);
            else if (tag == 0x0128) unit = U16(e + 8);
        }
        return (x, y, unit);
    }
}
