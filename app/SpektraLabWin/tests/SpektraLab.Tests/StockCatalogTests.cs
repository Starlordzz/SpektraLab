using SpektraLab.Core.Catalog;
using Xunit;

namespace SpektraLab.Tests;

[Collection("LocalizerShared")]
public sealed class StockCatalogTests
{
    [Fact]
    public void LoadsAllMac250StocksAndPapers()
    {
        var cat = StockCatalog.Shared;
        Assert.True(cat.All.Count >= 100, $"Expected >=100 stocks & papers, found {cat.All.Count}");
        Assert.NotNull(cat.Stock("kodak_portra_400"));
        Assert.NotNull(cat.Stock("kodak_supra_endura"));
        Assert.NotNull(cat.Stock("fujifilm_velvia_50"));
        Assert.NotNull(cat.Stock("ilford_multigrade_iv_rc"));
    }

    [Fact]
    public void SlideFilmsReportScanReasonAndBlackAndWhiteDetected()
    {
        var cat = StockCatalog.Shared;
        Assert.True(cat.IsSlide("fujifilm_velvia_50"));
        Assert.False(cat.IsSlide("kodak_portra_400"));
        Assert.NotNull(cat.WhyNotPrinted("fujifilm_velvia_50", scanFilm: false, digitalIntermediate: false));
        Assert.Null(cat.WhyNotPrinted("kodak_portra_400", scanFilm: false, digitalIntermediate: false));
        Assert.True(cat.IsBlackAndWhite("kodak_double_x_5222"));
    }

    [Fact]
    public void SearchFiltersByCategoryAndQuery()
    {
        var cat = StockCatalog.Shared;
        var slides = cat.SearchFilms("Velvia", StockCategory.Slide);
        Assert.NotEmpty(slides);
        Assert.All(slides, s => Assert.True(s.IsSlide));
    }
}
