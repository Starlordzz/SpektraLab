using SpektraLab.Core.Model;
using SpektraLab.Core.Session;
using Xunit;

namespace SpektraLab.Tests;

[Collection("LocalizerShared")]
public sealed class EditHistoryTests
{
    [Fact]
    public void Bounded256StepsUndoRedoBranchCutAndLabelsWork()
    {
        var hist = new EditHistory(limit: 4);
        var e0 = new FrameEdit();
        hist.Seed(e0);

        var e1 = e0 with { Params = e0.Params with { FilmStock = "kodak_gold_200" } };
        var e2 = e1 with { Params = e1.Params with { ExposureCompensationEv = 0.5 } };
        var e3 = e2 with { Adjustments = e2.Adjustments with { Contrast = 20 } };
        var e4 = e3 with { Params = e3.Params with { PrintBrightnessStops = -0.3 } };
        var e5 = e4 with { Geometry = e4.Geometry with { Crop = new CropRect(0.1, 0.1, 0.8, 0.8) } };

        Assert.True(hist.Record(e0, e1));
        Assert.True(hist.Record(e1, e2));
        Assert.True(hist.Record(e2, e3));
        Assert.True(hist.Record(e3, e4));
        Assert.Equal(4, hist.Count);
        Assert.False(hist.BaseIsEarlier);

        // 5th step overflows limit 4 -> base shifts to e1 and BaseIsEarlier becomes true
        Assert.True(hist.Record(e4, e5));
        Assert.Equal(4, hist.Count);
        Assert.True(hist.BaseIsEarlier);
        Assert.Equal("Crop", hist.Entries[^1].Label);

        var back = hist.Undo();
        Assert.Equal(e4, back);
        Assert.True(hist.CanRedo);

        var branch = e4 with { Leak = new LeakSettings { Kind = LeakKind.Corner } };
        Assert.True(hist.Record(e4, branch));
        Assert.False(hist.CanRedo);
    }
}
