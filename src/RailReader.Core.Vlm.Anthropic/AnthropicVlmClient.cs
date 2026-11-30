using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using RailReader.Core.Services;

namespace RailReader.Core.Vlm.Anthropic;

/// <summary>
/// <see cref="IVlmService"/> implementation that calls Claude through the Anthropic
/// Messages API.
///
/// The transport is a plain <see cref="HttpClient"/> with source-generated JSON rather than the
/// official SDK, whose reflection-based serialisation fails under NativeAOT (#232) — so this
/// package can be used from an AOT-published host such as the railreader2 CLI.
///
/// <see cref="VlmEndpointConfig.Endpoint"/> is an optional base URL (blank means
/// <c>ANTHROPIC_BASE_URL</c>, then <c>https://api.anthropic.com</c>; set it for a gateway or
/// proxy that speaks the Messages API). <see cref="VlmEndpointConfig.ApiKey"/> may be blank, in
/// which case <c>ANTHROPIC_API_KEY</c> is sent as <c>x-api-key</c>, or failing that
/// <c>ANTHROPIC_AUTH_TOKEN</c> as a bearer token. <see cref="VlmEndpointConfig.Model"/> is a
/// Claude model id such as <c>claude-opus-5-5</c>.
///
/// Stateless — safe to construct per call or hold as a singleton.
/// </summary>
public sealed class AnthropicVlmClient : IVlmService
{
    /// <summary>
    /// Output cap per block. Generous because on current models (thinking always on) thinking
    /// tokens count against it, and a too-small cap truncates the answer itself; only tokens
    /// actually generated are billed.
    /// </summary>
    internal const int MaxOutputTokens = 16000;

    /// <summary>Beta header for server-side refusal fallback with the <c>"default"</c> routing.</summary>
    internal const string ServerFallbackBeta = "server-side-fallback-2026-07-01";

    internal const string DefaultBaseUrl = "https://api.anthropic.com";
    internal const string ApiVersion = "2023-06-01";

    /// <summary>Retries after the first attempt, for a transient failure (as the SDK did).</summary>
    internal const int MaxRetries = 2;

    /// <summary>Per-attempt timeout. Long, because a thinking model can take minutes on a dense crop.</summary>
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Models whose safety classifiers can decline a request and that accept
    /// <c>fallbacks: "default"</c>. Others (Haiku, older models) either reject the parameter or
    /// have nothing to fall back to, so they are sent the plain request.
    /// </summary>
    internal static readonly IReadOnlySet<string> ServerFallbackModels = new HashSet<string>(StringComparer.Ordinal)
    {
        "claude-opus-5-5", "claude-opus-5", "claude-sonnet-5-5",
        "claude-fable-5-2", "claude-fable-5-1", "claude-fable-5",
        "claude-mythos-5-2", "claude-mythos-5-1",
    };

