namespace Tpgc.Core.Color;

/// <summary>An immutable 3x3 matrix of doubles, stored row by row.</summary>
public readonly record struct Matrix3(
    double M00, double M01, double M02,
    double M10, double M11, double M12,
    double M20, double M21, double M22)
{
    /// <summary>The identity matrix.</summary>
    public static Matrix3 Identity { get; } = new(1, 0, 0, 0, 1, 0, 0, 0, 1);

    /// <summary>Builds a matrix from three rows of three values each.</summary>
    public static Matrix3 FromRows(double[][] rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Length != 3 || rows.Any(r => r is null || r.Length != 3))
            throw new ArgumentException("A 3x3 matrix needs three rows of three values.", nameof(rows));
        return new Matrix3(
            rows[0][0], rows[0][1], rows[0][2],
            rows[1][0], rows[1][1], rows[1][2],
            rows[2][0], rows[2][1], rows[2][2]);
    }

    /// <summary>Gets one element by row and column (0..2).</summary>
    public double this[int row, int column] => (row, column) switch
    {
        (0, 0) => M00, (0, 1) => M01, (0, 2) => M02,
        (1, 0) => M10, (1, 1) => M11, (1, 2) => M12,
        (2, 0) => M20, (2, 1) => M21, (2, 2) => M22,
        _ => throw new ArgumentOutOfRangeException(nameof(row)),
    };

    /// <summary>The determinant.</summary>
    public double Determinant =>
        M00 * (M11 * M22 - M12 * M21) - M01 * (M10 * M22 - M12 * M20) + M02 * (M10 * M21 - M11 * M20);

    /// <summary>Multiplies the matrix by a column vector.</summary>
    public (double A, double B, double C) Transform(double a, double b, double c) => (
        M00 * a + M01 * b + M02 * c,
        M10 * a + M11 * b + M12 * c,
        M20 * a + M21 * b + M22 * c);

    /// <summary>Matrix product <c>this * right</c>.</summary>
    public Matrix3 Multiply(Matrix3 right) => new(
        M00 * right.M00 + M01 * right.M10 + M02 * right.M20,
        M00 * right.M01 + M01 * right.M11 + M02 * right.M21,
        M00 * right.M02 + M01 * right.M12 + M02 * right.M22,
        M10 * right.M00 + M11 * right.M10 + M12 * right.M20,
        M10 * right.M01 + M11 * right.M11 + M12 * right.M21,
        M10 * right.M02 + M11 * right.M12 + M12 * right.M22,
        M20 * right.M00 + M21 * right.M10 + M22 * right.M20,
        M20 * right.M01 + M21 * right.M11 + M22 * right.M21,
        M20 * right.M02 + M21 * right.M12 + M22 * right.M22);

    /// <summary>Matrix product.</summary>
    public static Matrix3 operator *(Matrix3 left, Matrix3 right) => left.Multiply(right);

    /// <summary>
    /// Inverts the matrix by cofactors. Returns null when the absolute determinant is below
    /// <paramref name="tolerance"/>.
    /// </summary>
    /// <param name="tolerance">Smallest determinant magnitude treated as invertible.</param>
    /// <param name="directDivision">
    /// When true each cofactor is divided by the determinant; when false it is multiplied by the
    /// reciprocal. The two differ only in the last bit.
    /// </param>
    public Matrix3? Inverse(double tolerance = 1e-12, bool directDivision = false)
    {
        double a = M00, b = M01, c = M02, d = M10, e = M11, f = M12, g = M20, h = M21, i = M22;
        double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
        if (double.IsNaN(det) || Math.Abs(det) < tolerance) return null;
        if (directDivision)
        {
            return new Matrix3(
                (e * i - f * h) / det, (c * h - b * i) / det, (b * f - c * e) / det,
                (f * g - d * i) / det, (a * i - c * g) / det, (c * d - a * f) / det,
                (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det);
        }
        double inv = 1 / det;
        return new Matrix3(
            (e * i - f * h) * inv, (c * h - b * i) * inv, (b * f - c * e) * inv,
            (f * g - d * i) * inv, (a * i - c * g) * inv, (c * d - a * f) * inv,
            (d * h - e * g) * inv, (b * g - a * h) * inv, (a * e - b * d) * inv);
    }

    /// <summary>Returns the nine elements row by row.</summary>
    public double[] ToArray() => [M00, M01, M02, M10, M11, M12, M20, M21, M22];
}
