using SpektraLab.Core.Interop;
using SpektraLab.Core.Model;
using SpektraLab.Core.Storage;
using Xunit;

namespace SpektraLab.Tests;

public sealed class CreativeModesTests
{
    [Fact]
    public void HalfFrameDoubleExposureAndSpotRepairWorkEndToEnd()
    {
        using var engine = new EngineActor();
        using var a = SyntheticFrames.CreateColorCheckerFrame(64, 48);
        using var b = SyntheticFrames.CreateColorCheckerFrame(64, 48);

        var pair = new HalfFramePair { Orientation = PairOrientation.SideBySide, GapRatio = 0.05 };
        using var composedHalf = EngineActor.ComposeHalfFrame(a, b, pair.ToNative());
        var (hw, hh, hc) = EngineActor.GetFloatFrameInfo(composedHalf);
        Assert.True(hw > 128);
        Assert.Equal(48u, hh);
        Assert.Equal(3u, hc);

        foreach (var mode in Enum.GetValues<SpkDoubleBlendMode>())
        {
            var dbl = new DoubleExposure { BlendMode = mode, Balance = 0.5, ScaleB = 1.0 };
            using var composedDbl = EngineActor.ComposeDoubleExposure(a, b, dbl.ToNative());
            var (dw, dh, _) = EngineActor.GetFloatFrameInfo(composedDbl);
            Assert.Equal(64u, dw);
            Assert.Equal(48u, dh);
        }

        // Spot repair modifies pixels cleanly without throwing
        EngineActor.ApplySpotRepairs(a, [
            new SpkRepairSpot { X0 = 0.2f, Y0 = 0.2f, X1 = 0.2f, Y1 = 0.2f, Radius = 0.04f, HasShift = 0 }
        ]);
    }

    [Fact]
    public void WatermarkTokensMaskBakerAndCubeLutParserWork()
    {
        var exif = new WatermarkExifContext(Camera: "Leica M6", Film: "Tri-X 400", Lens: "35mm f/2", Date: "2026-12-04");
        Assert.Equal("Leica M6 · Tri-X 400 (35mm f/2)", exif.ExpandTokens("{camera} · {film} ({lens})"));

        var layer = new LocalLayer
        {
            Stage = LayerStage.Edit,
            Linear = new LinearGradientMask(0, 0, 1, 0),
            Strokes = [new BrushStroke(Guid.NewGuid(), [new(0.5, 0.5)], Radius: 0.1)],
            Invert = false,
            Print = new PrintDeltas { Exposure = 0.5 }
        };
        ushort[] mask = MaskBaker.Bake(layer, 64, 64);
        Assert.Equal(64 * 64, mask.Length);
        Assert.True(mask[0] > mask[63]);

        // Inline 2x2x2 identity .cube LUT
        string cube = """
            TITLE "Identity 2"
            LUT_3D_SIZE 2
            0 0 0
            1 0 0
            0 1 0
            1 1 0
            0 0 1
            1 0 1
            0 1 1
            1 1 1
            """;
        var parsed = CubeLutParser.ParseText(cube);
        Assert.Equal("Identity 2", parsed.Title);
        Assert.Equal(2, parsed.Size);
        Assert.Equal(24, parsed.TableRgb.Length);
    }

    [Fact]
    public void CatalogPersistsPairsDoublesMasksRepairsAndWatermarksRoundTrip()
    {
        using var scope = new TempDirScope();
        using var store = new CatalogStore(scope.Paths);

        var edit = new FrameEdit
        {
            Layers = new LocalLayers
            {
                Items =
                [
                    new LocalLayer { Name = "Sky", Stage = LayerStage.Scene, Linear = new LinearGradientMask(0, 0, 0, 1), Scene = new SceneDeltas { Exposure = -0.5 } },
                    new LocalLayer { Name = "Shadow Lift", Stage = LayerStage.Edit, Radial = new RadialGradientMask(0.5, 0.5, 0.4, 0.4), Print = new PrintDeltas { Shadows = 25 } }
                ]
            },
            Repairs = [new RepairLayer { Name = "Dust", Spots = [new RepairSpot(0.25, 0.3, 0.25, 0.3, 0.02)] }],
            Watermarks = [new WatermarkPlacement { Kind = WatermarkKind.Text, Text = "{camera} {film}" }]
        };

        var pairRec = new LibraryFrameRecord
        {
            Id = Guid.NewGuid(),
            Kind = FrameKind.HalfFramePair,
            FileName = "PairTest",
            Pair = new HalfFramePair { Orientation = PairOrientation.Stacked, GapRatio = 0.06, ExposureAEv = 0.5 },
            EditJson = CatalogStore.SerializeEdit(edit)
        };
        var dblRec = new LibraryFrameRecord
        {
            Id = Guid.NewGuid(),
            Kind = FrameKind.DoubleExposure,
            FileName = "DoubleTest",
            DoubleExposure = new DoubleExposure { BlendMode = SpkDoubleBlendMode.Screen, Balance = 0.65 },
            EditJson = CatalogStore.SerializeEdit(edit)
        };

        store.UpsertFrame(pairRec);
        store.UpsertFrame(dblRec);

        var loadedPair = store.GetFrame(pairRec.Id)!;
        var loadedDbl = store.GetFrame(dblRec.Id)!;
        Assert.Equal(PairOrientation.Stacked, loadedPair.Pair!.Orientation);
        Assert.Equal(SpkDoubleBlendMode.Screen, loadedDbl.DoubleExposure!.BlendMode);

        var loadedEdit = CatalogStore.DeserializeEdit(loadedPair.EditJson);
        Assert.Equal(2, loadedEdit.Layers.Items.Count);
        Assert.Single(loadedEdit.Repairs[0].Spots);
        Assert.Single(loadedEdit.Watermarks);

        var pairsSmart = store.QueryFrames(new LibraryQueryFilter(SmartFilterKind.FilmPairsAndDoubles));
        Assert.Equal(2, pairsSmart.Count);
    }
}
