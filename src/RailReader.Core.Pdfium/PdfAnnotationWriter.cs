using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using RailReader.Core.Models;
using static RailReader.Core.Services.PdfiumNative;

namespace RailReader.Core.Services;

/// <summary>
/// Writes Core annotations into a PDF as native PDF annotation objects.
///
/// <para><b>Coordinates:</b> Core annotations are in page-point space (top-left
/// origin, Y-down); these helpers convert to PDF user space (bottom-left, Y-up)
/// via <see cref="PageTransform.PageToPdf"/>, the inverse of
/// <see cref="PdfAnnotationReader"/>.</para>
///
/// <para><see cref="AddAuthoredAnnotations"/> performs an <b>in-place</b>
/// write: it loads the existing document, appends the RailReader-authored
/// annotations, and saves via <c>FPDF_SaveAsCopy</c> — preserving
/// the document's existing /Annots, AcroForm, and any digital signatures. This is
/// the opposite of <see cref="AnnotationExportService"/>, which bakes a flattened
/// copy into a new document.</para>
///
/// <para>The per-annotation writer (<see cref="WriteAnnotationToPage"/>) is shared
/// with the export path so there is a single source of truth for the geometry and
/// metadata mapping.</para>
/// </summary>
public sealed class PdfAnnotationWriter
{
    private const float StickyNoteSize = 24f;

    /// <summary>
    /// Appends every RailReader-authored annotation (<see cref="AnnotationSource.RailReader"/>)
    /// from <paramref name="annotations"/> into the existing PDF and returns the updated
    /// bytes (a full rewrite that preserves the document's existing content). In-PDF annotations are left untouched.
    /// </summary>
    /// <remarks>
    /// This method only <i>adds</i> authored annotations; it does not reconcile
    /// edits/deletes of existing in-PDF annotations and does not mark the written
    /// annotations as persisted — so it is not idempotent across repeated calls.
    /// For edit/delete-by-/NM reconciliation and idempotent saves use
    /// <see cref="WriteReconciled"/>.
    /// </remarks>
    public byte[] AddAuthoredAnnotations(byte[] pdfBytes, AnnotationFile annotations, string? password = null)
    {
        lock (PdfiumGate.Lock)
        {
            PdfiumResolver.EnsureLibraryInitialized();

            var pinned = GCHandle.Alloc(pdfBytes, GCHandleType.Pinned);
            try
            {
                var doc = LoadDocumentChecked(pinned.AddrOfPinnedObject(), pdfBytes.Length, password);
                if (doc == IntPtr.Zero)
                    throw new InvalidOperationException("Failed to load PDF via PDFium");

                try
                {
                    int pageCount = FPDF_GetPageCount(doc);
                    foreach (var (pageIndex, list) in annotations.Pages)
                    {
                        if (pageIndex < 0 || pageIndex >= pageCount) continue;

                        var authored = list.Where(a => a.Source != AnnotationSource.InPdf).ToList();
                        if (authored.Count == 0) continue;

                        var page = FPDF_LoadPage(doc, pageIndex);
                        if (page == IntPtr.Zero) continue;
                        try
                        {
                            var tx = GetPageTransform(page);
                            foreach (var ann in authored)
                                WriteAnnotationToPage(doc, page, ann, tx);
                        }
                        finally
                        {
                            FPDF_ClosePage(page);
                        }
                    }

                    return SaveDocumentBytes(doc);
                }
                finally
                {
                    FPDF_CloseDocument(doc);
                }
            }
            finally
            {
                pinned.Free();
            }
        }
    }

    /// <summary>
    /// Reconciles the PDF's managed annotations to match <paramref name="file"/>,
    /// keyed by <see cref="Annotation.NativeId"/> (/NM), and returns the updated bytes. Idempotent and lossless for unchanged annotations:
    /// <list type="bullet">
    /// <item><b>Add</b> — annotations without a /NM are created; a fresh /NM is minted and
    /// written back into <paramref name="file"/> (<see cref="AnnotationSource.InPdf"/>), so
    /// a subsequent save recognises them and does not duplicate.</item>
    /// <item><b>Delete</b> — managed PDF annotations whose /NM is no longer present in
    /// <paramref name="file"/> are removed.</item>
    /// <item><b>Edit</b> — matched annotations are compared by value; unchanged ones are left
    /// completely untouched (preserving Acrobat /RC, /AP, etc.); changed rect-based ones are
    /// updated in place; changed text-markup/ink ones are deleted and recreated with the
    /// same /NM.</item>
    /// </list>
    /// <para><b>Replies:</b> <see cref="Annotation.InReplyTo"/> is written as <c>/IRT</c> + <c>/RT /R</c>
    /// by a raw-PDF post-pass (<see cref="PdfReplyLinker"/>) because PDFium cannot store an indirect
    /// reference. Links that already match are left alone; changed or stale ones (re-parented, parent
    /// deleted or recreated) are rewritten; a parent absent from the document drops the link rather
    /// than leave it dangling.</para>
    /// <b>Mutates</b> <paramref name="file"/> by back-filling /NM and Source on newly persisted
    /// annotations. Caret annotations are created only when the post-pass runs and the document is
    /// unencrypted or AES-256 encrypted (<see cref="CaretAnnotation"/>). Only pages present in <paramref name="file"/> are
    /// visited.
    /// </summary>
    public byte[] WriteReconciled(byte[] pdfBytes, AnnotationFile file, string? password = null)
    {
        // A caret is only written when the post-pass runs, so if it backs off, a caret the first
        // attempt marked persisted is not in the retry's output: put back how it stood.
        var carets = file.Pages.Values.SelectMany(l => l).OfType<CaretAnnotation>()
            .Select(c => (Caret: c, c.Source, c.NativeId)).ToList();
        var linked = WriteReconciledCore(pdfBytes, file, password, withLinks: true);
        if (linked is not null) return linked;
        foreach (var (caret, source, id) in carets) (caret.Source, caret.NativeId) = (source, id);
        // The linker could not finish (and so could not strip its marker keys). PDFium can't remove a
        // key, so redo the save from the original bytes without tagging anything: no links this time,
        // but no junk in the user's PDF either. `file` already carries the minted /NM values, so the
        // second pass reconciles to the same document.
        return WriteReconciledCore(pdfBytes, file, password, withLinks: false)!;
    }

