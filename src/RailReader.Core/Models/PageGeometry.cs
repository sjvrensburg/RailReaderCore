namespace RailReader.Core.Models;

/// <summary>
/// The page deformation a layout model predicted for a whole page, as PP-DocLayoutV4's geometry
/// head reports it (<c>warp_params</c>): the <em>rectifying</em> transform, i.e. what to apply to
/// the analysed page to make it upright and fronto-parallel. Null on <see cref="PageAnalysis"/> for
/// every model that does not predict it. Build a correction from it with
/// <see cref="Services.PageRectifier"/>.
///
/// <para>
/// All values are in the frame of the page that was analysed: the displayed page under the
/// document's view rotation, in page points. They are scale-free, so they hold at any raster size
/// of that page (the analyser stretches the raster to a square, and the geometry is defined on
/// that square).
/// </para>
/// <para>
/// <b>How far to trust it</b> (measured on our export, <c>tools/v4-probe/rectify.py</c>): quarter
/// turns are exact with confidence ≈ 1. Roll is under-read (~0.8× the true angle) and partly
/// reported as shear; correcting both removes ~75–85 % of a 3–15° tilt. Keystone is barely
/// recovered on digital pages (kx ≈ 0.02 where ≈ 0.1 was needed) — the model was trained for
/// photographs. Below ~2° a correction is no better than leaving the page alone, which is why
/// <see cref="Services.RectificationGate"/> defaults to 2°.
/// </para>
/// </summary>
/// <param name="Roll">
/// Rectifying rotation in degrees, in [-180, 180): rotate the page by this much — clockwise on
/// screen for a positive value (y down) — to make it upright. A quarter-turn part plus a residual
/// within ±45°.
/// </param>
/// <param name="QuadrantConfidence">
/// The model's probability for the quarter turn it picked, in [0, 1] — the confidence of the
/// whole prediction.
/// </param>
/// <param name="Shear">Rectifying shear in degrees: x' = x + tan(shear)·y about the page centre.</param>
/// <param name="Kx">Horizontal perspective (keystone) coefficient, in [-1.5, 1.5].</param>
/// <param name="Ky">Vertical perspective (keystone) coefficient, in [-1.5, 1.5].</param>
public sealed record PageGeometry(float Roll, float QuadrantConfidence, float Shear, float Kx, float Ky)
{
    /// <summary>True when every value is finite — a broken prediction is never acted on.</summary>
    public bool IsFinite =>
        float.IsFinite(Roll) && float.IsFinite(QuadrantConfidence) && float.IsFinite(Shear)
        && float.IsFinite(Kx) && float.IsFinite(Ky);

    /// <summary>
    /// <see cref="Roll"/> split into clockwise quarter turns (0–3) and a residual in [-45, 45]
    /// degrees: <c>Roll = 90·n + Residual</c> with <c>QuarterTurns = n mod 4</c>. The quarter
    /// turns are the clockwise view rotation that reads the page upright — the convention of
    /// <see cref="LayoutBlock.UprightTurns"/> and <c>DocumentModel.ViewRotation</c>.
    /// </summary>
    public (int QuarterTurns, float Residual) SplitRoll()
    {
        int n = (int)Math.Round(Roll / 90.0, MidpointRounding.ToEven);
        return (((n % 4) + 4) % 4, Roll - 90f * n);
    }

    /// <summary>
    /// The clockwise quarter turns that read the page upright, when the model is at least
    /// <paramref name="minConfidence"/> sure of them; otherwise (or for a non-finite prediction)
    /// null. 0 means "confidently upright".
    /// </summary>
    public int? ConfidentQuarterTurns(float minConfidence = Services.RectificationGate.DefaultMinConfidence)
    {
        if (!IsFinite || QuadrantConfidence < minConfidence) return null;
        return SplitRoll().QuarterTurns;
    }
}
