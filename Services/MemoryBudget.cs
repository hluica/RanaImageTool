namespace RanaImageTool.Services;

public sealed class MemoryBudgetExceededException(long requestedBytes, long capacityBytes)
    : Exception($"Image memory estimate {requestedBytes} bytes exceeds memory budget {capacityBytes} bytes.")
{
    public long RequestedBytes { get; } = requestedBytes;
    public long CapacityBytes { get; } = capacityBytes;
}

public sealed class MemoryBudget(long capacityBytes)
{
    private readonly object _gate = new();
    private long _usedBytes;
    private long _peakBytes;
    private TaskCompletionSource _waiters = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public long CapacityBytes { get; } = capacityBytes > 0 ? capacityBytes : throw new ArgumentOutOfRangeException(nameof(capacityBytes));
    public long UsedBytes
    {
        get
        {
            lock (_gate)
                return _usedBytes;
        }
    }
    public long PeakBytes
    {
        get
        {
            lock (_gate)
                return _peakBytes;
        }
    }

    public async ValueTask<Lease> AcquireAsync(long bytes, CancellationToken cancellationToken)
    {
        if (bytes < 0)
            throw new ArgumentOutOfRangeException(nameof(bytes));
        if (bytes > CapacityBytes)
            throw new MemoryBudgetExceededException(bytes, CapacityBytes);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task waitTask;
            lock (_gate)
            {
                if (_usedBytes + bytes <= CapacityBytes)
                {
                    _usedBytes += bytes;
                    if (_usedBytes > _peakBytes)
                        _peakBytes = _usedBytes;
                    return new Lease(this, bytes);
                }

                waitTask = _waiters.Task;
            }

            await waitTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private void Release(long bytes)
    {
        TaskCompletionSource previous;
        lock (_gate)
        {
            if (bytes > _usedBytes)
                throw new InvalidOperationException("Memory budget lease released more bytes than are active.");
            _usedBytes -= bytes;
            previous = _waiters;
            _waiters = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        _ = previous.TrySetResult();
    }

    public sealed class Lease : IDisposable
    {
        private MemoryBudget? _owner;
        private readonly long _bytes;

        internal Lease(MemoryBudget owner, long bytes)
        {
            _owner = owner;
            _bytes = bytes;
        }

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release(_bytes);
    }
}