    /// <returns>The saved bytes, or null when <paramref name="withLinks"/> was requested, needed, and
    /// <see cref="PdfReplyLinker"/> backed off.</returns>
    private byte[]? WriteReconciledCore(byte[] pdfBytes, AnnotationFile file, string? password, bool withLinks)
    {
        lock (PdfiumGate.Lock)
        {
            PdfiumResolver.EnsureLibraryInitialized();

            var pinned = GCHandle.Alloc(pdfBytes, GCHandleType.Pinned);
            try
            {
                var doc = LoadDocumentChecked(pinned.AddrOfPinnedObject(), pdfBytes.Length, password);
                if (doc == IntPtr.Zero)
                    throw new InvalidOperationException("Failed to load PDF via PDFium");

                try
                {
                    int pageCount = FPDF_GetPageCount(doc);
                    var recreated = new HashSet<string>(StringComparer.Ordinal);
                    var written = new HashSet<string>(StringComparer.Ordinal);
                    // Carets need the post-pass (see CaretAnnotation); without it none are created. Nor in a
                    // file encrypted before AES-256 (security handler revision < 5): the post-pass can't
                    // encrypt an appearance stream there (Poppler then draws nothing) or promote the caret
                    // (PyMuPDF then sees nothing). AES-256 shares one key across the file, which the post-pass
                    // recovers from the password.
                    int revision = FPDF_GetSecurityHandlerRevision(doc);
                    bool drawable = revision == -1 || revision >= 5;
                    var carets = withLinks && drawable ? new Dictionary<string, CaretRetype>(StringComparer.Ordinal) : null;
                    var plan = withLinks ? new ReplyLinkPlan { Password = password } : null;
                    bool deleted = false;
                    foreach (var pageIndex in file.Pages.Keys.Where(k => k >= 0 && k < pageCount).OrderBy(k => k))
                    {
                        var page = FPDF_LoadPage(doc, pageIndex);
                        if (page == IntPtr.Zero) continue;
                        try
                        {
                            deleted |= ReconcilePage(doc, page, file.Pages[pageIndex], recreated, written, carets, plan);
                        }
                        finally
                        {
                            FPDF_ClosePage(page);
                        }
                    }

                    // Links only matter when a reply exists in the model, or the file carries an /IRT that
                    // might now be stale; promotion only when something was written. Otherwise skip the
                    // extra passes over every annotated page.
                    // Any change at all (a deletion too) is the save that repairs older direct entries (#186).
                    if (plan is not null) plan.Sweep = deleted || written.Count > 0;
                    var links = plan is not null
                        ? PlanPostPass(plan, doc, pageCount, file, recreated, written, MayNeedLinks(pdfBytes, file), carets)
                        : new ReplyLinkPlan();
                    ExtraPagesSearched = links.ExtraPagesSearched;
                    var saved = SaveDocumentBytes(doc);
                    return links.IsEmpty ? saved : LinkApplier(saved, links);
                }
                finally
                {
                    FPDF_CloseDocument(doc);
                }
            }
            finally
            {
                pinned.Free();
            }
        }
    }

    /// <param name="written">Receives the /NM of every annotation this pass created, recreated or edited,
    /// so <see cref="PlanPostPass"/> can have the ones PDFium left as direct dictionaries promoted.</param>
    /// <param name="carets">Receives the carets to draw, by /NM, for the post-pass: placeholders to retype
    /// and other producers' carets to recolour. Null when no appearance can be written (no post-pass, or
    /// an encryption it can't write into), in which case carets are neither created nor recoloured.</param>
    /// <param name="plan">The post-pass plan (null when there is none), to which links that only this
    /// pass can see are added: a recreated reply's link to a parent the model can't name.</param>
    /// <returns>True when an annotation was deleted from the page for good (not to be recreated).</returns>
    private static bool ReconcilePage(IntPtr doc, IntPtr page, List<Annotation> desired, HashSet<string> recreated,
        HashSet<string> written, Dictionary<string, CaretRetype>? carets, ReplyLinkPlan? plan)
    {
        var tx = GetPageTransform(page);

        var desiredByNm = new Dictionary<string, Annotation>(StringComparer.Ordinal);
        var desiredNew = new List<Annotation>();
        foreach (var a in desired)
        {
            if (string.IsNullOrEmpty(a.NativeId)) desiredNew.Add(a);
            else desiredByNm[a.NativeId!] = a;
        }

        var toDelete = new List<int>();
        var recreate = new List<Annotation>();
        var inPlace = new List<(int Index, Annotation Ann)>();
        var recolor = new HashSet<string>(StringComparer.Ordinal);
        var matched = new HashSet<string>(StringComparer.Ordinal);
        var strokes = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        bool removed = false;

        int count = FPDFPage_GetAnnotCount(page);
        for (int i = 0; i < count; i++)
        {
            var annot = FPDFPage_GetAnnot(page, i);
            if (annot == IntPtr.Zero) continue;
            try
            {
                if (!IsManagedSubtype(FPDFAnnot_GetSubtype(annot))) continue;

                var nm = ReadAnnotString(annot, "NM");
                if (string.IsNullOrEmpty(nm)) continue; // unidentifiable — never touch

                if (!desiredByNm.TryGetValue(nm!, out var want))
                {
                    // The caller never saw an annotation the reader skips, so its absence is no deletion.
                    if (!PdfAnnotationReader.IsSurfaced(annot)) continue;
                    toDelete.Add(i); // removed from the model → delete from the PDF
                    removed = true;
                    continue;
                }

                matched.Add(nm!);
                var current = PdfAnnotationReader.ReadSingle(annot, tx);
                if (current is not null && AnnotationEquivalence.ContentEquivalent(current, want)
                    && AnnotationEquivalence.MetadataEquivalent(current, want))
                    continue; // unchanged → leave the original annotation untouched

                // A caret whose colour or box changed is recreated, so its appearance stream is redrawn
                // — but only when that loses nothing: a post-pass will run (it writes the appearance), and
                // the caret carries nothing a recreation would drop (another producer's /RD, /RC, /Popup,
                // /Sy /P). Anything else is edited in place, which keeps every other key.
                // Markup or ink with no geometry to write (a highlight without /QuadPoints) can't be
                // recreated — deleting it would be all that happened — so it is edited in place too.
                if ((want is TextMarkupAnnotation or FreehandAnnotation or RectAnnotation && HasGeometry(want))
                    || (want is ImageAnnotation { Data.Length: > 0 } wi && current is ImageAnnotation ci && !SameBox(ci, wi))
                    || (want is CaretAnnotation wc && carets is not null && current is CaretAnnotation cc
                        && CaretAppearanceChanged(cc, wc) && CaretIsPlain(annot)))
                {
                    // Quad/ink geometry, and Rect fill — which can't be cleared in place since
                    // PDFium can't remove /IC — are handled by delete + recreate (same /NM).
                    toDelete.Add(i);
                    recreate.Add(want);
                    if (want is FreehandAnnotation { StrokeLengths: null }) strokes[nm!] = PdfAnnotationReader.ReadInkStrokeLengths(annot);
                    // Recreating drops /IRT. A link to a parent the model can name is rewritten from the
                    // model; one to a parent with no /NM can only be carried over from here.
                    if (plan is not null && string.IsNullOrEmpty(want.InReplyTo)) CarryUnnamedParentLink(annot, nm!, plan);
                }
                else
                {
                    inPlace.Add((i, want)); // rect-based → modify in place, preserving other keys
                    // PDFium won't set /C over an /AP, so another producer's caret is recoloured by the
                    // post-pass, which replaces its colour and appearance and keeps everything else.
                    if (want is CaretAnnotation wantCaret && carets is not null && current is CaretAnnotation cur
                        && CaretColorChanged(cur, wantCaret) && ReadAnnotString(annot, "Sy") is not "P")
                        recolor.Add(nm!);
                }
            }
            finally
            {
                FPDFPage_CloseAnnot(annot);
            }
        }

        // Desired annotations with a /NM that isn't in the PDF (e.g. migrated) → create with that /NM.
        foreach (var (nm, want) in desiredByNm)
            if (!matched.Contains(nm)) recreate.Add(want);

        // A recreated annotation is a new object, so any /IRT that pointed at the old one now dangles.
        foreach (var ann in recreate)
            if (!string.IsNullOrEmpty(ann.NativeId)) recreated.Add(ann.NativeId!);

        // In-place edits first (indices are still valid)…
        foreach (var (index, ann) in inPlace)
        {
            var annot = FPDFPage_GetAnnot(page, index);
            if (annot == IntPtr.Zero) continue;
            try { EditRectBasedInPlace(annot, ann, tx); }
            finally { FPDFPage_CloseAnnot(annot); }
            written.Add(ann.NativeId!);
            if (ann is CaretAnnotation c && recolor.Contains(c.NativeId!))
                carets![c.NativeId!] = CaretDrawing(c, tx) with { Recolor = true };
        }

        // …then deletions, descending so earlier indices stay valid…
        foreach (var index in toDelete.OrderByDescending(x => x))
            FPDFPage_RemoveAnnot(page, index);

        // …then additions: new authored (mint /NM, mark persisted) and recreated edits.
        foreach (var ann in desiredNew)
        {
            // An in-PDF annotation with no /NM is already in the document but unidentifiable;
            // re-creating it would duplicate it. Leave it untouched.
            if (ann.Source == AnnotationSource.InPdf) continue;

            ann.NativeId = Guid.NewGuid().ToString();
            // Only mark it persisted if an annotation was actually written — empty-geometry
            // annots (0 rects / 0 ink points) and Carets write nothing, and must NOT be
            // flagged InPdf or they'd be lost from both the PDF and the sidecar.
            if (WriteAnnotationToPage(doc, page, ann, tx, carets))
            {
                ann.Source = AnnotationSource.InPdf;
                ann.WrittenByRailReader = true;   // ShouldMark held: it wasn't in the PDF yet
                written.Add(ann.NativeId);
            }
            else
                ann.NativeId = null;
        }
        foreach (var ann in recreate)
        {
            // Same rule as a brand-new annotation: once actually written, it is persisted. Edits of an
            // annotation already in the PDF are InPdf anyway; this covers one that arrived with an id
            // but no PDF counterpart (migrated from the sidecar, or given an id by AddReply). A write
            // that produces nothing (empty geometry) must not be flagged, or it would be lost.
            bool marked = ShouldMark(ann);   // before Source flips to InPdf
            bool wrote = ann is FreehandAnnotation ink
                ? WriteInk(page, ink, tx, strokes.GetValueOrDefault(ink.NativeId!))
                : WriteAnnotationToPage(doc, page, ann, tx, carets);
            if (wrote)
            {
                ann.Source = AnnotationSource.InPdf;
                ann.WrittenByRailReader = marked;
                if (!string.IsNullOrEmpty(ann.NativeId)) written.Add(ann.NativeId!);
            }
        }
        return removed;
    }

