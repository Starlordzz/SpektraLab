using SpektraLab.Core.Localization;

namespace SpektraLab.Core.Model;

public enum ExportFormat
{
    Jpeg,
    Png8,
    Png16,
    Tiff16,
    Heif,
    Dpx10,
    TiffDi,
    Cube
}

public static class ExportFormatExtensions
{
    public static string WireCode(this ExportFormat fmt) => fmt switch
    {
        ExportFormat.Jpeg => "jpeg",
        ExportFormat.Png8 => "png8",
        ExportFormat.Png16 => "png16",
        ExportFormat.Tiff16 => "tiff16",
        ExportFormat.Heif => "heif",
        ExportFormat.Dpx10 => "dpx10",
        ExportFormat.TiffDi => "tiff_di",
        ExportFormat.Cube => "cube",
        _ => "jpeg"
    };

    public static string DefaultExtension(this ExportFormat fmt) => fmt switch
    {
        ExportFormat.Jpeg => ".jpg",
        ExportFormat.Png8 or ExportFormat.Png16 => ".png",
        ExportFormat.Tiff16 or ExportFormat.TiffDi => ".tif",
        ExportFormat.Heif => ".heic",
        ExportFormat.Dpx10 => ".dpx",
        ExportFormat.Cube => ".cube",
        _ => ".jpg"
    };
}

public enum ExportTargetSpace
{
    SRgb,
    DisplayP3,
    AdobeRgb,
    ProPhoto
}

public static class ExportTargetSpaceExtensions
{
    public static string WireCode(this ExportTargetSpace cs) => cs switch
    {
        ExportTargetSpace.SRgb => "srgb",
        ExportTargetSpace.DisplayP3 => "display-p3",
        ExportTargetSpace.AdobeRgb => "adobe-rgb",
        ExportTargetSpace.ProPhoto => "prophoto",
        _ => "srgb"
    };
}

public sealed record ExportRecipe
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Title { get; init; } = "Web JPEG";
    public ExportFormat Format { get; init; } = ExportFormat.Jpeg;
    public ExportTargetSpace TargetSpace { get; init; } = ExportTargetSpace.SRgb;
    public int JpegQuality { get; init; } = 92;
    public int MaxLongEdge { get; init; }
    public int Dpi { get; init; } = 300;
    public bool IncludeMetadata { get; init; } = true;
    public bool IncludeWatermarks { get; init; } = true;
    public string FilenameSuffix { get; init; } = "";
    public bool OverwriteExisting { get; init; }

    public ExportRecipe WithConfirmedOverwrite() => this with { OverwriteExisting = true };
}

public enum PrintPaper
{
    A4,
    A3,
    A5,
    Letter,
    In4x6,
    In5x7,
    In8x10,
    In11x14,
    Custom
}

public static class PrintPaperExtensions
{
    public static (double WidthMm, double HeightMm)? PortraitMm(this PrintPaper paper) => paper switch
    {
        PrintPaper.A4 => (210, 297),
        PrintPaper.A3 => (297, 420),
        PrintPaper.A5 => (148, 210),
        PrintPaper.Letter => (215.9, 279.4),
        PrintPaper.In4x6 => (101.6, 152.4),
        PrintPaper.In5x7 => (127.0, 177.8),
        PrintPaper.In8x10 => (203.2, 254.0),
        PrintPaper.In11x14 => (279.4, 355.6),
        PrintPaper.Custom => null,
        _ => (210, 297)
    };

    public static string Title(this PrintPaper p) => p switch
    {
        PrintPaper.A4 => "A4",
        PrintPaper.A3 => "A3",
        PrintPaper.A5 => "A5",
        PrintPaper.Letter => Localizer.LAs("Letter", "a paper size"),
        PrintPaper.In4x6 => "4 × 6 in",
        PrintPaper.In5x7 => "5 × 7 in",
        PrintPaper.In8x10 => "8 × 10 in",
        PrintPaper.In11x14 => "11 × 14 in",
        PrintPaper.Custom => Localizer.L("Custom"),
        _ => "A4"
    };
}

public enum PrintOrientation { Portrait, Landscape, Auto }
public enum PrintPlacement { Fit, Fill }
public enum PrintUnit { Millimetres, Inches }

public readonly record struct PrintMargins(double TopMm = 10, double RightMm = 10, double BottomMm = 10, double LeftMm = 10)
{
    public PrintMargins Held() => new(
        TopMm.Clamp(0, 100),
        RightMm.Clamp(0, 100),
        BottomMm.Clamp(0, 100),
        LeftMm.Clamp(0, 100));
}

