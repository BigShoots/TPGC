using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Tpgc.Calibration.Profiling;

/// <summary>A finished profile.</summary>
public sealed record IccBuildResult
{
    public required string FileName { get; init; }
    public required string Path { get; init; }
    public required IccValidation Validation { get; init; }
    public required IccBuildConfig Config { get; init; }

    /// <summary>The curves loaded by VCGT or composed by applycal, or null.</summary>
    public double[][]? Calibration { get; init; }

    /// <summary>A note for the user, for example that calibration curves fell back to identity.</summary>
    public string Note { get; init; } = "";

    public int Patches { get; init; }
    public double WhiteNits { get; init; }
    public double BlackNits { get; init; }

    /// <summary>The white an HDR MHC2 calibrates to (Windows HDR builds), or null.</summary>
    public double? CalibratedWhiteNits { get; init; }

    /// <summary>The HDR metadata white reading (Windows HDR builds), or null.</summary>
    public double? MetadataWhiteNits { get; init; }

    /// <summary>The device code each MHC2 curve reaches at its last entry (Windows HDR builds), or null.</summary>
    public IReadOnlyList<int>? Mhc2PeakCodes { get; init; }

    /// <summary>
    /// The probe profiles of a mhc2-feedback-provisional build by role (base, R, G, B, R_minus, G_minus,
    /// B_minus, clut_R, clut_G, clut_B, clut_R_minus, clut_G_minus, clut_B_minus), or null.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Mhc2FeedbackProfiles { get; init; }

    /// <summary>The peak step of the MHC2 probe profiles, or null.</summary>
    public double? Mhc2FeedbackDelta { get; init; }

    /// <summary>The curve step of the shadow and cLUT probe profiles, or null.</summary>
    public double? Mhc2FeedbackShadowDelta { get; init; }

    /// <summary>The provenance contract the probe readings must be returned with, or null.</summary>
    public string? Mhc2FeedbackContract { get; init; }
}

/// <summary>
/// Generates profiling charts with targen, and builds a display profile from readings with colprof,
/// adding the calibration (VCGT, applycal or MHC2) and CICP tags, then checks it with profcheck.
/// Profiles are written to an <see cref="IccProfileLibrary"/> folder.
/// </summary>
public sealed partial class IccProfileBuilder
{
    private readonly IArgyllRunner _runner;

