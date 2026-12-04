namespace SpektraLab.Core.Session;

public enum RenderJobPriority
{
    LivePrint = 0,
    Canvas = 1,
    FullRender = 2,
    Export = 3
}

public sealed class BatchExportInProgressException : InvalidOperationException
{
    public BatchExportInProgressException()
        : base("Cannot mutate or switch the open frame while a batch export is running.") { }
}

/// <summary>
/// Prioritized, debounced render scheduler with strict batch-export lock (Trap 34).
/// Guarantees interactive parameter drags coalesce and never race with batch exports.
/// </summary>
public sealed class RenderScheduler : IDisposable
{
    private sealed record ScheduledItem(
        string CoalesceKey,
        RenderJobPriority Priority,
        Func<CancellationToken, Task> Work,
        CancellationTokenSource Cts);

    private readonly object _lock = new();
    private readonly List<ScheduledItem> _queue = [];
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _workerTask;
    private int _batchExportDepth;
    private bool _disposed;

    public bool IsBatchExporting => Volatile.Read(ref _batchExportDepth) > 0;
    public bool IsBusy { get; private set; }
    public event Action<bool>? BusyChanged;
    public event Action<bool>? BatchExportStateChanged;

    public RenderScheduler()
    {
        _workerTask = Task.Run(WorkerLoopAsync);
    }

    public void EnsureFrameMutationAllowed()
    {
        if (IsBatchExporting)
            throw new BatchExportInProgressException();
    }

    public IAsyncDisposable BeginBatchExport()
    {
        int after = Interlocked.Increment(ref _batchExportDepth);
        if (after == 1) BatchExportStateChanged?.Invoke(true);
        return new BatchScope(this);
    }

    public Task EnqueueAsync(
        string coalesceKey,
        RenderJobPriority priority,
        Func<CancellationToken, Task> work,
        int debounceMs = 0,
        CancellationToken callerCt = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (priority != RenderJobPriority.Export)
            EnsureFrameMutationAllowed();

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token, callerCt);

        lock (_lock)
        {
            for (int i = _queue.Count - 1; i >= 0; i--)
            {
                if (_queue[i].CoalesceKey == coalesceKey)
                {
                    _queue[i].Cts.Cancel();
                    _queue.RemoveAt(i);
                }
            }

            _queue.Add(new ScheduledItem(
                coalesceKey,
                priority,
                async ct =>
                {
                    try
                    {
                        if (debounceMs > 0)
                            await Task.Delay(debounceMs, ct).ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                        await work(ct).ConfigureAwait(false);
                        tcs.TrySetResult();
                    }
                    catch (OperationCanceledException)
                    {
                        tcs.TrySetCanceled(ct);
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                },
                cts));
        }

        _signal.Release();
        return tcs.Task;
    }

    private async Task WorkerLoopAsync()
    {
        while (!_shutdownCts.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(_shutdownCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            ScheduledItem? next = null;
            lock (_lock)
            {
                if (_queue.Count > 0)
                {
                    int bestIdx = 0;
                    for (int i = 1; i < _queue.Count; i++)
                    {
                        if (_queue[i].Priority < _queue[bestIdx].Priority)
                            bestIdx = i;
                    }
                    next = _queue[bestIdx];
                    _queue.RemoveAt(bestIdx);
                }
            }

            if (next == null) continue;
            if (next.Cts.IsCancellationRequested) continue;

            IsBusy = true;
            BusyChanged?.Invoke(true);
            try
            {
                await next.Work(next.Cts.Token).ConfigureAwait(false);
            }
            catch
            {
                // Work already propagated exception or cancellation onto its TaskCompletionSource.
            }
            finally
            {
                bool empty;
                lock (_lock) empty = _queue.Count == 0;
                if (empty)
                {
                    IsBusy = false;
                    BusyChanged?.Invoke(false);
                }
            }
        }
    }

    private sealed class BatchScope(RenderScheduler owner) : IAsyncDisposable
    {
        private int _released;
        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                int rem = Interlocked.Decrement(ref owner._batchExportDepth);
                if (rem == 0) owner.BatchExportStateChanged?.Invoke(false);
            }
            return ValueTask.CompletedTask;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shutdownCts.Cancel();
        lock (_lock)
        {
            foreach (var item in _queue) item.Cts.Cancel();
            _queue.Clear();
        }
        try { _workerTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _signal.Dispose();
        _shutdownCts.Dispose();
    }
}