    /// <summary>
    /// Before <paramref name="annot"/> (a reply about to be deleted and recreated) loses its /IRT: when
    /// that points at an annotation with no /NM — which the model can't name, so would never restore —
    /// marks the parent now, through the link itself, and plans the link from the recreated reply to it.
    /// </summary>
    private static void CarryUnnamedParentLink(IntPtr annot, string childNm, ReplyLinkPlan plan)
    {
        if (!FPDFAnnot_HasKey(annot, "IRT")) return;
        var parent = FPDFAnnot_GetLinkedAnnot(annot, "IRT");
        if (parent == IntPtr.Zero) return;
        try
        {
            if (!string.IsNullOrEmpty(ReadAnnotString(parent, "NM"))) return;
            // A name no /NM can collide with, unique within the plan.
            int marker = plan.MarkerFor("\u0001irt:" + plan.Carried.Count.ToString(CultureInfo.InvariantCulture));
            SetString(parent, plan.KeyFor(marker), "1");
            var type = string.Equals(ReadAnnotString(annot, "RT"), "Group", StringComparison.Ordinal)
                ? AnnotationReplyType.Group : AnnotationReplyType.Reply;
            plan.Carried.Add((childNm, marker, type));
        }
        finally
        {
            FPDFPage_CloseAnnot(parent);
        }
    }

    /// <summary>What the post-pass needs to draw <paramref name="c"/>: its /Rect size in user space, colour,
    /// opacity and the page's rotation (the appearance turns with the page).</summary>
    private static CaretRetype CaretDrawing(CaretAnnotation c, in PageTransform tx)
    {
        var color = ResolveColor(c);
        var rect = BoxRect(c.X, c.Y, c.W, c.H, tx);
        // A NoRotate annotation (another producer's) is not turned with the page, so neither is its drawing.
        int rotation = (c.Flags & FPDF_ANNOT_FLAG_NOROTATE) != 0 ? 0 : tx.Rotation;
        return new CaretRetype(rect.Right - rect.Left, rect.Top - rect.Bottom,
            color.R / 255f, color.G / 255f, color.B / 255f, rotation, Alpha: color.A / 255f);
    }

    /// <summary>How many pages outside the model the last save loaded to find a reply's parent; for tests.</summary>
    internal int ExtraPagesSearched { get; private set; }

    /// <summary>The post-pass that writes the links; a seam so tests can force its back-off path.</summary>
    internal Func<byte[], ReplyLinkPlan, byte[]?> LinkApplier { get; set; } = PdfReplyLinker.Apply;

    private static readonly byte[] IrtKey = "/IRT"u8.ToArray();

    private static bool MayNeedLinks(byte[] pdfBytes, AnnotationFile file)
        => file.Pages.Values.Any(l => l.Any(a => !string.IsNullOrEmpty(a.InReplyTo)))
           || pdfBytes.AsSpan().IndexOf(IrtKey) >= 0;

