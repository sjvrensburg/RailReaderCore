using RailReader.Core.Models;

namespace RailReader.Core.Services;

/// <summary>
/// When a predicted <see cref="PageGeometry"/> is worth acting on. The defaults are PaddleX's
/// (<c>page_rectify.py</c>, PaddleOCR-VL-1.8): measured on wild_omnidocbench, correcting pages
/// whose blocks tilt by the median 0.3–0.5° made them straighter only 47.7 % of the time — no
/// better than chance — while from 2° on, 87 % or more come out straighter.
/// </summary>
/// <param name="MinConfidence">Below this quadrant confidence nothing is corrected: a wrong quarter turn hurts far more than none.</param>
/// <param name="MinRollDegrees">Residual roll (after the quarter turn) that makes the fine deformation significant.</param>
/// <param name="MinShearDegrees">Shear that makes it significant.</param>
/// <param name="MinKeystoneDegrees">Keystone, as the page-border tilt <see cref="PageRectifier.KeystoneDegrees"/>, that makes it significant.</param>
public sealed record RectificationGate(
    float MinConfidence = RectificationGate.DefaultMinConfidence,
    float MinRollDegrees = 2f,
    float MinShearDegrees = 2f,
    float MinKeystoneDegrees = 2f)
{
    public const float DefaultMinConfidence = 0.9f;

    /// <summary>PaddleX's defaults.</summary>
    public static RectificationGate Default { get; } = new();

    /// <summary>Quarter turns only: the fine deformation is never resampled.</summary>
    public static RectificationGate QuarterTurnsOnly { get; } =
        new(DefaultMinConfidence, float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
}

/// <summary>
/// What to do to one page's block crops (or the page). Exactly one of the two is set:
/// <see cref="Homography"/> is the full rectification, quarter turn included, mapping the analysed
/// page's points to rectified points (up to a translation and uniform scale, which whoever crops
/// chooses); otherwise <see cref="QuarterTurns"/> (1–3) is a bare clockwise quarter turn, undone
/// exactly with no resampling.
/// </summary>
public sealed record PageCorrection(int QuarterTurns, Homography? Homography)
{
    public bool IsQuarterTurnOnly => Homography is null;

    /// <summary>
    /// The clockwise quarter turns a block with <paramref name="blockUprightTurns"/>
    /// (<see cref="LayoutBlock.UprightTurns"/>) still needs once this correction has turned the
    /// page by <see cref="QuarterTurns"/>: 0 for a block that turns with its page, non-zero for one
    /// that reads differently from it (a sideways table on an upright but tilted page).
    /// </summary>
    public int TurnsAfter(int blockUprightTurns) => (((blockUprightTurns - QuarterTurns) % 4) + 4) % 4;
}

/// <summary>
/// Turns a layout model's <see cref="PageGeometry"/> into a page correction. A port of PaddleX's
/// <c>paddlex/inference/pipelines/components/common/page_rectify.py</c> (itself a port of
/// <c>build_page_homography</c> in PP-DocLayoutV4's training repo): same composition order, same
/// thresholds, same degeneracy floor. Pure geometry: no raster, no model.
///
/// <para>
/// The correction is defined on the square the model saw — the page stretched to
/// <c>side × side</c>, <c>side = max(width, height)</c> — so it is conjugated by that squash, and
/// unsquashed to the <em>rectified</em> page's aspect (width and height swapped after an odd
/// number of quarter turns):
/// <c>H = S_out⁻¹ · T(+c) · U(shear) · R(roll) · P(kx, ky) · T(−c) · S_in</c>.
/// The result is scale-equivariant, so it can be built directly in page points.
/// </para>
/// </summary>
public static class PageRectifier
{
    /// <summary>
    /// Smallest projective denominator allowed anywhere on the square: it is
    /// <c>1 + kx·u/side + ky·v/side</c> with (u, v) from the centre, bottoming out at
    /// <c>1 − (|kx| + |ky|)/2</c>. The floor caps local magnification near 6.7×; hitting it
    /// under-corrects, which beats folding the page over itself.
    /// </summary>
    internal const double MinDenominator = 0.15;

    /// <summary>
    /// Decides how to correct one page, or returns null to leave it alone. As PaddleX's
    /// <c>plan_page_correction</c>:
    /// <list type="number">
    /// <item>no geometry, a non-finite value, or confidence below the gate: null;</item>
    /// <item>split the roll into a quarter turn and a residual; the fine deformation is
    /// significant when the residual roll, the shear or the keystone reaches its threshold;</item>
    /// <item>significant: the full homography with all four values as predicted — they are one
    /// joint estimate, so a subset would be a correction the model never predicted; otherwise
    /// a non-zero quarter turn alone; otherwise null.</item>
    /// </list>
    /// </summary>
    /// <param name="width">Width of the analysed page (points, or pixels of any raster of it).</param>
    /// <param name="height">Height, in the same units.</param>
    public static PageCorrection? Plan(PageGeometry? geometry, double width, double height,
        RectificationGate? gate = null)
    {
        gate ??= RectificationGate.Default;
        if (geometry is null || !geometry.IsFinite || !(width > 0) || !(height > 0)) return null;
        if (geometry.QuadrantConfidence < gate.MinConfidence) return null;

        var (turns, residual) = geometry.SplitRoll();
        bool significant = Math.Abs(residual) >= gate.MinRollDegrees
            || Math.Abs(geometry.Shear) >= gate.MinShearDegrees
            || KeystoneDegrees(geometry, width, height) >= gate.MinKeystoneDegrees;
        if (significant
            && BuildHomography(geometry, width, height, minRoll: 0, minShear: 0, minTilt: 0) is { } h)
            return new PageCorrection(turns, h);
        return turns != 0 ? new PageCorrection(turns, null) : null;
    }

    /// <summary>
    /// The rectifying homography in the coordinates of a <paramref name="width"/> ×
    /// <paramref name="height"/> page, or null when every stage is below its threshold (nothing to
    /// correct). Each stage is skipped below its own threshold; the projective stage is refused
    /// outside [<paramref name="minTilt"/>, <paramref name="maxTilt"/>]. The defaults are PaddleX's.
    /// </summary>
    public static Homography? BuildHomography(PageGeometry geometry, double width, double height,
        double minRoll = 0.3, double minShear = 0.3, double minTilt = 0.005, double maxTilt = 1.5)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        double side = Math.Max(width, height);

        // Right to left: projectivity, then roll, then shear — the RQ order.
        var m = Homography.Identity;
        double kx = geometry.Kx, ky = geometry.Ky;
        double tilt = Math.Max(Math.Abs(kx), Math.Abs(ky));
        if (tilt >= minTilt && tilt <= maxTilt)
            m = Projective(kx, ky, side);
        if (Math.Abs(geometry.Roll) >= minRoll)
            m = Homography.Rotation(geometry.Roll) * m;
        if (Math.Abs(geometry.Shear) >= minShear)
            m = new Homography(1, Math.Tan(geometry.Shear * Math.PI / 180.0), 0, 0, 1, 0, 0, 0, 1) * m;

        if (m.IsIdentity()) return null;

        // After a quarter turn the upright page's width is the input's height: unsquashing with
        // the input's own W/H would flatten every block by (W/H)² across its lines.
        bool oddQuadrant = ((int)Math.Round(geometry.Roll / 90.0, MidpointRounding.ToEven) % 2) != 0;
        double outW = oddQuadrant ? height : width, outH = oddQuadrant ? width : height;
        var squashIn = Homography.Scale(side / width, side / height);
        var unsquashOut = Homography.Scale(outW / side, outH / side);
        var toCentre = Homography.Translation(-side / 2, -side / 2);
        var fromCentre = Homography.Translation(side / 2, side / 2);
        return (unsquashOut * fromCentre * m * toCentre * squashIn).Normalized();
    }

    /// <summary>
    /// The keystone as an angle: how far correcting it turns the page's border. kx tilts the top
    /// and bottom edges by about <c>atan(kx·H / 2W)</c>, ky the left and right edges by
    /// <c>atan(ky·W / 2H)</c>; the larger, in degrees. The border is the most affected place on
    /// the page, so this bounds what any block experiences.
    /// </summary>
    public static double KeystoneDegrees(PageGeometry geometry, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        double a = Math.Atan(Math.Abs(geometry.Kx) * height / (2.0 * width));
        double b = Math.Atan(Math.Abs(geometry.Ky) * width / (2.0 * height));
        return Math.Max(a, b) * 180.0 / Math.PI;
    }

    /// <summary><c>[[1,0,0],[0,1,0],[kx/side, ky/side, 1]]</c>, weakened (same factor on both) if it would degenerate.</summary>
    private static Homography Projective(double kx, double ky, double side)
    {
        double half = 0.5 * (Math.Abs(kx) + Math.Abs(ky));
        if (1.0 - half < MinDenominator && half > 1e-12)
        {
            double s = (1.0 - MinDenominator) / half;
            kx *= s;
            ky *= s;
        }
        return new Homography(1, 0, 0, 0, 1, 0, kx / side, ky / side, 1);
    }

    /// <summary>
    /// Clockwise quarter turns as a map from a <paramref name="width"/> × <paramref name="height"/>
    /// page onto the turned page (continuous coordinates, origin top-left): one turn sends
    /// (x, y) to (height − y, x).
    /// </summary>
    public static Homography QuarterTurnMap(int quarterTurns, double width, double height)
    {
        var m = Homography.Identity;
        double w = width, h = height;
        for (int i = 0; i < ((quarterTurns % 4) + 4) % 4; i++)
        {
            m = new Homography(0, -1, h, 1, 0, 0, 0, 0, 1) * m;
            (w, h) = (h, w);
        }
        return m;
    }
}
