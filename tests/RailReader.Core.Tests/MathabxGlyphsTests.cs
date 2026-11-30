using RailReader.Core.Services;
using Xunit;
using Family = RailReader.Core.Services.MathabxGlyphs.Family;

namespace RailReader.Core.Tests;

/// <summary>
/// Issue #230: maths in the mathabx fonts extracts as T1 placeholder characters. These cover the
/// repair itself; <see cref="PdfiumMathabxTests"/> and <see cref="PdfPigMathabxTests"/> cover each
/// backend against <c>tests/fixtures/mathabx/mathabx-codes.pdf</c> (every glyph of the three fonts,
/// embedded without a ToUnicode map, as arXiv's pipeline does).
/// </summary>
public class MathabxGlyphsTests
{
    private const string F = "\u200B";   // MathabxGlyphs.Filler

    // Theory data is public; the family enum is internal, so cases name it by letter.
    private static Family Fam(char c) => c switch
    {
        'a' => Family.A, 'b' => Family.B, 'x' => Family.X, _ => Family.None,
    };

    [Theory]
    [InlineData("TeX-matha10", 'a')]
    [InlineData("XPDYJN+TeX-matha10", 'a')]   // PdfPig keeps the subset tag; PDFium strips it
    [InlineData("TeX-mathb7", 'b')]
    [InlineData("EUFOAU+TeX-mathx10", 'x')]
    [InlineData("TeX-mathx5", 'x')]
    [InlineData("TeX-matha", '-')]           // no design size: not one of mathabx's fonts
    [InlineData("TeX-mathastrotest10", '-')]
    [InlineData("TeX-mathc10", '-')]
    [InlineData("xpdyjn+TeX-matha10", '-')]  // a subset tag is six capitals
    [InlineData("CMSY10", '-')]
    [InlineData("", '-')]
    [InlineData(null, '-')]
    public void FamilyOf_recognises_mathabx_base_font_names(string? name, char expected)
        => Assert.Equal(Fam(expected), MathabxGlyphs.FamilyOf(name));

    [Theory]
    // The examples in the issue (arXiv 1905.06528 p. 5 and 1907.08360).
    [InlineData('a', "“", "=")]
    [InlineData('a', "´", "−")]
    [InlineData('a', "`", "+")]
    [InlineData('a', "ˆ", "×")]
    [InlineData('a', "¨", "·")]
    [InlineData('a', "ă", "<")]
    [InlineData('a', "ą", ">")]
    [InlineData('a', "ě", "≥")]
    [InlineData('a', "P", "∈")]
    [InlineData('a', "@", "∀")]
    [InlineData('a', "p", "(")]
    [InlineData('a', "u", "}")]
    [InlineData('a', "}", "‖")]
    [InlineData('x', "ř", "∑")]     // text-style sum
    [InlineData('x', "ÿ", "∑")]     // display-style sum, by the TFM's size chain
    // One position, three meanings: the font decides.
    [InlineData('x', "`", "(")]
    [InlineData('a', "ř", "≰")]
    public void TryRepair_maps_a_placeholder_to_the_symbol_its_font_draws(char family, string placeholder, string expected)
    {
        var glyph = placeholder.ToCharArray();
        Assert.True(MathabxGlyphs.TryRepair(Fam(family), glyph));
        Assert.Equal(expected, new string(glyph));
    }

    [Theory]
    // matha 0x1B-0x1F are T1's ff..ffl: PDFium spells them out, PdfPig gives the ligature.
    [InlineData("ff", "≉" + F)]
    [InlineData("ﬀ", "≉")]
    [InlineData("ffi", "≭" + F + F)]
    [InlineData("ﬄ", "∤")]
    public void TryRepair_keeps_one_char_per_reported_char_for_a_spelled_out_glyph(string placeholder, string expected)
    {
        var glyph = placeholder.ToCharArray();
        Assert.True(MathabxGlyphs.TryRepair(Family.A, glyph));
        Assert.Equal(expected, new string(glyph));
    }

    [Fact]
    public void A_negation_Unicode_spells_with_two_characters_is_unrepresentable_in_one()
    {
        // matha 0x27 is \ndashv; Unicode has only U+22A3 U+0338. The glyph extracted as one
        // character (U+2019), so dropping the overlay would claim the opposite relation.
        var glyph = "’".ToCharArray();
        Assert.True(MathabxGlyphs.TryRepair(Family.A, glyph));
        Assert.Equal("�", new string(glyph));
    }

