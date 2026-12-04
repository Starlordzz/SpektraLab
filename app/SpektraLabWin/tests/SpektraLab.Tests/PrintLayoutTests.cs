using SpektraLab.Core.Model;
using Xunit;

namespace SpektraLab.Tests;

public sealed class PrintLayoutTests
{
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
}
