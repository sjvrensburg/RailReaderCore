using RailReader.Core.Models;

namespace RailReader.Core.Services;

/// <summary>
/// Optional capability: where a page draws raster images (embedded bitmaps — photos,
/// screenshots, scanned figures).
///
/// <para>
/// Discovered, like <see cref="IPdfRulingService"/>, by testing whether the platform's
/// <see cref="IPdfTextService"/> also implements it, so no consumer changes its wiring to gain
/// it. Core uses it to recognise a screenshot the layout model has read as an app's widgets —
/// text-like blocks inside a bitmap with no text-layer characters under them — and keep it one
/// figure (<see cref="ScreenshotCollapse"/>). A backend without it leaves the model's blocks
/// as they are.
/// </para>
/// </summary>
public interface IPdfRasterImageService
{
    /// <summary>
    /// The bounds of every raster image the page draws, in page points in the view-rotated
    /// display frame (top-left origin, Y-down; clockwise quarter-turns, 0–3) — the space of
    /// <see cref="CharBox"/> and <see cref="BBox"/>. Images inside form XObjects are included.
    /// Never null; empty for a page with no images.
    /// </summary>
    IReadOnlyList<BBox> ExtractRasterImages(byte[] pdfBytes, int pageIndex, int viewRotation, string? password = null);
}
