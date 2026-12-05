using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tpgc.Calibration.Profiling;

/// <summary>One patch of the profile self-check with its fit error.</summary>
public sealed record ValidationPatch
{
    public int Index { get; init; }
    public string Name { get; init; } = "";

    /// <summary>Device values in percent.</summary>
    public double[] Rgb { get; init; } = [];

    public double De00 { get; init; }
}

/// <summary>Share of patches at or below ΔE00 1, 2 and 3, in percent.</summary>
public sealed record FitDistribution
{
    public double Within1Percent { get; init; }
    public double Within2Percent { get; init; }
    public double Within3Percent { get; init; }
}

/// <summary>White and black of the characterization a profile was built from.</summary>
public sealed record CharacterizationSummary
{
    public double? WhiteX { get; init; }
    public double? WhiteY { get; init; }
    public double WhiteNits { get; init; }
    public double BlackNits { get; init; }
    public double? ContrastRatio { get; init; }
}

/// <summary>
/// The profile self-check: profcheck's CIEDE2000 fit of the finished profile against the
/// characterization it was built from, with the profile's structure and build settings.
/// Saved next to the profile as "&lt;file&gt;.validation.json".
/// </summary>
public sealed record IccValidation
{
    public string Engine { get; init; } = "ArgyllCMS profcheck";
    public string Method { get; init; } = "CIEDE2000 forward-profile fit against saved characterization data";
    public string ProfileModel { get; init; } = "";
    public string ProfileModelLabel { get; init; } = "";
    public string PatchSet { get; init; } = "";
    public int Patches { get; init; }
    public string Rating { get; init; } = "";
    public double AverageDe00 { get; init; }
    public double RmsDe00 { get; init; }
    public double PeakDe00 { get; init; }
    public double? MedianDe00 { get; init; }
    public double? P95De00 { get; init; }
    public FitDistribution? Distribution { get; init; }
    public IccHeaderInfo? ProfileInfo { get; init; }
    public CharacterizationSummary? Characterization { get; init; }
    public IReadOnlyList<ValidationPatch> WorstPatches { get; init; } = [];

    /// <summary>Every patch error in chart order, for the error chart.</summary>
    public IReadOnlyList<ValidationPatch> AllPatches { get; init; } = [];

    public string Note { get; init; } = "";
    public string ProfileQuality { get; init; } = "";
    public int? B2aGrid { get; init; }
    public string ProfileType { get; init; } = "";
    public string? TargetTransfer { get; init; }
    public string CalibrationMode { get; init; } = "";
    public string IccVersion { get; init; } = "";
    public Mhc2Check? Mhc2 { get; init; }

    /// <summary>Excellent, Good, Fair or Poor from the average, RMS and peak ΔE00.</summary>
    public static string RatingFor(double average, double rms, double peak) =>
        average <= 1 && rms <= 1.5 && peak <= 4 ? "Excellent"
        : average <= 2 && rms <= 2.5 && peak <= 7 ? "Good"
        : average <= 3 && rms <= 4 && peak <= 10 ? "Fair"
        : "Poor";

    /// <summary>The fixed rating scale text.</summary>
    public const string RatingScale = "Rating scale: Excellent ≤ 1.0 average, 1.5 RMS, 4.0 peak; Good ≤ 2.0 average, 2.5 RMS, 7.0 peak; Fair ≤ 3.0 average, 4.0 RMS, 10.0 peak; Poor exceeds one or more Fair limits.";

    /// <summary>The default note.</summary>
    public const string SelfCheckNote = "This mathematical self-check compares the finished ICC transform with the saved characterization data used to build it. Lower values indicate a closer profile fit.";

