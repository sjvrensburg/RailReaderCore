using RailReader.Core.Models;
using RailReader.Core.Services;
using RailReader.Export;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>
/// Issue #234: a failed VLM call used to be dropped silently — the block fell back to its text
/// and nothing was logged or reported. Failures are now logged, counted for the host, and a fatal
/// one (bad key, unknown model) stops the rest of the export from sending requests.
/// </summary>
public class MarkdownExportVlmFailureTests
{
    private sealed class CapturingLogger : ILogger
    {
        public readonly List<string> Warnings = [];
        public readonly List<string> Errors = [];
        public void Debug(string message) { }
        public void Info(string message) { }
        public void Warn(string message) { lock (Warnings) Warnings.Add(message); }
        public void Error(string message, Exception? ex = null) { lock (Errors) Errors.Add(message); }
    }

    private sealed class StubVlm(Func<int, VlmService.VlmResult> reply) : IVlmService
    {
        private int _calls;
        public int Calls => _calls;

        public Task<VlmService.VlmResult> DescribeBlockAsync(byte[] pngBytes, VlmService.BlockAction action,
            VlmEndpointConfig endpoint, VlmService.PromptStyle style = VlmService.PromptStyle.Instruction,
            bool structuredOutput = false, CancellationToken ct = default)
            => Task.FromResult(reply(Interlocked.Increment(ref _calls)));

        public Task<string?> TestConnectionAsync(VlmEndpointConfig endpoint, CancellationToken ct = default)
            => Task.FromResult<string?>(null);
    }

    private static readonly VlmEndpointConfig Endpoint = new("http://x", "m", null);

    private static List<MarkdownExportService.VlmBlockRequest> Requests(int n) =>
        Enumerable.Range(0, n)
            .Select(i => new MarkdownExportService.VlmBlockRequest(
                i, BlockRole.Table, VlmService.BlockAction.Markdown, [1, 2, 3]))
            .ToList();

    private static async Task<Dictionary<int, PageMarkdownBuilder.VlmBlockResult>> Run(
        IVlmService vlm, int blocks, MarkdownExportService.VlmTally tally, ILogger logger, int concurrency = 1)
    {
        var results = new Dictionary<int, PageMarkdownBuilder.VlmBlockResult>();
        await MarkdownExportService.DescribeBlocksAsync(vlm, Requests(blocks), pageIdx: 2, Endpoint,
            new MarkdownExportOptions { VlmConcurrency = concurrency }, results, tally, logger, default);
        return results;
    }

    [Fact]
    public async Task A_non_fatal_failure_is_logged_and_counted_and_the_rest_still_run()
    {
        var vlm = new StubVlm(call => call == 2
            ? new VlmService.VlmResult(null, "API error (500): boom")
            : new VlmService.VlmResult("| a |", null));
        var tally = new MarkdownExportService.VlmTally();
        var logger = new CapturingLogger();

        var results = await Run(vlm, 3, tally, logger);

        Assert.Equal(3, vlm.Calls);
        Assert.Equal(3, tally.Attempted);
        Assert.Equal(1, tally.Failed);
        Assert.Equal(0, tally.Skipped);
        Assert.Null(tally.FatalError);
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("Page 3", warning);
        Assert.Contains("Table", warning);
        Assert.Contains("API error (500): boom", warning);
        Assert.Empty(logger.Errors);
        Assert.Equal(2, results.Values.Count(r => r.Text != null));
    }

    [Fact]
    public async Task A_fatal_failure_stops_further_requests_on_this_and_later_pages()
    {
        var vlm = new StubVlm(_ => new VlmService.VlmResult(null, "Invalid or missing API key") { Fatal = true });
        var tally = new MarkdownExportService.VlmTally();
        var logger = new CapturingLogger();

        await Run(vlm, 4, tally, logger);
        Assert.Equal(1, vlm.Calls);
        Assert.Equal(1, tally.Failed);
        Assert.Equal(3, tally.Skipped);
        Assert.Equal("Invalid or missing API key", tally.FatalError);
        Assert.Single(logger.Errors);

        // A later page sends nothing.
        await Run(vlm, 2, tally, logger);
        Assert.Equal(1, vlm.Calls);
        Assert.Equal(5, tally.Skipped);

        var progress = tally.Stamp(new ExportProgress(2, 2, "Complete"));
        Assert.Equal(1, progress.VlmBlocksAttempted);
        Assert.Equal(1, progress.VlmBlocksFailed);
        Assert.Equal(5, progress.VlmBlocksSkipped);
        Assert.Equal("Invalid or missing API key", progress.VlmFatalError);
        Assert.True(progress.HasVlmFailures);
    }

    [Fact]
    public async Task Concurrent_fatal_failures_report_the_stop_once()
    {
        var vlm = new StubVlm(_ => new VlmService.VlmResult(null, "Invalid API key") { Fatal = true });
        var tally = new MarkdownExportService.VlmTally();
        var logger = new CapturingLogger();

        await Run(vlm, 10, tally, logger, concurrency: 4);

        Assert.Single(logger.Errors);
        Assert.Equal(10, tally.Failed + tally.Skipped);
        Assert.Equal(vlm.Calls, tally.Attempted);
        Assert.True(vlm.Calls <= 4);
    }

    [Fact]
    public async Task Three_unreachable_failures_in_a_row_stop_further_requests()
    {
        var vlm = new StubVlm(_ => new VlmService.VlmResult(null, "Cannot reach VLM endpoint: refused") { Unreachable = true });
        var tally = new MarkdownExportService.VlmTally();
        var logger = new CapturingLogger();

        await Run(vlm, 10, tally, logger);

        Assert.Equal(MarkdownExportService.VlmTally.MaxConsecutiveUnreachable, vlm.Calls);
        Assert.Equal(3, tally.Failed);
        Assert.Equal(7, tally.Skipped);
        Assert.Contains("Cannot reach VLM endpoint", tally.FatalError);
        Assert.Contains("3 failures in a row", tally.FatalError);
        Assert.Single(logger.Errors);
    }

    [Fact]
    public async Task A_reply_between_unreachable_failures_resets_the_run()
    {
        // Unreachable, unreachable, success, repeated: never three in a row.
        var vlm = new StubVlm(call => call % 3 == 0
            ? new VlmService.VlmResult("ok", null)
            : new VlmService.VlmResult(null, "Cannot reach VLM endpoint: blip") { Unreachable = true });
        var tally = new MarkdownExportService.VlmTally();
        var logger = new CapturingLogger();

        await Run(vlm, 9, tally, logger);

        Assert.Equal(9, vlm.Calls);
        Assert.Null(tally.FatalError);
        Assert.Equal(6, tally.Failed);
        Assert.Empty(logger.Errors);
    }

    [Fact]
    public async Task A_parse_failure_keeps_the_raw_reply_and_is_not_counted_as_failed()
    {
        var vlm = new StubVlm(_ => new VlmService.VlmResult("raw", "Structured parse failed: x"));
        var tally = new MarkdownExportService.VlmTally();
        var logger = new CapturingLogger();

        var results = await Run(vlm, 1, tally, logger);

        Assert.Equal(0, tally.Failed);
        Assert.False(tally.HasFailures);
        Assert.Single(logger.Warnings);
        Assert.Equal("raw", results[0].Text);
    }

    [Fact]
    public void A_clean_progress_report_has_no_failures()
    {
        var progress = new MarkdownExportService.VlmTally().Stamp(new ExportProgress(1, 1, "Complete"));
        Assert.False(progress.HasVlmFailures);
        Assert.Null(progress.VlmFatalError);
    }
}