    public IccProfileBuilder(IArgyllRunner runner, IccProfileLibrary library)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        Library = library ?? throw new ArgumentNullException(nameof(library));
    }

    public IccProfileLibrary Library { get; }

    /// <summary>Folder for the working files of one run; it is deleted afterwards.</summary>
    private static string NewWorkFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "tpgc-icc-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void DeleteFolder(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A locked temporary file is left for the system to clear.
        }
    }

    private void Require(string tool)
    {
        if (!_runner.HasTool(tool)) throw new IccProfileException($"The ArgyllCMS {tool} tool is missing from this installation.");
    }

    /// <summary>Generates a chart with targen. <paramref name="preconditionPath"/> is an optional device profile to distribute the patches with.</summary>
    public async Task<List<ProfilePatch>> GeneratePatchesAsync(PatchSetSettings settings, string? preconditionPath = null, CancellationToken cancellationToken = default)
    {
        Require("targen");
        var s = settings.Clamped();
        if (s.IsBelowMinimum) throw new IccProfileException($"Increase total patches to at least {s.StructuredMinimum} for the selected structured patch coverage.");
        if (string.IsNullOrEmpty(preconditionPath) && s.PreconditionProfile.Length > 0)
        {
            preconditionPath = Library.PathOf(s.PreconditionProfile) ?? throw new IccProfileException("Preconditioning profile was not found");
        }
        var folder = NewWorkFolder();
        try
        {
            var outputBase = Path.Combine(folder, "patches");
            var result = await _runner.RunAsync("targen", ArgyllCommands.Targen(s, outputBase, preconditionPath), folder, ArgyllCommands.TargenTimeout(s.PatchCount), cancellationToken).ConfigureAwait(false);
            if (result.TimedOut) throw new IccProfileException("ArgyllCMS patch generation timed out");
            if (result.ExitCode != 0 || !File.Exists(outputBase + ".ti1"))
            {
                throw new IccProfileException("ArgyllCMS patch generation failed" + (result.LastLine.Length > 0 ? ": " + result.LastLine : ""));
            }
            return ProfileData.ParseTi1(await File.ReadAllTextAsync(outputBase + ".ti1", cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    /// <summary>
    /// Builds a temporary low-quality shaper/matrix model from a short pre-read, then lets targen
    /// distribute the final chart in the measured display's response.
    /// </summary>
    public async Task<List<ProfilePatch>> GeneratePreconditionedPatchesAsync(IReadOnlyList<ProfileReading> preRead, IccBuildConfig config, CancellationToken cancellationToken = default)
    {
        Require("colprof");
        var rows = ProfileData.Normalize(preRead.Where(r => r.Name != IccMeasurement.MetadataWhiteName), 0, config.Category.InputMax);
        var folder = NewWorkFolder();
        try
        {
            var inputBase = Path.Combine(folder, "precondition");
            await File.WriteAllTextAsync(inputBase + ".ti3", ProfileData.MakeTi3(rows, config.Name + " precondition", config.MeterName), Encoding.ASCII, cancellationToken).ConfigureAwait(false);
            var profilePath = inputBase + ".icc";
            var options = new ArgyllCommands.ColprofOptions
            {
                Model = IccCatalog.Model("matrix"),
                Category = config.Category,
                TableResolution = "low",
                Description = config.Name + " precondition",
            };
            var result = await _runner.RunAsync("colprof", ArgyllCommands.Colprof(options, inputBase, profilePath), folder,
                ArgyllCommands.ColprofTimeout(options.Model, "low", rows.Count + 20), cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0 || !File.Exists(profilePath))
            {
                throw new IccProfileException("ArgyllCMS could not build the display pre-read model" + (result.LastLine.Length > 0 ? ": " + result.LastLine : ""));
            }
            return await GeneratePatchesAsync(config.PatchSettings with { PreconditionProfile = "" }, profilePath, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    /// <summary>The ICC description: the name, with the SDR target appended when the profile calibrates.</summary>
    public static string Description(IccBuildConfig config)
    {
        var name = config.Name.Length > 0 ? config.Name : "TPGC display profile";
        if (config.ProfileType is "sdr" or "windows-sdr" && config.CalibrationMode != "none")
        {
            var label = IccCatalog.TransferShortLabel(config.TargetTransfer);
            var suffix = config.ProfileType == "windows-sdr" ? $" (SDR MHC2, {label})" : $" (SDR, {label})";
            return (name.Length > 120 - suffix.Length ? name[..(120 - suffix.Length)] : name) + suffix;
        }
        return name.Length > 120 ? name[..120] : name;
    }

    /// <summary>Why a configuration cannot be built in TPGC, or null when it can.</summary>
    public static string? Unsupported(IccBuildConfig config)
    {
        var category = config.Category;
        if (category.Mhc2 && !config.Model.Mhc2) return "MHC2 profiles require a profile model with matrix and tone-curve fallback tags.";
        if (config.CalibrationMode is not ("vcgt" or "profile" or "none")) return "Unsupported calibration mode.";
        if (config.AvgDeviation is { } d && (!double.IsFinite(d) || d < 0 || d > 5)) return "Measurement deviation must be between 0 and 5 percent.";
        if (IccCatalog.EffectiveIccVersion(config.IccVersion, config.ProfileType) == "4.4" && !(config.Cicp ?? Cicp.DefaultFor(config.ProfileType)).IsSupported) return "Unsupported CICP code points.";
        return null;
    }

    /// <summary>Builds, checks and stores a profile from readings.</summary>
    /// <param name="config">What to build.</param>
    /// <param name="readings">The characterization readings (reference and metadata white readings are handled).</param>
    /// <param name="status">Receives stage messages.</param>
    /// <param name="cancellationToken">Stops the tools.</param>
    public async Task<IccBuildResult> BuildAsync(IccBuildConfig config, IReadOnlyList<ProfileReading> readings, IProgress<string>? status = null, CancellationToken cancellationToken = default)
    {
        using var targetWhite = new ProfileWhite(config.TargetWhite);
        if (Unsupported(config) is { } problem) throw new IccProfileException(problem);
        Require("colprof");
        Require("profcheck");
        if (config.ProfileType == "windows-hdr") return await BuildWindowsHdrAsync(config, readings, status, cancellationToken).ConfigureAwait(false);
        if (config.ProfileType == "kde-hdr" && config.CalibrationMode != "none") return await BuildKdeHdrAsync(config, readings, status, cancellationToken).ConfigureAwait(false);
        if (config.Mhc2Readings is not null) throw new IccProfileException("Separate MHC2 measurements require a calibrated Windows HDR profile");
        var category = config.Category;
        var model = config.Model;
        string iccVersion = IccCatalog.EffectiveIccVersion(config.IccVersion, config.ProfileType);
        var cicp = config.Cicp ?? Cicp.DefaultFor(config.ProfileType);

        var metadataWhite = readings.Where(r => r.Name == IccMeasurement.MetadataWhiteName).ToList();
        var rows = ProfileData.Normalize(readings.Where(r => r.Name != IccMeasurement.MetadataWhiteName), 0, category.InputMax);
        // A KDE HDR ramp that crossed presentation states cannot be profiled, as on Windows HDR.
        if (config.ProfileType == "kde-hdr") WindowsHdrMhc2.ValidateHdrNeutralResponseContinuity(rows.Select(Mhc2Row.From).ToList());
        var summary = ProfileData.Summarize(rows);
        string patchSet = config.Quality is "small" or "medium" or "large" ? config.Quality : "custom";

        // Calibration: curves for VCGT or applycal, and the MHC2 correction for Windows categories.
        double[][]? curves = null;
        Mhc2Correction? mhc2 = null;
        var notes = new List<string>();
        var fitRows = rows;
        string transfer = config.TargetTransfer is "gamma22" or "gamma24" or "bt1886" ? config.TargetTransfer : "srgb";
        if (!category.Hdr && config.CalibrationMode != "none")
        {
            status?.Report("Deriving the calibration curves...");
            var calibration = DisplayCalibration.SdrCurves(rows, summary, transfer);
            curves = calibration.Curves;
            if (calibration.FellBackToIdentity) notes.Add("The measured response could not be inverted cleanly, so the calibration curves were left at identity.");
            if (category.Mhc2)
            {
                mhc2 = DisplayCalibration.SdrMhc2(rows, summary, transfer);
                // The same uninvertible response would make the MHC2 curves just as wrong: keep the
                // white-point matrix and leave its curves at identity.
                if (calibration.FellBackToIdentity) mhc2 = mhc2 with { Curves = DisplayCalibration.Identity(mhc2.Curves[0].Length) };
                if (config.CalibrationMode == "vcgt")
                {
                    var matrix = Enumerable.Range(0, 3).Select(i => new[] { mhc2.Matrix[i, 0], mhc2.Matrix[i, 1], mhc2.Matrix[i, 2] }).ToArray();
                    curves = WindowsHdrMhc2.VcgtFromMhc2(matrix, mhc2.Curves, WindowsHdrMhc2.WireMatrix(false), curves[0].Length, hdr: false);
                }
            }
            else if (config.CalibrationMode == "vcgt") fitRows = DisplayCalibration.ApplyToRows(rows, curves);
        }
        if (category.Mhc2 && mhc2 is null)
        {
            double? peak = category.Hdr && metadataWhite.Count > 0 ? metadataWhite.Average(r => r.Y) : null;
            mhc2 = DisplayCalibration.IdentityMhc2(summary, category.Hdr, peak);
        }

        Directory.CreateDirectory(Library.Directory);
        var fileName = Library.UniqueFileName(IccProfileLibrary.ProfileFileName(config.Name, category, model));
        var outputPath = Path.Combine(Library.Directory, fileName);
        var description = Description(config);
        var folder = NewWorkFolder();
        try
        {
            // colprof
            var inputBase = Path.Combine(folder, "profile");
            var ti3 = ProfileData.MakeTi3(fitRows, description, config.MeterName);
            await File.WriteAllTextAsync(inputBase + ".ti3", ti3, Encoding.ASCII, cancellationToken).ConfigureAwait(false);
            var options = new ArgyllCommands.ColprofOptions
            {
                Model = model,
                Category = category,
                TableResolution = config.ProfileQuality,
                Description = description,
                DarkEmphasis = config.PatchSettings.DarkEmphasis,
                AverageDeviation = config.AvgDeviation,
                Icc44 = iccVersion == "4.4",
            };
            if (options.Icc44)
            {
                var help = await _runner.RunAsync("colprof", ["-?"], folder, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
                if (!help.Output.Contains("ICC v4.4", StringComparison.Ordinal)) throw new IccProfileException("ICC v4.4 profile creation requires the ICC v4.4/CICP build of ArgyllCMS");
            }
            status?.Report("Building the ICC profile with ArgyllCMS colprof...");
            var temporary = inputBase + ".icc";
            var built = await _runner.RunAsync("colprof", ArgyllCommands.Colprof(options, inputBase, temporary), folder,
                ArgyllCommands.ColprofTimeout(model, config.ProfileQuality, ti3.Split('\n').Length), cancellationToken).ConfigureAwait(false);
            if (built.TimedOut) throw new IccProfileException("ArgyllCMS profile creation timed out");
            if (built.ExitCode != 0 || !File.Exists(temporary) || new FileInfo(temporary).Length == 0)
            {
                throw new IccProfileException("ArgyllCMS profile creation failed" + (built.LastLine.Length > 0 ? ": " + built.LastLine : ""));
            }

            // Calibration and format tags.
            var profile = await File.ReadAllBytesAsync(temporary, cancellationToken).ConfigureAwait(false);
            var replacements = new Dictionary<string, byte[]?>(StringComparer.Ordinal)
            {
                ["vcgt"] = config.CalibrationMode == "vcgt" && curves is not null ? IccFile.VcgtTag(curves) : null,
                ["cicp"] = iccVersion == "4.4" ? IccFile.CicpTag(cicp) : null,
            };
            byte[]? mhc2Tag = null;
            if (mhc2 is not null)
            {
                mhc2Tag = IccFile.Mhc2Tag(mhc2.MinLuminance, mhc2.PeakLuminance, mhc2.Matrix, mhc2.Curves);
                replacements["MHC2"] = mhc2Tag;
                replacements["lumi"] = IccFile.XyzTag(0, mhc2.PeakLuminance, 0);
            }
            else replacements["MHC2"] = null;
            profile = IccFile.Rebuild(profile, replacements);
            await File.WriteAllBytesAsync(temporary, profile, cancellationToken).ConfigureAwait(false);

            if (config.CalibrationMode == "profile" && !category.Mhc2 && curves is not null)
            {
                status?.Report("Incorporating the calibration into the profile with ArgyllCMS applycal...");
                profile = await ApplyCalibrationAsync(profile, curves, folder, cancellationToken).ConfigureAwait(false);
            }
            // Private markers: the Windows association that owns an MHC2 profile, and where its calibration lives.
            profile = IccFile.Rebuild(profile, new Dictionary<string, byte[]?>(StringComparer.Ordinal)
            {
                ["pGAs"] = WindowsHdrMhc2.AssociationTag(config.ProfileType),
                ["pGCm"] = WindowsHdrMhc2.CalibrationContractTag(config.ProfileType, config.CalibrationMode, model),
            });
            await File.WriteAllBytesAsync(outputPath, profile, cancellationToken).ConfigureAwait(false);

            // Self-check against the characterization the profile describes.
            var validationRows = config.CalibrationMode == "profile" ? rows : fitRows;
            var validation = await CheckAndRecordAsync(config, readings, fileName, outputPath, profile, validationRows, description, patchSet, v =>
            {
                v = v with
                {
                    TargetTransfer = category.Hdr ? null : transfer,
                    // The finished profile: tags, curves, the matrix undoing the measured primaries, and lumi.
                    Mhc2 = mhc2Tag is not null
                        ? WindowsHdrMhc2.ValidateProfile(profile, mhc2Tag,
                            WindowsHdrMhc2.MeasuredPrimaryMatrix(WindowsHdrMhc2.Summarize(rows.Select(Mhc2Row.From).ToList())),
                            WindowsHdrMhc2.WireMatrix(category.Hdr), mhc2!.PeakLuminance, config.ProfileType,
                            expectCalibration: config.CalibrationMode != "none")
                        : null,
                };
                return v.Mhc2 is null ? v : v with { Note = "ArgyllCMS checks the saved characterization fit. The MHC2 self-check also verifies the correction tag structure, adjustment curves and luminance metadata." };
            }, status, cancellationToken).ConfigureAwait(false);

            return new IccBuildResult
            {
                FileName = fileName,
                Path = outputPath,
                Validation = validation,
                Config = config,
                Calibration = config.CalibrationMode == "none" ? null : curves,
                Note = string.Join(" ", notes),
                Patches = rows.Count,
                WhiteNits = summary.White.Y,
                BlackNits = summary.Black.Y,
            };
        }
        catch
        {
            DeleteOutputs(outputPath);
            throw;
        }
        finally
        {
            DeleteFolder(folder);
        }
    }

    /// <summary>Removes a failed build's profile and side files.</summary>
    private static void DeleteOutputs(string outputPath)
    {
        foreach (var leftover in new[] { outputPath, outputPath + ".validation.json", outputPath + ".measurements.json", Path.ChangeExtension(outputPath, ".ti3") })
        {
            try
            {
                if (File.Exists(leftover)) File.Delete(leftover);
            }
            catch (IOException)
            {
                // Best effort: a half-written profile must not appear in the history.
            }
        }
    }

    /// <summary>
    /// Checks a saved profile against <paramref name="validationRows"/> with profcheck (their .ti3 is
    /// kept beside the profile), then writes the .validation.json and .measurements.json side files.
    /// <paramref name="annotate"/> adds the build-specific validation fields.
    /// </summary>
    private async Task<IccValidation> CheckAndRecordAsync(IccBuildConfig config, IReadOnlyList<ProfileReading> readings, string fileName, string outputPath, byte[] profile,
        IReadOnlyList<ProfileRow> validationRows, string description, string patchSet, Func<IccValidation, IccValidation> annotate, IProgress<string>? status, CancellationToken cancellationToken)
    {
        var category = config.Category;
        var model = config.Model;
        var ti3Path = Path.ChangeExtension(outputPath, ".ti3");
        await File.WriteAllTextAsync(ti3Path, ProfileData.MakeTi3(validationRows, description, config.MeterName), Encoding.ASCII, cancellationToken).ConfigureAwait(false);
        status?.Report("Checking the profile fit with ArgyllCMS profcheck...");
        var check = await _runner.RunAsync("profcheck", ArgyllCommands.Profcheck(ti3Path, outputPath), Library.Directory,
            ArgyllCommands.ProfcheckTimeout(validationRows.Count), cancellationToken).ConfigureAwait(false);
        if (check.ExitCode != 0) throw new IccProfileException("ArgyllCMS profile validation failed" + (check.LastLine.Length > 0 ? ": " + check.LastLine : ""));
        var validation = annotate(IccValidation.FromProfcheck(ArgyllCommands.ParseProfcheck(check.Output), validationRows, profile, model, patchSet) with
        {
            Engine = "ArgyllCMS profcheck",
            ProfileQuality = config.ProfileQuality,
            B2aGrid = category.Hdr && model.IsClut ? config.B2aGrid : null,
            ProfileType = config.ProfileType,
            CalibrationMode = config.CalibrationMode,
            IccVersion = IccCatalog.EffectiveIccVersion(config.IccVersion, config.ProfileType),
        });
        await File.WriteAllTextAsync(outputPath + ".validation.json", validation.ToJson(), cancellationToken).ConfigureAwait(false);

        var saved = new SavedMeasurements
        {
            Created = DateTimeOffset.UtcNow,
            Profile = fileName,
            ProfileType = config.ProfileType,
            ReuseSignature = config.ReuseSignature,
            SignalMode = category.SignalMode,
            BuildConfig = config,
            Readings = readings.ToList(),
        };
        await File.WriteAllTextAsync(outputPath + ".measurements.json", JsonSerializer.Serialize(saved, IccValidation.Json), cancellationToken).ConfigureAwait(false);
        return validation;
    }

    /// <summary>
    /// Composes calibration curves into both directions of a profile with applycal, so the profile
    /// accepts raw device values without a VCGT. ICC v4 headers and multi-language text tags, which
    /// applycal cannot copy, are swapped for v2 forms during the call and put back afterwards.
    /// </summary>
    private async Task<byte[]> ApplyCalibrationAsync(byte[] profile, double[][] curves, string folder, CancellationToken cancellationToken)
    {
        Require("applycal");
        var calPath = Path.Combine(folder, "profile.cal");
        await File.WriteAllTextAsync(calPath, DisplayCalibration.CalFile(curves), Encoding.ASCII, cancellationToken).ConfigureAwait(false);
        var mluc = IccFile.ReadTags(profile).Where(t => t.Type == "mluc").ToDictionary(t => t.Signature, t => t.Data, StringComparer.Ordinal);
        var input = profile;
        if (mluc.Count > 0)
        {
            var swap = mluc.Keys.ToDictionary(k => k, k => (byte[]?)null, StringComparer.Ordinal);
            if (mluc.ContainsKey("desc")) swap["desc"] = TextDescription("TPGC display profile");
            if (mluc.ContainsKey("cprt")) swap["cprt"] = IccFile.TextTag("TPGC");
            input = IccFile.Rebuild(profile, swap);
        }
        var version = profile.AsSpan(8, 4).ToArray();
        if (version[0] >= 4)
        {
            input = input.ToArray();
            input[8] = 2; input[9] = 0x10; input[10] = 0; input[11] = 0;
        }
        var inPath = Path.Combine(folder, "applycal-in.icc");
        var outPath = Path.Combine(folder, "applycal-out.icc");
        await File.WriteAllBytesAsync(inPath, input, cancellationToken).ConfigureAwait(false);
        var result = await _runner.RunAsync("applycal", ArgyllCommands.Applycal(calPath, inPath, outPath), folder, TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0 || !File.Exists(outPath) || new FileInfo(outPath).Length == 0)
        {
            throw new IccProfileException("ArgyllCMS could not incorporate the calibration into the ICC" + (result.LastLine.Length > 0 ? ": " + result.LastLine : ""));
        }
        var output = await File.ReadAllBytesAsync(outPath, cancellationToken).ConfigureAwait(false);
        if (version[0] >= 4) version.CopyTo(output, 8);
        if (mluc.Count > 0) output = IccFile.Rebuild(output, mluc.ToDictionary(p => p.Key, p => (byte[]?)p.Value, StringComparer.Ordinal));
        return output;
    }

    /// <summary>An ICC v2 textDescriptionType tag.</summary>
    private static byte[] TextDescription(string text)
    {
        var ascii = Encoding.ASCII.GetBytes(text + "\0");
        var data = new byte[12 + ascii.Length + 4 + 4 + 2 + 1 + 67];
        "desc"u8.CopyTo(data);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), (uint)ascii.Length);
        ascii.CopyTo(data, 12);
        return data;
    }

    /// <summary>A short summary of a build for the status line.</summary>
    public static string Summary(IccBuildResult result) => string.Create(CultureInfo.InvariantCulture,
        $"{result.FileName}: {result.Validation.Grade} profile fit, average ΔE00 {result.Validation.AverageDe00:0.000}, peak {result.Validation.PeakDe00:0.000} over {result.Patches} patches.");
}
