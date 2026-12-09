using System.Text.Json;
using System.Text.Json.Serialization;

namespace WakizashiResize;

public sealed record AppConfig
{
    [JsonPropertyName("loggingEnabled")]
    public bool LoggingEnabled { get; init; } = false;

    // ── Detection ─────────────────────────────────────────────────────────────
    [JsonPropertyName("requireCursorChange")]
    public bool RequireCursorChange { get; init; } = true;

    [JsonPropertyName("useBorderDetection")]
    public bool UseBorderDetection { get; init; } = false;

    [JsonPropertyName("pollIntervalMs")]
    public int PollIntervalMs       { get; init; } = 1;

    // ── Activation zone ───────────────────────────────────────────────────────
    [JsonPropertyName("hoverZoneWidthPx")]
    public int HoverZoneWidthPx     { get; init; } = 48;

    // ── Animation ─────────────────────────────────────────────────────────────
    [JsonPropertyName("springAlphaPerTick")]
    public float SpringAlphaPerTick { get; init; } = 0.30f;

    [JsonPropertyName("fadeAlphaPerTick")]
    public float FadeAlphaPerTick   { get; init; } = 0.06f;

    [JsonPropertyName("fadeDelayMs")]
    public int FadeDelayMs          { get; init; } = 1400;

    // ── Button geometry ───────────────────────────────────────────────────────
    [JsonPropertyName("buttonOffsetPx")]
    public int ButtonOffsetPx       { get; init; } = 20;

    [JsonPropertyName("buttonWidthPx")]
    public int ButtonWidthPx        { get; init; } = 30;

    [JsonPropertyName("buttonHeightPx")]
    public int ButtonHeightPx       { get; init; } = 22;

    [JsonPropertyName("buttonMarginPx")]
    public int ButtonMarginPx       { get; init; } = 10;

    // ── Button appearance ─────────────────────────────────────────────────────
    [JsonPropertyName("borderAlpha")]
    public byte BorderAlpha         { get; init; } = 80;

    [JsonPropertyName("fillAlpha")]
    public byte FillAlpha           { get; init; } = 12;

    [JsonPropertyName("contrastAlpha")]
    public byte ContrastAlpha     { get; init; } = 110;

    [JsonPropertyName("adaptiveColor")]
    public bool AdaptiveColor       { get; init; } = true;

    // ── Resize chunks ─────────────────────────────────────────────────────────
    [JsonPropertyName("chunkDefaultPx")]
    public int ChunkDefaultPx       { get; init; } = 100;

    [JsonPropertyName("chunkShiftPx")]
    public int ChunkShiftPx         { get; init; } = 10;   // Shift+click

    [JsonPropertyName("chunkCtrlPx")]
    public int ChunkCtrlPx          { get; init; } = 200;  // Ctrl+click

    // ── LLM (optional fallback classifier) ───────────────────────────────────
    [JsonPropertyName("llmProvider")]
    public string LlmProvider       { get; init; } = "none"; // "none" | "ollama"

    [JsonPropertyName("ollamaModel")]
    public string OllamaModel       { get; init; } = "moondream";

    [JsonPropertyName("ollamaEndpoint")]
    public string OllamaEndpoint    { get; init; } = "http://localhost:11434";
}

[JsonSerializable(typeof(AppConfig))]
internal sealed partial class AppConfigContext : JsonSerializerContext { }

internal static class ConfigLoader
{
    private const string Path = "appsettings.json";

    internal static AppConfig Load()
    {
        if (!File.Exists(Path)) return new AppConfig();
        try
        {
            using var stream = File.OpenRead(Path);
            return JsonSerializer.Deserialize(stream, AppConfigContext.Default.AppConfig)
                   ?? new AppConfig();
        }
        catch { return new AppConfig(); }
    }

    internal static void OpenInEditor() =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = System.IO.Path.GetFullPath(Path),
            UseShellExecute = true
        });
}
