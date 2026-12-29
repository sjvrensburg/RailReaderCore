using RailReader.Core.Models;
using RailReader.Core.Services;

namespace RailReader.Core;

/// <summary>
/// Owns all annotation tool state and interaction logic.
///
/// <para>Interaction methods are keyed to a <see cref="Viewport"/> (issue #74): add / remove /
/// hit-test / text-extract all resolve that view's <see cref="Viewport.CurrentPage"/> and reach the
/// document through <see cref="Viewport.Owner"/>. A multi-viewport host passes its focused view
/// (<c>controller.FocusedViewport</c>) so a focused <em>non-primary</em> pane sitting on a different
/// page than the document's primary edits annotations on its OWN page — not the primary's. In the
/// single-viewport world the focused view is the document's primary, so behaviour is unchanged.</para>
/// </summary>
public sealed class AnnotationInteractionHandler
{
    // Annotation tool state
    public AnnotationTool ActiveTool { get; set; } = AnnotationTool.None;
    public bool IsAnnotating => ActiveTool != AnnotationTool.None;
    public Annotation? SelectedAnnotation { get; set; }
    public Annotation? PreviewAnnotation { get; set; }

    /// <summary>
    /// A FreeText box drawn with the <see cref="AnnotationTool.FreeText"/> tool that is
    /// waiting for the UI to supply its text. Set on pointer-up; the UI then collects text
    /// (its own dialog) and calls <see cref="CommitPendingFreeText"/> or
    /// <see cref="CancelPendingFreeText"/>. Null when no FreeText box is pending.
    /// </summary>
    public FreeTextAnnotation? PendingFreeText { get; private set; }
    public string ActiveAnnotationColor { get; set; } = "#FFFF00";
    public float ActiveAnnotationOpacity { get; set; } = 0.4f;

    /// <summary>
    /// When true, a text markup committed by the drag-over-text tools is merged into any
    /// same-style markup (same subtype, colour, opacity) it overlaps on the page, so extending
    /// or re-dragging a highlight yields one annotation instead of a stack (one undo step).
    /// Default off — hosts expose it as a preference. See <see cref="DocumentModel.AddTextMarkupMerging"/>.
    /// </summary>
    public bool AutoMergeTextMarkup { get; set; }

    /// <summary>
    /// Name stamped into <see cref="Annotation.Author"/> (PDF /T) of every annotation this handler
    /// creates — all tools, paste, merge results and replies. Null/blank leaves the author unset.
    /// <see cref="Annotation.CreatedUtc"/> is stamped on those annotations either way (#213): the
    /// creation time is not personal the way a name is, so it is not tied to having one.
    /// Driven by <c>CoreSettings.AnnotationAuthor</c>. Annotations that already exist (read from the
    /// PDF) are never re-authored.
    /// </summary>
    public string? Author { get; set; }

    /// <summary>
    /// Stamps a freshly authored annotation: always its creation time, and the author when one is
    /// set (see <see cref="Author"/>).
    /// </summary>
    private T Stamp<T>(T annotation) where T : Annotation
    {
        annotation.CreatedUtc = DateTimeOffset.UtcNow;
        if (!string.IsNullOrWhiteSpace(Author)) annotation.Author = Author;
        return annotation;
    }
    public float ActiveStrokeWidth { get; set; } = 2f;

    /// <summary>
    /// The one fixed five-colour palette shared by every colour-capable tool (Highlight,
    /// Underline, Squiggly, StrikeOut, Pen, Rectangle, TextNote, FreeText). A tool's opacity is
    /// a separate per-tool constant (<see cref="DefaultOpacityFor"/>) — translucent fills
    /// (Highlight) and solid strokes/text (everything else) share hue selection but not alpha.
    /// </summary>
    public static readonly string[] AnnotationColors =
    [
        "#FFFF00", // Yellow
        "#00A000", // Green
        "#FF0000", // Red
        "#0066FF", // Blue
        "#000000", // Black
    ];

    /// <summary>Stroke width presets: thin, normal, thick.</summary>
    public static readonly float[] ThicknessPresets = [1f, 2f, 4f];

    /// <summary>Each tool's historical default index into <see cref="AnnotationColors"/> — the
    /// seed for a fresh handler and the fallback for any tool a persisted settings snapshot
    /// doesn't mention. Also defines the full set of colour-capable tools (see
    /// <see cref="ColorCapableTools"/>).</summary>
    private static readonly Dictionary<AnnotationTool, int> DefaultColorIndices =
        new()
        {
            [AnnotationTool.Highlight] = 0,  // Yellow
            [AnnotationTool.Underline] = 1,  // Green
            [AnnotationTool.Squiggly] = 1,   // Green
            [AnnotationTool.StrikeOut] = 2,  // Red
            [AnnotationTool.Pen] = 2,        // Red
            [AnnotationTool.Rectangle] = 3,  // Blue
            [AnnotationTool.TextNote] = 0,   // Yellow
            [AnnotationTool.FreeText] = 4,   // Black
        };

    /// <summary>The tools that support selecting from <see cref="AnnotationColors"/>.</summary>
    public static IReadOnlyCollection<AnnotationTool> ColorCapableTools => DefaultColorIndices.Keys;

    /// <summary>Per-tool current index into <see cref="AnnotationColors"/>, seeded with each
    /// tool's historical default hue so switching tools doesn't change the remembered look.
    /// Overridden at construction / config load by <see cref="ApplyColorIndices"/>.</summary>
    private readonly Dictionary<AnnotationTool, int> _colorIndices = new(DefaultColorIndices);

    private static float DefaultOpacityFor(AnnotationTool tool) => tool switch
    {
        AnnotationTool.Highlight => 0.35f,
        AnnotationTool.Pen => 0.8f,
        AnnotationTool.Rectangle => 0.5f,
        AnnotationTool.TextNote => 0.9f,
        // Underline/StrikeOut/Squiggly are line markups (not translucent fills), and FreeText
        // is typewriter text — both read as solid colour at full opacity.
        _ => 1.0f,
    };

    private int _penThicknessIndex = 1;  // default: normal (2f)
    private int _rectThicknessIndex = 1;

    // In-progress annotation building state
    private List<PointF>? _freehandPoints;
    private float _rectStartX, _rectStartY;
    // In-drag sentinel for the box tools (Rectangle/FreeText) — the analogue of Pen's
    // `_freehandPoints is not null` and the markup tools' `_highlightCharStart >= 0`. Without
    // it, a pointer-move/up not preceded by pointer-down (drag entered from off-page, pointer
    // capture loss, hover moves) would fabricate a preview/commit anchored at stale _rectStart.
    private bool _boxDragActive;
    private int _highlightCharStart = -1;

