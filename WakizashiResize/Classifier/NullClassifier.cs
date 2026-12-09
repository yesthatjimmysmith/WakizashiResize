namespace WakizashiResize.Classifier;

// ── Null (default — cursor heuristic is enough for most apps) ─────────────────

public sealed class NullClassifier : ILlmClassifier
{
    public static readonly NullClassifier Instance = new();
    public ValueTask<bool> IsResizeHandleAsync(ReadOnlyMemory<byte> _, CancellationToken __) =>
        ValueTask.FromResult(true);
}

// Do not rely on System.Text.Json source generation here — use the runtime APIs
// to keep AOT/build simpler in diverse environments.
