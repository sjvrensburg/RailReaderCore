using System.Text;
using System.Text.RegularExpressions;
using RailReader.Core.Models;
using RailReader.Core.Services;
using Xunit;

namespace RailReader.Core.Tests;

/// <summary>Another producer's annotations that the model holds incompletely or not at all must survive
/// a save (#254).</summary>
public class PdfAnnotationForeignLossTests
{
    private const string Dot = "<< /Type /Annot /Subtype /Ink /NM (dot) /Rect [100 100 102 102] /InkList [[101 101]] /C [1 0 0] >>";

    /// <summary>A one-page PDF whose annotations are objects 4, 5, ….</summary>
    private static byte[] Pdf(params string[] annots)
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Annots [{string.Join(" ", annots.Select((_, i) => $"{i + 4} 0 R"))}] >>",
            .. annots,
        ];
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        foreach (var (body, i) in objects.Select((o, i) => (o, i)))
        {
            offsets.Add(sb.Length);
            sb.Append($"{i + 1} 0 obj\n{body}\nendobj\n");
        }
        int xref = sb.Length;
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int o in offsets) sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static string Save(byte[] pdf, Action<List<Annotation>> edit)
    {
        var file = new PdfAnnotationReader().Read(pdf);
        if (!file.Pages.TryGetValue(0, out var page)) file.Pages[0] = page = [];
        edit(page);
        return Encoding.Latin1.GetString(new PdfAnnotationWriter().WriteReconciled(pdf, file));
    }

    /// <summary>The numbers of each stroke in the file's only /InkList.</summary>
    private static float[][] Strokes(string pdf)
    {
        var list = Regex.Match(pdf, @"/InkList\s*\[((?:\s*\[[^\]]*\])*)\s*\]");
        Assert.True(list.Success, "no /InkList");
        return Regex.Matches(list.Groups[1].Value, @"\[([^\]]*)\]")
            .Select(m => m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray())
            .ToArray();
    }

    [Fact]
    public void DotSurvivesASaveOfItsPage()
    {
        var saved = Save(Pdf(Dot), page =>
        {
            Assert.Equal([new PointF(101, 199)], Assert.IsType<FreehandAnnotation>(Assert.Single(page)).Points);
            page.Add(new TextNoteAnnotation { X = 20, Y = 20, Text = "new" });
        });
        Assert.Contains("(dot)", saved);
        Assert.Equal([101, 101], Assert.Single(Strokes(saved)));
        Assert.Equal(2, AnnotationTestHelpers.ReadBack(Encoding.Latin1.GetBytes(saved)).Count);
    }

    [Fact]
    public void InkWithoutPointsIsNotReadButSurvivesASave()
    {
        var saved = Save(Pdf("<< /Type /Annot /Subtype /Ink /NM (empty) /Rect [100 100 102 102] /InkList [] >>"), page =>
        {
            Assert.Empty(page);
            page.Add(new TextNoteAnnotation { X = 20, Y = 20, Text = "new" });
        });
        Assert.Contains("(empty)", saved);
    }

    private const string TwoStrokes = "<< /Type /Annot /Subtype /Ink /NM (ink) /Rect [10 10 200 200] /InkList [[20 20 60 60] [100 100 150 150]] /C [1 0 0] >>";

    [Fact]
    public void InkDeletedSavedAndRestoredKeepsItsStrokes()
    {
        var pdf = Pdf(TwoStrokes);
        var file = new PdfAnnotationReader().Read(pdf);
        var ink = Assert.Single(file.Pages[0]);
        file.Pages[0].Clear();
        var without = new PdfAnnotationWriter().WriteReconciled(pdf, file);
        Assert.Empty(AnnotationTestHelpers.ReadBack(without));

        file.Pages[0].Add(ink); // undo
        var restored = Encoding.Latin1.GetString(new PdfAnnotationWriter().WriteReconciled(without, file));
        Assert.Equal([[20, 20, 60, 60], [100, 100, 150, 150]], Strokes(restored));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InkFromAHostWithoutStrokeLengthsDoesNotJoinThePdfs(bool recolour)
    {
        var saved = Save(Pdf(TwoStrokes), page =>
        {
            var ink = Assert.IsType<FreehandAnnotation>(Assert.Single(page));
            ink.StrokeLengths = null; // as an older sidecar would have it
            if (recolour) ink.Color = "#0000FF";
        });
        Assert.Equal([[20, 20, 60, 60], [100, 100, 150, 150]], Strokes(saved));
    }

    [Fact]
    public void ChangingOnlyWhereStrokesEndIsWritten()
    {
        var saved = Save(Pdf(TwoStrokes), page => ((FreehandAnnotation)page[0]).StrokeLengths = [4]);
        Assert.Equal([[20, 20, 60, 60, 100, 100, 150, 150]], Strokes(saved));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // editing the reply too
    public void ReplyToADotKeepsItsLink(bool editReply)
    {
        var saved = Save(Pdf(Dot, "<< /Type /Annot /Subtype /Highlight /NM (reply) /Rect [10 10 30 30] /QuadPoints [10 30 30 30 10 10 30 10] /IRT 4 0 R >>"), page =>
        {
            var reply = page.Single(a => a.NativeId == "reply");
            Assert.Equal("dot", reply.InReplyTo);
            if (editReply) reply.Author = "edited";
            page.Add(new TextNoteAnnotation { X = 20, Y = 20, Text = "new" });
        });
        var back = AnnotationTestHelpers.ReadBack(Encoding.Latin1.GetBytes(saved));
        Assert.Equal("dot", back.Single(a => a.NativeId == "reply").InReplyTo);
    }

    [Theory]
    [InlineData("author")]
    [InlineData("colour")]
    [InlineData("move")]
    public void EditingInkKeepsItsStrokesApart(string what)
    {
        var pdf = Pdf("<< /Type /Annot /Subtype /Ink /NM (ink) /Rect [10 10 200 200] /InkList [[20 20 60 60] [80 80] [100 100 150 150 160 170]] /C [1 0 0] >>");
        float dx = what == "move" ? 10 : 0;
        var saved = Save(pdf, page =>
        {
            var ink = Assert.IsType<FreehandAnnotation>(Assert.Single(page));
            if (what == "author") ink.Author = "edited";
            if (what == "colour") ink.Color = "#0000FF";
            if (what == "move") ink.Points = [.. ink.Points.Select(p => new PointF(p.X + dx, p.Y))];
        });
        float[][] expected = [[20 + dx, 20, 60 + dx, 60], [80 + dx, 80], [100 + dx, 100, 150 + dx, 150, 160 + dx, 170]];
        Assert.Equal(expected, Strokes(saved));
    }

    [Fact]
    public void DeletingInkOfSeveralStrokesStillDeletesIt()
        => Assert.DoesNotContain("/InkList", Save(
            Pdf("<< /Type /Annot /Subtype /Ink /NM (ink) /Rect [10 10 200 200] /InkList [[20 20 60 60] [100 100 150 150]] >>"),
            page => page.Clear()));

    [Theory]
    [InlineData("Highlight")]
    [InlineData("Underline")]
    [InlineData("StrikeOut")]
    [InlineData("Squiggly")]
    public void EditingMarkupWithoutQuadPointsKeepsIt(string subtype)
    {
        var saved = Save(Pdf($"<< /Type /Annot /Subtype /{subtype} /NM (m) /Rect [10 10 200 30] /C [1 0 0] >>"), page =>
        {
            var m = Assert.Single(page);
            m.Author = "edited";
            m.Contents = "a comment";
            m.Color = "#0000FF";
        });
        var back = Assert.Single(AnnotationTestHelpers.ReadBack(Encoding.Latin1.GetBytes(saved)));
        Assert.Equal(("m", "edited", "a comment", "#0000FF"), (back.NativeId, back.Author, back.Contents, back.Color.ToUpperInvariant()));
        Assert.Matches(@"/Rect\s*\[\s*10 10 200 30\s*\]", saved);
    }
}