    // Browse-mode drag state (for moving/resizing annotations)
    private Annotation? _dragAnnotation;
    private float _dragStartPageX, _dragStartPageY;
    private PositionSnapshot? _dragOriginalPosition;
    private ResizeHandle _resizeHandle = ResizeHandle.None;
    private RectF _resizeStartBounds;
    private List<PointF>? _resizeOriginalPoints;

    // Text selection state
    public string? SelectedText { get; set; }
    public List<HighlightRect>? TextSelectionRects { get; set; }
    private int _textSelectCharStart = -1;

    // Clipboard callback (set by UI)
    public Action<string>? CopyToClipboard { get; set; }

    /// <summary>
    /// Drops the active text selection. Selection rects are page-local, so they read as valid
    /// (and get redrawn in the wrong place) on any page after the one they were built for —
    /// callers must invoke this whenever the underlying page changes out from under a selection,
    /// not just when the user switches tools or starts a new drag.
    /// </summary>
    public void ClearTextSelection()
    {
        SelectedText = null;
        TextSelectionRects = null;
        _textSelectCharStart = -1;
    }

    public void SetAnnotationTool(AnnotationTool tool)
    {
        ActiveTool = tool;
        SelectedAnnotation = null;
        PreviewAnnotation = null;
        PendingFreeText = null;
        _freehandPoints = null;
        _boxDragActive = false;
        _highlightCharStart = -1;

        if (tool != AnnotationTool.TextSelect)
            ClearTextSelection();

        switch (tool)
        {
            case AnnotationTool.Highlight:
            case AnnotationTool.Underline:
            case AnnotationTool.Squiggly:
            case AnnotationTool.StrikeOut:
            case AnnotationTool.TextNote:
            case AnnotationTool.FreeText:
                ActiveAnnotationColor = AnnotationColors[_colorIndices[tool]];
                ActiveAnnotationOpacity = DefaultOpacityFor(tool);
                break;
            case AnnotationTool.Pen:
                ActiveAnnotationColor = AnnotationColors[_colorIndices[tool]];
                ActiveAnnotationOpacity = DefaultOpacityFor(tool);
                ActiveStrokeWidth = ThicknessPresets[_penThicknessIndex];
                break;
            case AnnotationTool.Rectangle:
                ActiveAnnotationColor = AnnotationColors[_colorIndices[tool]];
                ActiveAnnotationOpacity = DefaultOpacityFor(tool);
                ActiveStrokeWidth = ThicknessPresets[_rectThicknessIndex];
                break;
            case AnnotationTool.Eraser:
            case AnnotationTool.None:
                break;
        }
    }

    /// <summary>
    /// Re-applies the active tool's colour/opacity from its current palette index, without
    /// resetting selection/drag/pending-FreeText state (unlike <see cref="SetAnnotationTool"/>,
    /// which is a full tool switch). Used after <see cref="ApplyColorIndices"/> so an in-progress
    /// annotation session picks up a colour changed elsewhere immediately. No-op for a tool that
    /// doesn't support colour selection (Eraser/None/TextSelect).
    /// </summary>
    public void RefreshActiveColor()
    {
        if (!_colorIndices.TryGetValue(ActiveTool, out var index)) return;
        ActiveAnnotationColor = AnnotationColors[index];
        ActiveAnnotationOpacity = DefaultOpacityFor(ActiveTool);
    }

    /// <summary>Selects one of the five <see cref="AnnotationColors"/> entries for
    /// <paramref name="tool"/>. No-op for a tool that doesn't support colour selection
    /// (Eraser/None/TextSelect).</summary>
    public void SetAnnotationColorIndex(AnnotationTool tool, int index)
    {
        if (!_colorIndices.ContainsKey(tool)) return;
        _colorIndices[tool] = Math.Clamp(index, 0, AnnotationColors.Length - 1);
    }

    public int GetAnnotationColorIndex(AnnotationTool tool) =>
        _colorIndices.TryGetValue(tool, out var index) ? index : 0;

    /// <summary>
    /// Snapshot of every colour-capable tool's current palette index, for the UI shell to persist
    /// (e.g. into <c>CoreSettings.AnnotationColorIndices</c> / its own config file). Core never
    /// writes anything to disk itself — this is only the read side of that round-trip.
    /// </summary>
    public IReadOnlyDictionary<AnnotationTool, int> ColorIndices => _colorIndices;

    /// <summary>
    /// Restores per-tool palette indices from a persisted settings snapshot (e.g. at
    /// <see cref="DocumentController"/> construction, or on <see cref="DocumentController.OnConfigChanged"/>).
    /// Unknown tools and out-of-range indices are ignored rather than throwing, so a settings file
    /// from a future build with more tools/colours than this one still loads. A tool the snapshot
    /// doesn't mention keeps its current (default-seeded) index. Does not itself touch
    /// <see cref="ActiveAnnotationColor"/> — call <see cref="SetAnnotationTool"/> (or re-select the
    /// active tool) afterwards if the active tool's colour needs to reflect the restored index.
    /// </summary>
    public void ApplyColorIndices(IReadOnlyDictionary<AnnotationTool, int>? indices)
    {
        if (indices is null) return;
        foreach (var (tool, index) in indices)
        {
            if (_colorIndices.ContainsKey(tool) && index >= 0 && index < AnnotationColors.Length)
                _colorIndices[tool] = index;
        }
    }

    public void SetThicknessIndex(AnnotationTool tool, int index)
    {
        int clamped = Math.Clamp(index, 0, ThicknessPresets.Length - 1);
        switch (tool)
        {
            case AnnotationTool.Pen: _penThicknessIndex = clamped; break;
            case AnnotationTool.Rectangle: _rectThicknessIndex = clamped; break;
        }
        ActiveStrokeWidth = ThicknessPresets[clamped];
    }

    public int GetThicknessIndex(AnnotationTool tool) => tool switch
    {
        AnnotationTool.Pen => _penThicknessIndex,
        AnnotationTool.Rectangle => _rectThicknessIndex,
        _ => 1,
    };

    public void CancelAnnotationTool()
    {
        SetAnnotationTool(AnnotationTool.None);
    }

