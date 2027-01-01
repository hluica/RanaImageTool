using RanaImageTool.Services;

namespace RanaImageTool.Tests.TestHelpers;

internal sealed class RecordingProgressUi : IProgressUi
{
    private readonly object _gate = new();
    private readonly List<RecordingStage> _stages = [];

    public bool IsEnabled { get; set; } = true;

    public IReadOnlyList<RecordingStage> Stages
    {
        get { lock (_gate) return _stages.ToList(); }
    }

    public async Task<T> RunAsync<T>(
        string description,
        long? total,
        Func<IProgressHandle, Task<T>> operation)
    {
        var stage = new RecordingStage(description, total);
        lock (_gate)
        {
            _stages.Add(stage);
        }

        try
        {
            return await operation(new RecordingHandle(stage)).ConfigureAwait(false);
        }
        finally
        {
            stage.MarkCompleted();
        }
    }

    internal sealed class RecordingStage(string description, long? total)
    {
        private long _advances;
        private int _completed;

        public string Description { get; } = description;
        public long? Total { get; } = total;
        public long Advances => Interlocked.Read(ref _advances);
        public bool Completed => Volatile.Read(ref _completed) != 0;

        public void Advance(long amount)
        {
            Interlocked.Add(ref _advances, amount);
        }

        public void MarkCompleted()
        {
            Interlocked.Exchange(ref _completed, 1);
        }
    }

    private sealed class RecordingHandle(RecordingStage stage) : IProgressHandle
    {
        public void Advance(long amount = 1) => stage.Advance(amount);
    }
}
