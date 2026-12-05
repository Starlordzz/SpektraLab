using System.Text.Json;
using SpektraLab.Core.Catalog;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Model;
using Xunit;

namespace SpektraLab.Tests;

public sealed class EngineWireTests
{
    [Fact]
    public void AllWireKeysExistInLiveEngineParamsSchema()
    {
        using var engine = new EngineActor();
        string schemaJson = engine.ParamsSchemaJson();
        using var doc = JsonDocument.Parse(schemaJson);
        var schemaKeys = new HashSet<string>(StringComparer.Ordinal);
        if (doc.RootElement.TryGetProperty("fields", out var fieldsEl) && fieldsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in fieldsEl.EnumerateArray())
            {
                if (f.TryGetProperty("name", out var n)) schemaKeys.Add(n.GetString()!);
            }
        }
        else if (doc.RootElement.TryGetProperty("params", out var pEl) && pEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in pEl.EnumerateObject()) schemaKeys.Add(prop.Name);
        }

        Assert.NotEmpty(schemaKeys);

        var edit = FrameEdit.CreateBorn("kodak_portra_400", "kodak_supra_endura", new PixelSize(149, 100), false) with
        {
            FilmEdge = new FilmEdgeSettings { Active = true, Format = FilmEdgeFormat.F135 },
            DateBack = new DateBackSettings { Active = true, Style = DateBackFace.Lcd },
            Leak = new LeakSettings { Kind = LeakKind.Back, Amount = 0.6, Edge = 0.25, Seed = 42 },
            Lens = new LensSettings { Filter = SoftFilter.BlackMist, Strength = 0.5, Character = LensCharacter.Swirl, Amount = 0.7 }
        };
        var ctx = new WireContext(DefaultEdgeText: "PORTRA 400", DefaultDateText: "'26 12 04", SceneLayersStamp: "abc123");
        var map = EngineWire.BuildMap(edit, ctx);

        foreach (string key in map.Keys)
            Assert.Contains(key, schemaKeys);
    }

    [Fact]
    public void PrintExposureAndFilterShiftScaleMatchEngineContract()
    {
        var edit = new FrameEdit
        {
            Params = new FilmParams { PrintBrightnessStops = 1.0, YFilterShift = 0.5, MFilterShift = -0.25 }
        };
        var map = EngineWire.BuildMap(edit, new WireContext());
        Assert.Equal(0.5, Convert.ToDouble(map["print_exposure"]), 5);
        Assert.Equal(40.0, Convert.ToDouble(map["filter_shift_scale"]), 5);
    }

    [Fact]
    public void StepDeltaEmitsRestWhenSometimesSentLeaves()
    {
        var applied = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["film_stock"] = "kodak_portra_400",
            ["print_stock"] = "kodak_supra_endura",
            ["leak_kind"] = "back",
            ["scene_layers"] = "stamp99"
        };
        var now = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["film_stock"] = "kodak_portra_400",
            ["print_stock"] = "kodak_supra_endura"
        };

        var delta = EngineWire.ComputeStepDelta(applied, now);
        Assert.Equal("off", delta["leak_kind"]);
        Assert.Equal("", delta["scene_layers"]);
    }

    [Fact]
    public void ClassifyChangeSeparatesLivePrintReprintRedevelopLayer2AndRedecode()
    {
        var ctx = new WireContext();
        var baseEdit = new FrameEdit();

        Assert.Equal(ChangeImpact.LivePrintOnly,
            EngineWire.ClassifyChange(baseEdit, baseEdit with { Params = baseEdit.Params with { PrintBrightnessStops = 0.5 } }, ctx, ctx));
        Assert.Equal(ChangeImpact.Reprint,
            EngineWire.ClassifyChange(baseEdit, baseEdit with { Params = baseEdit.Params with { PrintStock = "kodak_endura_premier" } }, ctx, ctx));
        Assert.Equal(ChangeImpact.Redevelop,
            EngineWire.ClassifyChange(baseEdit, baseEdit with { Params = baseEdit.Params with { ExposureCompensationEv = 0.7 } }, ctx, ctx));
        Assert.Equal(ChangeImpact.Layer2Only,
            EngineWire.ClassifyChange(baseEdit, baseEdit with { Adjustments = baseEdit.Adjustments with { Exposure = 0.5 } }, ctx, ctx));
        Assert.Equal(ChangeImpact.Redecode,
            EngineWire.ClassifyChange(baseEdit, baseEdit with { Decode = baseEdit.Decode with { Temperature = 4200, TemperatureAsShot = false } }, ctx, ctx));
    }

    [Fact]
    public void ClassifyChangeHandlesFilmOffSceneLocalLayersFilmEdgeAndPerspective()
    {
        var ctx = new WireContext();
        var baseEdit = new FrameEdit();

        Assert.Equal(ChangeImpact.Redevelop,
            EngineWire.ClassifyChange(baseEdit, baseEdit with { FilmOff = true }, ctx, ctx));

        var sceneLayer = new LocalLayer
        {
            Stage = LayerStage.Scene,
            On = true,
            Opacity = 1.0,
            Linear = new LinearGradientMask(0, 0, 0, 1),
            Scene = new SceneDeltas { Exposure = 0.8 }
        };
        Assert.Equal(ChangeImpact.Redevelop,
            EngineWire.ClassifyChange(baseEdit, baseEdit with { Layers = new LocalLayers { Items = [sceneLayer] } }, ctx, ctx));

        Assert.Equal(ChangeImpact.Redecode,
            EngineWire.ClassifyChange(baseEdit, baseEdit with { FilmEdge = new FilmEdgeSettings { Active = true } }, ctx, ctx));

        Assert.Equal(ChangeImpact.Redecode,
            EngineWire.ClassifyChange(baseEdit, baseEdit with { Geometry = baseEdit.Geometry with { VerticalKeystone = 0.12 } }, ctx, ctx));
    }

    [Fact]
    public void DecodeSceneCurveProducesNonEmptyWireAndResetsCleanly()
    {
        var ctx = new WireContext();
        var baseEdit = new FrameEdit();

        var baseMap = EngineWire.BuildMap(baseEdit, ctx, StockCatalog.Shared);
        Assert.Equal("", Assert.IsType<string>(baseMap["scene_curve"]));

        var cs = new CurveSet()
            .WithPoints(CurveChannel.Rgb, [new CurvePoint(0.0, 0.0), new CurvePoint(0.5, 0.62), new CurvePoint(1.0, 1.0)])
            .WithPoints(CurveChannel.Luma, [new CurvePoint(0.0, 0.0), new CurvePoint(0.4, 0.48), new CurvePoint(1.0, 1.0)])
            .WithPoints(CurveChannel.R, [new CurvePoint(0.0, 0.0), new CurvePoint(0.6, 0.52), new CurvePoint(1.0, 1.0)])
            .WithPoints(CurveChannel.G, [new CurvePoint(0.0, 0.0), new CurvePoint(0.5, 0.55), new CurvePoint(1.0, 1.0)])
            .WithPoints(CurveChannel.B, [new CurvePoint(0.0, 0.0), new CurvePoint(0.35, 0.25), new CurvePoint(1.0, 1.0)]);

        var edited = baseEdit with { Params = baseEdit.Params with { SceneCurve = cs } };
        var wireMap = EngineWire.BuildMap(edited, ctx, StockCatalog.Shared);
        string curveWire = Assert.IsType<string>(wireMap["scene_curve"]);
        Assert.False(string.IsNullOrEmpty(curveWire));
        Assert.Equal(ChangeImpact.Redevelop, EngineWire.ClassifyChange(baseEdit, edited, ctx, ctx, StockCatalog.Shared));

        var reset = edited with { Params = edited.Params with { SceneCurve = new CurveSet() } };
        var resetMap = EngineWire.BuildMap(reset, ctx, StockCatalog.Shared);
        Assert.Equal("", Assert.IsType<string>(resetMap["scene_curve"]));
    }
}