    /// <summary>
    /// Handle pointer down in annotation mode. Returns true if a text note dialog
    /// is needed (caller should show dialog and call CompleteTextNote/CompleteTextNoteEdit).
    /// </summary>
    public (bool NeedsTextNoteDialog, bool IsEdit, TextNoteAnnotation? ExistingNote, float PageX, float PageY)
        HandleAnnotationPointerDown(Viewport? vp, double pageX, double pageY)
    {
        if (vp is null) return default;

        // The drag-over-text markup tools share one path; the set lives in IsTextMarkupTool
        // so adding a tool can't drift out of sync across the three pointer handlers.
        if (IsTextMarkupTool(ActiveTool))
        {
            _highlightCharStart = FindNearestCharIndex(vp, (float)pageX, (float)pageY);
            return default;
        }

        switch (ActiveTool)
        {
            case AnnotationTool.TextSelect:
                _textSelectCharStart = FindNearestCharIndex(vp, (float)pageX, (float)pageY);
                SelectedText = null;
                TextSelectionRects = null;
                break;
            case AnnotationTool.Pen:
                _freehandPoints = [new PointF((float)pageX, (float)pageY)];
                break;
            case AnnotationTool.Rectangle:
            case AnnotationTool.FreeText:
                _rectStartX = (float)pageX;
                _rectStartY = (float)pageY;
                _boxDragActive = true;
                PendingFreeText = null;
                break;
            case AnnotationTool.TextNote:
                var hitNote = FindTextNoteAtPoint(vp, (float)pageX, (float)pageY);
                return (true, hitNote is not null, hitNote, (float)pageX, (float)pageY);
            case AnnotationTool.Eraser:
                EraseAtPoint(vp, (float)pageX, (float)pageY);
                break;
        }
        return default;
    }

    /// <summary>
    /// Complete a text note creation after dialog returns.
    /// </summary>
    public void CompleteTextNote(Viewport? vp, float pageX, float pageY, string text)
    {
        if (vp is null || string.IsNullOrEmpty(text)) return;
        var note = new TextNoteAnnotation
        {
            X = pageX,
            Y = pageY,
            Color = ActiveAnnotationColor,
            Opacity = ActiveAnnotationOpacity,
            Text = text,
        };
        vp.Owner.AddAnnotation(vp.CurrentPage, Stamp(note));
    }

    /// <summary>
    /// Replies to <paramref name="parent"/> with <paramref name="text"/> as one undo step, stamped
    /// with <see cref="Author"/>. See <see cref="DocumentModel.AddReply"/> for the (flat) threading
    /// rule. Returns the reply, or null when refused (no view, blank text, parent not on the
    /// document, rotated view).
    /// </summary>
    public TextNoteAnnotation? CreateReply(Viewport? vp, Annotation parent, string text)
        => vp?.Owner.AddReply(parent, text, Author);

    /// <summary>The reply threads on the view's document — only those rooted on the view's current
    /// page when <paramref name="currentPageOnly"/>.</summary>
    public List<AnnotationThread> GetThreads(Viewport? vp, bool currentPageOnly = false)
        => vp is null ? [] : vp.Owner.GetThreads(currentPageOnly ? vp.CurrentPage : null);

    /// <summary>
    /// Complete a text note edit after dialog returns.
    /// </summary>
    public void CompleteTextNoteEdit(Viewport? vp, TextNoteAnnotation note, string newText)
        => CompleteCommentEdit(vp, note, newText);

    /// <summary>
    /// Sets the comment body of any annotation after the host's text dialog returns — a sticky
    /// note's text, or a comment on a highlight/underline/box/drawing. Empty clears it. One undo
    /// step (<see cref="DocumentModel.UpdateAnnotationContents"/>).
    /// </summary>
    public void CompleteCommentEdit(Viewport? vp, Annotation annotation, string? newContents)
    {
        if (vp is null) return;
        vp.Owner.UpdateAnnotationContents(vp.CurrentPage, annotation, newContents);
    }

    /// <summary>
    /// Merges the selected text markup with every same-style markup it overlaps on its page
    /// (see <see cref="DocumentModel.MergeOverlappingTextMarkup(int, TextMarkupAnnotation, out TextMarkupMerge.Refusal)"/>).
    /// The merged annotation becomes the selection. Returns it, or null when nothing was merged.
    /// </summary>
    public TextMarkupAnnotation? MergeSelectedTextMarkup(Viewport? vp, out TextMarkupMerge.Refusal refusal)
    {
        refusal = TextMarkupMerge.Refusal.NothingToMerge;
        if (vp is null || SelectedAnnotation is not TextMarkupAnnotation m) return null;
        var merged = vp.Owner.MergeOverlappingTextMarkup(vp.CurrentPage, m, out refusal);
        if (merged is not null)
        {
            // The merge keeps the sources' author; only fill the gap when none had one.
            if (string.IsNullOrWhiteSpace(merged.Author) && !string.IsNullOrWhiteSpace(Author)) merged.Author = Author;
            SelectedAnnotation = merged;
        }
        return merged;
    }

