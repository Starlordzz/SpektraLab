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
public sealed class RenderScheduler : IDisposable, IAsyncDisposable
{
    private sealed record ScheduledItem(
        string CoalesceKey,
        RenderJobPriority Priority,
        Func<CancellationToken, Task> Work,
        CancellationTokenSource Cts,
        TaskCompletionSource Completion);

    private readonly object _lock = new();
    private readonly List<ScheduledItem> _queue = [];
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _workerTask;
    private int _batchExportDepth;
    private bool _disposed;
    private TaskCompletionSource? _idle;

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
        int after;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            after = Interlocked.Increment(ref _batchExportDepth);
        }
        if (after == 1) BatchExportStateChanged?.Invoke(true);
        return new BatchScope(this);
    }

    public async Task<IAsyncDisposable> BeginBatchExportAsync(CancellationToken ct = default)
    {
        var scope = BeginBatchExport();
        try
        {
            Task idle;
            lock (_lock) idle = _idle?.Task ?? Task.CompletedTask;
            await idle.WaitAsync(ct).ConfigureAwait(false);
            return scope;
        }
        catch
        {
            await scope.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public Task EnqueueAsync(
        string coalesceKey,
        RenderJobPriority priority,
        Func<CancellationToken, Task> work,
        int debounceMs = 0,
        CancellationToken callerCt = default)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (priority != RenderJobPriority.Export)
                EnsureFrameMutationAllowed();

            var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token, callerCt);
            for (int i = _queue.Count - 1; i >= 0; i--)
            {
                var item = _queue[i];
                if (item.CoalesceKey != coalesceKey) continue;
                _queue.RemoveAt(i);
                CancelQueued(item);
            }

            _idle ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Add(new ScheduledItem(coalesceKey, priority, async ct =>
            {
                if (debounceMs > 0)
                    await Task.Delay(debounceMs, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                await work(ct).ConfigureAwait(false);
            }, cts, completion));
            _signal.Release();
        }
        return completion.Task;
    }

    private static void CancelQueued(ScheduledItem item)
    {
        item.Cts.Cancel();
        item.Completion.TrySetCanceled(item.Cts.Token);
        item.Cts.Dispose();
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

            IsBusy = true;
            BusyChanged?.Invoke(true);
            try
            {
                await next.Work(next.Cts.Token).ConfigureAwait(false);
                next.Completion.TrySetResult();
            }
            catch (OperationCanceledException)
            {
                next.Completion.TrySetCanceled(next.Cts.Token);
            }
            catch (Exception ex)
            {
                next.Completion.TrySetException(ex);
            }
            finally
            {
                next.Cts.Dispose();
                bool empty;
                lock (_lock)
                {
                    empty = _queue.Count == 0;
                    if (empty)
                    {
                        _idle?.TrySetResult();
                        _idle = null;
                        IsBusy = false;
                    }
                }
                if (empty) BusyChanged?.Invoke(false);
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

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _shutdownCts.Cancel();
            foreach (var item in _queue) CancelQueued(item);
            _queue.Clear();
        }
        await _workerTask.ConfigureAwait(false);
        lock (_lock)
        {
            _idle?.TrySetResult();
            _idle = null;
        }
        _signal.Dispose();
        _shutdownCts.Dispose();
    }
}
