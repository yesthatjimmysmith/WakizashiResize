using System.Text.Json;
using System.Text.Json.Serialization;

namespace WakizashiResize.Classifier;

/// <summary>Classifies a screen region as a resize handle or not.</summary>
public interface ILlmClassifier
{
    /// <param name="regionPng">PNG bytes of the candidate region.</param>
    ValueTask<bool> IsResizeHandleAsync(ReadOnlyMemory<byte> regionPng, CancellationToken ct = default);
}


