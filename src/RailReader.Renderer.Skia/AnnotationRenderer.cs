using System.Runtime.CompilerServices;
using RailReader.Core.Models;
using RailReader.Core.Services;
using SkiaSharp;

namespace RailReader.Renderer.Skia;

/// <summary>
/// Shared annotation drawing logic used by both the overlay layer and the export path.
/// </summary>
public static class AnnotationRenderer
{
    // Cached paints — per render thread via [ThreadStatic].
    // Color/StrokeWidth are mutated per annotation; Style/StrokeCap/etc. are stable.
    [ThreadStatic] private static SKPaint? s_fillPaint;
    [ThreadStatic] private static SKPaint? s_strokePaint;
    [ThreadStatic] private static SKPaint? s_noteBorderPaint;
    [ThreadStatic] private static SKPaint? s_noteTextPaint;
    [ThreadStatic] private static SKPaint? s_noteBgPaint;
    [ThreadStatic] private static SKFont? s_noteFont;
    [ThreadStatic] private static SKPaint? s_shadowPaint;
    [ThreadStatic] private static SKPaint? s_dashPaint;
    [ThreadStatic] private static SKPaint? s_handleFillPaint;
    [ThreadStatic] private static SKPaint? s_handleStrokePaint;

    // Cached freehand SKPath per thread — avoids rebuilding native path every frame.
    // ConditionalWeakTable so paths are GC'd when annotations are collected.
    // Invalidation is keyed by a hash over the point GEOMETRY, not just the count:
    // move/resize mutate Points[i] in place without changing the count
    // (AnnotationInteractionHandler.MoveAnnotation/ResizeFreehand), so a
    // count-only key would keep drawing the pre-drag path forever.
    private sealed class FreehandPathCache { public SKPath Path = null!; public int PointsHash; }
    [ThreadStatic] private static ConditionalWeakTable<FreehandAnnotation, FreehandPathCache>? s_freehandPaths;

    // Shared SKPath for ephemeral preview freehand rendering. Preview annotations
    // are recreated on every pointer move, which would pollute the cache and
    // leak native SKPath handles to the finalizer thread at pointer-input rate.
    [ThreadStatic] private static SKPath? s_previewFreehandPath;

    // Cached text note popup layout per thread — avoids WrapText + MeasureText every frame.
    // Keyed per note via ConditionalWeakTable (like s_freehandPaths) so multiple
    // simultaneously expanded notes each keep their own entry: a single slot
    // thrashes as soon as two expanded notes draw in the same frame.
    private sealed record NoteLayoutCache(string Body, List<string> Lines, float PopupW, float PopupH);
    [ThreadStatic] private static ConditionalWeakTable<Annotation, NoteLayoutCache>? s_noteLayouts;

    // Shared unit-size icon path for text notes — translated per note, never rebuilt.
    [ThreadStatic] private static SKPath? s_noteIconPath;
    [ThreadStatic] private static SKPath? s_noteFoldPath;

    // Reused per-draw paths/paints for the markup line / caret / free-text subtypes.
    [ThreadStatic] private static SKPath? s_squigglyPath;
    [ThreadStatic] private static SKPath? s_caretPath;
    [ThreadStatic] private static SKPaint? s_freeTextBgPaint;
    [ThreadStatic] private static SKPaint? s_freeTextPaint;

    /// <summary>
    /// Z-order: images → text-markup (highlight/underline/strikeout/squiggly) → freehand + rects +
    /// free-text → text notes + carets.
    /// </summary>
    internal static int ZOrder(Annotation ann) => ann switch
    {
        ImageAnnotation      => -1, // under the rest, so what is written on a picture shows
        TextMarkupAnnotation => 0, // Highlight + Underline/StrikeOut/Squiggly
        FreehandAnnotation   => 1,
        RectAnnotation       => 1,
        FreeTextAnnotation   => 1,
        TextNoteAnnotation   => 2,
        CaretAnnotation      => 2,
        _ => 1,
    };

    /// <summary>
    /// Returns a pre-sorted copy of annotations in z-order for use by the compositor.
    /// Call on the UI thread when building render state to avoid LINQ on the render path.
    /// Stable so insertion order is preserved within a z-band; exhaustive via <see cref="ZOrder"/>.
    /// </summary>
    public static List<Annotation> SortByZOrder(List<Annotation> annotations)
        => annotations.OrderBy(ZOrder).ToList();

