using System.Net.Http.Json;

namespace WakizashiResize.Classifier;

// ── Ollama REST (moondream, LM Studio, llama.cpp server, OpenRouter proxy) ────

public sealed class OllamaClassifier : ILlmClassifier
{
    private readonly HttpClient _http;
    private readonly string _model;

    private const string Prompt =
        "Does this image show a draggable panel resize handle or splitter bar? " +
        "Answer only: yes or no.";

    public OllamaClassifier(AppConfig cfg)
    {
        _http  = new HttpClient { BaseAddress = new Uri(cfg.OllamaEndpoint) };
        _model = cfg.OllamaModel;
    }

    public async ValueTask<bool> IsResizeHandleAsync(ReadOnlyMemory<byte> regionPng, CancellationToken ct)
    {
        var req = new OllamaRequest
        {
            Model = _model,
            Messages =
            [
                new()
                {
                    Role    = "user",
                    Content =
                    [
                        new() { Type = "image_url",
                                ImageUrl = new() { Url = $"data:image/png;base64,{Convert.ToBase64String(regionPng.Span)}" } },
                        new() { Type = "text", Text = Prompt }
                    ]
                }
            ]
        };

        using var resp = await _http.PostAsJsonAsync(
            "/v1/chat/completions", req, cancellationToken: ct);

        var body = await resp.Content.ReadFromJsonAsync<OllamaResponse>(cancellationToken: ct);

        return body?.Choices is [{ Message: { Content: var c } }, ..]
            && c.Contains("yes", StringComparison.OrdinalIgnoreCase);
    }
}

// Do not rely on System.Text.Json source generation here — use the runtime APIs
// to keep AOT/build simpler in diverse environments.
