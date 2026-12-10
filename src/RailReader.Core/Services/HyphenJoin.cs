using System.Text;

namespace RailReader.Core.Services;

/// <summary>
/// Resolves the in-band line-break hyphen marker (U+0002) a text layer reports where a
/// producer split a word across a line with a hyphen. The marker does not say whether the
/// hyphen belonged to the word: "inter-" / "pretable" is a broken word, "English-" /
/// "to-German" is a compound. LaTeX writes both as an ordinary '-' glyph, so this decides
/// from the text (issue #244). One rule, so hosts that rejoin text (Markdown export, quote
/// matching) agree.
/// </summary>
public static class HyphenJoin
{
    /// <summary>The marker <see cref="IPdfTextService"/> emits for a line-break hyphen.</summary>
    public const char Marker = '\u0002';

    /// <summary>
    /// Replaces every marker in <paramref name="text"/> with either nothing (a broken word)
    /// or a hyphen (a compound). Returns the instance unchanged when it holds no marker.
    /// </summary>
    /// <remarks>
    /// A marker keeps its hyphen when the continuation, up to the next whitespace, carries a
    /// hyphen of its own between word characters ("to-German", "state-of-the-art"): a
    /// typesetter's break almost never lands inside a word that is hyphenated further along.
    /// </remarks>
    public static string Resolve(string text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf(Marker) < 0)
            return text;

        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c != Marker) { sb.Append(c); continue; }
            if (IsCompound(text, i)) sb.Append('-');
        }
        return sb.ToString();
    }

    private static bool IsCompound(string text, int marker)
    {
        // Needs a word character before the break, or it is stray punctuation.
        if (marker == 0 || !char.IsLetterOrDigit(text[marker - 1])) return false;

        int start = marker + 1;
        int end = start;
        while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] != Marker) end++;

        for (int k = start + 1; k < end - 1; k++)
            if (text[k] == '-' && char.IsLetterOrDigit(text[k - 1]) && char.IsLetterOrDigit(text[k + 1]))
                return true;
        return false;
    }
}
