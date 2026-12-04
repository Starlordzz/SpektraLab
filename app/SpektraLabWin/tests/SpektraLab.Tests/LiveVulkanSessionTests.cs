using System.Text.Json;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Model;
using SpektraLab.Core.Session;
using SpektraLab.Core.Storage;
using Xunit;

namespace SpektraLab.Tests;

public sealed class LiveVulkanSessionTests
{
    [Fact]
    public async Task LiveDevelopOverscanDateImprintSceneLayersLatitudeAndDi()
    {
        using var scope = new TempDirScope();
        using var engine = new EngineActor();
        using var scheduler = new RenderScheduler();
        var settings = new AppSettingsStore(scope.Paths);

        // Verify capabilities & LUT table
        string caps = engine.CapabilitiesJson();
        Assert.Contains("vulkan", caps, StringComparison.OrdinalIgnoreCase);
        var lutInfo = engine.TryGetPrintLutTable("kodak_supra_endura");
        Assert.NotNull(lutInfo);
        Assert.True(lutInfo!.Value.Size > 0);

        using var synth = SyntheticFrames.CreateColorCheckerFrame(149, 100);
        var edit = FrameEdit.CreateBorn("kodak_portra_400", "kodak_supra_endura", new PixelSize(149, 100), false) with
        {
            FilmEdge = new FilmEdgeSettings { Active = true, Format = FilmEdgeFormat.F135, Mode = FilmEdgeView.Strip },
            DateBack = new DateBackSettings { Active = true, Style = DateBackFace.Lcd, Placement = DateBackPlacement.Frame },
            Layers = new LocalLayers
            {
                Items =
                [
                    new LocalLayer
                    {
                        Stage = LayerStage.Scene,
                        Name = "Warm Top",
                        On = true,
                        Opacity = 0.8,
                        Linear = new LinearGradientMask(0, 0, 0, 0.7),
                        Scene = new SceneDeltas { Exposure = 0.5, Temperature = 25, Tint = -5 }
                    }
                ]
            }
        };

        await using var session = await OpenFrameSession.OpenSyntheticAsync(engine, scheduler, settings, synth, edit, new PixelSize(149, 100));
        Assert.NotNull(session.DevelopedFrame);
        Assert.True(session.DevelopedSize.Width > 149); // 135 strip overscan expands frame width
        Assert.Contains(session.HistogramBins, b => b > 0);

        // Scene Latitude solve
        var lat = await session.SolveSceneLatitudeAsync(1.5, 1.0);
        Assert.True(lat.LatitudeStops > 0);
        Assert.NotEmpty(lat.SceneFractions);

        // DI export on negative stock succeeds
        string diPath = Path.Combine(scope.Root, "test_di.tif");
        var diRecipe = new ExportRecipe { Format = ExportFormat.TiffDi, TargetSpace = ExportTargetSpace.ProPhoto, OverwriteExisting = true };
        await session.ExportAsync(diPath, diRecipe);
        Assert.True(File.Exists(diPath) && new FileInfo(diPath).Length > 1000);

        // Slide film live switch + re-render + verify DI refusal on slide film
        await session.ApplyEditAsync(edit with
        {
            FilmEdge = new FilmEdgeSettings { Active = false },
            DateBack = new DateBackSettings { Active = false },
            Params = edit.Params.LoadFilm("fujifilm_velvia_50")
        });
        Assert.Equal(149, session.DevelopedSize.Width);

        // Pixel sampling
        float[] px = await session.SamplePixelAsync(0.5f, 0.5f);
        Assert.Equal(3, px.Length);
        Assert.All(px, v => Assert.InRange(v, 0f, 1f));

        await Assert.ThrowsAsync<EngineException>(async () =>
            await session.ExportAsync(Path.Combine(scope.Root, "slide_di.tif"), diRecipe));
    }

    [Fact]
    public async Task FilmOffOriginalCompareAndSceneLocalLayerAddRemoveRoundTrip()
    {
        using var scope = new TempDirScope();
        using var engine = new EngineActor();
        using var scheduler = new RenderScheduler();
        var settings = new AppSettingsStore(scope.Paths);

        string bmpPath = Path.Combine(scope.Root, "film_off_check.bmp");
        SyntheticFrames.WriteBmpRgb24(bmpPath, 128, 96, 110, 120, 130);

        var filmOffEdit = FrameEdit.CreateBorn("kodak_portra_400", "kodak_supra_endura", new PixelSize(128, 96), false) with
        {
            FilmOff = true,
            FilmEdge = new FilmEdgeSettings { Active = false },
            DateBack = new DateBackSettings { Active = false }
        };
        var frame = new LibraryFrameRecord
        {
            FileName = "film_off_check.bmp",
            SourcePath = bmpPath,
            Width = 128,
            Height = 96,
            EditJson = CatalogStore.SerializeEdit(filmOffEdit)
        };

        await using var session = await OpenFrameSession.OpenAsync(engine, scheduler, settings, frame);
        Assert.NotNull(session.DevelopedFrame);
        bool hasOriginal = await engine.RunAsync(() => session.OriginalForCompare() != null);
        Assert.True(hasOriginal);

        var filmOnEdit = filmOffEdit with { FilmOff = false };
        await session.ApplyEditAsync(filmOnEdit);
        float[] basePx = await session.SamplePixelAsync(0.5f, 0.5f);

        var sceneLayer = new LocalLayer
        {
            Stage = LayerStage.Scene,
            On = true,
            Opacity = 1.0,
            Linear = new LinearGradientMask(0, 0, 0, 1),
            Scene = new SceneDeltas { Exposure = 1.5 }
        };
        await session.ApplyEditAsync(filmOnEdit with { Layers = new LocalLayers { Items = [sceneLayer] } });
        float[] liftedPx = await session.SamplePixelAsync(0.5f, 0.5f);
        float deltaAdded = liftedPx.Zip(basePx, (a, b) => Math.Abs(a - b)).Max();
        Assert.True(deltaAdded > 0.03f, $"Expected active Scene local layer to change developed pixel measurably (delta={deltaAdded:F4})");

        await session.ApplyEditAsync(filmOnEdit);
        float[] restoredPx = await session.SamplePixelAsync(0.5f, 0.5f);
        float deltaRemoved = restoredPx.Zip(basePx, (a, b) => Math.Abs(a - b)).Max();
        Assert.True(deltaRemoved < 0.02f, $"Expected removing Scene local layer to revert cleanly (delta={deltaRemoved:F4})");
    }
}