    /// <summary>
    /// Builds the report from profcheck output. Patch numbers are the 1-based rows of
    /// <paramref name="rows"/>, the rows written to the .ti3.
    /// </summary>
    public static IccValidation FromProfcheck(ArgyllCommands.ProfcheckOutput check, IReadOnlyList<ProfileRow> rows, byte[] profile, IccModel model, string patchSet)
    {
        var patches = check.Patches
            .Where(p => p.Index >= 1 && p.Index <= rows.Count)
            .Select(p =>
            {
                var row = rows[p.Index - 1];
                return new ValidationPatch
                {
                    Index = p.Index,
                    Name = row.Name.Length > 0 ? row.Name : "Patch " + p.Index.ToString(CultureInfo.InvariantCulture),
                    Rgb = [Math.Round(row.R * 100, 2), Math.Round(row.G * 100, 2), Math.Round(row.B * 100, 2)],
                    De00 = Math.Round(p.DeltaE, 4),
                };
            })
            .ToList();
        var errors = patches.Select(p => p.De00).OrderBy(v => v).ToList();
        double? median = null, p95 = null;
        FitDistribution? distribution = null;
        if (errors.Count > 0)
        {
            int mid = errors.Count / 2;
            median = errors.Count % 2 == 1 ? errors[mid] : (errors[mid - 1] + errors[mid]) / 2;
            p95 = errors[Math.Min(errors.Count - 1, (int)Math.Ceiling(errors.Count * 0.95) - 1)];
            double Share(double limit) => Math.Round(100.0 * errors.Count(v => v <= limit) / errors.Count, 1);
            distribution = new FitDistribution { Within1Percent = Share(1), Within2Percent = Share(2), Within3Percent = Share(3) };
        }
        CharacterizationSummary? characterization = null;
        try
        {
            var s = ProfileData.Summarize(rows);
            double total = s.White.X + s.White.Y + s.White.Z;
            characterization = new CharacterizationSummary
            {
                WhiteX = total > 0 ? Math.Round(s.White.X / total, 6) : null,
                WhiteY = total > 0 ? Math.Round(s.White.Y / total, 6) : null,
                WhiteNits = Math.Round(s.White.Y, 4),
                BlackNits = Math.Round(s.Black.Y, 6),
                ContrastRatio = s.Black.Y > 0 ? Math.Round(s.White.Y / s.Black.Y, 1) : null,
            };
        }
        catch (IccProfileException)
        {
            // A summary needs the anchors; without them the report simply leaves it out.
        }
        return new IccValidation
        {
            ProfileModel = model.Key,
            ProfileModelLabel = model.ShortLabel,
            PatchSet = patchSet,
            Patches = rows.Count,
            Rating = RatingFor(check.Average, check.Rms, check.Peak),
            AverageDe00 = Math.Round(check.Average, 3),
            RmsDe00 = Math.Round(check.Rms, 3),
            PeakDe00 = Math.Round(check.Peak, 3),
            MedianDe00 = median is { } m ? Math.Round(m, 3) : null,
            P95De00 = p95 is { } q ? Math.Round(q, 3) : null,
            Distribution = distribution,
            ProfileInfo = IccFile.Header(profile),
            Characterization = characterization,
            WorstPatches = patches.OrderByDescending(p => p.De00).Take(10).ToList(),
            AllPatches = patches.OrderBy(p => p.Index).ToList(),
            Note = SelfCheckNote,
        };
    }

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Reads a saved report; null when the text is not one.</summary>
    public static IccValidation? FromJson(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<IccValidation>(text, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"Excellent", "Good", ... recomputed from the numbers.</summary>
    public string Grade => RatingFor(AverageDe00, RmsDe00, PeakDe00);

    /// <summary>The meta line: model, table resolution, patch count and engine.</summary>
    public string MetaLine => string.Create(CultureInfo.InvariantCulture,
        $"{(ProfileModelLabel.Length > 0 ? ProfileModelLabel : "ICC profile")}; {(ProfileQuality.Length > 0 ? ProfileQuality : "standard")} table resolution; {Patches} characterization patches; {Engine}");

    /// <summary>The profile structure line, or empty.</summary>
    public string StructureLine => ProfileInfo is { } i
        ? string.Create(CultureInfo.InvariantCulture, $"Profile structure: ICC {i.IccVersion}; {i.ProfileClass}; {i.ColorSpace} to {i.Pcs}; {i.RenderingIntent}; {i.TagCount} tags; {i.SizeLabel}.")
        : "";

    /// <summary>The saved characterization line, or empty.</summary>
    public string CharacterizationLine => Characterization is { } c
        ? string.Create(CultureInfo.InvariantCulture,
            $"Saved characterization: white xy {c.WhiteX ?? 0:0.0000}, {c.WhiteY ?? 0:0.0000} at {c.WhiteNits:0.00} cd/m²; black {c.BlackNits:0.0000} cd/m²; contrast {(c.ContrastRatio is { } r ? r.ToString("0", CultureInfo.InvariantCulture) + ":1" : "infinite")}.")
        : "";

    /// <summary>The fit distribution line, or empty.</summary>
    public string DistributionLine => Distribution is { } d
        ? string.Create(CultureInfo.InvariantCulture,
            $"Fit distribution: {d.Within1Percent:0.0}% at or below ΔE00 1; {d.Within2Percent:0.0}% at or below 2; {d.Within3Percent:0.0}% at or below 3.")
        : "";

    /// <summary>The MHC2 check line, or empty when there is no passed check.</summary>
    public string Mhc2Line => Mhc2 is { Status: "passed" } m
        ? string.Create(CultureInfo.InvariantCulture,
            $"MHC2 check passed. Matrix round-trip maximum error: {m.MatrixRoundTripMaxError:0.0000000}. Curves: {m.CurveEntries} points, {m.Curves}. Metadata white: {m.MetadataWhiteLuminanceNits:0.0} cd/m²; measured peak: {m.PeakLuminanceNits:0.0} cd/m².")
        : "";
}
