using System.ClientModel;
using OpenAI;
using OpenAI.Chat;
using RailReader.Core.Services;

namespace RailReader.Core.Vlm.OpenAI;

/// <summary>
/// <see cref="IVlmService"/> implementation that calls an OpenAI-compatible
/// chat-completions endpoint. Works against OpenAI proper, Ollama, vLLM,
/// LightOnOCR, and other servers that speak the same protocol.
///
/// Stateless — safe to construct per call or hold as a singleton. All endpoint
/// configuration is passed per request via <see cref="VlmEndpointConfig"/>.
/// </summary>
public sealed class OpenAIVlmClient : IVlmService
{
    public async Task<VlmService.VlmResult> DescribeBlockAsync(
        byte[] pngBytes,
        VlmService.BlockAction action,
        VlmEndpointConfig endpoint,
        VlmService.PromptStyle style = VlmService.PromptStyle.Instruction,
        bool structuredOutput = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint.Endpoint))
            return new VlmService.VlmResult(null, "VLM not configured — check Settings") { Fatal = true };

        if (string.IsNullOrWhiteSpace(endpoint.Model))
            return new VlmService.VlmResult(null, "VLM model not configured — check Settings") { Fatal = true };

        try
        {
            var client = CreateClient(endpoint);

            var imageContent = ChatMessageContentPart.CreateImagePart(
                BinaryData.FromBytes(pngBytes), "image/png");
            var textContent = ChatMessageContentPart.CreateTextPart(
                VlmService.GetPrompt(action, style, structuredOutput));

            var messages = new List<ChatMessage>
            {
                new UserChatMessage(imageContent, textContent),
            };

            var chatOptions = new ChatCompletionOptions { MaxOutputTokenCount = 1024 };
            if (structuredOutput)
            {
                var (_, schema) = VlmService.GetSchema(action);
                chatOptions.ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat(
                    jsonSchemaFormatName: $"railreader_{action.ToString().ToLowerInvariant()}",
                    jsonSchema: BinaryData.FromString(schema),
                    jsonSchemaIsStrict: true);
            }

            var completion = await client.CompleteChatAsync(messages, chatOptions, ct);
            var text = completion.Value.Content[0].Text?.Trim();

            if (string.IsNullOrWhiteSpace(text))
                return new VlmService.VlmResult(null, "VLM returned empty response");

            if (structuredOutput)
            {
                var (fieldName, _) = VlmService.GetSchema(action);
                var (parsed, parseError) = VlmService.ExtractSchemaField(text, fieldName);
                if (parsed != null) return new VlmService.VlmResult(parsed, null);
                // Parse failure: return raw text so the user can recover, but flag it.
                return new VlmService.VlmResult(text, $"Structured parse failed: {parseError}");
            }

            return new VlmService.VlmResult(text, null);
        }
        catch (OperationCanceledException)
        {
            return new VlmService.VlmResult(null, "Request cancelled");
        }
        catch (Exception ex) when (FindConnectionFailure(ex) is { } http)
        {
            // The SDK retries a connection failure itself and then throws an AggregateException of
            // ClientResultExceptions (status 0) wrapping the HttpRequestException, so this has to
            // look inside rather than catch HttpRequestException.
            return new VlmService.VlmResult(null, $"Cannot reach VLM endpoint: {http.Message}") { Unreachable = true };
        }
        catch (ClientResultException ex) when (ex.Status == 401)
        {
            return new VlmService.VlmResult(null, "Invalid API key") { Fatal = true };
        }
        catch (ClientResultException ex)
        {
            // 403 (key lacks access) and 404 (unknown model, or a typo in the endpoint's path) would
            // fail every further request too.
            return new VlmService.VlmResult(null, $"API error ({ex.Status}): {ex.Message}")
            {
                Fatal = ex.Status is 403 or 404,
            };
        }
        catch (UriFormatException ex)
        {
            return new VlmService.VlmResult(null, $"Invalid VLM endpoint URL: {ex.Message}") { Fatal = true };
        }
        catch (Exception ex)
        {
            return new VlmService.VlmResult(null, $"VLM error: {ex.Message}");
        }
    }

    /// <summary>
    /// The <see cref="HttpRequestException"/> behind <paramref name="ex"/> when the request got no
    /// HTTP response — directly, or wrapped by the SDK's retry loop (an
    /// <see cref="AggregateException"/> of <see cref="ClientResultException"/>s with status 0) —
    /// else null. A ClientResultException carrying a real status is an HTTP error, not this.
    /// </summary>
    internal static HttpRequestException? FindConnectionFailure(Exception ex) => ex switch
    {
        HttpRequestException http => http,
        ClientResultException { Status: 0, InnerException: { } inner } => FindConnectionFailure(inner),
        // Every attempt must have failed to connect: one that got an HTTP status is not this.
        AggregateException agg => agg.InnerExceptions.Select(FindConnectionFailure).ToList() is var found
            && found.Count > 0 && found.All(f => f != null) ? found[^1] : null,
        _ => null,
    };

    public async Task<string?> TestConnectionAsync(VlmEndpointConfig endpoint, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint.Endpoint))
            return "Enter an endpoint URL first";

        if (string.IsNullOrWhiteSpace(endpoint.Model))
            return "Enter a model name first";

        try
        {
            var client = CreateClient(endpoint);

            var messages = new List<ChatMessage>
            {
                new UserChatMessage("Reply with OK"),
            };

            var chatOptions = new ChatCompletionOptions { MaxOutputTokenCount = 8 };
            await client.CompleteChatAsync(messages, chatOptions, ct);
            return null;
        }
        catch (ClientResultException ex) when (ex.Status == 401)
        {
            return "Invalid API key";
        }
        catch (ClientResultException ex)
        {
            return $"API error ({ex.Status}): {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            return $"Cannot reach endpoint: {ex.Message}";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Caller-initiated cancellation (e.g. the settings dialog closed) —
            // not a timeout; don't report a spurious endpoint failure.
            return "Request cancelled";
        }
        catch (TaskCanceledException)
        {
            return "Connection timed out";
        }
        catch (Exception ex)
        {
            return $"Error: {ex.Message}";
        }
    }

    private static ChatClient CreateClient(VlmEndpointConfig endpoint)
    {
        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(endpoint.Endpoint!),
        };
        // Local endpoints like Ollama don't require an API key
        var credential = new ApiKeyCredential(
            string.IsNullOrWhiteSpace(endpoint.ApiKey) ? "not-required" : endpoint.ApiKey);
        return new ChatClient(endpoint.Model!, credential, options);
    }
}