    /// <summary>
    /// Works out what <see cref="PdfReplyLinker"/> must do to the saved bytes, and tags each annotation
    /// involved with a throw-away marker key so the linker can find its object (PDFium exposes no object
    /// numbers). Two jobs:
    /// <list type="bullet">
    /// <item><b>Links</b> (when <paramref name="needLinks"/>) — annotations whose <c>/IRT</c> must be set,
    /// changed or cleared. Ones whose link already matches are not tagged.</item>
    /// <item><b>Promotion</b> — every annotation this save wrote (<paramref name="written"/>). PDFium before
    /// 162 puts what it creates into <c>/Annots</c> as a direct dictionary, but ISO 32000 requires indirect
    /// references there, and some readers (PyMuPDF's <c>page.annots()</c>) don't see direct ones at all. The linker moves
    /// any that are direct into objects of their own — and, while it is at it, every other direct
    /// <c>/Annots</c> entry in the document (#186), which it finds itself without markers.</item>
    /// </list>
    /// An ordinary re-save that writes nothing therefore appends nothing.
    /// </summary>
    private static ReplyLinkPlan PlanPostPass(ReplyLinkPlan plan, IntPtr doc, int pageCount, AnnotationFile file,
        HashSet<string> recreated, HashSet<string> written, bool needLinks, Dictionary<string, CaretRetype>? carets)
    {
        if (!needLinks && written.Count == 0) return plan;
        var byNm = new Dictionary<string, Annotation>(StringComparer.Ordinal);
        foreach (var a in file.Pages.Values.SelectMany(l => l))
            if (!string.IsNullOrEmpty(a.NativeId)) byNm.TryAdd(a.NativeId!, a);
        if (byNm.Count == 0) return plan;

        var pages = file.Pages.Keys.Where(k => k >= 0 && k < pageCount).OrderBy(k => k).ToList();
        var present = new HashSet<string>(StringComparer.Ordinal);
        var needs = new List<(string Child, string? Parent, bool HasLink, AnnotationReplyType Type)>();

        ForEachManagedAnnot(doc, pages, (annot, nm) =>
        {
            present.Add(nm);
            if (!needLinks || !byNm.TryGetValue(nm, out var ann)) return;

            string? parent = !string.IsNullOrEmpty(ann.InReplyTo) && ann.InReplyTo != nm ? ann.InReplyTo : null;
            bool has = FPDFAnnot_HasKey(annot, "IRT");
            string? actual = null;
            bool linkedManaged = false, linkedFound = false;
            if (has)
            {
                var linked = FPDFAnnot_GetLinkedAnnot(annot, "IRT");
                if (linked != IntPtr.Zero)
                {
                    linkedFound = true;
                    try
                    {
                        actual = ReadAnnotString(linked, "NM");
                        linkedManaged = IsManagedSubtype(FPDFAnnot_GetSubtype(linked)) && PdfAnnotationReader.IsSurfaced(linked);
                    }
                    finally { FPDFPage_CloseAnnot(linked); }
                }
            }
            var type = ann.ReplyType;
            bool sameType = (type == AnnotationReplyType.Group)
                == string.Equals(ReadAnnotString(annot, "RT"), "Group", StringComparison.Ordinal);

            bool consistent;
            if (parent is not null && byNm.ContainsKey(parent))
                consistent = actual == parent && sameType && !recreated.Contains(parent);
            else if (parent is not null && linkedFound && linkedManaged)
            {
                // The link points at an annotation of a subtype the model holds, yet the model doesn't
                // hold it: it was deleted. The link is stale.
                needs.Add((nm, null, has, type));
                return;
            }
            else if (parent is not null)
                // The parent is in the PDF but not in the model — a subtype the reader doesn't model
                // (Circle, Stamp, Line, …). A link already there is right; a missing one (the child was
                // just recreated, which drops /IRT) is restored against the parent found on the page.
                consistent = has && actual == parent && sameType;
            else
                // No parent in the model. Only a link to an annotation the model owns is stale (that
                // parent was deleted or the reply unlinked); one to something the model can't see — an
                // unmodelled subtype, or an annotation with no /NM to name it by — is left alone.
                consistent = !has || (linkedFound && (!linkedManaged || string.IsNullOrEmpty(actual)));
            if (!consistent) needs.Add((nm, parent, has, type));
        });

        // Links carried over by ReconcilePage: their parents are marked already, the children below. A
        // child that wasn't written gets no link; its parent's marker is still stripped, since the
        // linker runs whenever a marker was handed out.
        foreach (var (child, parentMarker, type) in plan.Carried)
            if (present.Contains(child)) plan.Links.Add((plan.MarkerFor(child), parentMarker, type));

        // Parents the model names but does not hold, looked up among every annotation on the pages — then,
        // for any still missing, on the document's other pages (a page with no annotation the model holds
        // is not in the model at all). That wider search is only for a reply this save recreated, which
        // has just lost its link: a reply naming a parent that is gone for good would otherwise have
        // every page of the document loaded on every save, looking for it.
        var unmodelled = new HashSet<string>(StringComparer.Ordinal);
        var markPages = new List<int>(pages);
        var wanted = needs.Where(n => n.Parent is not null && !byNm.ContainsKey(n.Parent)).Select(n => n.Parent!).ToHashSet();
        if (wanted.Count > 0)
            ForEachManagedAnnot(doc, pages, (_, nm) => { if (wanted.Contains(nm)) unmodelled.Add(nm); }, managedOnly: false);
        var farWanted = needs.Where(n => n.Parent is not null && wanted.Contains(n.Parent) && !unmodelled.Contains(n.Parent)
                                         && recreated.Contains(n.Child))
            .Select(n => n.Parent!).ToHashSet();
        if (farWanted.Count > 0)
        {
            var modelPages = pages.ToHashSet();
            foreach (var other in Enumerable.Range(0, pageCount).Where(p => !modelPages.Contains(p)))
            {
                bool found = false;
                plan.ExtraPagesSearched++;
                ForEachManagedAnnot(doc, [other], (_, nm) =>
                {
                    if (farWanted.Remove(nm) && unmodelled.Add(nm)) found = true;
                }, managedOnly: false);
                if (found) markPages.Add(other);
                if (farWanted.Count == 0) break;
            }
        }

        foreach (var (child, parent, hasLink, type) in needs)
        {
            // A parent that was never written (empty geometry, a caret with no post-pass) is an orphan.
            string? target = parent is not null && (present.Contains(parent) || unmodelled.Contains(parent)) ? parent : null;
            // Nothing to clear and nowhere to point: leave the child alone. Nor is a link cleared for want
            // of an unmodelled parent that wasn't found — the reader named it, so it is somewhere.
            if (target is null && (!hasLink || (parent is not null && !byNm.ContainsKey(parent)))) continue;
            plan.Links.Add((plan.MarkerFor(child), target is null ? -1 : plan.MarkerFor(target), type));
        }
        foreach (var (nm, retype) in (carets ?? []).OrderBy(c => c.Key, StringComparer.Ordinal))
            if (present.Contains(nm)) plan.Retype[plan.MarkerFor(nm)] = retype;
        // Sorted so the promoted objects are numbered the same way on every run.
        foreach (var nm in written.Where(present.Contains).Order(StringComparer.Ordinal))
            plan.Promote.Add(plan.MarkerFor(nm));
        if (plan.MarkerCount == 0) return plan; // nothing to tag (a sweep alone needs no markers)

        // Every subtype: a parent the model doesn't hold may need a marker too.
        ForEachManagedAnnot(doc, markPages, (annot, nm) =>
        {
            int marker = plan.TryGetMarker(nm);
            if (marker >= 0) SetString(annot, plan.KeyFor(marker), "1");
        }, managedOnly: false);
        return plan;
    }

