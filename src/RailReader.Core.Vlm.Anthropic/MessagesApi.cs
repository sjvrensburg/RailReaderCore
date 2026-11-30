using System.Text.Json;
using System.Text.Json.Serialization;

namespace RailReader.Core.Vlm.Anthropic;

// The slice of the Anthropic Messages API this client uses, as plain DTOs serialised through a
// source-generated context — no reflection, so the package works under NativeAOT and trimming
// (#232). Only the fields the client sends or reads are modelled; anything else in a reply is
// ignored on deserialisation.

/// <summary>Body of <c>POST /v1/messages</c>.</summary>
internal sealed class MessagesRequest
{
    [JsonPropertyName("model")] public required string Model { get; init; }
    [JsonPropertyName("max_tokens")] public required int MaxTokens { get; init; }
    [JsonPropertyName("messages")] public required List<RequestMessage> Messages { get; init; }

    [JsonPropertyName("output_config")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OutputConfig? OutputConfig { get; init; }

    /// <summary><c>"default"</c> for server-side refusal fallback (beta); omitted otherwise.</summary>
    [JsonPropertyName("fallbacks")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fallbacks { get; init; }
}

internal sealed class RequestMessage
{
    [JsonPropertyName("role")] public required string Role { get; init; }
    [JsonPropertyName("content")] public required List<RequestContentBlock> Content { get; init; }
}

/// <summary>A <c>text</c> or <c>image</c> content block; the unused members are omitted.</summary>
internal sealed class RequestContentBlock
{
    [JsonPropertyName("type")] public required string Type { get; init; }

    [JsonPropertyName("text")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; init; }

    [JsonPropertyName("source")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImageSource? Source { get; init; }

    public static RequestContentBlock FromText(string text) => new() { Type = "text", Text = text };

    public static RequestContentBlock FromPng(byte[] png) => new()
    {
        Type = "image",
        Source = new ImageSource { Type = "base64", MediaType = "image/png", Data = Convert.ToBase64String(png) },
    };
}

internal sealed class ImageSource
{
    [JsonPropertyName("type")] public required string Type { get; init; }
    [JsonPropertyName("media_type")] public required string MediaType { get; init; }
    [JsonPropertyName("data")] public required string Data { get; init; }
}

internal sealed class OutputConfig
{
    [JsonPropertyName("format")] public required OutputFormat Format { get; init; }
}

internal sealed class OutputFormat
{
    [JsonPropertyName("type")] public string Type { get; init; } = "json_schema";
    [JsonPropertyName("schema")] public required JsonElement Schema { get; init; }
}

/// <summary>A Messages API reply: only what the client reads.</summary>
internal sealed class MessagesResponse
{
    [JsonPropertyName("content")] public List<ResponseContentBlock>? Content { get; init; }
    [JsonPropertyName("stop_reason")] public string? StopReason { get; init; }
}

/// <summary>
/// One reply block. Only <c>text</c> blocks carry what the client wants; <c>thinking</c>,
/// <c>fallback</c> and any future type are skipped by type.
/// </summary>
internal sealed class ResponseContentBlock
{
    [JsonPropertyName("type")] public string? Type { get; init; }
    [JsonPropertyName("text")] public string? Text { get; init; }
}

/// <summary>An error reply: <c>{"type":"error","error":{"type":…,"message":…}}</c>.</summary>
internal sealed class ErrorResponse
{
    [JsonPropertyName("error")] public ErrorDetail? Error { get; init; }
}

internal sealed class ErrorDetail
{
    [JsonPropertyName("type")] public string? Type { get; init; }
    [JsonPropertyName("message")] public string? Message { get; init; }
}

[JsonSerializable(typeof(MessagesRequest))]
[JsonSerializable(typeof(MessagesResponse))]
[JsonSerializable(typeof(ErrorResponse))]
internal sealed partial class MessagesJsonContext : JsonSerializerContext;