    [Fact]
    public void An_ambiguous_placeholder_resolves_only_when_the_font_has_one_candidate()
    {
        // U+00DF is slot 0xDF (SS, without ToUnicode) and 0xFF (germandbls).
        var a = "ß".ToCharArray();
        Assert.True(MathabxGlyphs.TryRepair(Family.A, a));   // matha has no 0xFF
        Assert.Equal("|", new string(a));                      // \mapsfromchar

        var b = "ß".ToCharArray();
        Assert.True(MathabxGlyphs.TryRepair(Family.B, b));   // mathb has both
        Assert.Equal("�", new string(b));
    }

    [Theory]
    [InlineData('a', "≤")]     // a real symbol: the font carries a real ToUnicode
    [InlineData('a', "fx")]
    [InlineData('-', "“")]
    public void TryRepair_leaves_anything_but_a_placeholder_of_that_font_alone(char family, string text)
    {
        var glyph = text.ToCharArray();
        Assert.False(MathabxGlyphs.TryRepair(Fam(family), glyph));
        Assert.Equal(text, new string(glyph));
    }

    [Fact]
    public void A_font_with_any_unrecognised_glyph_is_left_alone_entirely()
    {
        // Font R maps "=" correctly through its own ToUnicode; its "+" must not be read as the
        // T1 slot 0x2B. Font S is placeholder text throughout and is repaired.
        var text = "+≤=“p".ToCharArray();
        var repair = new MathabxTextRepair();
        repair.Add(Family.A, "TeX-matha10", 0, 1);
        repair.Add(Family.A, "TeX-matha10", 1, 1);
        repair.Add(Family.A, "TeX-matha10", 2, 1);
        repair.Add(Family.A, "TeX-matha7", 3, 1);
        repair.Add(Family.A, "TeX-matha7", 4, 1);
        repair.Apply(text);
        Assert.Equal("+≤==(", new string(text));
    }
}

/// <summary>PDFium backend against the mathabx fixture (#230).</summary>
public class PdfiumMathabxTests
{
    internal static string FixturePath =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "mathabx", "mathabx-codes.pdf");

    [Fact]
    public void Matha_extracts_as_its_symbols()
    {
        var page = new PdfTextService().ExtractPageText(File.ReadAllBytes(FixturePath), 0);
        Assert.Equal(page.Text.Length, page.CharBoxes.Count);
        var lines = page.Text.Split("\r\n");
        // slots 0x00-0x0F and 0x10-0x1F; 0x1B-0x1F are T1's ligature slots
        Assert.Equal("+ − × ÷ · ∘ ∗ ∗ ± ∓ ⋉ ⋊ ⋄ ∙ ⋆ ✶", lines[0]);
        Assert.Equal("= ≡ ∼ ≈ ≃ ≅ ≍ ∣ ≠ ≢ ≁ ≉\u200B ≄\u200B ≇\u200B ≭\u200B\u200B ∤\u200B\u200B", lines[1]);
        Assert.Equal("< > ≮ ≯ ≤ ≥ ≰ ≱ ≤ ≥ ≰ ≱ ⪇ ⪈ ≦ ≧", lines[10]);
    }

    [Fact]
    public void Mathx_size_variants_extract_as_their_base_symbol()
    {
        var page = new PdfTextService().ExtractPageText(File.ReadAllBytes(PdfiumMathabxTests.FixturePath), 2);
        var lines = page.Text.Split("\r\n");
        // ( in five sizes, then the extensible's other pieces as filler; \vert's large form.
        Assert.StartsWith("(((((\u200B\u200B|", lines[0]);
        // 0xB0-0xBF: text and display forms of the large operators.
        Assert.Equal("∑∏∐∫∬∭∮∯∑∏∐∫∬∭∮∯", lines[11]);
    }
}

/// <summary>PdfPig backend against the mathabx fixture (#230). Kept PDFium-free.</summary>
public class PdfPigMathabxTests
{
    [Fact]
    public void Matha_extracts_as_its_symbols()
    {
        var page = new RailReader.Core.PdfPig.PdfTextService()
            .ExtractPageText(File.ReadAllBytes(PdfiumMathabxTests.FixturePath), 0);
        Assert.Equal(page.Text.Length, page.CharBoxes.Count);
        // PdfPig reports the ligature slots as one character each, so no filler here.
        Assert.Contains("= ≡ ∼ ≈ ≃ ≅ ≍ ∣ ≠ ≢ ≁ ≉ ≄ ≇ ≭ ∤", page.Text);
        Assert.DoesNotContain("“", page.Text);
    }
}