    public bool HandleAnnotationPointerMove(Viewport? vp, double pageX, double pageY,
        bool shiftHeld = false)
    {
        if (vp is null) return false;
        bool changed = false;

        if (IsTextMarkupTool(ActiveTool))
        {
            if (_highlightCharStart >= 0)
            {
                int endChar = FindNearestCharIndex(vp, (float)pageX, (float)pageY);
                if (endChar >= 0)
                {
                    int start = Math.Min(_highlightCharStart, endChar);
                    int end = Math.Max(_highlightCharStart, endChar);
                    var pageText = vp.Owner.GetOrExtractText(vp.CurrentPage);
                    var rects = BuildHighlightRects(pageText, start, end - start + 1);
                    PreviewAnnotation = CreateTextMarkup(ActiveTool, rects,
                        ActiveAnnotationColor, ActiveAnnotationOpacity);
                    changed = true;
                }
            }
            return changed;
        }

        switch (ActiveTool)
        {
            case AnnotationTool.TextSelect when _textSelectCharStart >= 0:
                int tsEnd = FindNearestCharIndex(vp, (float)pageX, (float)pageY);
                if (tsEnd >= 0)
                {
                    int tsStart = Math.Min(_textSelectCharStart, tsEnd);
                    int tsLen = Math.Max(_textSelectCharStart, tsEnd) - tsStart + 1;
                    var pageText = vp.Owner.GetOrExtractText(vp.CurrentPage);
                    TextSelectionRects = BuildHighlightRects(pageText, tsStart, tsLen);
                    int textEnd = Math.Min(tsStart + tsLen, pageText.Text.Length);
                    SelectedText = tsStart < pageText.Text.Length
                        ? pageText.Text[tsStart..textEnd]
                        : null;
                    changed = true;
                }
                break;
            case AnnotationTool.Pen when _freehandPoints is not null:
                _freehandPoints.Add(new PointF((float)pageX, (float)pageY));
                List<PointF> penPoints = shiftHeld
                    ? [_freehandPoints[0], new PointF((float)pageX, (float)pageY)]
                    : [.. _freehandPoints];
                PreviewAnnotation = new FreehandAnnotation
                {
                    Points = penPoints,
                    Color = ActiveAnnotationColor,
                    Opacity = ActiveAnnotationOpacity,
                    StrokeWidth = ActiveStrokeWidth,
                };
                changed = true;
                break;
            case AnnotationTool.Rectangle when _boxDragActive:
                var (rx, ry, rw, rh) = NormalizeBox(_rectStartX, _rectStartY, (float)pageX, (float)pageY);
                PreviewAnnotation = new RectAnnotation
                {
                    X = rx, Y = ry, W = rw, H = rh,
                    Color = ActiveAnnotationColor,
                    Opacity = ActiveAnnotationOpacity,
                    StrokeWidth = ActiveStrokeWidth,
                };
                changed = true;
                break;
            case AnnotationTool.FreeText when _boxDragActive:
                var (px, py, pw, ph) = NormalizeBox(_rectStartX, _rectStartY, (float)pageX, (float)pageY);
                PreviewAnnotation = new FreeTextAnnotation
                {
                    X = px, Y = py, W = pw, H = ph,
                    Color = ActiveAnnotationColor,
                    Opacity = ActiveAnnotationOpacity,
                };
                changed = true;
                break;
        }
        return changed;
    }

    public bool HandleAnnotationPointerUp(Viewport? vp, double pageX, double pageY)
    {
        if (vp is null) return false;
        bool changed = false;

        if (IsTextMarkupTool(ActiveTool))
        {
            if (PreviewAnnotation is TextMarkupAnnotation tm)
            {
                Stamp(tm);
                if (AutoMergeTextMarkup)
                    vp.Owner.AddTextMarkupMerging(vp.CurrentPage, tm);
                else
                    vp.Owner.AddAnnotation(vp.CurrentPage, tm);
                PreviewAnnotation = null;
                _highlightCharStart = -1;
                changed = true;
            }
            return changed;
        }

        switch (ActiveTool)
        {
            case AnnotationTool.TextSelect:
                _textSelectCharStart = -1;
                break;
            case AnnotationTool.Pen when PreviewAnnotation is FreehandAnnotation f:
                vp.Owner.AddAnnotation(vp.CurrentPage, Stamp(f));
                PreviewAnnotation = null;
                _freehandPoints = null;
                changed = true;
                break;
            case AnnotationTool.Rectangle when PreviewAnnotation is RectAnnotation r:
                if (r.W > 1 && r.H > 1)
                    vp.Owner.AddAnnotation(vp.CurrentPage, Stamp(r));
                PreviewAnnotation = null;
                _boxDragActive = false;
                changed = true;
                break;
            case AnnotationTool.Rectangle:
                // Click without a drag (no preview built) — end the box gesture anyway.
                _boxDragActive = false;
                break;
            case AnnotationTool.FreeText when _boxDragActive:
                // Finalise the box geometry; a too-small drag (or a plain click) falls back
                // to a default-sized box anchored at the press point. The text itself is
                // supplied later by the UI via CommitPendingFreeText.
                var (fx, fy, fw, fh) = NormalizeBox(_rectStartX, _rectStartY, (float)pageX, (float)pageY);
                if (fw < 8f || fh < 8f) { fx = _rectStartX; fy = _rectStartY; fw = 200f; fh = 48f; }
                PendingFreeText = new FreeTextAnnotation
                {
                    X = fx, Y = fy, W = fw, H = fh,
                    Color = ActiveAnnotationColor,
                    Opacity = ActiveAnnotationOpacity,
                };
                PreviewAnnotation = null;
                _boxDragActive = false;
                changed = true;
                break;
        }
        return changed;
    }

    /// <summary>
    /// Finalises a pending FreeText box (drawn with the FreeText tool) once the UI has
    /// collected its text. Empty/whitespace text — or a cancelled dialog — discards the box.
    /// Returns the committed annotation, or null when nothing was added.
    /// </summary>
    public FreeTextAnnotation? CommitPendingFreeText(Viewport? vp, string? text)
    {
        var pending = PendingFreeText;
        PendingFreeText = null;
        if (vp is null || pending is null || string.IsNullOrWhiteSpace(text)) return null;
        pending.Contents = text;
        vp.Owner.AddAnnotation(vp.CurrentPage, Stamp(pending));
        return pending;
    }

    /// <summary>Discards a pending FreeText box (e.g. the UI's text dialog was cancelled).</summary>
    public void CancelPendingFreeText() => PendingFreeText = null;

    /// <summary>
    /// Creates a FreeText ("typewriter") annotation directly, for a consumer that collects the
    /// text up front (or for headless/programmatic creation) rather than via the drag gesture.
    /// Uses the tool's active colour/opacity as the text appearance. No-op for empty text.
    /// </summary>
    public FreeTextAnnotation? AddFreeText(Viewport? vp,
        float x, float y, float w, float h, string text, float fontSize = 12f)
    {
        if (vp is null || string.IsNullOrWhiteSpace(text)) return null;
        var ft = new FreeTextAnnotation
        {
            X = x, Y = y, W = w, H = h,
            Color = ActiveAnnotationColor,
            Opacity = ActiveAnnotationOpacity,
            FontSize = fontSize,
            Contents = text,
        };
        vp.Owner.AddAnnotation(vp.CurrentPage, Stamp(ft));
        return ft;
    }

    /// <summary>A pasted picture shows at 96 pixels to the inch, the usual screen, before it is fitted.</summary>
    private const float PointsPerPixel = 72f / 96f;