    /// <param name="managedOnly">Visit only the subtypes the reconciler manages (default); false visits
    /// every annotation that has an /NM.</param>
    private static void ForEachManagedAnnot(IntPtr doc, List<int> pages, Action<IntPtr, string> visit, bool managedOnly = true)
    {
        foreach (var pageIndex in pages)
        {
            var page = FPDF_LoadPage(doc, pageIndex);
            if (page == IntPtr.Zero) continue;
            try
            {
                int count = FPDFPage_GetAnnotCount(page);
                for (int i = 0; i < count; i++)
                {
                    var annot = FPDFPage_GetAnnot(page, i);
                    if (annot == IntPtr.Zero) continue;
                    try
                    {
                        if (managedOnly && !IsManagedSubtype(FPDFAnnot_GetSubtype(annot))) continue;
                        var nm = ReadAnnotString(annot, "NM");
                        if (!string.IsNullOrEmpty(nm)) visit(annot, nm!);
                    }
                    finally
                    {
                        FPDFPage_CloseAnnot(annot);
                    }
                }
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }
    }

    private static bool SameBox(ImageAnnotation a, ImageAnnotation b)
        => MathF.Abs(a.X - b.X) <= 0.01f && MathF.Abs(a.Y - b.Y) <= 0.01f && MathF.Abs(a.W - b.W) <= 0.01f && MathF.Abs(a.H - b.H) <= 0.01f;

    /// <summary>The colour, opacity or box differ — what a caret's appearance stream depends on.</summary>
    private static bool CaretAppearanceChanged(CaretAnnotation current, CaretAnnotation want)
    {
        static bool Near(float a, float b) => MathF.Abs(a - b) <= 0.75f;
        return CaretColorChanged(current, want)
               || !Near(current.X, want.X) || !Near(current.Y, want.Y) || !Near(current.W, want.W) || !Near(current.H, want.H);
    }

    /// <summary>The colour or opacity differ — what a recolour redraws.</summary>
    private static bool CaretColorChanged(CaretAnnotation current, CaretAnnotation want)
        => !string.Equals(current.Color, want.Color, StringComparison.OrdinalIgnoreCase)
           || MathF.Abs(current.Opacity - want.Opacity) > 0.01f;

    /// <summary>
    /// A caret with nothing a delete + recreate would lose: no /RD, /RC or /Popup and no symbol other
    /// than /None — the shape RailReader writes. Acrobat's carets typically fail this.
    /// </summary>
    private static bool CaretIsPlain(IntPtr annot)
        => !FPDFAnnot_HasKey(annot, "RD") && !FPDFAnnot_HasKey(annot, "RC") && !FPDFAnnot_HasKey(annot, "Popup")
           && ReadAnnotString(annot, "Sy") is null or "None";

    /// <summary>False for markup without rects and ink without points, for which
    /// <see cref="WriteAnnotationToPage"/> writes nothing.</summary>
    private static bool HasGeometry(Annotation ann) => ann switch
    {
        TextMarkupAnnotation m => m.Rects.Count > 0,
        FreehandAnnotation f => f.Points.Count > 0,
        _ => true,
    };

    private static bool IsManagedSubtype(int subtype) => subtype is
        FPDF_ANNOT_TEXT or FPDF_ANNOT_FREETEXT or FPDF_ANNOT_SQUARE or
        FPDF_ANNOT_HIGHLIGHT or FPDF_ANNOT_UNDERLINE or FPDF_ANNOT_SQUIGGLY or
        FPDF_ANNOT_STRIKEOUT or FPDF_ANNOT_CARET or FPDF_ANNOT_INK or FPDF_ANNOT_STAMP;

    /// <summary>
    /// In-place edit for rect-based annotations that PDFium can't (or shouldn't) recreate —
    /// Text (sticky), Caret (another producer's, or any in a file without the post-pass), and FreeText — preserving their other keys.
    /// Rect/markup/ink changes go through delete+recreate instead, except markup and ink with no geometry
    /// to write (<see cref="HasGeometry"/>), whose /Rect stays as it is.
    /// </summary>
    private static void EditRectBasedInPlace(IntPtr annot, Annotation ann, in PageTransform tx)
    {
        FsRectF? rect = ann switch
        {
            TextNoteAnnotation tn => StickyRect(tn.X, tn.Y, tx),
            CaretAnnotation c => BoxRect(c.X, c.Y, c.W, c.H, tx),
            FreeTextAnnotation ft => BoxRect(ft.X, ft.Y, ft.W, ft.H, tx),
            // Only with a picture that couldn't be read, or its box would be redrawn by recreating it: a
            // viewer fits the appearance to the new /Rect.
            ImageAnnotation { Data.Length: 0 } im => BoxRect(im.X, im.Y, im.W, im.H, tx),
            _ => null,
        };
        if (rect is { } r) FPDFAnnot_SetRect(annot, ref r);

        // Re-apply appearance so a colour/size edit isn't dropped. FreeText's colour and
        // size live in /DA (setting /C would paint an opaque background box); every other
        // rect-based subtype carries its colour in /C.
        if (ann is FreeTextAnnotation ft2)
        {
            SetString(annot, "DA", BuildFreeTextDa(ft2));
        }
        else if (ann is not ImageAnnotation)
        {
            var color = ResolveColor(ann);
            FPDFAnnot_SetColor(annot, FPDFANNOT_COLORTYPE_COLOR, color.R, color.G, color.B, color.A);
        }

        SetString(annot, "Contents", AnnotationEquivalence.EffectiveContents(ann));
        // Author and subject are rewritten too, or re-attributing a note would be silently dropped. A
        // cleared value blanks the key, since PDFium has no way to remove one (it reads back as null).
        SetOrBlank(annot, "T", ann.Author);
        SetOrBlank(annot, "Subj", ann.Subject);
        SetString(annot, "M", FormatPdfDate(DateTimeOffset.Now));
        if (ann.State == ReviewState.None)
            SetOrBlank(annot, "State", null); // reads back as None; a stale state would never clear
        else
            WriteReviewState(annot, ann.State);
    }

    private static void SetOrBlank(IntPtr annot, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value)) SetString(annot, key, value);
        else if (FPDFAnnot_HasKey(annot, key)) SetString(annot, key, "");
    }

    // The sticky-note icon is anchored at its page-point (X, Y) and occupies a
    // StickyNoteSize square below-right of it on screen; the square stays axis-
    // aligned under quarter-turn rotation, so transform it as a rect.
    private static FsRectF StickyRect(float x, float y, in PageTransform tx)
        => BoxRect(x, y, StickyNoteSize, StickyNoteSize, tx);

    private static FsRectF BoxRect(float x, float y, float w, float h, in PageTransform tx)
    {
        var (l, b, r, t) = tx.PageRectToPdf(x, y, w, h);
        return new FsRectF { Left = l, Bottom = b, Right = r, Top = t };
    }

    /// <summary>
    /// Writes a single annotation onto an already-loaded PDFium page. Shared by the
    /// in-place writer and <see cref="AnnotationExportService"/>. Caller holds
    /// <see cref="PdfiumGate.Lock"/>.
    /// </summary>
    /// <summary>Returns true iff a PDF annotation was actually created (false for an
    /// unsupported subtype or empty geometry, so the caller can avoid marking it persisted).</summary>
    /// <param name="carets">Where caret placeholders are recorded for the post-pass to retype; null when
    /// no post-pass will run (export, or the writer's no-links retry), and then carets are skipped.</param>
    internal static bool WriteAnnotationToPage(IntPtr doc, IntPtr page, Annotation ann, in PageTransform tx,
        Dictionary<string, CaretRetype>? carets = null)
    {
        switch (ann)
        {
            case TextMarkupAnnotation m:
                return WriteTextMarkup(page, m, MarkupSubtype(m), tx);
            case FreehandAnnotation f:
                return WriteInk(page, f, tx);
            case RectAnnotation r:
                return WriteRect(page, r, tx);
            case TextNoteAnnotation tn:
                return WriteTextNote(page, tn, tx);
            case CaretAnnotation c when carets is not null:
                return WriteCaretPlaceholder(page, c, tx, carets);
            case CaretAnnotation:
                // PDFium's FPDFPage_CreateAnnot cannot create Caret annotations (not in its
                // supported-subtype whitelist), and without the post-pass no placeholder can be
                // turned into one.
                RailReaderLogging.Logger.Debug("[PdfAnnotationWriter] Skipping Caret: no post-pass to create it");
                return false;
            case FreeTextAnnotation ft:
                return WriteFreeText(page, ft, tx);
            case ImageAnnotation { Data.Length: > 0 } im:
                return WriteImage(doc, page, im, tx);
            default:
                return false;
        }
    }

    private static int MarkupSubtype(TextMarkupAnnotation m) => m switch
    {
        UnderlineAnnotation => FPDF_ANNOT_UNDERLINE,
        SquigglyAnnotation => FPDF_ANNOT_SQUIGGLY,
        StrikeOutAnnotation => FPDF_ANNOT_STRIKEOUT,
        _ => FPDF_ANNOT_HIGHLIGHT,
    };

    private static bool WriteTextMarkup(IntPtr page, TextMarkupAnnotation m, int subtype,
        in PageTransform tx)
    {
        if (m.Rects.Count == 0) return false;

        var annot = FPDFPage_CreateAnnot(page, subtype);
        if (annot == IntPtr.Zero) return false;
        try
        {
            var color = ResolveColor(m);
            FPDFAnnot_SetColor(annot, FPDFANNOT_COLORTYPE_COLOR, color.R, color.G, color.B, color.A);

            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (var rect in m.Rects)
            {
                var (lx, by, rx, ty) = tx.PageRectToPdf(rect.X, rect.Y, rect.W, rect.H);
                var quad = new FsQuadPointsF { X1 = lx, Y1 = by, X2 = rx, Y2 = by, X3 = lx, Y3 = ty, X4 = rx, Y4 = ty };
                FPDFAnnot_AppendAttachmentPoints(annot, ref quad);
                minX = Math.Min(minX, lx); minY = Math.Min(minY, by);
                maxX = Math.Max(maxX, rx); maxY = Math.Max(maxY, ty);
            }

            var bounding = new FsRectF { Left = minX, Bottom = minY, Right = maxX, Top = maxY };
            FPDFAnnot_SetRect(annot, ref bounding);
            ApplyCommonMetadata(annot, m);
            return true;
        }
        finally
        {
            FPDFPage_CloseAnnot(annot);
        }
    }

    /// <param name="strokeLengths">Points per stroke of the annotation being recreated, for a model that
    /// doesn't specify them (<see cref="FreehandAnnotation.StrokeLengths"/> is null).</param>
    private static bool WriteInk(IntPtr page, FreehandAnnotation f, in PageTransform tx, List<int>? strokeLengths = null)
    {
        if (f.Points.Count == 0) return false;

        var annot = FPDFPage_CreateAnnot(page, FPDF_ANNOT_INK);
        if (annot == IntPtr.Zero) return false;
        try
        {
            var color = ResolveColor(f);
            FPDFAnnot_SetColor(annot, FPDFANNOT_COLORTYPE_COLOR, color.R, color.G, color.B, color.A);
            FPDFAnnot_SetBorder(annot, 0, 0, f.StrokeWidth);

            var pts = new FsPointF[f.Points.Count];
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < f.Points.Count; i++)
            {
                var (px, py) = tx.PageToPdf(f.Points[i].X, f.Points[i].Y);
                pts[i] = new FsPointF { X = px, Y = py };
                minX = Math.Min(minX, px); minY = Math.Min(minY, py);
                maxX = Math.Max(maxX, px); maxY = Math.Max(maxY, py);
            }
            var source = f.StrokeLengths is null && strokeLengths is not null
                ? new FreehandAnnotation { Points = f.Points, StrokeLengths = strokeLengths } : f;
            foreach (var (start, length) in source.Strokes())
                FPDFAnnot_AddInkStroke(annot, pts[start..(start + length)], (nuint)length);

            float pad = f.StrokeWidth / 2f;
            var bounding = new FsRectF { Left = minX - pad, Bottom = minY - pad, Right = maxX + pad, Top = maxY + pad };
            FPDFAnnot_SetRect(annot, ref bounding);
            ApplyCommonMetadata(annot, f);
            return true;
        }
        finally
        {
            FPDFPage_CloseAnnot(annot);
        }
    }

    private static bool WriteRect(IntPtr page, RectAnnotation ra, in PageTransform tx)
    {
        var annot = FPDFPage_CreateAnnot(page, FPDF_ANNOT_SQUARE);
        if (annot == IntPtr.Zero) return false;
        try
        {
            ApplyRectStyle(annot, ra);

            var (lx, by, rx, ty) = tx.PageRectToPdf(ra.X, ra.Y, ra.W, ra.H);
            var rect = new FsRectF { Left = lx, Bottom = by, Right = rx, Top = ty };
            FPDFAnnot_SetRect(annot, ref rect);
            ApplyCommonMetadata(annot, ra);
            return true;
        }
        finally
        {
            FPDFPage_CloseAnnot(annot);
        }
    }

    /// <summary>
    /// Writes a /Square standing in for <paramref name="c"/> — its /Rect, /C and metadata are exactly a
    /// caret's — and records it for <see cref="PdfReplyLinker"/>, which retypes it to /Caret. The /NM
    /// must already be set (both callers set it before writing), since it is how the two find each other.
    /// </summary>
    private static bool WriteCaretPlaceholder(IntPtr page, CaretAnnotation c, in PageTransform tx,
        Dictionary<string, CaretRetype> carets)
    {
        if (string.IsNullOrEmpty(c.NativeId)) return false;
        var annot = FPDFPage_CreateAnnot(page, FPDF_ANNOT_SQUARE);
        if (annot == IntPtr.Zero) return false;
        try
        {
            var color = ResolveColor(c);
            FPDFAnnot_SetColor(annot, FPDFANNOT_COLORTYPE_COLOR, color.R, color.G, color.B, color.A);
            var rect = BoxRect(c.X, c.Y, c.W, c.H, tx);
            FPDFAnnot_SetRect(annot, ref rect);
            ApplyCommonMetadata(annot, c);
            carets[c.NativeId!] = CaretDrawing(c, tx);
            return true;
        }
        finally
        {
            FPDFPage_CloseAnnot(annot);
        }
    }

    private static bool WriteTextNote(IntPtr page, TextNoteAnnotation tn, in PageTransform tx)
    {
        var annot = FPDFPage_CreateAnnot(page, FPDF_ANNOT_TEXT);
        if (annot == IntPtr.Zero) return false;
        try
        {
            var color = ResolveColor(tn);
            FPDFAnnot_SetColor(annot, FPDFANNOT_COLORTYPE_COLOR, color.R, color.G, color.B, color.A);

            var rect = StickyRect(tn.X, tn.Y, tx);
            FPDFAnnot_SetRect(annot, ref rect);
            ApplyCommonMetadata(annot, tn);
            return true;
        }
        finally
        {
            FPDFPage_CloseAnnot(annot);
        }
    }

    private static bool WriteImage(IntPtr doc, IntPtr page, ImageAnnotation im, in PageTransform tx)
    {
        var annot = FPDFPage_CreateAnnot(page, FPDF_ANNOT_STAMP);
        if (annot == IntPtr.Zero) return false;
        bool ok = false;
        try
        {
            // The box first: PDFium gives the appearance the /Rect the annotation has at that moment.
            var rect = BoxRect(im.X, im.Y, im.W, im.H, tx);
            FPDFAnnot_SetRect(annot, ref rect);
            ok = PdfImageStamp.Fill(doc, annot, im, tx);
            if (ok) ApplyCommonMetadata(annot, im);
            return ok;
        }
        finally
        {
            FPDFPage_CloseAnnot(annot);
            if (!ok) FPDFPage_RemoveAnnot(page, FPDFPage_GetAnnotCount(page) - 1); // don't leave an empty stamp
        }
    }

    private const float DefaultFreeTextFontSize = 12f;

    /// <summary>
    /// Writes a FreeText ("typewriter") annotation. Unlike the rect/quad subtypes,
    /// FreeText carries no geometry a viewer can synthesise an appearance from — it needs a
    /// <c>/DA</c> (default appearance: font, size, colour) so a viewer can lay out the
    /// <c>/Contents</c> text. PDFium creates the <c>/FreeText</c> object but never generates
    /// the <c>/DA</c> (nor an <c>/AP</c>), which is why an authored FreeText was previously
    /// invisible. We synthesise a minimal <c>/DA</c> referencing the standard Helvetica
    /// (<c>/Helv</c>); the text colour lives there, not in <c>/C</c> (which would paint an
    /// opaque background box). Viewers (Poppler, MuPDF, Acrobat) then synthesise the
    /// appearance from <c>/DA</c> + <c>/Contents</c> — the same viewer-side-synthesis
    /// contract the markup subtypes rely on (see <see cref="WriteTextMarkup"/>).
    /// </summary>
    private static bool WriteFreeText(IntPtr page, FreeTextAnnotation ft, in PageTransform tx)
    {
        var annot = FPDFPage_CreateAnnot(page, FPDF_ANNOT_FREETEXT);
        if (annot == IntPtr.Zero) return false;
        try
        {
            var (lx, by, rx, ty) = tx.PageRectToPdf(ft.X, ft.Y, ft.W, ft.H);
            var rect = new FsRectF { Left = lx, Bottom = by, Right = rx, Top = ty };
            FPDFAnnot_SetRect(annot, ref rect);

            SetString(annot, "DA", BuildFreeTextDa(ft));

            ApplyCommonMetadata(annot, ft);
            return true;
        }
        finally
        {
            FPDFPage_CloseAnnot(annot);
        }
    }

    /// <summary>
    /// Builds a minimal FreeText <c>/DA</c> string: <c>/Helv &lt;size&gt; Tf &lt;r g b&gt; rg</c>.
    /// The named font <c>/Helv</c> is a PDF standard font; viewers fall back to built-in
    /// Helvetica when no AcroForm <c>/DR</c> resource is present, so no font embedding is needed.
    /// </summary>
    private static string BuildFreeTextDa(FreeTextAnnotation ft)
    {
        var c = ColorUtils.ParseHexColor(ft.Color, 255);
        float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
        float size = ft.FontSize > 0 ? ft.FontSize : DefaultFreeTextFontSize;
        return string.Create(CultureInfo.InvariantCulture,
            $"/Helv {size:0.##} Tf {r:0.###} {g:0.###} {b:0.###} rg");
    }

    /// <summary>Applies a rect annotation's colour, fill, and border — shared by create and in-place edit.</summary>
    private static void ApplyRectStyle(IntPtr annot, RectAnnotation ra)
    {
        var color = ResolveColor(ra);
        if (ra.Filled)
        {
            FPDFAnnot_SetColor(annot, FPDFANNOT_COLORTYPE_INTERIOR, color.R, color.G, color.B, color.A);
            FPDFAnnot_SetColor(annot, FPDFANNOT_COLORTYPE_COLOR, color.R, color.G, color.B, color.A);
        }
        else
        {
            FPDFAnnot_SetColor(annot, FPDFANNOT_COLORTYPE_COLOR, color.R, color.G, color.B, 255);
        }
        FPDFAnnot_SetBorder(annot, 0, 0, ra.StrokeWidth);
    }

    /// <summary>
    /// Private key marking an annotation RailReader Core created (<see cref="Annotation.WrittenByRailReader"/>).
    /// A key, not an <c>/NM</c> prefix: Core also mints <c>/NM</c> for other people's annotations that
    /// lack one (so a reply can link to them), and a prefixed id would mark those as ours.
    /// </summary>
    internal const string OriginMarkKey = "RailReader";
    private const string OriginMarkValue = "1";

    /// <summary>
    /// Whether a created or recreated annotation gets the origin mark: one authored here (not yet in
    /// the PDF: new, pasted, migrated from the sidecar, or a reply Core gave an id) or one that
    /// already carried it. A reviewer's annotation recreated by an edit stays unmarked.
    /// </summary>
    internal static bool ShouldMark(Annotation ann)
        => ann.WrittenByRailReader || ann.Source != AnnotationSource.InPdf;

    /// <summary>Stamps the shared PDF metadata keys (/NM, /Contents, /T, /Subj, dates, flags) and
    /// the origin mark. Only creation paths call this; an in-place edit keeps the keys it finds.</summary>
    private static void ApplyCommonMetadata(IntPtr annot, Annotation ann)
    {
        if (ShouldMark(ann)) SetString(annot, OriginMarkKey, OriginMarkValue);

        // Preserve the annotation's original /F flags (Hidden/NoView/ReadOnly/Locked/…);
        // default to Print for RailReader-authored annots (Flags unset).
        FPDFAnnot_SetFlags(annot, ann.Flags != 0 ? ann.Flags : FPDF_ANNOT_FLAG_PRINT);

        // Stable id: reuse the existing /NM when known, otherwise mint one. The PDF is
        // the record; the in-memory model is not mutated here.
        SetString(annot, "NM", string.IsNullOrEmpty(ann.NativeId) ? Guid.NewGuid().ToString() : ann.NativeId!);

        var contents = !string.IsNullOrEmpty(ann.Contents)
            ? ann.Contents
            : (ann as TextNoteAnnotation)?.Text;
        if (!string.IsNullOrEmpty(contents)) SetString(annot, "Contents", contents!);
        if (!string.IsNullOrEmpty(ann.Author)) SetString(annot, "T", ann.Author!);
        if (!string.IsNullOrEmpty(ann.Subject)) SetString(annot, "Subj", ann.Subject!);

        var now = DateTimeOffset.Now;
        SetString(annot, "CreationDate", FormatPdfDate(ann.CreatedUtc ?? now));
        SetString(annot, "M", FormatPdfDate(ann.ModifiedUtc ?? now));

        WriteReviewState(annot, ann.State);
        // /IRT (reply linkage) is an indirect object reference, which PDFium has no API to set.
        // WriteReconciled adds it after saving — see PdfReplyLinker.
    }

    /// <summary>Writes the Acrobat review state (/State + /StateModel "Review"); no-op for None.</summary>
    private static void WriteReviewState(IntPtr annot, ReviewState state)
    {
        if (state == ReviewState.None) return;
        SetString(annot, "StateModel", "Review");
        SetString(annot, "State", state.ToString()); // Accepted/Rejected/Cancelled/Completed
    }

    private static ColorRGBA ResolveColor(Annotation ann)
    {
        // The hex Color is the write source of truth: ColorComponents (faithful floats from
        // the reader) only matter for displaying unchanged annotations, which are never
        // rewritten. Preferring ColorComponents here would ignore a user's colour edit, which
        // updates Color but leaves the stale ColorComponents in place.
        byte a = (byte)Math.Clamp(ann.Opacity * 255f, 0f, 255f);
        return ColorUtils.ParseHexColor(ann.Color, a);
    }

    /// <summary>Formats a PDF date string: D:YYYYMMDDHHmmSS±HH'mm'.</summary>
    internal static string FormatPdfDate(DateTimeOffset dt)
    {
        var o = dt.Offset;
        char sign = o < TimeSpan.Zero ? '-' : '+';
        return string.Create(CultureInfo.InvariantCulture,
            $"D:{dt:yyyyMMddHHmmss}{sign}{Math.Abs(o.Hours):D2}'{Math.Abs(o.Minutes):D2}'");
    }

    private static void SetString(IntPtr annot, string key, string value)
    {
        var utf16 = Encoding.Unicode.GetBytes(value + "\0");
        var pin = GCHandle.Alloc(utf16, GCHandleType.Pinned);
        try { FPDFAnnot_SetStringValue(annot, key, pin.AddrOfPinnedObject()); }
        finally { pin.Free(); }
    }

    /// <summary>
    /// Serialises the (already-modified) loaded document to bytes. Uses a full
    /// <c>FPDF_SaveAsCopy</c> rewrite (flag 0), not an incremental update: PDFium's
    /// incremental save appends a fresh xref section that strict validators (qpdf)
    /// flag as damaged on linearised / xref-stream source PDFs, whereas a full rewrite
    /// of the loaded document emits one clean xref while still preserving the document's
    /// existing /Annots and AcroForm (this is the loaded-doc path, not the
    /// new-doc/ImportPages flatten). Signed PDFs never reach here — they are routed to
    /// the sidecar by <see cref="CompositeAnnotationStore"/> — so incremental's
    /// signature-ByteRange preservation is not needed.
    /// </summary>
    internal static byte[] SaveDocumentBytes(IntPtr document)
    {
        using var ms = new MemoryStream();
        byte[] buffer = [];
        WriteBlockDelegate writeBlock = (IntPtr self, IntPtr data, uint size) =>
        {
            int n = (int)size;
            if (buffer.Length < n) buffer = new byte[n];
            Marshal.Copy(data, buffer, 0, n);
            ms.Write(buffer, 0, n);
            return 1;
        };

        var fileWrite = new FpdfFileWrite
        {
            Version = 1,
            WriteBlock = Marshal.GetFunctionPointerForDelegate(writeBlock),
        };

        bool ok = FPDF_SaveAsCopy(document, ref fileWrite, 0);
        GC.KeepAlive(writeBlock);
        if (!ok) throw new InvalidOperationException("FPDF_SaveAsCopy failed");
        return ms.ToArray();
    }
}