    /// <summary>
    /// True for colour effects whose page background is dark, where a Multiply highlight
    /// would vanish. Pass the result as <c>darkBackdrop</c> to the draw methods.
    /// </summary>
    public static bool IsDarkBackdrop(ColourEffect effect)
        => effect is ColourEffect.HighContrast or ColourEffect.HighVisibility or ColourEffect.Invert;

    /// <summary>Alpha ceiling for SrcOver highlights on a dark backdrop (render-only; stored /CA is untouched).</summary>
    private const float DarkBackdropHighlightAlpha = 0.4f;

    public static void DrawAnnotations(SKCanvas canvas, List<Annotation> annotations, Annotation? selected,
        bool expandAllNotes = false, bool darkBackdrop = false)
    {
        // Annotations are expected to arrive pre-sorted by ZOrder from the UI thread.
        foreach (var ann in annotations)
            DrawAnnotation(canvas, ann, ann == selected, expandAllNotes, darkBackdrop);
    }

    public static void DrawAnnotation(SKCanvas canvas, Annotation annotation, bool isSelected,
        bool expandAllNotes = false, bool darkBackdrop = false)
    {
        var color = ParseColor(annotation.Color, annotation.Opacity);

        switch (annotation)
        {
            case HighlightAnnotation highlight:
                DrawHighlight(canvas, highlight, color, darkBackdrop);
                break;
            case UnderlineAnnotation underline:
                DrawTextMarkupLine(canvas, underline, color, MarkupLineStyle.Underline);
                break;
            case StrikeOutAnnotation strikeOut:
                DrawTextMarkupLine(canvas, strikeOut, color, MarkupLineStyle.StrikeOut);
                break;
            case SquigglyAnnotation squiggly:
                DrawTextMarkupLine(canvas, squiggly, color, MarkupLineStyle.Squiggly);
                break;
            case FreehandAnnotation freehand:
                DrawFreehand(canvas, freehand, color);
                break;
            case TextNoteAnnotation textNote:
                DrawTextNote(canvas, textNote, color, expandAllNotes);
                break;
            case RectAnnotation rect:
                DrawRect(canvas, rect, color);
                break;
            case CaretAnnotation caret:
                DrawCaret(canvas, caret, color);
                break;
            case FreeTextAnnotation freeText:
                DrawFreeText(canvas, freeText, color);
                break;
            case ImageAnnotation image:
                DrawImage(canvas, image);
                break;
        }

        // Whitespace-only is "no comment" — the same rule UpdateAnnotationContents and
        // TextMarkupMerge apply — so a PDF carrying a blank /Contents gets no glyph or empty card.
        if (annotation is TextMarkupAnnotation markup && !string.IsNullOrWhiteSpace(markup.EffectiveContents))
            DrawMarkupComment(canvas, markup, color, isSelected || expandAllNotes);

        if (isSelected)
            DrawSelectionIndicator(canvas, annotation);
    }

    /// <summary>
    /// Renders a preview annotation — one that may be recreated every pointer move.
    /// Uses a shared SKPath for freehand to avoid allocating a native path handle
    /// per move (which would pile up on the finalizer thread).
    /// </summary>
    public static void DrawPreviewAnnotation(SKCanvas canvas, Annotation annotation)
    {
        if (annotation is FreehandAnnotation freehand)
        {
            DrawFreehandEphemeral(canvas, freehand);
            return;
        }
        DrawAnnotation(canvas, annotation, isSelected: false);
    }

    private static void DrawFreehandEphemeral(SKCanvas canvas, FreehandAnnotation freehand)
    {
        if (freehand.Points.Count == 0) return;

        var path = s_previewFreehandPath ??= new SKPath();
        path.Reset();
        BuildFreehandPath(path, freehand);

        var paint = GetStrokePaint();
        paint.Color = ParseColor(freehand.Color, freehand.Opacity);
        paint.StrokeWidth = freehand.StrokeWidth;
        canvas.DrawPath(path, paint);
    }

