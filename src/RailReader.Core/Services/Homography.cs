namespace RailReader.Core.Services;

/// <summary>
/// A 3×3 projective transform of the plane, row-major, acting on column vectors
/// <c>(x, y, 1)</c>: <c>(x', y') = ((M11·x + M12·y + M13) / w, (M21·x + M22·y + M23) / w)</c>
/// with <c>w = M31·x + M32·y + M33</c>. <c>a * b</c> applies <c>b</c> first.
/// </summary>
public readonly record struct Homography(
    double M11, double M12, double M13,
    double M21, double M22, double M23,
    double M31, double M32, double M33)
{
    public static Homography Identity { get; } = new(1, 0, 0, 0, 1, 0, 0, 0, 1);

    public static Homography Translation(double tx, double ty) => new(1, 0, tx, 0, 1, ty, 0, 0, 1);

    public static Homography Scale(double sx, double sy) => new(sx, 0, 0, 0, sy, 0, 0, 0, 1);

    /// <summary>Rotation by <paramref name="degrees"/>, clockwise on screen (y down) for a positive angle.</summary>
    public static Homography Rotation(double degrees)
    {
        double a = degrees * Math.PI / 180.0, c = Math.Cos(a), s = Math.Sin(a);
        return new(c, -s, 0, s, c, 0, 0, 0, 1);
    }

    /// <summary>Maps a point. A point on the vanishing line (w = 0) maps to infinity.</summary>
    public (double X, double Y) Map(double x, double y)
    {
        double w = M31 * x + M32 * y + M33;
        return ((M11 * x + M12 * y + M13) / w, (M21 * x + M22 * y + M23) / w);
    }

    /// <summary>The denominator <c>w</c> at a point: positive on the side of the vanishing line the page is on.</summary>
    public double Denominator(double x, double y) => M31 * x + M32 * y + M33;

    public double Determinant =>
        M11 * (M22 * M33 - M23 * M32) - M12 * (M21 * M33 - M23 * M31) + M13 * (M21 * M32 - M22 * M31);

    /// <summary>The inverse transform. Throws for a singular matrix.</summary>
    public Homography Inverse()
    {
        double det = Determinant;
        if (Math.Abs(det) < 1e-15 || !double.IsFinite(det))
            throw new InvalidOperationException("Homography is singular.");
        double inv = 1.0 / det;
        return new(
            (M22 * M33 - M23 * M32) * inv, (M13 * M32 - M12 * M33) * inv, (M12 * M23 - M13 * M22) * inv,
            (M23 * M31 - M21 * M33) * inv, (M11 * M33 - M13 * M31) * inv, (M13 * M21 - M11 * M23) * inv,
            (M21 * M32 - M22 * M31) * inv, (M12 * M31 - M11 * M32) * inv, (M11 * M22 - M12 * M21) * inv);
    }

    /// <summary>The same transform with M33 = 1 (when it is not 0).</summary>
    public Homography Normalized()
    {
        if (M33 == 0 || M33 == 1) return this;
        double k = 1.0 / M33;
        return new(M11 * k, M12 * k, M13 * k, M21 * k, M22 * k, M23 * k, M31 * k, M32 * k, 1);
    }

    /// <summary>Composition: <c>(a * b)(p) = a(b(p))</c>.</summary>
    public static Homography operator *(Homography a, Homography b) => new(
        a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31,
        a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32,
        a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33,
        a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31,
        a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32,
        a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33,
        a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31,
        a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32,
        a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33);

    /// <summary>True when every entry is within <paramref name="tolerance"/> of the identity's.</summary>
    public bool IsIdentity(double tolerance = 1e-8)
    {
        var n = Normalized();
        return Math.Abs(n.M11 - 1) <= tolerance && Math.Abs(n.M12) <= tolerance && Math.Abs(n.M13) <= tolerance
            && Math.Abs(n.M21) <= tolerance && Math.Abs(n.M22 - 1) <= tolerance && Math.Abs(n.M23) <= tolerance
            && Math.Abs(n.M31) <= tolerance && Math.Abs(n.M32) <= tolerance;
    }
}
