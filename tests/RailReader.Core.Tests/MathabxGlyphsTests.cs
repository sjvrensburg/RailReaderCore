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
    public void A_font_with_any_glyph_that_is_not_a_placeholder_is_left_alone()
    {
        // Font R's real ToUnicode writes ∣ (U+2223) where the table chose |, so the exact checks
        // miss it; its "+" must not be read as the T1 slot 0x2B. Font S is repaired.
        object r = "R", sFont = "S";
        var text = "+\u2223=\u201Cp".ToCharArray();
        var repair = new MathabxTextRepair();
        repair.Add(Family.A, r, 0, 1);
        repair.Add(Family.A, r, 1, 1);
        repair.Add(Family.A, r, 2, 1);
        repair.Add(Family.A, sFont, 3, 1);
        repair.Add(Family.A, sFont, 4, 1);
        repair.Apply(text);
        Assert.Equal("+\u2223==(", new string(text));
    }

    [Fact]
    public void MapsToSymbols_is_false_for_name_derived_mappings()
    {
        // No ToUnicode: each slot's T1 glyph name (0x1B is the ff ligature); a subset's missing
        // codes fall back to a standard encoding (0x80 reads as the euro sign) and prove nothing.
        string? NoToUnicode(int code) => code switch
        {
            0x00 => "`", 0x10 => "\u201C", 0x1B => "\uFB00", 0x70 => "p", 0x80 => "\u20AC", _ => null,
        };
        Assert.False(MathabxGlyphs.MapsToSymbols(Family.A, NoToUnicode));
        // pdfTeX's name-derived ToUnicode spells the ligature out.
        Assert.False(MathabxGlyphs.MapsToSymbols(Family.A, c => c == 0x1B ? "ff" : NoToUnicode(c)));
        // matha 0x7C draws | and is named bar: its own placeholder, so it proves nothing either.
        Assert.False(MathabxGlyphs.MapsToSymbols(Family.A, c => c == 0x7C ? "|" : null));
    }

    [Fact]
    public void MapsToSymbols_is_true_once_any_slot_maps_to_what_it_draws()
    {
        // A real ToUnicode: 0x10 is "=", which is the placeholder of 0x3D, not of 0x10.
        Assert.True(MathabxGlyphs.MapsToSymbols(Family.A, c => c == 0x10 ? "=" : null));
        Assert.False(MathabxGlyphs.MapsToSymbols(Family.None, _ => "="));
    }

    [Fact]
    public void SlotsDrawing_names_the_slots_to_probe_for_a_symbol()
    {
        // matha draws "=" at 0x10, whose placeholder is U+201C.
        Assert.Contains(((byte)0x10, '\u201C'), MathabxGlyphs.SlotsDrawing(Family.A, "="));
        // slot 0 ("+") is left out: PDFium's reverse lookup returns 0 for "not found"
        Assert.Empty(MathabxGlyphs.SlotsDrawing(Family.A, "+"));
        // a symbol no slot draws, and anything longer than one character
        Assert.Empty(MathabxGlyphs.SlotsDrawing(Family.A, "a"));
        Assert.Empty(MathabxGlyphs.SlotsDrawing(Family.A, "=="));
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

    internal static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "mathabx", name);

    internal static string Squeeze(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"\s+", "");

    [Fact]
    public void A_font_with_a_real_ToUnicode_is_left_alone()
    {
        // #231: page 1 draws only + = ( ), all of which are also T1 placeholders, so no glyph on
        // the page gives the real ToUnicode away; the glyph-path probe has to.
        var bytes = File.ReadAllBytes(Fixture("mathabx-tounicode.pdf"));
        var svc = new PdfTextService();
        Assert.Equal("a+b=c(x)", Squeeze(svc.ExtractPageText(bytes, 0).Text));
        Assert.Equal("x∈y", Squeeze(svc.ExtractPageText(bytes, 1).Text));
    }

    [Fact]
    public void A_name_derived_ToUnicode_is_still_repaired()
    {
        var bytes = File.ReadAllBytes(Fixture("mathabx-gentounicode.pdf"));
        var svc = new PdfTextService();
        Assert.Equal("a+b=c(x)", Squeeze(svc.ExtractPageText(bytes, 0).Text));
        Assert.Equal("x∈y", Squeeze(svc.ExtractPageText(bytes, 1).Text));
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

    [Theory]
    [InlineData("mathabx-tounicode.pdf")]     // real ToUnicode: left alone
    [InlineData("mathabx-gentounicode.pdf")]  // name-derived ToUnicode: repaired
    public void Both_kinds_of_ToUnicode_extract_as_the_symbols_drawn(string fixture)
    {
        var bytes = File.ReadAllBytes(PdfiumMathabxTests.Fixture(fixture));
        var svc = new RailReader.Core.PdfPig.PdfTextService();
        Assert.Equal("a+b=c(x)", PdfiumMathabxTests.Squeeze(svc.ExtractPageText(bytes, 0).Text));
        Assert.Equal("x∈y", PdfiumMathabxTests.Squeeze(svc.ExtractPageText(bytes, 1).Text));
    }
}