public readonly record struct PrintPosition(int Column = 1, int Row = 1);

public sealed record PrintLayout
{
    public const double LimitMegapixels = 120.0;

    public PrintPaper Paper { get; init; } = PrintPaper.A4;
    public double CustomWidthMm { get; init; } = 210.0;
    public double CustomHeightMm { get; init; } = 297.0;
    public PrintOrientation Orientation { get; init; } = PrintOrientation.Portrait;
    public PrintMargins Margins { get; init; } = new(10, 10, 10, 10);
    public bool LinkedMargins { get; init; } = true;
    public PrintUnit Unit { get; init; } = PrintUnit.Millimetres;
    public double BorderMm { get; init; }
    public PrintPlacement Placement { get; init; } = PrintPlacement.Fit;
    public PrintPosition Position { get; init; } = new(1, 1);
    public int Ppi { get; init; } = 300;
    public bool CropMarks { get; init; } = true;

    public (double WidthMm, double HeightMm) PaperMm => Paper.PortraitMm() ?? (CustomWidthMm, CustomHeightMm);

    public PrintLayout Held() => this with
    {
        Margins = Margins.Held(),
        BorderMm = BorderMm.Clamp(0, 50),
        CustomWidthMm = CustomWidthMm.Clamp(20, 1200),
        CustomHeightMm = CustomHeightMm.Clamp(20, 1200),
        Ppi = Ppi.Clamp(72, 1200)
    };
}

public enum PrintRefusalReason
{
    NoPicture,
    NoRoom,
    TooLarge,
    FillTooLarge
}

public readonly record struct SheetBox(int MinX, int MinY, int MaxX, int MaxY)
{
    public int Width => Math.Max(0, MaxX - MinX);
    public int Height => Math.Max(0, MaxY - MinY);
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public PixelSize Size => new(Width, Height);
}

public sealed record PrintSheetPlan
{
    public PrintLayout Layout { get; init; } = new();
    public bool Landscape { get; init; }
    public (double W, double H) SheetMm { get; init; }
    public (double X, double Y, double W, double H) PlacedMm { get; init; }
    public PixelSize SheetPixels { get; init; }
    public SheetBox AreaPixels { get; init; }
    public SheetBox PlacedPixels { get; init; }
    public SheetBox PicturePixels { get; init; }
    public PrintRefusalReason? Refusal { get; init; }
    public int? EffectivePpi { get; init; }

