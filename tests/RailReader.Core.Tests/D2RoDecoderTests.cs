using System.Text.Json;
using RailReader.Core.Analysis;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>
/// <see cref="D2RoDecoder"/> must reproduce PP-DocLayoutV4's upstream reading-order
/// decode exactly. The expected ranks in <c>fixtures/d2ro/d2ro_cases.json</c> were
/// produced by transformers' own <c>PPDocLayoutV4ImageProcessor._decode_reading_order</c>
/// (regenerate with <c>tools/v4-probe/gen_order_fixtures.py</c>): hand-built graphs for
/// each branch of the decoder, random graphs dense with cycles, and the kept-query
/// submatrices of real pages.
/// </summary>
public class D2RoDecoderTests
{
    private sealed record Case(string Name, int N, float[] Relative, float[] Successor, int[] Ranks);

    private static readonly Lazy<Dictionary<string, Case>> Cases = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "d2ro", "d2ro_cases.json");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var cases = new Dictionary<string, Case>();
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var name = c.GetProperty("name").GetString()!;
            cases[name] = new Case(name, c.GetProperty("n").GetInt32(),
                Floats(c.GetProperty("relative").GetString()!),
                Floats(c.GetProperty("successor").GetString()!),
                c.GetProperty("ranks").EnumerateArray().Select(r => r.GetInt32()).ToArray());
        }
        return cases;
    });

    private static float[] Floats(string base64)
    {
        var bytes = Convert.FromBase64String(base64);
        var floats = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, floats, 0, bytes.Length);
        return floats;
    }

    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Cases.Value.Keys) data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Decode_MatchesUpstream(string name)
    {
        var c = Cases.Value[name];
        var ranks = D2RoDecoder.Decode(c.Relative, c.Successor, c.N);
        Assert.Equal(c.Ranks, ranks);
    }

    [Fact]
    public void Fixtures_CoverRealPagesAndCycles()
    {
        // Guard against a regenerated fixture file silently losing coverage.
        var names = Cases.Value.Keys.ToList();
        Assert.True(names.Count(n => n.StartsWith("page:")) >= 5);
        Assert.Contains("overlapping_cycles", names);
        Assert.Contains("fork_borda_tie", names);
        Assert.True(names.Count(n => n.StartsWith("random_")) >= 10);
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Decode_ReturnsAPermutation(string name)
    {
        var c = Cases.Value[name];
        var ranks = D2RoDecoder.Decode(c.Relative, c.Successor, c.N);
        Assert.Equal(Enumerable.Range(0, c.N), ranks.OrderBy(r => r));
    }

    [Fact]
    public void Decode_RejectsMatricesSmallerThanN()
    {
        Assert.Throws<ArgumentException>(() => D2RoDecoder.Decode(new float[4], new float[9], 3));
    }
}