    private static void BuildFreehandPath(SKPath path, FreehandAnnotation freehand)
    {
        var points = freehand.Points;
        foreach (var (start, length) in freehand.Strokes())
        {
            path.MoveTo(points[start].X, points[start].Y);
            // A dot: a line to itself, which the round cap turns into a disc.
            if (length == 1) path.LineTo(points[start].X, points[start].Y);
            for (int i = start + 1; i < start + length; i++)
                path.LineTo(points[i].X, points[i].Y);
        }
    }

    private static SKPaint GetFillPaint()
        => s_fillPaint ??= new SKPaint { IsAntialias = true };

    private static SKPaint GetStrokePaint()
        => s_strokePaint ??= new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            IsAntialias = true,
        };

    private static void DrawHighlight(SKCanvas canvas, HighlightAnnotation highlight, SKColor color, bool darkBackdrop)
    {
        // Conforming viewers composite highlights with Multiply, so text stays visible
        // even at /CA 1. Multiply on a dark backdrop is invisible, so fall back to a
        // capped-alpha SrcOver there.
        var paint = GetFillPaint();
        if (darkBackdrop)
        {
            paint.BlendMode = SKBlendMode.SrcOver;
            paint.Color = color.WithAlpha((byte)Math.Min((int)color.Alpha, (int)(DarkBackdropHighlightAlpha * 255)));
        }
        else
        {
            paint.BlendMode = SKBlendMode.Multiply;
            paint.Color = color;
        }
        try
        {
            foreach (var r in highlight.Rects)
                canvas.DrawRect(SKRect.Create(r.X, r.Y, r.W, r.H), paint);
        }
        finally { paint.BlendMode = SKBlendMode.SrcOver; } // paint is shared with other subtypes
    }

    private enum MarkupLineStyle { Underline, StrikeOut, Squiggly }

    /// <summary>Draws underline/strikeout/squiggly markup as a line per QuadPoint rect.</summary>
    private static void DrawTextMarkupLine(SKCanvas canvas, TextMarkupAnnotation m, SKColor color, MarkupLineStyle style)
    {
        var paint = GetStrokePaint();
        paint.Color = color.WithAlpha(255);
        foreach (var r in m.Rects)
        {
            float thickness = Math.Max(1f, r.H * 0.06f);
            paint.StrokeWidth = thickness;
            float y = style == MarkupLineStyle.StrikeOut ? r.Y + r.H / 2f : r.Y + r.H - thickness;
            if (style == MarkupLineStyle.Squiggly)
                DrawSquiggle(canvas, r.X, r.X + r.W, y, paint, Math.Max(1.5f, thickness));
            else
                canvas.DrawLine(r.X, y, r.X + r.W, y, paint);
        }
    }

    private static void DrawSquiggle(SKCanvas canvas, float x0, float x1, float y, SKPaint paint, float amplitude)
    {
        var path = s_squigglyPath ??= new SKPath();
        path.Reset();
        float halfWave = Math.Max(2f, amplitude * 2f);
        path.MoveTo(x0, y);
        bool up = true;
        for (float x = x0; x < x1; x += halfWave)
        {
            float nx = Math.Min(x + halfWave, x1);
            path.LineTo(nx, up ? y - amplitude : y + amplitude);
            up = !up;
        }
        canvas.DrawPath(path, paint);
    }

    private static void DrawCaret(SKCanvas canvas, CaretAnnotation c, SKColor color)
    {
        // Upward insertion marker filling the annotation rect.
        var path = s_caretPath ??= new SKPath();
        path.Reset();
        float cx = c.X + c.W / 2f;
        path.MoveTo(c.X, c.Y + c.H);
        path.LineTo(cx, c.Y);
        path.LineTo(c.X + c.W, c.Y + c.H);
        path.Close();
        var paint = GetFillPaint();
        paint.Color = color.WithAlpha(255);
        canvas.DrawPath(path, paint);
    }

    private static void DrawFreeText(SKCanvas canvas, FreeTextAnnotation ft, SKColor color)
    {
        var rect = SKRect.Create(ft.X, ft.Y, ft.W, ft.H);

        var bg = s_freeTextBgPaint ??= new SKPaint { IsAntialias = true };
        bg.Color = new SKColor(255, 255, 255, 220);
        canvas.DrawRect(rect, bg);

        var border = GetStrokePaint();
        border.Color = color.WithAlpha(255);
        border.StrokeWidth = 1f;
        canvas.DrawRect(rect, border);

        if (string.IsNullOrEmpty(ft.Contents)) return;

        var font = s_noteFont ??= new SKFont(SKTypeface.Default, 9);
        var textPaint = s_freeTextPaint ??= new SKPaint { IsAntialias = true };
        textPaint.Color = color.WithAlpha(255);

        var lines = WrapText(ft.Contents!, font, Math.Max(1f, ft.W - PopupPadding * 2));
        float lineHeight = font.Size * 1.4f;
        float ty = ft.Y + PopupPadding + font.Size;
        foreach (var line in lines)
        {
            if (ty > ft.Y + ft.H) break; // clip to the box
            canvas.DrawText(line, ft.X + PopupPadding, ty, font, textPaint);
            ty += lineHeight;
        }
    }

    private static void DrawFreehand(SKCanvas canvas, FreehandAnnotation freehand, SKColor color)
    {
        if (freehand.Points.Count == 0) return;

        var path = GetOrCreateFreehandPath(freehand);
        var paint = GetStrokePaint();
        paint.Color = color;
        paint.StrokeWidth = freehand.StrokeWidth;
        canvas.DrawPath(path, paint);
    }

    /// <summary>
    /// Returns a cached SKPath for the freehand annotation, rebuilding only when
    /// the point geometry changes (count, position or shape — see the cache
    /// field docs). Eliminates O(points) native interop per frame; the managed
    /// hash pass over the points is cheap by comparison.
    /// </summary>
    private static SKPath GetOrCreateFreehandPath(FreehandAnnotation freehand)
    {
        var paths = s_freehandPaths ??= new();
        int pointsHash = ComputePointsHash(freehand);

        if (paths.TryGetValue(freehand, out var cache) && cache.PointsHash == pointsHash)
            return cache.Path;

        var path = new SKPath();
        BuildFreehandPath(path, freehand);

        if (cache is not null)
        {
            cache.Path.Dispose();
            cache.Path = path;
            cache.PointsHash = pointsHash;
        }
        else
        {
            paths.AddOrUpdate(freehand, new FreehandPathCache { Path = path, PointsHash = pointsHash });
        }
        return path;
    }

    /// <summary>Order-sensitive hash over the full point list, including its count, and where strokes end.</summary>
    private static int ComputePointsHash(FreehandAnnotation freehand)
    {
        var hash = new HashCode();
        hash.Add(freehand.Points.Count);
        foreach (int length in freehand.StrokeLengths ?? [])
            hash.Add(length);
        foreach (var p in freehand.Points)
        {
            hash.Add(p.X);
            hash.Add(p.Y);
        }
        return hash.ToHashCode();
    }

    private const float NoteIconSize = 16f;
    private const float PopupMaxWidth = 200f;
    private const float PopupPadding = 6f;

    private static void DrawTextNote(SKCanvas canvas, TextNoteAnnotation note, SKColor color,
        bool forceExpand = false)
    {
        float ix = note.X - NoteIconSize / 2;
        float iy = note.Y - NoteIconSize / 2;

        // Shared unit-size icon paths — built once per thread, translated per note.
        var iconPath = GetNoteIconPath();
        var foldPath = GetNoteFoldPath();

        canvas.Save();
        canvas.Translate(ix, iy);

        var fillPaint = GetFillPaint();
        fillPaint.Color = color;
        canvas.DrawPath(iconPath, fillPaint);

        // Fold triangle
        var foldColor = color.WithAlpha((byte)(color.Alpha * 0.6f));
        fillPaint.Color = foldColor;
        canvas.DrawPath(foldPath, fillPaint);

        // Border
        var borderPaint = s_noteBorderPaint ??= new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1,
            IsAntialias = true,
        };
        borderPaint.Color = color.WithAlpha(255);
        canvas.DrawPath(iconPath, borderPaint);

        canvas.Restore();

        // Expanded popup. Use the effective body (Contents for notes read from the PDF,
        // the legacy Text field for RailReader-authored ones) — not Text alone, which is
        // empty for Source.InPdf notes.
        if ((note.IsExpanded || forceExpand) && !string.IsNullOrEmpty(note.EffectiveContents))
            DrawCommentPopup(canvas, note, note.X + NoteIconSize / 2 + 4, note.Y + NoteIconSize / 2 + 2);
    }

    /// <summary>Size of the comment glyph drawn beside a commented text markup, in page units.</summary>
    public const float MarkupCommentGlyphSize = 10f;

    /// <summary>
    /// Page-space rect of the comment glyph for a commented text markup: a small note icon
    /// hanging off the top-right corner of its first (topmost) rect. Public so hosts can hit-test
    /// it. Null when the markup has no rects.
    /// </summary>
    public static SKRect? GetMarkupCommentGlyphRect(TextMarkupAnnotation markup)
    {
        if (markup.Rects.Count == 0) return null;
        var first = markup.Rects[0];
        foreach (var r in markup.Rects)
            if (r.Y < first.Y || (r.Y == first.Y && r.X + r.W > first.X + first.W)) first = r;
        float x = first.X + first.W - MarkupCommentGlyphSize * 0.4f;
        float y = first.Y - MarkupCommentGlyphSize * 0.6f;
        return SKRect.Create(x, y, MarkupCommentGlyphSize, MarkupCommentGlyphSize);
    }

    /// <summary>
    /// Draws the "this markup has a comment" glyph (a miniature of the sticky-note icon in the
    /// markup's own colour, at full alpha so it reads over the translucent fill) and, when
    /// <paramref name="showBody"/>, the comment popup beside it — the same popup a text note
    /// uses, so the two read as one family.
    /// </summary>
    private static void DrawMarkupComment(SKCanvas canvas, TextMarkupAnnotation markup, SKColor color, bool showBody)
    {
        if (GetMarkupCommentGlyphRect(markup) is not { } glyph) return;

        float scale = MarkupCommentGlyphSize / NoteIconSize;
        canvas.Save();
        canvas.Translate(glyph.Left, glyph.Top);
        canvas.Scale(scale);

        var fillPaint = GetFillPaint();
        fillPaint.Color = new SKColor(255, 255, 255, 230); // paper, so the glyph stands off the fill
        canvas.DrawPath(GetNoteIconPath(), fillPaint);
        fillPaint.Color = color.WithAlpha(255);
        canvas.DrawPath(GetNoteFoldPath(), fillPaint);

        var borderPaint = s_noteBorderPaint ??= new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1,
            IsAntialias = true,
        };
        borderPaint.Color = color.WithAlpha(255);
        borderPaint.StrokeWidth = 1f / scale;
        canvas.DrawPath(GetNoteIconPath(), borderPaint);
        borderPaint.StrokeWidth = 1f;
        canvas.Restore();

        if (showBody)
            DrawCommentPopup(canvas, markup, glyph.Right + 4, glyph.Bottom + 2);
    }

    /// <summary>
    /// Draws an annotation's comment body as the note-style popup (yellow card, drop shadow,
    /// wrapped text) with its top-left at (<paramref name="popupX"/>, <paramref name="popupY"/>).
    /// Layout is cached per annotation (<see cref="GetOrComputeNoteLayout"/>).
    /// </summary>
    private static void DrawCommentPopup(SKCanvas canvas, Annotation annotation, float popupX, float popupY)
    {
        if (string.IsNullOrEmpty(annotation.EffectiveContents)) return;
        var font = s_noteFont ??= new SKFont(SKTypeface.Default, 9);
        var textPaint = s_noteTextPaint ??= new SKPaint { Color = new SKColor(0, 0, 0, 220), IsAntialias = true };
        var bgPaint = s_noteBgPaint ??= new SKPaint { Color = new SKColor(255, 255, 200, 240) };
        var borderPaint = s_noteBorderPaint ??= new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1,
            IsAntialias = true,
        };

        // Cached text layout — skip WrapText + MeasureText when the body hasn't changed.
        var (lines, popupW, popupH) = GetOrComputeNoteLayout(annotation, font);

        // Shadow
        var shadowPaint = s_shadowPaint ??= new SKPaint
        {
            Color = new SKColor(0, 0, 0, 40),
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2),
            IsAntialias = true,
        };
        canvas.DrawRoundRect(SKRect.Create(popupX + 1, popupY + 1, popupW, popupH), 3, 3, shadowPaint);

        // Popup background
        var popupRect = SKRect.Create(popupX, popupY, popupW, popupH);
        canvas.DrawRoundRect(popupRect, 3, 3, bgPaint);

        // Popup border
        borderPaint.Color = new SKColor(180, 170, 100, 200);
        canvas.DrawRoundRect(popupRect, 3, 3, borderPaint);

        // Text lines
        float lineHeight = font.Size * 1.4f;
        float ty = popupY + PopupPadding + font.Size;
        foreach (var line in lines)
        {
            canvas.DrawText(line, popupX + PopupPadding, ty, font, textPaint);
            ty += lineHeight;
        }
    }

    /// <summary>
    /// Returns the shared unit-size note icon path (built once per thread).
    /// Path is in local coordinates [0, 0] → [NoteIconSize, NoteIconSize].
    /// </summary>
    private static SKPath GetNoteIconPath()
    {
        if (s_noteIconPath is not null) return s_noteIconPath;
        const float foldSize = 4f;
        var path = new SKPath();
        path.MoveTo(0, 0);
        path.LineTo(NoteIconSize - foldSize, 0);
        path.LineTo(NoteIconSize, foldSize);
        path.LineTo(NoteIconSize, NoteIconSize);
        path.LineTo(0, NoteIconSize);
        path.Close();
        s_noteIconPath = path;
        return path;
    }

    /// <summary>
    /// Returns the shared unit-size note fold triangle path (built once per thread).
    /// </summary>
    private static SKPath GetNoteFoldPath()
    {
        if (s_noteFoldPath is not null) return s_noteFoldPath;
        const float foldSize = 4f;
        var path = new SKPath();
        path.MoveTo(NoteIconSize - foldSize, 0);
        path.LineTo(NoteIconSize - foldSize, foldSize);
        path.LineTo(NoteIconSize, foldSize);
        path.Close();
        s_noteFoldPath = path;
        return path;
    }

    /// <summary>
    /// Returns cached text layout for a note popup. Recomputes only when the
    /// note identity or text changes, eliminating WrapText + MeasureText per frame.
    /// </summary>
    private static (List<string> Lines, float PopupW, float PopupH) GetOrComputeNoteLayout(
        Annotation note, SKFont font)
    {
        var layouts = s_noteLayouts ??= new();
        string body = note.EffectiveContents;
        if (layouts.TryGetValue(note, out var cached) && cached.Body == body)
            return (cached.Lines, cached.PopupW, cached.PopupH);

        var lines = WrapText(body, font, PopupMaxWidth - PopupPadding * 2);
        float lineHeight = font.Size * 1.4f;
        float popupW = PopupPadding * 2;
        foreach (var line in lines)
        {
            float lw = font.MeasureText(line);
            if (lw + PopupPadding * 2 > popupW) popupW = lw + PopupPadding * 2;
        }
        popupW = Math.Min(popupW, PopupMaxWidth);
        float popupH = lines.Count * lineHeight + PopupPadding * 2;

        layouts.AddOrUpdate(note, new(body, lines, popupW, popupH));
        return (lines, popupW, popupH);
    }

    private static List<string> WrapText(string text, SKFont font, float maxWidth)
    {
        var lines = new List<string>();
        float spaceWidth = font.MeasureText(" ");
        foreach (var paragraph in text.Split('\n'))
        {
            if (string.IsNullOrEmpty(paragraph)) { lines.Add(""); continue; }

            var words = paragraph.Split(' ');
            string current = "";
            float currentWidth = 0;
            foreach (var word in words)
            {
                float wordWidth = font.MeasureText(word);
                float testWidth = current.Length == 0 ? wordWidth : currentWidth + spaceWidth + wordWidth;
                if (testWidth > maxWidth && current.Length > 0)
                {
                    lines.Add(current);
                    current = word;
                    currentWidth = wordWidth;
                }
                else
                {
                    current = current.Length == 0 ? word : current + " " + word;
                    currentWidth = testWidth;
                }
            }
            if (current.Length > 0) lines.Add(current);
        }
        return lines.Count > 0 ? lines : [""];
    }

    private static void DrawRect(SKCanvas canvas, RectAnnotation rect, SKColor color)
    {
        var skRect = SKRect.Create(rect.X, rect.Y, rect.W, rect.H);
        if (rect.Filled)
        {
            var fillPaint = GetFillPaint();
            fillPaint.Color = color;
            canvas.DrawRect(skRect, fillPaint);
        }
        var strokePaint = GetStrokePaint();
        strokePaint.Color = color.WithAlpha(255);
        strokePaint.StrokeWidth = rect.StrokeWidth;
        canvas.DrawRect(skRect, strokePaint);
    }

    // Decoded pictures, one per Data array, dropped with it. Shared by all threads: an SKImage can be drawn
    // from any of them, and decoding is the slow part. A null image is one that can't be decoded.
    private sealed class DecodedImage { public SKImage? Image; }
    private static readonly ConditionalWeakTable<byte[], DecodedImage> s_images = [];

    private static void DrawImage(SKCanvas canvas, ImageAnnotation image)
    {
        var box = SKRect.Create(image.X, image.Y, image.W, image.H);
        var decoded = s_images.GetValue(image.Data, static data => new DecodedImage { Image = AnnotationImage.Decode(data) }).Image;
        if (decoded is not null)
        {
            canvas.DrawImage(decoded, box, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            return;
        }
        // A picture that couldn't be read keeps its place, so it can still be seen, moved and deleted.
        var paint = GetStrokePaint();
        paint.Color = new SKColor(128, 128, 128, 200);
        paint.StrokeWidth = 1f;
        canvas.DrawRect(box, paint);
        canvas.DrawLine(box.Left, box.Top, box.Right, box.Bottom, paint);
        canvas.DrawLine(box.Left, box.Bottom, box.Right, box.Top, paint);
    }

    private static void DrawSelectionIndicator(SKCanvas canvas, Annotation annotation)
    {
        var bounds = GetAnnotationBounds(annotation);
        if (bounds is not { } rect) return;

        var dashPaint = s_dashPaint ??= new SKPaint
        {
            Color = new SKColor(0, 120, 212, 200),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.5f,
            PathEffect = SKPathEffect.CreateDash([4f, 4f], 0),
            IsAntialias = true,
        };
        var selRect = SKRect.Create(rect.Left - 3, rect.Top - 3, rect.Width + 6, rect.Height + 6);
        canvas.DrawRect(selRect, dashPaint);

        if (AnnotationGeometry.IsResizable(annotation))
            DrawResizeHandles(canvas, selRect, annotation);
    }

    private static void DrawResizeHandles(SKCanvas canvas, SKRect bounds, Annotation annotation)
    {
        const float size = 6f;
        const float half = size / 2;

        var fill = s_handleFillPaint ??= new SKPaint { Color = SKColors.White, IsAntialias = true };
        var stroke = s_handleStrokePaint ??= new SKPaint
        {
            Color = new SKColor(0, 120, 212, 255),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.5f,
            IsAntialias = true,
        };

        var positions = GetHandlePositions(bounds);
        for (int i = 0; i < positions.Length; i++)
        {
            if (!AnnotationGeometry.HasHandle(annotation, (ResizeHandle)(i + 1))) continue;
            var (hx, hy) = positions[i];
            var handleRect = SKRect.Create(hx - half, hy - half, size, size);
            canvas.DrawRect(handleRect, fill);
            canvas.DrawRect(handleRect, stroke);
        }
    }

    private static (float X, float Y)[] GetHandlePositions(SKRect bounds)
    {
        float cx = bounds.MidX, cy = bounds.MidY;
        return
        [
            (bounds.Left, bounds.Top),      // TopLeft
            (cx, bounds.Top),               // Top
            (bounds.Right, bounds.Top),     // TopRight
            (bounds.Right, cy),             // Right
            (bounds.Right, bounds.Bottom),  // BottomRight
            (cx, bounds.Bottom),            // Bottom
            (bounds.Left, bounds.Bottom),   // BottomLeft
            (bounds.Left, cy),              // Left
        ];
    }

    private static SKRect? GetAnnotationBounds(Annotation annotation)
    {
        var bounds = AnnotationGeometry.GetAnnotationBounds(annotation);
        if (bounds is not { } r) return null;
        return new SKRect(r.Left, r.Top, r.Right, r.Bottom);
    }

    private static SKColor ParseColor(string hex, float opacity)
        => ColorUtils.ParseHexColor(hex, (byte)(opacity * 255)).ToSKColor();
}
