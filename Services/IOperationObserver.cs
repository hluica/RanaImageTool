namespace RanaImageTool.Services;

/// <summary>Test and diagnostics seam invoked at deterministic pipeline checkpoints.</summary>
public interface IOperationObserver
{
    void Checkpoint(string stage, string? path);
}

public sealed class NullOperationObserver : IOperationObserver
{
    public static NullOperationObserver Instance { get; } = new();

    public void Checkpoint(string stage, string? path)
    {
    }
}
