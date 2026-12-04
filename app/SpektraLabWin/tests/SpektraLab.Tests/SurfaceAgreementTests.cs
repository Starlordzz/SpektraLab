using SpektraLab.Core.Interop;
using SpektraLab.Core.Model;
using SpektraLab.Core.Session;
using SpektraLab.Core.Storage;
using Xunit;

namespace SpektraLab.Tests;

public sealed class SurfaceAgreementTests
{
    [Fact]
    public async Task D3D11ViewportAndSrgbExportAgreeWithLayer2AndHistogramReflectsExposure()
    {
        using var scope = new TempDirScope();
        using var engine = new EngineActor();
        using var scheduler = new RenderScheduler();
        var settings = new AppSettingsStore(scope.Paths);

        const int W = 128, H = 96;
        using var synth = SyntheticFrames.CreateColorCheckerFrame(W, H);
        var baseEdit = FrameEdit.CreateBorn("kodak_portra_400", "kodak_supra_endura", new PixelSize(W, H), false) with
        {
            Adjustments = new Adjustments
            {
                Enabled = true,
                Exposure = 0.5,
                Temperature = 18.0,
                Contrast = 12.0,
                Curves = new CurveSet
                {
                    Rgb = [new(0, 0), new(0.25, 0.22), new(0.75, 0.79), new(1, 1)]
                }
            }
        };

        await using var session = await OpenFrameSession.OpenSyntheticAsync(engine, scheduler, settings, synth, baseEdit, new PixelSize(W, H));

        // 1. Export CPU Layer-2 + CAM16 sRGB PNG8
        string pngPath = Path.Combine(scope.Root, "agree.png");
        await session.ExportAsync(pngPath, new ExportRecipe
        {
            Format = ExportFormat.Png8,
            TargetSpace = ExportTargetSpace.SRgb,
            OverwriteExisting = true
        });
        var (ew, eh, ech, expPx) = SyntheticFrames.DecodePng8(pngPath);
        Assert.Equal(W, ew);
        Assert.Equal(H, eh);
        Assert.True(ech >= 3);

        // 2. Render identical frame + Layer 2 via headless D3D11 viewport readback (Trap 33)
        byte[] gpuPx = await engine.RunAsync(() =>
        {
            using var vp = NativeViewportBridge.Create(0, engine, W, H);
            return session.WithLayer2AndLocalLayers((l2, locals) =>
            {
                vp.SetSource(session.DevelopedFrame!, null, locals, -1);
                vp.SetLayer2(l2);
                vp.SetViewState(session.BuildViewState());
                return vp.ReadbackRgba8(W, H);
            });
        });

        double sumDiff = 0.0;
        int maxDiff = 0;
        for (int i = 0; i < W * H; i++)
        {
            int dr = Math.Abs(gpuPx[i * 4 + 0] - expPx[i * ech + 0]);
            int dg = Math.Abs(gpuPx[i * 4 + 1] - expPx[i * ech + 1]);
            int db = Math.Abs(gpuPx[i * 4 + 2] - expPx[i * ech + 2]);
            sumDiff += dr + dg + db;
            maxDiff = Math.Max(maxDiff, Math.Max(dr, Math.Max(dg, db)));
        }
        double meanDiff = sumDiff / (W * H * 3.0);
        Assert.True(meanDiff <= 2.5, $"Mean viewport-vs-export sRGB delta too high: {meanDiff:F2}/255");
        Assert.True(maxDiff <= 6, $"Max viewport-vs-export delta exceeded tolerance: {maxDiff}/255");

        // 3. Verify post-Layer-2 histogram shifts rightward under +1.2 EV (Trap 33 histogram agreement)
        double MeanBin(uint[] bins)
        {
            double s = 0, w = 0;
            for (int b = 0; b < 256; b++) { s += b * bins[768 + b]; w += bins[768 + b]; }
            return w > 0 ? s / w : 0;
        }

        double baseMeanL = MeanBin(session.HistogramBins);
        await session.ApplyEditAsync(baseEdit with { Adjustments = baseEdit.Adjustments with { Exposure = 1.7 } });
        double brightMeanL = MeanBin(session.HistogramBins);
        Assert.True(brightMeanL > baseMeanL + 15.0, $"Expected Layer-2 +EV to shift luma histogram right ({baseMeanL:F1} -> {brightMeanL:F1})");
    }

