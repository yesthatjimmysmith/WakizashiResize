// appsettings / config
using System.Text.Json.Serialization;

public record ProbeOptions
{
    public bool RequireCursorChange { get; init; } = true;
    public int SettleMs            { get; init; } = 50;
    public int ChunkPx             { get; init; } = 50;
}

// ── AOT-safe JSON models ───────────────────────────────────────────────────────

public sealed class OllamaRequest
{
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("messages")] public OllamaMessage[] Messages { get; set; } = [];
}

public sealed class OllamaMessage
{
    [JsonPropertyName("role")] public string Role { get; set; } = "user";
    [JsonPropertyName("content")] public OllamaContent[] Content { get; set; } = [];
}

public sealed class OllamaContent
{
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("image_url")] public OllamaImageUrl? ImageUrl { get; set; }
}

public sealed class OllamaImageUrl
{
    [JsonPropertyName("url")] public string Url { get; set; } = "";
}

public sealed class OllamaResponse
{
    [JsonPropertyName("choices")] public OllamaChoice[] Choices { get; set; } = [];
}

public sealed class OllamaChoice
{
    [JsonPropertyName("message")] public OllamaChoiceMessage Message { get; set; } = new();
}

public sealed class OllamaChoiceMessage
{
    [JsonPropertyName("content")] public string Content { get; set; } = "";
}

// Do not rely on System.Text.Json source generation here — use the runtime APIs
// to keep AOT/build simpler in diverse environments.