    /// <summary>
    /// Places a picture on <paramref name="vp"/>'s current page, centred on (<paramref name="centreX"/>,
    /// <paramref name="centreY"/>) and selected. It gets its natural size, scaled down to fit
    /// <paramref name="maxWidth"/> × <paramref name="maxHeight"/> (the part of the page in view, say) and the
    /// page, and is kept on the page. Returns false when there is no view, no picture, or the view is
    /// rotated (<see cref="IsPasteBlockedByRotation"/>).
    /// </summary>
    public bool AddImage(Viewport? vp, ImageAnnotation image, float centreX, float centreY,
        float maxWidth = float.MaxValue, float maxHeight = float.MaxValue)
    {
        if (vp is null || IsPasteBlockedByRotation(vp)) return false;
        if (image is not { Data.Length: > 0, PixelWidth: > 0, PixelHeight: > 0 }) return false;

        float pageW = (float)vp.PageWidth, pageH = (float)vp.PageHeight;
        if (pageW > 0 && pageH > 0) (maxWidth, maxHeight) = (Math.Min(maxWidth, pageW), Math.Min(maxHeight, pageH));
        float w = image.PixelWidth * PointsPerPixel, h = image.PixelHeight * PointsPerPixel;
        float scale = Math.Min(1f, Math.Min(maxWidth / w, maxHeight / h));
        (image.W, image.H) = (w * scale, h * scale);
        (image.X, image.Y) = (centreX - image.W / 2, centreY - image.H / 2);
        if (pageW > 0 && pageH > 0)
        {
            image.X = Math.Clamp(image.X, 0, Math.Max(0, pageW - image.W));
            image.Y = Math.Clamp(image.Y, 0, Math.Max(0, pageH - image.H));
        }

        int page = vp.CurrentPage;
        vp.Owner.AddAnnotation(page, Stamp(image));
        if (!vp.Owner.Annotations.Pages.TryGetValue(page, out var list) || !list.Contains(image)) return false;
        SelectedAnnotation = image;
        return true;
    }