    [Fact]
    public async Task CroppedHistogramMatchesCroppedCanvasAndRespectsLocalLayer()
    {
        using var scope = new TempDirScope();
        using var engine = new EngineActor();
        using var scheduler = new RenderScheduler();

        const int srcW = 128, srcH = 96;
        var rgb = new float[srcW * srcH * 3];
        for (int y = 0; y < srcH; y++)
        {
            for (int x = 0; x < srcW; x++)
            {
                float v = x < srcW / 2 ? 0.04f : 0.75f;
                int idx = (y * srcW + x) * 3;
                rgb[idx] = v;
                rgb[idx + 1] = v;
                rgb[idx + 2] = v;
            }
        }

        using var source = EngineActor.CreateFloatFrame(srcW, srcH, 3, rgb);
        var settings = new AppSettingsStore(scope.Paths);
        var baseEdit = FrameEdit.CreateBorn("kodak_portra_400", "kodak_supra_endura", new PixelSize(srcW, srcH), false) with
        {
            FilmOff = true,
            PrintCrop = PrintCrop.Identity
        };

        await using var session = await OpenFrameSession.OpenSyntheticAsync(
            engine, scheduler, settings, source, baseEdit, new PixelSize(srcW, srcH));

        double MeanBin(uint[] bins)
        {
            double s = 0, w = 0;
            for (int b = 0; b < 256; b++) { s += b * bins[768 + b]; w += bins[768 + b]; }
            return w > 0 ? s / w : 0;
        }

        double uncroppedMeanL = MeanBin(session.HistogramBins);

        var layer = new LocalLayer
        {
            Stage = LayerStage.Edit,
            On = true,
            Opacity = 1.0,
            Linear = new LinearGradientMask(0, 0, 0, 1),
            Print = new PrintDeltas { Exposure = 1.0 }
        };
        var croppedEdit = baseEdit with
        {
            PrintCrop = new PrintCrop { Crop = new CropRect(0.0, 0.0, 0.5, 1.0) },
            Layers = new LocalLayers { Items = [layer] }
        };
        await session.ApplyEditAsync(croppedEdit);

        const int vpW = 64, vpH = 96;
        using var vp = NativeViewportBridge.Create(0, engine, vpW, vpH);
        byte[] gpuPx = session.WithLayer2AndLocalLayers((l2, locals) =>
        {
            vp.SetSource(session.DevelopedFrame!, session.OriginalForCompare(), locals, -1);
            vp.SetLayer2(l2);
            vp.SetViewState(session.BuildViewState());
            vp.Render();
            return vp.ReadbackRgba8(vpW, vpH);
        });

        double sumL = 0;
        for (int i = 0; i < vpW * vpH; i++)
        {
            double r = gpuPx[i * 4 + 0];
            double g = gpuPx[i * 4 + 1];
            double b = gpuPx[i * 4 + 2];
            sumL += 0.2126 * r + 0.7152 * g + 0.0722 * b;
        }
        double canvasMeanL = sumL / (vpW * vpH);
        double histMeanL = MeanBin(session.HistogramBins);

        Assert.True(histMeanL < uncroppedMeanL - 20.0,
            $"Expected left-half crop histogram ({histMeanL:F1}) to exclude bright right half (uncropped {uncroppedMeanL:F1})");
        Assert.True(Math.Abs(histMeanL - canvasMeanL) <= 12.0,
            $"Cropped histogram luma ({histMeanL:F1}/255) diverged from canvas readback ({canvasMeanL:F1}/255)");
    }
}