    /// <summary>
    /// One HTTP client for every instance: an export makes one call per block, and a client per
    /// call would mean a connection pool per call. Infinite timeout because <see cref="RequestTimeout"/>
    /// is enforced per attempt instead; HttpClient's 100 s default would cut a thinking model short.
    /// </summary>
    private static readonly HttpClient SharedHttp = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// Sent with every request: some gateways and WAFs reject a request with none, and the 403 they
    /// answer with would read as a permissions problem.
    /// </summary>
    internal static readonly string UserAgent =
        $"RailReader.Core.Vlm.Anthropic/{typeof(AnthropicVlmClient).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"}";

    private readonly HttpClient _http;
    private readonly Func<string, string?> _getEnv;
    private readonly Func<int, TimeSpan?, TimeSpan> _retryDelay;

    public AnthropicVlmClient() : this(SharedHttp, Environment.GetEnvironmentVariable, DefaultRetryDelay) { }

    /// <summary>Test seam: an HTTP stack, an environment and a retry clock of the caller's own.</summary>
    internal AnthropicVlmClient(HttpClient http, Func<string, string?> getEnv, Func<int, TimeSpan?, TimeSpan> retryDelay)
    {
        _http = http;
        _getEnv = getEnv;
        _retryDelay = retryDelay;
    }

    public async Task<VlmService.VlmResult> DescribeBlockAsync(
        byte[] pngBytes,
        VlmService.BlockAction action,
        VlmEndpointConfig endpoint,
        VlmService.PromptStyle style = VlmService.PromptStyle.Instruction,
        bool structuredOutput = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint.Model))
            return new VlmService.VlmResult(null, "VLM model not configured — check Settings") { Fatal = true };
        // One trimmed id for every path: a stray space in the setting must not make one path 404.
        string model = endpoint.Model.Trim();

        try
        {
            // A declined request is re-run server-side on the model Anthropic recommends for the
            // refusal's category; the reply then holds that model's answer (plus a `fallback`
            // marker block, which ExtractText skips). Categories with no fallback still come back
            // as a refusal.
            bool fallback = UseServerFallback(endpoint, _getEnv("ANTHROPIC_BASE_URL"));
            var request = BuildDescribeRequest(pngBytes, action, model, style, structuredOutput, fallback);
            var response = await SendAsync(endpoint, request, fallback ? ServerFallbackBeta : null, ct);

            if (response.StopReason == "refusal")
                return new VlmService.VlmResult(null, "Claude declined to transcribe this block");

            string text = ExtractText(response);
            if (string.IsNullOrWhiteSpace(text))
            {
                return new VlmService.VlmResult(null, response.StopReason == "max_tokens"
                    ? "VLM response was cut off before any text (max_tokens)"
                    : "VLM returned empty response");
            }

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
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new VlmService.VlmResult(null, "Request cancelled");
        }
        catch (Exception ex)
        {
            return new VlmService.VlmResult(null, DescribeError(ex, forTest: false))
            {
                Fatal = IsFatal(ex),
                Unreachable = IsUnreachable(ex),
            };
        }
    }

    /// <summary>
    /// Whether every further request would fail the same way: an auth/permission rejection, an
    /// unknown model (404) or a malformed or unsupported endpoint URL. See <see cref="VlmService.VlmResult.Fatal"/>.
    /// </summary>
    internal static bool IsFatal(Exception ex) => ex switch
    {
        AnthropicApiException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            or HttpStatusCode.NotFound } => true,
        // A URL with no or an unsupported scheme ("localhost:8080" parses with scheme "localhost"):
        // HttpClient rejects it the same way every time.
        UriFormatException or NotSupportedException => true,
        _ => false,
    };

    /// <summary>
    /// Whether no HTTP response came back: a connection failure or a timed-out attempt, after the
    /// transport's retries. See <see cref="VlmService.VlmResult.Unreachable"/>.
    /// </summary>
    internal static bool IsUnreachable(Exception ex) =>
        ex is HttpRequestException or TimeoutException or TaskCanceledException;

    public async Task<string?> TestConnectionAsync(VlmEndpointConfig endpoint, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint.Model))
            return "Enter a model name first";

        try
        {
            // A tiny real request, not a Models API lookup: it exercises the same endpoint
            // DescribeBlockAsync uses, which a Messages-only gateway may be all that exists.
            await SendAsync(endpoint, BuildTestRequest(endpoint.Model.Trim()), beta: null, ct);
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Caller-initiated cancellation (e.g. the settings dialog closed) — not a timeout.
            return "Request cancelled";
        }
        catch (Exception ex)
        {
            return DescribeError(ex, forTest: true);
        }
    }

    /// <summary>
    /// The request for one block crop: the image, then the instruction. With
    /// <paramref name="serverFallback"/> it also carries <c>fallbacks: "default"</c> (sent with the
    /// <see cref="ServerFallbackBeta"/> header).
    /// </summary>
    internal static MessagesRequest BuildDescribeRequest(byte[] pngBytes, VlmService.BlockAction action,
        string model, VlmService.PromptStyle style, bool structuredOutput, bool serverFallback = false)
    {
        OutputConfig? outputConfig = null;
        if (structuredOutput)
        {
            var (_, schema) = VlmService.GetSchema(action);
            using var doc = JsonDocument.Parse(schema);
            outputConfig = new OutputConfig { Format = new OutputFormat { Schema = doc.RootElement.Clone() } };
        }

        return new MessagesRequest
        {
            Model = model,
            MaxTokens = MaxOutputTokens,
            Messages =
            [
                new RequestMessage
                {
                    Role = "user",
                    Content =
                    [
                        RequestContentBlock.FromPng(pngBytes),
                        RequestContentBlock.FromText(VlmService.GetPrompt(action, style, structuredOutput)),
                    ],
                },
            ],
            OutputConfig = outputConfig,
            Fallbacks = serverFallback ? "default" : null,
        };
    }

    internal static MessagesRequest BuildTestRequest(string model) => new()
    {
        Model = model,
        MaxTokens = 64,
        Messages = [new RequestMessage { Role = "user", Content = [RequestContentBlock.FromText("Reply with OK")] }],
    };

    internal static string Serialize(MessagesRequest request) =>
        JsonSerializer.Serialize(request, MessagesJsonContext.Default.MessagesRequest);

    /// <summary>
    /// Whether to ask for server-side refusal fallback: only against Anthropic's own API (no
    /// configured base URL, in the config or <c>ANTHROPIC_BASE_URL</c>) — a gateway may not know
    /// the beta — and only for a model that accepts it.
    /// </summary>
    internal static bool UseServerFallback(VlmEndpointConfig endpoint, string? baseUrlFromEnvironment) =>
        string.IsNullOrWhiteSpace(endpoint.Endpoint)
        && string.IsNullOrWhiteSpace(baseUrlFromEnvironment)
        && endpoint.Model is { } model && ServerFallbackModels.Contains(model.Trim());

    /// <summary>The <c>/v1/messages</c> URL: the configured base, else <c>ANTHROPIC_BASE_URL</c>, else the default.</summary>
    internal static Uri MessagesUri(VlmEndpointConfig endpoint, string? baseUrlFromEnvironment, bool beta)
    {
        string baseUrl = !string.IsNullOrWhiteSpace(endpoint.Endpoint) ? endpoint.Endpoint.Trim()
            : !string.IsNullOrWhiteSpace(baseUrlFromEnvironment) ? baseUrlFromEnvironment.Trim()
            : DefaultBaseUrl;
        return new Uri(baseUrl.TrimEnd('/') + "/v1/messages" + (beta ? "?beta=true" : ""));
    }

    /// <summary>All text blocks of the reply, joined; thinking and fallback blocks are skipped.</summary>
    internal static string ExtractText(MessagesResponse response)
    {
        var sb = new StringBuilder();
        foreach (var block in response.Content ?? [])
        {
            if (block.Type == "text" && block.Text is { } text)
                sb.Append(text);
        }
        return sb.ToString().Trim();
    }

    private async Task<MessagesResponse> SendAsync(VlmEndpointConfig endpoint, MessagesRequest request,
        string? beta, CancellationToken ct)
    {
        var uri = MessagesUri(endpoint, _getEnv("ANTHROPIC_BASE_URL"), beta != null);
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(request, MessagesJsonContext.Default.MessagesRequest);

        for (int attempt = 0; ; attempt++)
        {
            bool lastAttempt = attempt >= MaxRetries;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RequestTimeout);

            HttpStatusCode status;
            string json;
            bool retryable;
            TimeSpan? retryAfter;
            // One attempt is the send *and* the body read: with ResponseHeadersRead the body arrives
            // after SendAsync returns, and a connection dropped mid-body is as transient as one
            // dropped before the headers.
            try
            {
                using var message = BuildHttpRequest(uri, body, endpoint, beta);
                using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                json = await response.Content.ReadAsStringAsync(timeout.Token);
                status = response.StatusCode;
                retryable = !response.IsSuccessStatusCode && ShouldRetry(response);
                retryAfter = retryable ? RetryAfter(response) : null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The per-attempt timeout fired, not the caller.
                if (lastAttempt) throw new TimeoutException("Connection timed out");
                await Task.Delay(_retryDelay(attempt, null), ct);
                continue;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException && !ct.IsCancellationRequested)
            {
                if (lastAttempt || !IsTransient(ex))
                    throw ex as HttpRequestException ?? new HttpRequestException(ex.Message, ex);
                await Task.Delay(_retryDelay(attempt, null), ct);
                continue;
            }

            if ((int)status is >= 200 and < 300)
            {
                return JsonSerializer.Deserialize(json, MessagesJsonContext.Default.MessagesResponse)
                    ?? throw new InvalidDataException("Empty response body");
            }

            if (!lastAttempt && retryable)
            {
                await Task.Delay(_retryDelay(attempt, retryAfter), ct);
                continue;
            }

            throw new AnthropicApiException(status, ParseErrorMessage(json));
        }
    }

    /// <summary>
    /// Whether a transport failure may succeed on a retry: a refused, reset or truncated connection
    /// may; a DNS miss, a TLS failure or a protocol/configuration mismatch will fail the same way again.
    /// </summary>
    internal static bool IsTransient(Exception ex)
    {
        var error = ex switch
        {
            HttpRequestException http => http.HttpRequestError,
            HttpIOException io => io.HttpRequestError,
            IOException => HttpRequestError.ResponseEnded,   // a socket dropped mid-read
            _ => HttpRequestError.Unknown,
        };
        return error is HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded
            or HttpRequestError.HttpProtocolError or HttpRequestError.Unknown;
    }

    private HttpRequestMessage BuildHttpRequest(Uri uri, byte[] body, VlmEndpointConfig endpoint, string? beta)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new ByteArrayContent(body),
        };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        message.Headers.TryAddWithoutValidation("user-agent", UserAgent);
        message.Headers.TryAddWithoutValidation("anthropic-version", ApiVersion);
        if (beta != null)
            message.Headers.TryAddWithoutValidation("anthropic-beta", beta);

        // With no credential at all the request still goes out, and the 401 says what is wrong.
        if (!string.IsNullOrWhiteSpace(endpoint.ApiKey))
            message.Headers.TryAddWithoutValidation("x-api-key", endpoint.ApiKey.Trim());
        else if (_getEnv("ANTHROPIC_API_KEY") is { } envKey && !string.IsNullOrWhiteSpace(envKey))
            message.Headers.TryAddWithoutValidation("x-api-key", envKey.Trim());
        else if (_getEnv("ANTHROPIC_AUTH_TOKEN") is { } token && !string.IsNullOrWhiteSpace(token))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());

        return message;
    }

    /// <summary>The server's <c>x-should-retry</c> wins; otherwise 408, 409, 429 and 5xx are transient.</summary>
    private static bool ShouldRetry(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("x-should-retry", out var values))
        {
            string? v = values.FirstOrDefault();
            if (string.Equals(v, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(v, "false", StringComparison.OrdinalIgnoreCase)) return false;
        }
        int status = (int)response.StatusCode;
        return status is 408 or 409 or 429 || status >= 500;
    }

    /// <summary>The server's requested wait: <c>retry-after-ms</c>, else <c>retry-after</c> (seconds or a date).</summary>
    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("retry-after-ms", out var ms)
            && double.TryParse(ms.FirstOrDefault(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double millis) && millis >= 0)
            return TimeSpan.FromMilliseconds(millis);

        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta) return delta;
        if (retryAfter?.Date is { } date) return date - DateTimeOffset.UtcNow;
        return null;
    }

    /// <summary>
    /// The server's wait when it gave a sane one (≤ 60 s), else exponential backoff from 0.5 s,
    /// capped at 8 s, with up to 25% jitter taken off.
    /// </summary>
    private static TimeSpan DefaultRetryDelay(int attempt, TimeSpan? serverDelay)
    {
        if (serverDelay is { } d && d >= TimeSpan.Zero && d <= TimeSpan.FromSeconds(60))
            return d;
        double seconds = Math.Min(0.5 * Math.Pow(2, attempt), 8.0);
        return TimeSpan.FromSeconds(seconds * (1 - 0.25 * Random.Shared.NextDouble()));
    }

    private static string ParseErrorMessage(string json)
    {
        try
        {
            var error = JsonSerializer.Deserialize(json, MessagesJsonContext.Default.ErrorResponse)?.Error;
            if (!string.IsNullOrWhiteSpace(error?.Message)) return error.Message;
        }
        catch (JsonException)
        {
            // Not the API's error envelope (a proxy's HTML page, say): fall through to the raw body.
        }
        string trimmed = json.Trim();
        return trimmed.Length == 0 ? "(no response body)" : trimmed.Length > 300 ? trimmed[..300] + "…" : trimmed;
    }

    private static string DescribeError(Exception ex, bool forTest) => ex switch
    {
        // Also what a missing key looks like: with none configured the request is still sent.
        AnthropicApiException { StatusCode: HttpStatusCode.Unauthorized } => "Invalid or missing API key",
        AnthropicApiException { StatusCode: HttpStatusCode.Forbidden } => "API key lacks permission for this model",
        AnthropicApiException { StatusCode: HttpStatusCode.NotFound } => "Model not found — check the model name",
        AnthropicApiException { StatusCode: HttpStatusCode.TooManyRequests } => "Rate limited — try again shortly",
        AnthropicApiException api => $"API error ({(int)api.StatusCode}): {api.Message}",
        HttpRequestException http => (forTest ? "Cannot reach endpoint: " : "Cannot reach VLM endpoint: ")
            + (http.InnerException?.Message ?? http.Message),
        UriFormatException => (forTest ? "Invalid endpoint URL: " : "Invalid VLM endpoint URL: ") + ex.Message,
        TimeoutException or TaskCanceledException or OperationCanceledException => "Connection timed out",
        _ => (forTest ? "Error: " : "VLM error: ") + ex.Message,
    };
}

/// <summary>A non-success reply from the Messages API, after any retries.</summary>
internal sealed class AnthropicApiException(HttpStatusCode statusCode, string message) : Exception(message)
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}
