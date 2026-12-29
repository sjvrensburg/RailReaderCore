using System.Text;
using RailReader.Core.Models;
using RailReader.Core.Services;

namespace RailReader.Export;

/// <summary>
/// Assembles Markdown output for a single page from classified layout blocks,
/// resolved heading levels, extracted text, VLM results, and annotations.
/// </summary>
public static class PageMarkdownBuilder
{
    public record VlmBlockResult(int BlockIndex, string? Text, string? Error);

    /// <summary>
    /// Reader-visible annotations for a page, in document order. Holds every surfaced
    /// type (text markups, sticky notes, typewriter/FreeText, carets, and commented
    /// drawings) rather than a fixed pair of lists, so adding a type needs no shape change.
    /// </summary>
    public record PageAnnotations(IReadOnlyList<Annotation> Annotations)
    {
        /// <summary>
        /// Host-supplied colour-category names (see
        /// <see cref="MarkdownExportOptions.ColourCategories"/>); keys need not be
        /// normalised. Null or empty renders exactly as without it.
        /// </summary>
        public IReadOnlyDictionary<string, string>? ColourCategories { get; init; }
    }

    /// <summary>
    /// Builds Markdown for a single page from layout blocks.
    /// </summary>
    public static string Build(
        IReadOnlyList<LayoutBlock> blocks,
        IReadOnlyDictionary<int, int> headingLevels,
        IReadOnlyDictionary<int, string> blockTexts,
        IReadOnlyDictionary<int, VlmBlockResult>? vlmResults,
        IReadOnlyDictionary<int, string>? figurePaths)
    {
        var sb = new StringBuilder();

        for (int i = 0; i < blocks.Count; i++)
        {
            var role = blocks[i].Role;
            var vlm = vlmResults?.GetValueOrDefault(i);
            blockTexts.TryGetValue(i, out var rawText);
            var text = MarkdownText.CleanOrNull(rawText);

            var blockMd = RenderBlock(role, i, text, headingLevels, vlm, figurePaths);
            if (blockMd != null)
            {
                if (sb.Length > 0)
                    sb.AppendLine();
                sb.Append(blockMd);
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Builds plain-text Markdown for a page with no layout analysis.
    /// Uses outline entries at page boundaries for heading markers.
    /// </summary>
    public static string BuildPlainText(
        PageText pageText,
        IReadOnlyList<HeadingLevelResolver.FlatOutlineEntry> flatOutline,
        int pageIndex,
        PageAnnotations? annotations)
    {
        var pageHeadings = flatOutline.Where(e => e.Page == pageIndex).ToList();
        return BuildPlainTextForPage(pageText, pageHeadings, annotations);
    }

    /// <summary>
    /// Builds plain-text Markdown using outline entries already filtered to this page.
    /// Avoids the per-page outline re-scan that <see cref="BuildPlainText"/> performs.
    /// </summary>
    public static string BuildPlainTextForPage(
        PageText pageText,
        IReadOnlyList<HeadingLevelResolver.FlatOutlineEntry> pageHeadings,
        PageAnnotations? annotations)
    {
        var sb = new StringBuilder();

        foreach (var heading in pageHeadings)
        {
            var prefix = new string('#', Math.Clamp(heading.Depth, 1, 6));
            sb.AppendLine($"{prefix} {MarkdownText.Clean(heading.Title)}");
            sb.AppendLine();
        }

        var trimmed = MarkdownText.Clean(pageText.Text).Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            sb.AppendLine(trimmed);
            sb.AppendLine();
        }

        if (annotations != null)
            AppendAnnotations(sb, annotations, pageText);

        return sb.ToString();
    }

    /// <summary>
    /// Appends annotation blockquotes in document order. Text markups
    /// (highlight/underline/strikeout/squiggly) render the text they cover (when
    /// pageText is available) plus the reviewer's attached comment; sticky notes and
    /// FreeText render their body; carets and commented drawings render their comment.
    /// </summary>
    internal static void AppendAnnotations(StringBuilder sb, PageAnnotations annotations, PageText? pageText = null)
    {
        if (annotations.Annotations.Count == 0)
            return;

        // Render into a buffer first so the leading separator line is emitted only when at
        // least one annotation actually produced output — markups always do; comment-only
        // types render nothing when they carry no comment. This dispatch is the single
        // source of truth for which annotation types appear in the export.
        var categories = NormaliseCategories(annotations.ColourCategories);
        var body = new StringBuilder();
        foreach (var ann in annotations.Annotations)
        {
            var category = ann is ImageAnnotation ? null : CategoryOf(categories, ann.Color); // a picture has no colour of its own
            if (ann is TextMarkupAnnotation markup)
                AppendMarkup(body, markup, pageText, category);
            else
                AppendComment(body, CommentLabel(ann), ann.EffectiveContents, category);
        }

        if (body.Length == 0)
            return;

        sb.AppendLine();
        sb.Append(body);
    }

    /// <summary>
    /// Re-keys the host's names by <see cref="ColourKey.Normalise"/>, dropping unparseable
    /// keys and blank (or invisible-only) names. Where two keys normalise alike, the first non-blank name in the
    /// map's enumeration order wins. Null when nothing usable remains.
    /// </summary>
    private static Dictionary<string, string>? NormaliseCategories(IReadOnlyDictionary<string, string>? raw)
    {
        if (raw is null || raw.Count == 0) return null;
        Dictionary<string, string>? result = null;
        foreach (var (key, name) in raw)
        {
            // Clean before the blank test: a name of only invisible controls (U+0002, a soft
            // hyphen) is not whitespace but renders as nothing, leaving "**:**" / "Note ()".
            var k = ColourKey.Normalise(key);
            var clean = MarkdownText.Clean(name);
            if (k is null || string.IsNullOrWhiteSpace(clean)) continue;
            result ??= new Dictionary<string, string>(StringComparer.Ordinal);
            result.TryAdd(k, clean.Trim());
        }
        return result;
    }

    private static string? CategoryOf(Dictionary<string, string>? categories, string? colour) =>
        categories is not null && ColourKey.Normalise(colour) is { } key
            && categories.TryGetValue(key, out var name) ? name : null;

    private static string CommentLabel(Annotation ann) => ann switch
    {
        TextNoteAnnotation => "Note",
        FreeTextAnnotation => "Comment",
        CaretAnnotation => "Inserted text",
        RectAnnotation => "Box",
        FreehandAnnotation => "Drawing",
        ImageAnnotation => "Image",
        _ => "Annotation",
    };

    /// <summary>
    /// Renders a text-markup annotation: the covered text (or a colour marker when the
    /// text can't be recovered) followed by the reviewer's comment if one is attached.
    /// </summary>
    private static void AppendMarkup(StringBuilder sb, TextMarkupAnnotation markup, PageText? pageText, string? category)
    {
        var label = MarkupLabel(markup);
        var covered = ExtractMarkupText(markup, pageText);
        // A well-formed hex colour is written as stored (the usual case, byte-identical to
        // before). Anything else came from a hand-edited or crafted sidecar and is made safe
        // for where it lands, so e.g. "-->" can't close the HTML comment.
        var validColour = ColourKey.Normalise(markup.Color) is not null;
        var colourInComment = validColour ? markup.Color : MarkdownText.HtmlCommentSafe(markup.Color);
        var colourInline = validColour ? markup.Color : MarkdownText.EscapeInline(markup.Color);

        if (covered != null)
        {
            if (category is null)
            {
                sb.AppendLine($"> {covered}");
                sb.AppendLine($"<!-- {label}: {colourInComment} -->");
            }
            else
            {
                sb.AppendLine($"> **{MarkdownText.EscapeInline(category)}:** {covered}");
                sb.AppendLine($"<!-- {label}: {colourInComment} ({MarkdownText.HtmlCommentSafe(category)}) -->");
            }
        }
        else if (category is null)
        {
            sb.AppendLine($"> [{label}: {colourInline}]");
        }
        else
        {
            sb.AppendLine($"> [{label}: {MarkdownText.EscapeInline(category)} ({colourInline})]");
        }

        // The reviewer's note attached to the markup (PDF /Contents) — for moderation
        // this comment is the substance, distinct from the text being marked.
        var comment = MarkdownText.QuoteContinuation(markup.EffectiveContents);
        if (comment.Length > 0)
            sb.AppendLine($"> — {comment}");

        sb.AppendLine();
    }

    private static string MarkupLabel(TextMarkupAnnotation markup) => markup switch
    {
        UnderlineAnnotation => "underline",
        StrikeOutAnnotation => "strikeout",
        SquigglyAnnotation => "squiggly",
        _ => "highlight",
    };

    private static string? ExtractMarkupText(TextMarkupAnnotation markup, PageText? pageText)
    {
        if (pageText == null || markup.Rects.Count == 0)
            return null;

        var texts = new List<string>();
        foreach (var rect in markup.Rects)
        {
            var t = pageText.ExtractTextInRect(rect.X, rect.Y, rect.X + rect.W, rect.Y + rect.H);
            if (t != null) texts.Add(t);
        }
        if (texts.Count == 0) return null;
        var quoted = MarkdownText.QuoteContinuation(string.Join(" ", texts));
        return quoted.Length > 0 ? quoted : null;
    }

    private static void AppendComment(StringBuilder sb, string label, string contents, string? category)
    {
        var body = MarkdownText.QuoteContinuation(contents);
        if (body.Length == 0)
            return;
        if (category is not null)
            label = $"{label} ({MarkdownText.EscapeInline(category)})";
        sb.AppendLine($"> **{label}:** {body}");
        sb.AppendLine();
    }

    /// <summary>
    /// Whether <see cref="Build"/> writes a block of this role's extracted text (figures, charts,
    /// running headers/footers, page numbers and decorations never do). Keep in step with
    /// <see cref="RenderBlock"/>.
    /// </summary>
    internal static bool EmitsText(BlockRole role) => role is not (
        BlockRole.Figure or BlockRole.Chart
        or BlockRole.Header or BlockRole.Footer or BlockRole.PageNumber or BlockRole.Decoration);

    private static string? RenderBlock(
        BlockRole role,
        int blockIndex,
        string? text,
        IReadOnlyDictionary<int, int> headingLevels,
        VlmBlockResult? vlm,
        IReadOnlyDictionary<int, string>? figurePaths)
    {
        return role switch
        {
            BlockRole.Title or BlockRole.Heading => RenderHeading(blockIndex, text, headingLevels),
            BlockRole.Text or BlockRole.Aside or BlockRole.Reference or BlockRole.Footnote => RenderTextBlock(text),
            BlockRole.DisplayMath or BlockRole.InlineMath or BlockRole.Algorithm => RenderEquation(vlm, text),
            BlockRole.Table => RenderTable(vlm, text),
            BlockRole.Figure or BlockRole.Chart => RenderFigure(blockIndex, vlm, figurePaths),
            BlockRole.Caption => RenderFigureTitle(text),
            BlockRole.Header or BlockRole.Footer or BlockRole.PageNumber or BlockRole.Decoration => null,
            _ => RenderTextBlock(text),
        };
    }

    private static string? RenderHeading(int blockIndex, string? text, IReadOnlyDictionary<int, int> headingLevels)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        int level = headingLevels.GetValueOrDefault(blockIndex, 2);
        var prefix = new string('#', level);
        return $"{prefix} {text.Trim()}";
    }

    private static string? RenderTextBlock(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        return text.Trim();
    }

    private static string RenderEquation(VlmBlockResult? vlm, string? fallbackText)
    {
        if (vlm?.Text != null)
            return $"$${vlm.Text.Trim()}$$";

        if (!string.IsNullOrWhiteSpace(fallbackText))
            return $"[equation: {fallbackText.Trim()}]";

        return "[equation]";
    }

    private static string RenderTable(VlmBlockResult? vlm, string? fallbackText)
    {
        if (vlm?.Text != null)
            return vlm.Text.Trim();

        if (!string.IsNullOrWhiteSpace(fallbackText))
        {
            var sb = new StringBuilder();
            sb.AppendLine("```");
            sb.AppendLine(fallbackText.Trim());
            sb.Append("```");
            return sb.ToString();
        }

        return "[table]";
    }

    private static string RenderFigure(int blockIndex, VlmBlockResult? vlm, IReadOnlyDictionary<int, string>? figurePaths)
    {
        var path = figurePaths?.GetValueOrDefault(blockIndex);
        var description = vlm?.Text?.Trim();

        if (path != null)
            return $"![{description ?? "figure"}]({path})";

        if (description != null)
            return $"[figure: {description}]";

        return "[figure]";
    }

    private static string? RenderFigureTitle(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        return $"*{text.Trim()}*";
    }
}
