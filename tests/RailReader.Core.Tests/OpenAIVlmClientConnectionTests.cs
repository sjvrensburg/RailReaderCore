using System.ClientModel;
using System.Net.Sockets;
using RailReader.Core.Services;
using RailReader.Core.Vlm.OpenAI;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>
/// #234: the OpenAI SDK wraps a connection failure (after its own retries) in an
/// AggregateException of status-0 ClientResultExceptions, so the client used to report it as a
/// generic "VLM error" and the export could not tell the endpoint was down.
/// </summary>
public class OpenAIVlmClientConnectionTests
{
    private static ClientResultException Wrapped(Exception inner) => new("failed", null, inner);

    [Fact]
    public void A_retried_connection_failure_is_found_inside_the_aggregate()
    {
        var http = new HttpRequestException("Connection refused");
        var ex = new AggregateException(Wrapped(http), Wrapped(new HttpRequestException("again")));
        Assert.NotNull(OpenAIVlmClient.FindConnectionFailure(ex));
        Assert.Same(http, OpenAIVlmClient.FindConnectionFailure(Wrapped(http)));
    }

    [Fact]
    public void An_aggregate_with_an_http_error_is_not_a_connection_failure()
    {
        var ex = new AggregateException(Wrapped(new HttpRequestException("refused")), new InvalidOperationException());
        Assert.Null(OpenAIVlmClient.FindConnectionFailure(ex));
        Assert.Null(OpenAIVlmClient.FindConnectionFailure(new InvalidOperationException()));
    }

    [Fact]
    public async Task A_closed_port_is_reported_as_unreachable()
    {
        // Grab a free loopback port, then close it so the connection is refused.
        var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var result = await new OpenAIVlmClient().DescribeBlockAsync([1, 2, 3], VlmService.BlockAction.Markdown,
            new VlmEndpointConfig($"http://127.0.0.1:{port}/v1", "m", "k"));

        Assert.Null(result.Text);
        Assert.True(result.Unreachable);
        Assert.False(result.Fatal);
        Assert.StartsWith("Cannot reach VLM endpoint", result.Error);
    }
}