    public static PrintSheetPlan Compute(PrintLayout raw, PixelSize picture)
    {
        var l = raw.Held();
        int ppi = l.Ppi;
        int Px(double mm) => (int)Math.Round(mm / 25.4 * ppi);

        var baseMm = l.PaperMm;
        bool landscape = l.Orientation switch
        {
            PrintOrientation.Portrait => false,
            PrintOrientation.Landscape => true,
            _ => (picture.Width > picture.Height && baseMm.WidthMm < baseMm.HeightMm) ||
                 (!(picture.Height > picture.Width) && baseMm.WidthMm > baseMm.HeightMm)
        };
        double sheetW = landscape ? Math.Max(baseMm.WidthMm, baseMm.HeightMm) : Math.Min(baseMm.WidthMm, baseMm.HeightMm);
        double sheetH = landscape ? Math.Min(baseMm.WidthMm, baseMm.HeightMm) : Math.Max(baseMm.WidthMm, baseMm.HeightMm);

        var sheetPx = new PixelSize(Math.Max(1, Px(sheetW)), Math.Max(1, Px(sheetH)));
        double cellX = l.Margins.LeftMm;
        double cellY = l.Margins.TopMm;
        double cellW = sheetW - l.Margins.LeftMm - l.Margins.RightMm;
        double cellH = sheetH - l.Margins.TopMm - l.Margins.BottomMm;

        double areaX = cellX + l.BorderMm;
        double areaY = cellY + l.BorderMm;
        double areaW = cellW - 2.0 * l.BorderMm;
        double areaH = cellH - 2.0 * l.BorderMm;

        SheetBox ToBox(double x, double y, double w, double h) =>
            new(Px(x), Px(y), Px(x + w), Px(y + h));

        var areaBox = ToBox(areaX, areaY, areaW, areaH);
        PrintRefusalReason? refusal = sheetPx.Megapixels > PrintLayout.LimitMegapixels ? PrintRefusalReason.TooLarge : null;

        if (picture.Width <= 0 || picture.Height <= 0)
            return new() { Layout = l, Landscape = landscape, SheetMm = (sheetW, sheetH), SheetPixels = sheetPx, AreaPixels = areaBox, Refusal = refusal ?? PrintRefusalReason.NoPicture };

        if (areaW <= 0 || areaH <= 0 || areaBox.IsEmpty)
            return new() { Layout = l, Landscape = landscape, SheetMm = (sheetW, sheetH), SheetPixels = sheetPx, AreaPixels = areaBox, Refusal = PrintRefusalReason.NoRoom };

        double r = (double)picture.Width / picture.Height;
        bool wider = r > areaW / areaH;
        double pw, ph;
        if (l.Placement == PrintPlacement.Fit)
            (pw, ph) = wider ? (areaW, areaW / r) : (areaH * r, areaH);
        else
            (pw, ph) = wider ? (areaH * r, areaH) : (areaW, areaW / r);

        double px = areaX + (areaW - pw) * l.Position.Column.Clamp(0, 2) / 2.0;
        double py = areaY + (areaH - ph) * l.Position.Row.Clamp(0, 2) / 2.0;

        var placedBox = ToBox(px, py, pw, ph);
        var picBox = new SheetBox(
            Math.Max(placedBox.MinX, areaBox.MinX),
            Math.Max(placedBox.MinY, areaBox.MinY),
            Math.Min(placedBox.MaxX, areaBox.MaxX),
            Math.Min(placedBox.MaxY, areaBox.MaxY));

        if (picBox.IsEmpty || placedBox.IsEmpty) refusal ??= PrintRefusalReason.NoRoom;
        if (refusal == null && placedBox != picBox && placedBox.Size.Megapixels > PrintLayout.LimitMegapixels)
            refusal = PrintRefusalReason.FillTooLarge;

        int? effPpi = null;
        if (!picBox.IsEmpty && placedBox.Width > 0 && placedBox.Height > 0)
        {
            double actualPpi = Math.Min(picture.Width / (pw / 25.4), picture.Height / (ph / 25.4));
            if (actualPpi < ppi * 0.98) effPpi = Math.Max(1, (int)Math.Round(actualPpi));
        }

        return new PrintSheetPlan
        {
            Layout = l,
            Landscape = landscape,
            SheetMm = (sheetW, sheetH),
            PlacedMm = (px, py, pw, ph),
            SheetPixels = sheetPx,
            AreaPixels = areaBox,
            PlacedPixels = placedBox,
            PicturePixels = picBox,
            Refusal = refusal,
            EffectivePpi = effPpi
        };
    }
}

public sealed record PrintRecipe
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "A4";
    public PrintLayout Layout { get; init; } = new();

    public static readonly IReadOnlyList<PrintRecipe> BuiltIn =
    [
        new() { Id = new Guid("5B1D0101-0000-4000-8000-5052494E5452"), Name = "A4", Layout = new PrintLayout { Paper = PrintPaper.A4 } },
        new() { Id = new Guid("5B1D0102-0000-4000-8000-5052494E5452"), Name = "Letter", Layout = new PrintLayout { Paper = PrintPaper.Letter, Unit = PrintUnit.Inches } },
        new() { Id = new Guid("5B1D0103-0000-4000-8000-5052494E5452"), Name = "8 × 10 in", Layout = new PrintLayout { Paper = PrintPaper.In8x10, Unit = PrintUnit.Inches } }
    ];
}

public sealed record ContactSheetOptions
{
    public int PageWidthPx { get; init; } = 2480;
    public int PageHeightPx { get; init; } = 3508;
    public int Columns { get; init; } = 4;
    public int Rows { get; init; } = 6;
    public int MarginPx { get; init; } = 120;
    public int GapPx { get; init; } = 48;
    public int Dpi { get; init; } = 300;
    public bool CropMarks { get; init; }
    public byte[] BackgroundRgb { get; init; } = [24, 24, 26];
    public byte[] TextRgb { get; init; } = [228, 226, 221];
    public string HeaderText { get; init; } = "SpektraLab Contact Sheet";
    public ExportFormat Format { get; init; } = ExportFormat.Jpeg;
    public ExportTargetSpace TargetSpace { get; init; } = ExportTargetSpace.SRgb;
    public int JpegQuality { get; init; } = 92;
}
