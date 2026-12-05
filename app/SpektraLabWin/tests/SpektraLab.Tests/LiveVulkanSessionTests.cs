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

    [Fact]
    public async Task SolveSceneLatitudeAutoFitPopulatesRoomsAndChangesFrame()
    {
        using var scope = new TempDirScope();
        using var engine = new EngineActor();
        using var scheduler = new RenderScheduler();
        var settings = new AppSettingsStore(scope.Paths);

        const int w = 128, h = 96;
        var rgb = new float[w * h * 3];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float u = (float)x / (w - 1);
                // Span ~6 EV around mid-grey (0.025 to 1.6 linear) so slide film auto-fit activates pull-backs and fits cleanly.
                float val = u < 0.35f ? 0.025f : (u > 0.65f ? 1.6f : 0.18f);
                int idx = (y * w + x) * 3;
                rgb[idx] = rgb[idx + 1] = rgb[idx + 2] = val;
            }
        }
        using var synth = EngineActor.CreateFloatFrame(w, h, 3, rgb);
        var edit = FrameEdit.CreateBorn("fujifilm_velvia_50", "kodak_supra_endura", new PixelSize(w, h), false) with
        {
            FilmEdge = new FilmEdgeSettings { Active = false },
            DateBack = new DateBackSettings { Active = false }
        };

        await using var session = await OpenFrameSession.OpenSyntheticAsync(engine, scheduler, settings, synth, edit, new PixelSize(w, h));
        float[] beforeHi = await session.SamplePixelAsync(0.85f, 0.5f);
        float[] beforeSh = await session.SamplePixelAsync(0.15f, 0.5f);

        var lat = await session.SolveSceneLatitudeAsync(null, null);
        Assert.True(lat.CanFit, $"Expected valid auto-fit, got refusal: {lat.RefusalReason}");
        Assert.True(lat.SolvedActive);
        Assert.True(lat.SolvedHighlightPullBack > 0 || lat.SolvedShadowPullBack > 0);
        Assert.True(lat.SolvedHighlightRoom > 0 || lat.SolvedShadowRoom > 0);
        Assert.NotNull(lat.PlacedFractions);

        var impossible = await session.SolveSceneLatitudeAsync(5.5, 5.5);
        Assert.False(impossible.CanFit);
        Assert.False(string.IsNullOrWhiteSpace(impossible.RefusalReason));

        var next = edit with
        {
            Params = edit.Params with
            {
                SceneLatitude = edit.Params.SceneLatitude with
                {
                    Active = lat.SolvedActive,
                    HighlightPullBack = lat.SolvedHighlightPullBack,
                    ShadowPullBack = lat.SolvedShadowPullBack,
                    HighlightKnee = lat.SolvedHighlightKnee,
                    HighlightRoom = lat.SolvedHighlightRoom,
                    ShadowKnee = lat.SolvedShadowKnee,
                    ShadowRoom = lat.SolvedShadowRoom
                }
            }
        };
        await session.ApplyEditAsync(next);
        Assert.True(session.Edit.Params.SceneLatitude.Active);

        float[] afterHi = await session.SamplePixelAsync(0.85f, 0.5f);
        float[] afterSh = await session.SamplePixelAsync(0.15f, 0.5f);
        float maxDelta = Math.Max(
            afterHi.Zip(beforeHi, (a, b) => Math.Abs(a - b)).Max(),
            afterSh.Zip(beforeSh, (a, b) => Math.Abs(a - b)).Max());
        Assert.True(maxDelta > 0.01f, $"Expected Scene Latitude Auto Fit to change rendered pixels (delta={maxDelta:F4})");
    }

    [Fact]
    public async Task LivePrintReprintUsesCachedNegative()
    {
        using var scope = new TempDirScope();
        using var engine = new EngineActor();
        using var scheduler = new RenderScheduler();
        var settings = new AppSettingsStore(scope.Paths);

        using var synth = SyntheticFrames.CreateColorCheckerFrame(149, 100);
        var edit = FrameEdit.CreateBorn("kodak_portra_400", "kodak_supra_endura", new PixelSize(149, 100), false) with
        {
            FilmEdge = new FilmEdgeSettings { Active = false },
            DateBack = new DateBackSettings { Active = false }
        };

        await using var session = await OpenFrameSession.OpenSyntheticAsync(engine, scheduler, settings, synth, edit, new PixelSize(149, 100));
        float[] before = await session.SamplePixelAsync(0.5f, 0.5f);

        await session.ApplyEditAsync(edit with { Params = edit.Params with { PrintBrightnessStops = 0.5 } });
        Assert.True(session.LastRenderWasReprint);

        float[] after = await session.SamplePixelAsync(0.5f, 0.5f);
        float delta = after.Zip(before, (a, b) => Math.Abs(a - b)).Max();
        Assert.True(delta > 0.02f, $"Expected reprint brightness shift to alter developed output (delta={delta:F4})");
    }

    [Fact]
    public async Task ExportOverwriteRefusesWhenFalseAndReplacesWhenTrue()
    {
        using var scope = new TempDirScope();
        using var engine = new EngineActor();
        using var scheduler = new RenderScheduler();
        var settings = new AppSettingsStore(scope.Paths);

        using var synth = SyntheticFrames.CreateColorCheckerFrame(149, 100);
        var edit = FrameEdit.CreateBorn("kodak_portra_400", "kodak_supra_endura", new PixelSize(149, 100), false) with
        {
            FilmEdge = new FilmEdgeSettings { Active = false },
            DateBack = new DateBackSettings { Active = false }
        };

        await using var session = await OpenFrameSession.OpenSyntheticAsync(engine, scheduler, settings, synth, edit, new PixelSize(149, 100));

        var baseRecipe = new ExportRecipe
        {
            Format = ExportFormat.Jpeg,
            TargetSpace = ExportTargetSpace.SRgb,
            JpegQuality = 65,
            OverwriteExisting = false
        };
        var confirmedRecipe = baseRecipe.WithConfirmedOverwrite();
        Assert.True(confirmedRecipe.OverwriteExisting);
        Assert.False(baseRecipe.OverwriteExisting);

        string jpgPath = Path.Combine(scope.Root, "overwrite_check.jpg");
        await session.ExportAsync(jpgPath, baseRecipe);
        byte[] firstBytes = await File.ReadAllBytesAsync(jpgPath);
        Assert.True(firstBytes.Length > 100);

        await Assert.ThrowsAsync<EngineException>(async () =>
            await session.ExportAsync(jpgPath, baseRecipe with { JpegQuality = 98 }));
        Assert.Equal(firstBytes, await File.ReadAllBytesAsync(jpgPath));

        await session.ExportAsync(jpgPath, (baseRecipe with { JpegQuality = 98 }).WithConfirmedOverwrite());
        byte[] replacedBytes = await File.ReadAllBytesAsync(jpgPath);
        Assert.NotEqual(firstBytes, replacedBytes);

        string lutPath = Path.Combine(scope.Root, "overwrite_check.cube");
        var lutRecipe = new ExportRecipe { Format = ExportFormat.Cube, OverwriteExisting = false };
        await session.ExportAsync(lutPath, lutRecipe);
        await Assert.ThrowsAsync<EngineException>(async () =>
            await session.ExportAsync(lutPath, lutRecipe));
        await session.ExportAsync(lutPath, lutRecipe.WithConfirmedOverwrite());
        Assert.True(File.Exists(lutPath) && new FileInfo(lutPath).Length > 100);
    }
}