    private void EraseAtPoint(Viewport vp, float pageX, float pageY)
    {
        var list = GetCurrentPageAnnotations(vp);
        if (list is null) return;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            // Rubbing out ink on a picture must not take the picture: select it and delete it instead.
            if (list[i] is not ImageAnnotation && AnnotationGeometry.HitTest(list[i], pageX, pageY))
            {
                var erased = list[i];
                vp.Owner.RemoveAnnotation(vp.CurrentPage, erased);
                // Don't leave selection/drag state dangling on a removed annotation:
                // the host would keep rendering selection chrome for it, and a later
                // DeleteSelectedAnnotation would remove an annotation no longer present.
                if (ReferenceEquals(SelectedAnnotation, erased))
                    SelectedAnnotation = null;
                if (ReferenceEquals(_dragAnnotation, erased))
                {
                    _dragAnnotation = null;
                    _dragOriginalPosition = null;
                }
                return;
            }
        }
    }

    public void CopySelectedText()
    {
        if (SelectedText is not null)
            CopyToClipboard?.Invoke(SelectedText);
    }

    public void UndoAnnotation(Viewport? vp)
    {
        vp?.Owner.Undo();
        ClearStaleReferences(vp);
    }

    public void RedoAnnotation(Viewport? vp)
    {
        vp?.Owner.Redo();
        ClearStaleReferences(vp);
    }

    /// <summary>
    /// Drops selection/drag references to annotations no longer present in the document —
    /// undo of an AddAnnotationAction (or redo of a removal) can delete the annotation the
    /// handler still points at, leaving stale selection chrome and letting a subsequent
    /// DeleteSelectedAnnotation target an annotation that is not on any page.
    /// </summary>
    private void ClearStaleReferences(Viewport? vp)
    {
        if (vp is null) return;
        if (SelectedAnnotation is not null && !AnnotationExists(vp, SelectedAnnotation))
            SelectedAnnotation = null;
        if (_dragAnnotation is not null && !AnnotationExists(vp, _dragAnnotation))
        {
            _dragAnnotation = null;
            _dragOriginalPosition = null;
        }
    }

    private static bool AnnotationExists(Viewport vp, Annotation annotation)
    {
        foreach (var list in vp.Owner.Annotations.Pages.Values)
            if (list.Contains(annotation))
                return true;
        return false;
    }

    /// <summary>
    /// Delete the currently selected annotation (if any) in browse mode.
    /// Returns true if an annotation was deleted.
    /// </summary>
    public bool DeleteSelectedAnnotation(Viewport? vp)
    {
        if (vp is null || SelectedAnnotation is null) return false;
        var target = SelectedAnnotation;
        SelectedAnnotation = null;
        // A stale selection (annotation already removed, or selected while the focused view sat
        // on a different page) must not reach RemoveAnnotation: it would push a no-op removal
        // action whose Undo restores nothing (or, on the wrong page, misplaces the annotation).
        if (GetCurrentPageAnnotations(vp) is not { } list || !list.Contains(target)) return false;
        vp.Owner.RemoveAnnotation(vp.CurrentPage, target);
        return true;
    }

    // --- Copy / paste ---

    /// <summary>Offset, in points, between a same-page paste and its source (per successive paste).</summary>
    public const float PasteOffset = 10f;

    // In-process clipboard: a clone taken at copy time, so later edits/deletes of the source
    // don't affect it. DocumentController is shared by every document, so this also serves
    // cross-document paste.
    private Annotation? _clipboard;
    private WeakReference<DocumentModel>? _clipboardOwner; // weak: don't pin a closed document
    private int _clipboardPage;
    private int _pasteCount;

    public bool HasAnnotationClipboard => _clipboard is not null;

    /// <summary>
    /// Copy the selected annotation. Returns false (clipboard untouched) when nothing is
    /// selected or the selection is not copyable (text markup, caret).
    /// </summary>
    /// <param name="vp">The source view; lets a later paste onto the same page offset itself from the original.</param>
    public bool CopySelectedAnnotation(Viewport? vp = null)
    {
        if (SelectedAnnotation is not { } sel || !Annotation.IsCopyable(sel)) return false;
        // A stale selection (removed, or on another page than the focused view) isn't copyable.
        if (vp is not null && (GetCurrentPageAnnotations(vp) is not { } onPage || !onPage.Contains(sel))) return false;
        _clipboard = Annotation.CloneForPaste(sel);
        _clipboardOwner = vp is null ? null : new WeakReference<DocumentModel>(vp.Owner);
        _clipboardPage = vp?.CurrentPage ?? -1;
        _pasteCount = 0;
        return true;
    }

    /// <summary>Copy then delete the selection. Returns false (nothing deleted) if it isn't copyable.</summary>
    public bool CutSelectedAnnotation(Viewport? vp)
    {
        if (vp is null || !CopySelectedAnnotation(vp)) return false;
        return DeleteSelectedAnnotation(vp);
    }

    /// <summary>
    /// True when paste would be refused because the view is rotated. Annotation geometry is
    /// stored in the rotation-0 frame, so a host can show a toast instead of guessing why
    /// <see cref="PasteAnnotation"/> returned null.
    /// </summary>
    public static bool IsPasteBlockedByRotation(Viewport? vp) => vp is not null && vp.Owner.ViewRotation != 0;

    /// <summary>
    /// Paste a fresh clone of the clipboard onto <paramref name="vp"/>'s current page, select it,
    /// and return it (null if refused: empty clipboard, no view, rotated view).
    /// With <paramref name="pageX"/>/<paramref name="pageY"/> the bounds' top-left lands there;
    /// otherwise the original position is kept, nudged by <see cref="PasteOffset"/> per paste
    /// when pasting back onto the page it was copied from. The result is clamped into the page.
    /// </summary>
    public Annotation? PasteAnnotation(Viewport? vp, float? pageX = null, float? pageY = null)
    {
        if (vp is null || _clipboard is null || IsPasteBlockedByRotation(vp)) return null;

        var clone = Annotation.CloneForPaste(_clipboard);
        if (AnnotationGeometry.GetAnnotationBounds(clone) is not { } b) return null;

        float dx = 0, dy = 0;
        if (pageX is { } px && pageY is { } py)
        {
            dx = px - b.Left;
            dy = py - b.Top;
        }
        else if (_clipboardOwner is not null && _clipboardOwner.TryGetTarget(out var owner) && ReferenceEquals(vp.Owner, owner) && vp.CurrentPage == _clipboardPage)
        {
            dx = dy = PasteOffset * (_pasteCount + 1);
        }

        float pw = (float)vp.PageWidth, ph = (float)vp.PageHeight;
        if (pw > 0 && ph > 0)
        {
            // Right/bottom first, then left/top, so an oversize annotation pins to the origin.
            if (b.Right + dx > pw) dx = pw - b.Right;
            if (b.Left + dx < 0) dx = -b.Left;
            if (b.Bottom + dy > ph) dy = ph - b.Bottom;
            if (b.Top + dy < 0) dy = -b.Top;
        }

        MoveAnnotation(clone, dx, dy, PositionSnapshot.Capture(clone));

        int page = vp.CurrentPage;
        // CloneForPaste keeps the source's author; a paste is a new annotation by the current user.
        Stamp(clone);
        vp.Owner.AddAnnotation(page, clone);
        if (!vp.Owner.Annotations.Pages.TryGetValue(page, out var list) || !list.Contains(clone))
            return null;

        if (pageX is null) _pasteCount++;
        SelectedAnnotation = clone;
        return clone;
    }

    // --- Browse-mode interaction (select, move, resize) ---

    /// <summary>
    /// Raised when <see cref="HandleBrowsePointerDown"/> selects a text-markup annotation. That
    /// path returns false (the host pans), so the return value alone can't tell a host to
    /// refresh its selection chrome.
    /// </summary>
    public event Action? SelectionChanged;

    /// <summary>
    /// Handle pointer down in browse mode. Returns true if a movable annotation was hit
    /// (caller should not start camera pan). Text markup is selected but returns false.
    /// </summary>
    public bool HandleBrowsePointerDown(Viewport? vp, float pageX, float pageY)
    {
        if (vp is null) return false;
        var list = GetCurrentPageAnnotations(vp);

        // First check resize handles on the selected ink or image
        if (SelectedAnnotation is (FreehandAnnotation or ImageAnnotation) and { } resizable && list is not null)
        {
            var handle = AnnotationGeometry.HitTestResizeHandle(resizable, pageX, pageY);
            if (handle != ResizeHandle.None)
            {
                _resizeHandle = handle;
                _dragStartPageX = pageX;
                _dragStartPageY = pageY;
                var bounds = AnnotationGeometry.GetAnnotationBounds(resizable);
                _resizeStartBounds = bounds ?? RectF.Empty;
                _resizeOriginalPoints = resizable is FreehandAnnotation ink ? [.. ink.Points] : null;
                return true;
            }
        }

        // Hit-test annotations (top to bottom) against what is drawn. A highlight is drawn over the
        // text, so it can still lie on a note or box drawn earlier: movable annotations win over
        // markup, otherwise a select-only highlight would make them unreachable. An image is drawn under
        // everything, so whatever lies on it wins, except markup.
        if (list is not null)
        {
            int hitIndex = -1, imageIndex = -1, markupIndex = -1;
            for (int i = list.Count - 1; i >= 0 && hitIndex < 0; i--)
            {
                if (!AnnotationGeometry.HitTest(list[i], pageX, pageY)) continue;
                if (list[i] is TextMarkupAnnotation) { if (markupIndex < 0) markupIndex = i; }
                else if (list[i] is ImageAnnotation) { if (imageIndex < 0) imageIndex = i; }
                else hitIndex = i;
            }
            if (hitIndex < 0) hitIndex = imageIndex >= 0 ? imageIndex : markupIndex;
            // A selected movable annotation shows its selection box, so anywhere inside that box grabs
            // it; otherwise moving a thin stroke or an outline would mean hitting its line exactly.
            if (hitIndex < 0 && SelectedAnnotation is { } selected and not TextMarkupAnnotation
                && AnnotationGeometry.GetAnnotationBounds(selected) is { } selectedBounds
                && selectedBounds.Inflated(4f, 4f).Contains(pageX, pageY))
                hitIndex = list.IndexOf(selected);

            if (hitIndex >= 0)
            {
                var hit = list[hitIndex];
                var previous = SelectedAnnotation;
                SelectedAnnotation = hit;
                _resizeHandle = ResizeHandle.None;

                // Text markup only means something on the text it was made over: select it
                // (so it can be deleted) but never arm a drag, and let the host pan.
                if (hit is TextMarkupAnnotation)
                {
                    _dragAnnotation = null;
                    _dragOriginalPosition = null;
                    if (!ReferenceEquals(previous, hit)) SelectionChanged?.Invoke();
                    return false;
                }

                _dragAnnotation = hit;
                _dragStartPageX = pageX;
                _dragStartPageY = pageY;
                _dragOriginalPosition = PositionSnapshot.Capture(hit);
                return true;
            }
        }

        // Clicked empty space — deselect
        SelectedAnnotation = null;
        _dragAnnotation = null;
        _resizeHandle = ResizeHandle.None;
        return false;
    }

    /// <summary>
    /// Handle pointer move in browse mode (dragging annotation or resizing).
    /// Returns true if annotations changed.
    /// </summary>
    public bool HandleBrowsePointerMove(float pageX, float pageY)
    {
        if (_resizeHandle != ResizeHandle.None && _resizeOriginalPoints is not null
            && SelectedAnnotation is FreehandAnnotation freehand)
        {
            ResizeFreehand(freehand, pageX, pageY);
            return true;
        }
        if (_resizeHandle != ResizeHandle.None && SelectedAnnotation is ImageAnnotation image)
        {
            ResizeImageAction.Apply(image, AnnotationGeometry.ScaleFromCorner(_resizeStartBounds, _resizeHandle,
                pageX - _dragStartPageX, pageY - _dragStartPageY));
            return true;
        }

        if (_dragAnnotation is null) return false;

        float dx = pageX - _dragStartPageX;
        float dy = pageY - _dragStartPageY;

        MoveAnnotation(_dragAnnotation, dx, dy, _dragOriginalPosition!);
        return true;
    }

    /// <summary>
    /// Handle pointer up in browse mode. Creates undo action if moved/resized.
    /// Returns true if annotations changed.
    /// </summary>
    public bool HandleBrowsePointerUp(Viewport? vp, float pageX, float pageY)
    {
        if (vp is null) return false;

        if (_resizeHandle != ResizeHandle.None && _resizeOriginalPoints is not null
            && SelectedAnnotation is FreehandAnnotation freehand)
        {
            List<PointF> newPoints = [.. freehand.Points];
            if (!PointsEqual(_resizeOriginalPoints, newPoints))
            {
                freehand.ModifiedUtc = DateTimeOffset.UtcNow;
                vp.Owner.PushUndoAction(new ResizeFreehandAction(freehand, _resizeOriginalPoints, newPoints));
            }
            _resizeHandle = ResizeHandle.None;
            _resizeOriginalPoints = null;
            return true;
        }
        if (_resizeHandle != ResizeHandle.None && SelectedAnnotation is ImageAnnotation image)
        {
            _resizeHandle = ResizeHandle.None;
            var box = new RectF(image.X, image.Y, image.X + image.W, image.Y + image.H);
            if (Math.Abs(box.Width - _resizeStartBounds.Width) > 0.1f || Math.Abs(box.Height - _resizeStartBounds.Height) > 0.1f)
            {
                image.ModifiedUtc = DateTimeOffset.UtcNow;
                vp.Owner.PushUndoAction(new ResizeImageAction(image, _resizeStartBounds, box));
            }
            return true;
        }

        if (_dragAnnotation is not null && _dragOriginalPosition is not null)
        {
            var newPosition = PositionSnapshot.Capture(_dragAnnotation);
            float dx = pageX - _dragStartPageX;
            float dy = pageY - _dragStartPageY;
            if (Math.Abs(dx) > 0.5f || Math.Abs(dy) > 0.5f)
            {
                _dragAnnotation.ModifiedUtc = DateTimeOffset.UtcNow;
                vp.Owner.PushUndoAction(new MoveAnnotationAction(_dragAnnotation, _dragOriginalPosition, newPosition));
            }
            _dragAnnotation = null;
            _dragOriginalPosition = null;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Handle click in browse mode on annotations that carry a comment body.
    /// <list type="bullet">
    /// <item>Text note — single click toggles expand/collapse; double click selects and asks the
    /// host to open its edit dialog (<c>Edit</c> is the note).</item>
    /// <item>Text markup (highlight/underline/strike-out/squiggly) — double click selects it and asks
    /// the host to open a comment dialog for it (<c>Edit</c> is the markup); single click is not
    /// handled here (the host's pointer-down path already selected it and panned).</item>
    /// </list>
    /// A note wins over markup under the same point, mirroring the browse pointer-down priority
    /// (markup hit-tests on its union bounds, which can cover a note).
    /// </summary>
    public (bool Handled, Annotation? Edit) HandleBrowseClick(Viewport? vp, float pageX, float pageY, bool isDoubleClick = false)
    {
        if (vp is null) return (false, null);
        var list = GetCurrentPageAnnotations(vp);
        if (list is null) return (false, null);

        TextMarkupAnnotation? markup = null;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (list[i] is TextNoteAnnotation tn && AnnotationGeometry.HitTest(tn, pageX, pageY))
            {
                SelectedAnnotation = tn;
                if (isDoubleClick)
                {
                    tn.IsExpanded = true;
                    return (true, tn);
                }
                tn.IsExpanded = !tn.IsExpanded;
                return (true, null);
            }
            if (markup is null && list[i] is TextMarkupAnnotation m && AnnotationGeometry.HitTest(m, pageX, pageY))
                markup = m;
        }

        if (markup is not null && isDoubleClick)
        {
            SelectedAnnotation = markup;
            return (true, markup);
        }
        return (false, null);
    }

    private static void MoveAnnotation(Annotation annotation, float dx, float dy, PositionSnapshot original)
    {
        switch (annotation)
        {
            case TextNoteAnnotation tn:
                tn.X = original.X + dx;
                tn.Y = original.Y + dy;
                break;
            case FreehandAnnotation f when original.Points is not null:
                for (int i = 0; i < f.Points.Count && i < original.Points.Count; i++)
                    f.Points[i] = new PointF(original.Points[i].X + dx, original.Points[i].Y + dy);
                break;
            // TextMarkupAnnotation is deliberately absent: markup is not movable. (Undo of a
            // MoveAnnotationAction recorded by an older build still goes through PositionSnapshot.)
            case RectAnnotation r:
                r.X = original.X + dx;
                r.Y = original.Y + dy;
                break;
            case CaretAnnotation c:
                c.X = original.X + dx;
                c.Y = original.Y + dy;
                break;
            case FreeTextAnnotation ft:
                ft.X = original.X + dx;
                ft.Y = original.Y + dy;
                break;
            case ImageAnnotation im:
                im.X = original.X + dx;
                im.Y = original.Y + dy;
                break;
        }
    }

    private void ResizeFreehand(FreehandAnnotation freehand, float pageX, float pageY)
    {
        if (_resizeOriginalPoints is null) return;
        var oldBounds = _resizeStartBounds;
        if (!AnnotationGeometry.CanResize(oldBounds)) return;

        var newBounds = AnnotationGeometry.ComputeNewBounds(oldBounds, _resizeHandle, pageX, pageY, _dragStartPageX, _dragStartPageY);

        // Minimum size constraint
        if (newBounds.Width < 10 || newBounds.Height < 10) return;

        // Scale all points proportionally
        for (int i = 0; i < freehand.Points.Count && i < _resizeOriginalPoints.Count; i++)
        {
            var op = _resizeOriginalPoints[i];
            float nx = (op.X - oldBounds.Left) / oldBounds.Width;
            float ny = (op.Y - oldBounds.Top) / oldBounds.Height;
            freehand.Points[i] = new PointF(newBounds.Left + nx * newBounds.Width, newBounds.Top + ny * newBounds.Height);
        }
    }

    private static bool PointsEqual(List<PointF> a, List<PointF> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (Math.Abs(a[i].X - b[i].X) > 0.1f || Math.Abs(a[i].Y - b[i].Y) > 0.1f)
                return false;
        return true;
    }

    /// <summary>Annotations on <paramref name="vp"/>'s current page (issue #74): keyed to the view's
    /// <see cref="Viewport.CurrentPage"/>, reaching the document via <see cref="Viewport.Owner"/>. A
    /// multi-viewport host passes the pane being rendered/hit-tested so it sees its own page's markup.</summary>
    public static List<Annotation>? GetCurrentPageAnnotations(Viewport vp)
    {
        return vp.Owner.Annotations.Pages.TryGetValue(vp.CurrentPage, out var list) ? list : null;
    }

    public static TextNoteAnnotation? FindTextNoteAtPoint(Viewport vp, float pageX, float pageY)
    {
        if (GetCurrentPageAnnotations(vp) is not { } list) return null;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (list[i] is TextNoteAnnotation tn && AnnotationGeometry.HitTest(tn, pageX, pageY))
                return tn;
        }
        return null;
    }

    private static int FindNearestCharIndex(Viewport vp, float pageX, float pageY)
    {
        var pageText = vp.Owner.GetOrExtractText(vp.CurrentPage);
        if (pageText.CharBoxes.Count == 0) return -1;

        float bestDist = float.MaxValue;
        int bestIdx = -1;
        for (int i = 0; i < pageText.CharBoxes.Count; i++)
        {
            var cb = pageText.CharBoxes[i];
            if (cb.Left == 0 && cb.Right == 0 && cb.Top == 0 && cb.Bottom == 0) continue;
            float cx = (cb.Left + cb.Right) / 2;
            float cy = (cb.Top + cb.Bottom) / 2;
            float dist = (cx - pageX) * (cx - pageX) + (cy - pageY) * (cy - pageY);
            if (dist < bestDist) { bestDist = dist; bestIdx = i; }
        }
        return bestIdx;
    }

    /// <summary>True for the drag-over-text markup tools that share the Highlight
    /// selection→rects pipeline (Highlight/Underline/StrikeOut/Squiggly).</summary>
    public static bool IsTextMarkupTool(AnnotationTool tool) => tool is
        AnnotationTool.Highlight or AnnotationTool.Underline or
        AnnotationTool.StrikeOut or AnnotationTool.Squiggly;

    /// <summary>
    /// Builds the concrete <see cref="TextMarkupAnnotation"/> for a markup tool over the
    /// given selection rects. The four drag-over-text tools differ only in the subtype
    /// instantiated here — geometry, colour, and opacity are shared.
    /// </summary>
    public static TextMarkupAnnotation CreateTextMarkup(
        AnnotationTool tool, List<HighlightRect> rects, string color, float opacity)
    {
        TextMarkupAnnotation markup = tool switch
        {
            AnnotationTool.Underline => new UnderlineAnnotation(),
            AnnotationTool.StrikeOut => new StrikeOutAnnotation(),
            AnnotationTool.Squiggly => new SquigglyAnnotation(),
            _ => new HighlightAnnotation(),
        };
        markup.Rects = rects;
        markup.Color = color;
        markup.Opacity = opacity;
        return markup;
    }

    /// <summary>Normalises a drag (anchor → current pointer) into a top-left box (X, Y, W, H).</summary>
    private static (float X, float Y, float W, float H) NormalizeBox(float ax, float ay, float bx, float by)
        => (Math.Min(ax, bx), Math.Min(ay, by), Math.Abs(bx - ax), Math.Abs(by - ay));

    public static List<HighlightRect> BuildHighlightRects(PageText pageText, int charStart, int charLength)
    {
        var rects = new List<HighlightRect>();
        foreach (var (l, t, r, b) in MergeCharBoxesIntoLines(pageText, charStart, charLength))
            rects.Add(new HighlightRect(l - 1, t, r - l + 2, b - t));
        return rects;
    }

    private static IEnumerable<(float Left, float Top, float Right, float Bottom)> MergeCharBoxesIntoLines(
        PageText pageText, int charStart, int charLength)
    {
        if (pageText.CharBoxes.Count == 0) yield break;

        int end = Math.Min(charStart + charLength, pageText.CharBoxes.Count);
        float curLeft = 0, curTop = 0, curRight = 0, curBottom = 0;
        bool hasRect = false;

        // Group characters into one rect per visual line by VERTICAL OVERLAP with the running
        // line band, not by top-equality. Ascenders/capitals (l, h, T) sit several px above
        // x-height letters (a, o, e) — more than a fixed top threshold — so a top-equality test
        // fragmented one line into per-ascender rects, which made authored Underline/StrikeOut/
        // Squiggly draw a ragged, jumping baseline (issue #37). Overlap keeps the whole line as
        // a single band (top = min, bottom = max); the next line sits below the band past its
        // leading gap, so it correctly starts a fresh rect.
        for (int i = charStart; i < end; i++)
        {
            var cb = pageText.CharBoxes[i];
            if (cb.Left == 0 && cb.Right == 0 && cb.Top == 0 && cb.Bottom == 0) continue;

            // A box with no height is a space (PDFium gives most of them one on the baseline). It
            // overlaps nothing when the line has no descender, so it must not start a rect (#259).
            if (cb.Bottom <= cb.Top) continue;

            if (!hasRect)
            {
                curLeft = cb.Left; curTop = cb.Top; curRight = cb.Right; curBottom = cb.Bottom;
                hasRect = true;
            }
            else if (cb.Top < curBottom && cb.Bottom > curTop) // overlaps the current line band
            {
                curLeft = Math.Min(curLeft, cb.Left);
                curRight = Math.Max(curRight, cb.Right);
                curTop = Math.Min(curTop, cb.Top);
                curBottom = Math.Max(curBottom, cb.Bottom);
            }
            else
            {
                yield return (curLeft, curTop, curRight, curBottom);
                curLeft = cb.Left; curTop = cb.Top; curRight = cb.Right; curBottom = cb.Bottom;
            }
        }

        if (hasRect)
            yield return (curLeft, curTop, curRight, curBottom);
    }
}
