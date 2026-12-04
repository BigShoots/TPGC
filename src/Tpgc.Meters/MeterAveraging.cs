using Tpgc.Core.Meters;

namespace Tpgc.Meters;

/// <summary>Values worked out from one XYZ reading.</summary>
/// <param name="X">CIE X.</param>
/// <param name="Y">CIE Y in cd/m².</param>
/// <param name="Z">CIE Z.</param>
/// <param name="x">Chromaticity x, or 0 when the reading is black.</param>
/// <param name="y">Chromaticity y, or 0 when the reading is black.</param>
/// <param name="Luminance">Luminance in cd/m² (the same as Y).</param>
/// <param name="Cct">Correlated colour temperature in kelvin, or 0 when it cannot be estimated.</param>
/// <param name="SampleCount">How many readings were combined.</param>
public sealed record MeterRecord(double X, double Y, double Z, double x, double y, double Luminance, int Cct, int SampleCount = 1)
{
    /// <summary>The record as a plain measurement.</summary>
    public Measurement ToMeasurement() => new(X, Y, Z);
}

/// <summary>
/// Combines repeated readings of one patch. Readings are averaged in XYZ, which is linear
/// in light, and chromaticity and colour temperature are worked out once from the mean.
/// </summary>
public static class MeterAveraging
{
    /// <summary>The largest number of readings that may be averaged.</summary>
    public const int MaxReadings = 100;

    /// <summary>Averages readings and derives chromaticity and colour temperature.</summary>
    /// <param name="readings">One to one hundred readings with finite values.</param>
    /// <param name="requestedSampleCount">
    /// How many readings were asked for, or null when any number is acceptable. It must match
    /// the number supplied.
    /// </param>
    /// <exception cref="ArgumentException">The readings are missing, too many, not finite, or not the number requested.</exception>
    public static MeterRecord Average(IReadOnlyList<Measurement> readings, int? requestedSampleCount = null)
    {
        ArgumentNullException.ThrowIfNull(readings);
        if (readings.Count == 0)
        {
            throw new ArgumentException("At least one reading is required.", nameof(readings));
        }

        if (readings.Count > MaxReadings)
        {
            throw new ArgumentException("Too many readings.", nameof(readings));
        }

        int requested = requestedSampleCount ?? readings.Count;
        if (requested < 1 || requested > MaxReadings)
        {
            throw new ArgumentException("The requested sample count is outside its range.", nameof(requestedSampleCount));
        }

        int count = readings.Count;
        double[] xs = new double[count];
        double[] ys = new double[count];
        double[] zs = new double[count];
        for (int i = 0; i < count; i++)
        {
            Measurement reading = readings[i] ?? throw new ArgumentException("A reading is missing.", nameof(readings));
            xs[i] = RequireFinite(reading.X, "X");
            ys[i] = RequireFinite(reading.Y, "Y");
            zs[i] = RequireFinite(reading.Z, "Z");
        }

        if (requested != count)
        {
            throw new ArgumentException("The requested sample count does not match the readings supplied.", nameof(requestedSampleCount));
        }

        double meanX = ExactSum(xs) / count;
        double meanY = ExactSum(ys) / count;
        double meanZ = ExactSum(zs) / count;
        return Derive(meanX, meanY, meanZ) with { SampleCount = count };
    }

    /// <summary>Averages readings and returns the mean as one measurement.</summary>
    public static Measurement AverageMeasurement(IReadOnlyList<Measurement> readings)
    {
        MeterRecord record = Average(readings);
        TimeSpan? duration = null;
        foreach (Measurement reading in readings)
        {
            if (reading.Duration is { } one)
            {
                duration = (duration ?? TimeSpan.Zero) + one;
            }
        }

        return new Measurement(record.X, record.Y, record.Z) { Duration = duration };
    }

    /// <summary>Derives chromaticity, luminance and colour temperature from XYZ.</summary>
    /// <param name="X">CIE X.</param>
    /// <param name="Y">CIE Y.</param>
    /// <param name="Z">CIE Z.</param>
    /// <param name="sumTolerance">At or below this X+Y+Z the chromaticity is reported as 0, 0.</param>
    public static MeterRecord Derive(double X, double Y, double Z, double sumTolerance = 1e-15)
    {
        RequireFinite(X, "X");
        RequireFinite(Y, "Y");
        RequireFinite(Z, "Z");
        double total = ExactSum([X, Y, Z]);
        double x = 0.0;
        double y = 0.0;
        if (total > sumTolerance)
        {
            x = X / total;
            y = Y / total;
        }

        return new MeterRecord(X, Y, Z, x, y, Y, CctFromXy(x, y));
    }

    /// <summary>
    /// Estimates correlated colour temperature from chromaticity with McCamy's formula.
    /// Returns 0 for black, at the formula's singularity, and outside 1,000 to 25,000 K.
    /// </summary>
    public static int CctFromXy(double x, double y)
    {
        RequireFinite(x, "x");
        RequireFinite(y, "y");
        double denominator = 0.1858 - y;
        if (y <= 0.0 || Math.Abs(denominator) <= 1e-15)
        {
            return 0;
        }

        double n = (x - 0.3320) / denominator;
        double estimate = (449.0 * Math.Pow(n, 3)) + (3525.0 * Math.Pow(n, 2)) + (6823.3 * n) + 5520.33;
        if (!double.IsFinite(estimate) || estimate < 1000.0 || estimate > 25000.0)
        {
            return 0;
        }

        return (int)Math.Round(estimate, MidpointRounding.ToEven);
    }

    /// <summary>
    /// Adds numbers without losing precision to the order they are added in. The result is
    /// the exact sum rounded once to the nearest double.
    /// </summary>
    public static double ExactSum(ReadOnlySpan<double> values)
    {
        var partials = new List<double>(8);
        foreach (double value in values)
        {
            double x = value;
            int kept = 0;
            for (int j = 0; j < partials.Count; j++)
            {
                double y = partials[j];
                if (Math.Abs(x) < Math.Abs(y))
                {
                    (x, y) = (y, x);
                }

                double high = x + y;
                double low = y - (high - x);
                if (low != 0.0)
                {
                    partials[kept++] = low;
                }

                x = high;
            }

            partials.RemoveRange(kept, partials.Count - kept);
            partials.Add(x);
        }

        int n = partials.Count;
        double sum = 0.0;
        if (n > 0)
        {
            double low = 0.0;
            sum = partials[--n];
            while (n > 0)
            {
                double x = sum;
                double y = partials[--n];
                sum = x + y;
                double rounded = sum - x;
                low = y - rounded;
                if (low != 0.0)
                {
                    break;
                }
            }

            if (n > 0 && ((low < 0.0 && partials[n - 1] < 0.0) || (low > 0.0 && partials[n - 1] > 0.0)))
            {
                double y = low * 2.0;
                double x = sum + y;
                double rounded = x - sum;
                if (y == rounded)
                {
                    sum = x;
                }
            }
        }

        return sum;
    }

    internal static double RequireFinite(double value, string name)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentException($"{name} is not finite.");
        }

        return value;
    }
}
