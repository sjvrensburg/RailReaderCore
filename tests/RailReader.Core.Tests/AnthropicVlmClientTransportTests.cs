using System.Net;
using System.Text;
using System.Text.Json;
using RailReader.Core.Models;
using RailReader.Core.Services;
using RailReader.Core.Vlm.Anthropic;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>
/// <see cref="AnthropicVlmClient"/>'s own HTTP transport (#232: it replaced the SDK, whose
/// reflection JSON failed under NativeAOT). A stub handler stands in for the Messages API.
/// </summary>
public class AnthropicVlmClientTransportTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];

    private sealed record Seen(HttpMethod Method, Uri Uri, Dictionary<string, string> Headers, string Body);

    private sealed class StubHandler(params Func<HttpResponseMessage>[] replies) : HttpMessageHandler
    {
        private int _next;
        public List<Seen> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var headers = request.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(",", h.Value));
            if (request.Content != null)
                foreach (var h in request.Content.Headers)
                    headers[h.Key.ToLowerInvariant()] = string.Join(",", h.Value);
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            Requests.Add(new Seen(request.Method, request.RequestUri!, headers, body));
            var reply = replies[Math.Min(_next++, replies.Length - 1)];
            return reply();
        }
    }

    private static Func<HttpResponseMessage> Reply(HttpStatusCode status, string json,
        params (string Name, string Value)[] headers) => () =>
    {
        var r = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers) r.Headers.TryAddWithoutValidation(name, value);
        return r;
    };

    private static Func<HttpResponseMessage> Ok(string text, string stopReason = "end_turn") => Reply(HttpStatusCode.OK,
        $$$"""
        {"id":"msg_1","type":"message","role":"assistant","model":"m",
         "content":[{"type":"thinking","thinking":"hmm","signature":"x"},{"type":"text","text":{{{JsonSerializer.Serialize(text)}}}}],
         "stop_reason":"{{{stopReason}}}","usage":{"input_tokens":1,"output_tokens":1}}
        """);

    private static Func<HttpResponseMessage> Error(HttpStatusCode status, string type, string message,
        params (string, string)[] headers) =>
        Reply(status, $$$"""{"type":"error","error":{"type":"{{{type}}}","message":"{{{message}}}"}}""", headers);

    private static (AnthropicVlmClient Client, StubHandler Handler, List<int> Delays) Make(
        Dictionary<string, string>? env, params Func<HttpResponseMessage>[] replies)
    {
        var handler = new StubHandler(replies);
        var delays = new List<int>();
        var client = new AnthropicVlmClient(new HttpClient(handler), name => env?.GetValueOrDefault(name),
            (attempt, _) => { delays.Add(attempt); return TimeSpan.Zero; });
        return (client, handler, delays);
    }

    private static VlmEndpointConfig Config(string? endpoint = "http://stub.test", string model = "claude-opus-5-5",
        string? key = "sk-test") => new(endpoint, model, key) { Provider = VlmProvider.Anthropic };

    [Fact]
    public async Task Describe_posts_to_messages_with_version_and_key_headers_and_returns_the_text()
    {
        var (client, handler, _) = Make(null, Ok("  x^2  "));
        var result = await client.DescribeBlockAsync(Png, VlmService.BlockAction.LaTeX, Config("http://stub.test/"));

        Assert.Null(result.Error);
        Assert.Equal("x^2", result.Text);
        var req = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("http://stub.test/v1/messages", req.Uri.ToString());
        Assert.Equal(AnthropicVlmClient.ApiVersion, req.Headers["anthropic-version"]);
        Assert.Equal("sk-test", req.Headers["x-api-key"]);
        Assert.False(req.Headers.ContainsKey("anthropic-beta"));
        Assert.StartsWith("application/json", req.Headers["content-type"]);
        Assert.StartsWith("RailReader.Core.Vlm.Anthropic/", req.Headers["user-agent"]);

        using var body = JsonDocument.Parse(req.Body);
        Assert.Equal("claude-opus-5-5", body.RootElement.GetProperty("model").GetString());
        Assert.False(body.RootElement.TryGetProperty("fallbacks", out _));   // configured gateway
    }

    [Fact]
    public async Task Structured_reply_is_parsed_to_the_schema_field()
    {
        var (client, _, _) = Make(null, Ok("""{"latex":"a+b"}"""));
        var result = await client.DescribeBlockAsync(Png, VlmService.BlockAction.LaTeX, Config(),
            structuredOutput: true);
        Assert.Null(result.Error);
        Assert.Equal("a+b", result.Text);
    }

    [Fact]
    public async Task Anthropics_own_api_gets_the_fallback_beta_and_env_credentials()
    {
        var env = new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = "sk-env" };
        var (client, handler, _) = Make(env, Ok("ok"));
        await client.DescribeBlockAsync(Png, VlmService.BlockAction.LaTeX, Config(endpoint: null, key: null));

        var req = Assert.Single(handler.Requests);
        Assert.Equal("https://api.anthropic.com/v1/messages?beta=true", req.Uri.ToString());
        Assert.Equal(AnthropicVlmClient.ServerFallbackBeta, req.Headers["anthropic-beta"]);
        Assert.Equal("sk-env", req.Headers["x-api-key"]);
        using var body = JsonDocument.Parse(req.Body);
        Assert.Equal("default", body.RootElement.GetProperty("fallbacks").GetString());
    }

    [Fact]
    public async Task Env_base_url_and_auth_token_are_used_when_config_is_blank()
    {
        var env = new Dictionary<string, string>
        {
            ["ANTHROPIC_BASE_URL"] = "http://gateway.test/",
            ["ANTHROPIC_AUTH_TOKEN"] = "tok",
        };
        var (client, handler, _) = Make(env, Ok("ok"));
        Assert.Null(await client.TestConnectionAsync(Config(endpoint: null, key: null)));

        var req = Assert.Single(handler.Requests);
        Assert.Equal("http://gateway.test/v1/messages", req.Uri.ToString());   // gateway: no beta
        Assert.Equal("Bearer tok", req.Headers["authorization"]);
        Assert.False(req.Headers.ContainsKey("x-api-key"));
    }

    [Fact]
    public async Task Configured_key_wins_over_the_environment()
    {
        var env = new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = "sk-env", ["ANTHROPIC_AUTH_TOKEN"] = "tok" };
        var (client, handler, _) = Make(env, Ok("ok"));
        await client.TestConnectionAsync(Config());
        var req = Assert.Single(handler.Requests);
        Assert.Equal("sk-test", req.Headers["x-api-key"]);
        Assert.False(req.Headers.ContainsKey("authorization"));
    }

    [Fact]
    public async Task Refusal_and_truncation_are_reported()
    {
        var (refusing, _, _) = Make(null, Ok("", "refusal"));
        Assert.Equal("Claude declined to transcribe this block",
            (await refusing.DescribeBlockAsync(Png, VlmService.BlockAction.LaTeX, Config())).Error);

        var (truncated, _, _) = Make(null, Ok("", "max_tokens"));
        Assert.Contains("cut off", (await truncated.DescribeBlockAsync(Png, VlmService.BlockAction.LaTeX, Config())).Error);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_error", "Invalid or missing API key")]
    [InlineData(HttpStatusCode.Forbidden, "permission_error", "API key lacks permission for this model")]
    [InlineData(HttpStatusCode.NotFound, "not_found_error", "Model not found — check the model name")]
    [InlineData(HttpStatusCode.BadRequest, "invalid_request_error", "API error (400): bad thing")]
    public async Task Api_errors_are_mapped_without_retrying(HttpStatusCode status, string type, string expected)
    {
        var (client, handler, delays) = Make(null, Error(status, type, "bad thing"));
        Assert.Equal(expected, await client.TestConnectionAsync(Config()));
        Assert.Single(handler.Requests);
        Assert.Empty(delays);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    public async Task Only_errors_every_request_would_repeat_are_fatal(HttpStatusCode status, bool fatal)
    {
        // #234: the export stops sending blocks after a fatal failure.
        var (client, _, _) = Make(null, Error(status, "some_error", "bad thing"));
        var result = await client.DescribeBlockAsync(Png, VlmService.BlockAction.LaTeX, Config());
        Assert.Null(result.Text);
        Assert.Equal(fatal, result.Fatal);
    }

    [Fact]
    public void Connection_failures_and_timeouts_are_unreachable_not_fatal()
    {
        Assert.True(AnthropicVlmClient.IsUnreachable(new HttpRequestException("refused")));
        Assert.True(AnthropicVlmClient.IsUnreachable(new TaskCanceledException()));
        Assert.False(AnthropicVlmClient.IsFatal(new HttpRequestException("refused")));
        Assert.False(AnthropicVlmClient.IsUnreachable(new InvalidOperationException()));
    }

    [Fact]
    public async Task Transient_failures_are_retried_then_succeed()
    {
        var (client, handler, delays) = Make(null,
            Error((HttpStatusCode)529, "overloaded_error", "Overloaded"),
            Error(HttpStatusCode.TooManyRequests, "rate_limit_error", "slow down", ("retry-after", "1")),
            Ok("fine"));
        var result = await client.DescribeBlockAsync(Png, VlmService.BlockAction.LaTeX, Config());
        Assert.Equal("fine", result.Text);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal([0, 1], delays);
        Assert.Equal(handler.Requests[0].Body, handler.Requests[2].Body);   // same body re-sent
    }

    [Fact]
    public async Task Retries_stop_after_the_limit()
    {
        var (client, handler, _) = Make(null, Error(HttpStatusCode.TooManyRequests, "rate_limit_error", "slow down"));
        Assert.Equal("Rate limited — try again shortly", await client.TestConnectionAsync(Config()));
        Assert.Equal(AnthropicVlmClient.MaxRetries + 1, handler.Requests.Count);
    }

    [Fact]
    public async Task Server_can_veto_a_retry()
    {
        var (client, handler, _) = Make(null,
            Error(HttpStatusCode.InternalServerError, "api_error", "boom", ("x-should-retry", "false")));
        Assert.Equal("API error (500): boom", await client.TestConnectionAsync(Config()));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Non_json_error_body_is_surfaced_raw()
    {
        var (client, _, _) = Make(null, Reply(HttpStatusCode.BadGateway, "<html>bad gateway</html>",
            ("x-should-retry", "false")));
        Assert.Equal("API error (502): <html>bad gateway</html>", await client.TestConnectionAsync(Config()));
    }

    /// <summary>A 200 whose body stream breaks partway, as when a proxy resets the connection.</summary>
    private sealed class BrokenStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new IOException("Unable to read data from the transport connection");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            ValueTask.FromException<int>(new IOException("Unable to read data from the transport connection"));
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static Func<HttpResponseMessage> BrokenBody() =>
        () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) };

    private static Func<HttpResponseMessage> Throw(Exception ex) => () => throw ex;

    [Fact]
    public async Task Connection_dropped_mid_body_is_retried()
    {
        var (client, handler, delays) = Make(null, BrokenBody(), Ok("fine"));
        var result = await client.DescribeBlockAsync(Png, VlmService.BlockAction.LaTeX, Config());
        Assert.Equal("fine", result.Text);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal([0], delays);
    }

    [Fact]
    public async Task Connection_dropped_mid_body_every_time_reads_as_unreachable()
    {
        var (client, handler, _) = Make(null, BrokenBody());
        var result = await client.DescribeBlockAsync(Png, VlmService.BlockAction.LaTeX, Config());
        Assert.StartsWith("Cannot reach VLM endpoint: ", result.Error);
        Assert.Equal(AnthropicVlmClient.MaxRetries + 1, handler.Requests.Count);
    }

    [Fact]
    public async Task Timed_out_attempt_is_retried_then_reported()
    {
        // A cancellation the caller didn't ask for is the per-attempt timeout firing.
        var (retried, handler, _) = Make(null, Throw(new TaskCanceledException("timeout")), Ok("fine"));
        Assert.Equal("fine", (await retried.DescribeBlockAsync(Png, VlmService.BlockAction.LaTeX, Config())).Text);
        Assert.Equal(2, handler.Requests.Count);

        var (exhausted, handler2, _) = Make(null, Throw(new TaskCanceledException("timeout")));
        Assert.Equal("Connection timed out", await exhausted.TestConnectionAsync(Config()));
        Assert.Equal(AnthropicVlmClient.MaxRetries + 1, handler2.Requests.Count);
    }

    [Theory]
    [InlineData(HttpRequestError.NameResolutionError)]
    [InlineData(HttpRequestError.SecureConnectionError)]
    public async Task Permanent_connection_failures_are_not_retried(HttpRequestError error)
    {
        var (client, handler, delays) = Make(null, Throw(new HttpRequestException(error, "nope")));
        Assert.Equal("Cannot reach endpoint: nope", await client.TestConnectionAsync(Config()));
        Assert.Single(handler.Requests);
        Assert.Empty(delays);
    }

    [Fact]
    public async Task Refused_connection_is_retried()
    {
        var (client, handler, _) = Make(null,
            Throw(new HttpRequestException(HttpRequestError.ConnectionError, "refused")), Ok("fine"));
        Assert.Null(await client.TestConnectionAsync(Config()));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Unreachable_endpoint_is_reported()
    {
        // Port 9 (discard) on loopback: refused immediately. Real HttpClient, no retry delay.
        var client = new AnthropicVlmClient(new HttpClient(), _ => null, (_, _) => TimeSpan.Zero);
        string? error = await client.TestConnectionAsync(Config("http://127.0.0.1:9"));
        Assert.StartsWith("Cannot reach endpoint: ", error);
    }
}
