using SpektraLab.Core.Interop;
using SpektraLab.Core.Model;
using SpektraLab.Core.Session;
using SpektraLab.Core.Storage;
using Xunit;

namespace SpektraLab.Tests;

public sealed class BatchExportGuardTests
{
    [Fact]
    public async Task ReplacedRenderCompletesAsCancelled()
    {
        using var scheduler = new RenderScheduler();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = scheduler.EnqueueAsync("running", RenderJobPriority.Canvas, async _ =>
        {
            entered.SetResult();
            await resume.Task;
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        try
        {
            var replaced = scheduler.EnqueueAsync("edit", RenderJobPriority.Canvas, _ => Task.CompletedTask);
            var latest = scheduler.EnqueueAsync("edit", RenderJobPriority.Canvas, _ => Task.CompletedTask);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await replaced.WaitAsync(TimeSpan.FromSeconds(2)));
            resume.SetResult();
            await Task.WhenAll(running, latest).WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            resume.TrySetResult();
        }
    }

    [Fact]
    public async Task BlocksFrameSwitchAndInteractiveEditsDuringBatchExportAndRestoresAfter()
    {
        using var scope = new TempDirScope();
        using var engine = new EngineActor();
        using var scheduler = new RenderScheduler();
        var settings = new AppSettingsStore(scope.Paths);
        using var synth = SyntheticFrames.CreateColorCheckerFrame(64, 48);

        var edit = FrameEdit.CreateBorn("kodak_portra_400", "kodak_supra_endura", new PixelSize(64, 48), false);
        await using var session = await OpenFrameSession.OpenSyntheticAsync(engine, scheduler, settings, synth, edit, new PixelSize(64, 48));

        Assert.False(scheduler.IsBatchExporting);
        await using (var exportScope = scheduler.BeginBatchExport())
        {
            Assert.True(scheduler.IsBatchExporting);
            Assert.Throws<BatchExportInProgressException>(() => scheduler.EnsureFrameMutationAllowed());
            await Assert.ThrowsAsync<BatchExportInProgressException>(async () =>
                await session.ApplyEditAsync(edit with { Params = edit.Params with { PrintBrightnessStops = 0.5 } }));
        }

        Assert.False(scheduler.IsBatchExporting);
        await session.ApplyEditAsync(edit with { Params = edit.Params with { PrintBrightnessStops = 0.25 } });
        Assert.Equal(0.25, session.Edit.Params.PrintBrightnessStops, 5);
    }
}
