using System.Text;
using System.Text.Json;

namespace Tpgc.Calibration.Profiling;

/// <summary>The Windows HDR MHC2 build: measured MHC2, the cLUT second pass and the active-path stages.</summary>
public sealed partial class IccProfileBuilder
{
    /// <summary>The provenance contract a final Windows HDR build requires of its active-path readings.</summary>
    public const string Mhc2ProfileResponseContract = WindowsHdrMhc2.ProfileResponseContract;

    private static readonly HashSet<string> HdrMetadataWhiteNames = new(StringComparer.Ordinal) { "ICC HDR Metadata White", "ICC Full Frame White" };

    /// <summary>True for a reading measured through the active Windows HDR path, which belongs in <see cref="IccBuildConfig.Mhc2Readings"/>.</summary>
    public static bool IsMhc2ReadingName(string name) =>
        name is not null && (name.StartsWith("ICC MHC2 ", StringComparison.Ordinal) || name.StartsWith("ICC Neutral Jacobian ", StringComparison.Ordinal));

    /// <summary>The readings <see cref="ProfileData.Normalize"/> keeps.</summary>
    private static bool Usable(ProfileReading? r) =>
        r is not null && r.InputMax is (255 or 1023 or 4095)
        && double.IsFinite(r.X) && double.IsFinite(r.Y) && double.IsFinite(r.Z) && Math.Min(r.X, Math.Min(r.Y, r.Z)) >= 0
        && new[] { r.RCode, r.GCode, r.BCode }.All(c => c >= 0 && c <= r.InputMax);

    private static ProfileRow ToProfileRow(Mhc2Row row) => new(row.Name, row.Rgb[0], row.Rgb[1], row.Rgb[2], row.InputMax, row.Xyz[0], row.Xyz[1], row.Xyz[2]);

    private async Task<byte[]> RunColprofAsync(IccBuildConfig config, IReadOnlyList<ProfileRow> rows, string description, string inputBase, string outputPath, CancellationToken cancellationToken)
    {
        var ti3 = ProfileData.MakeTi3(rows, description, config.MeterName);
        await File.WriteAllTextAsync(inputBase + ".ti3", ti3, Encoding.ASCII, cancellationToken).ConfigureAwait(false);
        var options = new ArgyllCommands.ColprofOptions
        {
            Model = config.Model,
            Category = config.Category,
            TableResolution = config.ProfileQuality,
            Description = description,
            DarkEmphasis = config.PatchSettings.DarkEmphasis,
            AverageDeviation = config.AvgDeviation,
            Icc44 = IccCatalog.EffectiveIccVersion(config.IccVersion, config.ProfileType) == "4.4",
        };
        var folder = Path.GetDirectoryName(inputBase)!;
        var built = await _runner.RunAsync("colprof", ArgyllCommands.Colprof(options, inputBase, outputPath), folder,
            ArgyllCommands.ColprofTimeout(config.Model, config.ProfileQuality, ti3.Split('\n').Length), cancellationToken).ConfigureAwait(false);
        if (built.TimedOut) throw new IccProfileException("ArgyllCMS profile creation timed out");
        if (built.ExitCode != 0 || !File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
        {
            throw new IccProfileException("ArgyllCMS profile creation failed" + (built.LastLine.Length > 0 ? ": " + built.LastLine : ""));
        }
        return await File.ReadAllBytesAsync(outputPath, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds a Windows HDR profile. MHC2 carries the measured white-point matrix and post-PQ curves
    /// (identity without calibration); cLUT models get the A2B second pass, the explicit B2A
    /// calibration and, with <see cref="IccBuildConfig.Mhc2Readings"/>, an MHC2 fitted to the active
    /// Windows path and refined from the closed-loop feedback readings.
    /// </summary>
    private async Task<IccBuildResult> BuildWindowsHdrAsync(IccBuildConfig config, IReadOnlyList<ProfileReading> readings, IProgress<string>? status, CancellationToken cancellationToken)
    {
        string stage = config.Stage ?? "";
        // The seed is the profile installed while the active path is measured: the same fit with a null MHC2.
        if (stage == "mhc2-seed") config = config with { CalibrationMode = "none", Mhc2Readings = null };
        var category = config.Category;
        var model = config.Model;
        string mode = config.CalibrationMode;
        bool clut = model.IsClut;
        string iccVersion = IccCatalog.EffectiveIccVersion(config.IccVersion, config.ProfileType);
        var cicp = config.Cicp ?? Cicp.DefaultFor(config.ProfileType);
        int inputMax = category.InputMax;
        if (clut && config.B2aGrid is not (33 or 65)) throw new IccProfileException("HDR B2A cube density must be 33 or 65");

        var allRows = ProfileData.Normalize(readings, 0, inputMax);
        var metadataWhite = allRows.Where(r => HdrMetadataWhiteNames.Contains(r.Name)).ToList();
        var profileRows = allRows.Where(r => !HdrMetadataWhiteNames.Contains(r.Name)).ToList();
        var rawRows = profileRows.Select(Mhc2Row.From).ToList();
        var mhc2ProfileRows = rawRows;
        bool separate = config.Mhc2Readings is not null;
        List<ProfileReading>? savedMhc2Readings = null;
        if (separate)
        {
            if (mode == "none") throw new IccProfileException("Separate MHC2 measurements require a calibrated Windows HDR profile");
            // Sentinels are series-integrity evidence, not characterization samples.
            bool Keep(string name) => !HdrMetadataWhiteNames.Contains(name) && !WindowsHdrMhc2.IsSentinelName(name);
            mhc2ProfileRows = ProfileData.Normalize(config.Mhc2Readings!, 0, inputMax).Where(r => Keep(r.Name)).Select(Mhc2Row.From).ToList();
            savedMhc2Readings = config.Mhc2Readings!.Where(r => Usable(r) && Keep(r.Name)).ToList();
        }
        WindowsHdrMhc2.ValidateHdrNeutralResponseContinuity(rawRows);
        var mhc2FitRows = mhc2ProfileRows;
        if (separate)
        {
            mhc2FitRows = mhc2ProfileRows.Where(r => !WindowsHdrMhc2.IsProfileResponseFeedbackName(r.Name)).ToList();
            if (mhc2FitRows.Count == 0) mhc2FitRows = mhc2ProfileRows;
            WindowsHdrMhc2.ValidateHdrNeutralResponseContinuity(mhc2FitRows);
            WindowsHdrMhc2.ValidateActiveShadowCoverage(mhc2FitRows);
            WindowsHdrMhc2.ValidateActiveResponseCoherence(mhc2FitRows);
            if (mode == "profile" && clut && stage == "mhc2-final")
            {
                if (config.Mhc2FeedbackContract != Mhc2ProfileResponseContract)
                {
                    throw new IccProfileException("Final HDR MHC2 build requires current active-path response provenance; remeasure the active profile path");
                }
                WindowsHdrMhc2.ValidateCurveFeedbackComplete(mhc2ProfileRows);
            }
        }
        if (metadataWhite.Count == 0) throw new IccProfileException("HDR MHC2 profiling requires an HDR metadata white measurement");
        double metadataWhiteY = metadataWhite[0].Y;

        // MHC2 and the summary describe the raw panel; the active rows describe the Windows path.
        var summary = WindowsHdrMhc2.Summarize(rawRows);
        var mhc2Summary = separate ? WindowsHdrMhc2.Summarize(mhc2FitRows) : summary;
        double blackY = summary.Black.Xyz[1];
        var wire = WindowsHdrMhc2.WireMatrix(hdr: true);
        string patchSet = config.Quality is "small" or "medium" or "large" ? config.Quality : "custom";
        var notes = new List<string>();

        status?.Report("Deriving the HDR MHC2 correction...");
        var mhc2 = WindowsHdrMhc2.Payload(summary, rawRows, applyCalibration: mode != "none", hdrNeutralHeadroom: mode != "none" && !clut);
        var calibration = WindowsHdrMhc2.VcgtFromMhc2(mhc2.Matrix, mhc2.Luts, wire);
        bool degenerate = false;
        if (mode != "none" && WindowsHdrMhc2.TrimDeviation(calibration) > 0.08)
        {
            // A calibration is a trim; a sparse set can invert into a wire-to-linear map instead.
            degenerate = true;
            calibration = WindowsHdrMhc2.IdentityCurves(WindowsHdrMhc2.VcgtEntries);
            mhc2 = WindowsHdrMhc2.Payload(summary, rawRows, applyCalibration: true, lutsOverride: WindowsHdrMhc2.IdentityCurves(WindowsHdrMhc2.HdrLutEntries), hdrNeutralHeadroom: !clut);
            notes.Add("The measured response could not be inverted cleanly, so the MHC2 curves were left at identity.");
        }

        Directory.CreateDirectory(Library.Directory);
        var fileName = Library.UniqueFileName(IccProfileLibrary.ProfileFileName(config.Name, category, model));
        var outputPath = Path.Combine(Library.Directory, fileName);
        var description = Description(config);
        var written = new List<string> { outputPath, outputPath + ".validation.json", outputPath + ".measurements.json", Path.ChangeExtension(outputPath, ".ti3") };
        var folder = NewWorkFolder();
        try
        {
            if (iccVersion == "4.4")
            {
                var help = await _runner.RunAsync("colprof", ["-?"], folder, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
                if (!help.Output.Contains("ICC v4.4", StringComparison.Ordinal)) throw new IccProfileException("ICC v4.4 profile creation requires the ICC v4.4/CICP build of ArgyllCMS");
            }
            status?.Report("Building the ICC profile with ArgyllCMS colprof...");
            var profile = await RunColprofAsync(config, profileRows, description, Path.Combine(folder, "profile"), Path.Combine(folder, "profile.icc"), cancellationToken).ConfigureAwait(false);

            if (mode != "none" && clut)
            {
                // Second pass: curves from the fitted A2B and every neutral and mixed row.
                status?.Report("Refining the MHC2 curves from the fitted profile...");
                var rawLuts = WindowsHdrMhc2.ProfileAdjustmentLuts(profile, rawRows, calibration, summary.Black, summary.White, mhc2.Matrix, rawMeasurementModel: !separate);
                var raw = WindowsHdrMhc2.Payload(summary, rawRows, applyCalibration: true, lutsOverride: rawLuts, hdrNeutralHeadroom: separate);
                var rawCalibration = WindowsHdrMhc2.VcgtFromMhc2(raw.Matrix, raw.Luts, wire);
                mhc2 = separate ? WindowsHdrMhc2.FromActiveProfile(profile, mhc2ProfileRows, mhc2Summary) : raw;
                calibration = rawCalibration;
            }
            double rawPeak = Math.Max(summary.White.Xyz[1], blackY + 0.0001);
            double luminance = blackY + (mhc2.CalibratedPeak - blackY) / (rawPeak - blackY) * (metadataWhiteY - blackY);
            profile = IccFile.Rebuild(profile, new Dictionary<string, byte[]?> { ["MHC2"] = mhc2.Tag, ["lumi"] = IccFile.XyzTag(0, luminance, 0) });
            profile = IccFile.Rebuild(profile, new Dictionary<string, byte[]?> { ["vcgt"] = mode == "vcgt" ? IccFile.VcgtTag(calibration) : null });
            profile = IccFile.Rebuild(profile, new Dictionary<string, byte[]?> { ["cicp"] = iccVersion == "4.4" ? IccFile.CicpTag(cicp) : null });
            var check = WindowsHdrMhc2.ValidateProfile(profile, mhc2.Tag, WindowsHdrMhc2.MeasuredPrimaryMatrix(mhc2Summary), wire, luminance, config.ProfileType, mode != "none");
            if (clut)
            {
                // Raw-flavour corridor: the BToA neutral axis rebuilt from the embedded characterization.
                status?.Report("Repairing the BToA neutral corridor...");
                profile = IccB2aRepair.Repair(profile);
            }

            double[][]? fitCalibration = null;
            var validationRows = profileRows;
            if (mode == "profile" && clut)
            {
                // The explicit cLUT path keeps the raw-display calibration in its B2A output shapers.
                status?.Report("Building the calibrated virtual-device model with ArgyllCMS colprof...");
                var rawProfile = profile;
                var modeled = calibration;
                var composedPrimary = degenerate
                    ? calibration
                    : WindowsHdrMhc2.VcgtFromMhc2(mhc2.Matrix, WindowsHdrMhc2.HdrAdjustmentLuts(rawRows, summary, 256, wire, mhc2.Matrix, holdPlateau: false), wire);
                if (WindowsHdrMhc2.TrimDeviation(modeled) > 0.08)
                {
                    if (!degenerate) modeled = WindowsHdrMhc2.Copy(composedPrimary);
                    else throw new IccProfileException("This characterization lacks the dense neutral ramp a no-VCGT (composed) profile needs. Rebuild with Calibration with VCGT, or characterize with a grey ramp included.");
                }
                fitCalibration = modeled;
                validationRows = WindowsHdrMhc2.ApplyCalibrationToRows(rawRows, fitCalibration).Select(ToProfileRow).ToList();
                var virtualProfile = await RunColprofAsync(config, validationRows, description, Path.Combine(folder, "virtual"), Path.Combine(folder, "virtual.icc"), cancellationToken).ConfigureAwait(false);
                status?.Report("Shaping the BToA table for PQ...");
                var reshaped = IccFile.TagMap(WindowsHdrMhc2.ReshapeB2aForPq(virtualProfile, luminance, modeled, config.B2aGrid));
                var replacements = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
                foreach (var signature in new[] { "B2A0", "B2A1", "B2A2" })
                {
                    if (reshaped.TryGetValue(signature, out var data)) replacements[signature] = data;
                }
                profile = IccFile.Rebuild(rawProfile, replacements);
                profile = IccFile.Rebuild(profile, new Dictionary<string, byte[]?>
                {
                    ["MHC2"] = mhc2.Tag,
                    ["vcgt"] = null,
                    ["lumi"] = IccFile.XyzTag(0, luminance, 0),
                    ["cicp"] = iccVersion == "4.4" ? IccFile.CicpTag(cicp) : null,
                });
                status?.Report("Repairing the BToA neutral corridor...");
                profile = IccB2aRepair.Repair(profile, ProfileData.MakeTi3(profileRows, description, config.MeterName), fitCalibration);
            }

            if (separate && mode != "none" && clut)
            {
                // Refit the independent MHC2 against the exact final A2B model.
                status?.Report("Fitting MHC2 to the active Windows path...");
                mhc2 = WindowsHdrMhc2.FromActiveProfile(profile, mhc2ProfileRows, mhc2Summary);
                double activeBlack = mhc2Summary.Black.Xyz[1];
                double activePeak = Math.Max(mhc2Summary.White.Xyz[1], activeBlack + 0.0001);
                luminance = blackY + (mhc2.CalibratedPeak - activeBlack) / (activePeak - activeBlack) * (metadataWhiteY - blackY);
                profile = IccFile.Rebuild(profile, new Dictionary<string, byte[]?>
                {
                    ["MHC2"] = mhc2.Tag,
                    ["lumi"] = IccFile.XyzTag(0, luminance, 0),
                    ["vcgt"] = null,
                    ["cicp"] = iccVersion == "4.4" ? IccFile.CicpTag(cicp) : null,
                });
                check = WindowsHdrMhc2.ValidateProfile(profile, mhc2.Tag, WindowsHdrMhc2.MeasuredPrimaryMatrix(mhc2Summary), wire, luminance, config.ProfileType);
            }

            if (mode == "profile" && clut)
            {
                // Close both consumers on the measured feedback: the explicit cLUT corridor and MHC2.
                var finalMhc2 = IccFile.TagMap(profile).GetValueOrDefault("MHC2") ?? throw new IccProfileException("Windows HDR cLUT matching requires an MHC2 tag");
                var gains = WindowsHdrMhc2.NeutralGains(WindowsHdrMhc2.Mhc2Matrix(finalMhc2), wire);
                double calibratedWhite = mhc2.CalibratedPeak;
                if (stage == "mhc2-final") WindowsHdrMhc2.ValidateCurveFeedbackRecoverable(mhc2ProfileRows, "ICC MHC2 Curve Feedback", calibratedWhite);
                var reference = WindowsHdrMhc2.Mhc2LutsFromFinalB2a(profile, finalMhc2);
                var corrected = WindowsHdrMhc2.Copy(reference);
                bool borrowed = WindowsHdrMhc2.ApplyBorrowedShadowGreys(corrected, mhc2ProfileRows, gains);
                bool fed = WindowsHdrMhc2.ApplyProfileCurveFeedback(corrected, mhc2ProfileRows, gains, calibratedWhite, "ICC cLUT Curve Feedback",
                    codes: WindowsHdrMhc2.ClutFeedbackCodes, holdTop: true);
                if (fed || borrowed) profile = WindowsHdrMhc2.B2aWithShadowLuts(profile, reference, corrected, gains, sourceLimit: 1.0);
                profile = WindowsHdrMhc2.B2aWithLadderTrim(profile, mhc2ProfileRows);
                profile = WindowsHdrMhc2.B2aWithPeakDrive(profile, mhc2ProfileRows);

                var matching = WindowsHdrMhc2.Mhc2AdjustmentLuts(finalMhc2);
                WindowsHdrMhc2.ApplyProfileCurveFeedback(matching, mhc2ProfileRows, gains, calibratedWhite, "ICC MHC2 Curve Feedback", codes: WindowsHdrMhc2.MidbandFeedbackCodes);
                WindowsHdrMhc2.ApplyProbeLuminanceTrim(matching, mhc2ProfileRows, gains);
                WindowsHdrMhc2.ApplyFinalPeakFeedback(matching, mhc2ProfileRows, gains, calibratedWhite);
                WindowsHdrMhc2.ApplyUpperNeutralJacobians(matching, mhc2ProfileRows, gains);
                finalMhc2 = WindowsHdrMhc2.Mhc2WithAdjustmentLuts(finalMhc2, matching);
                profile = IccFile.Rebuild(profile, new Dictionary<string, byte[]?> { ["MHC2"] = finalMhc2 });
                check = WindowsHdrMhc2.ValidateProfile(profile, finalMhc2, WindowsHdrMhc2.MeasuredPrimaryMatrix(mhc2Summary), wire, luminance, config.ProfileType);
            }
            profile = IccFile.Rebuild(profile, new Dictionary<string, byte[]?>
            {
                ["pGAs"] = WindowsHdrMhc2.AssociationTag(config.ProfileType),
                ["pGCm"] = WindowsHdrMhc2.CalibrationContractTag(config.ProfileType, mode, model, independentMhc2: separate),
            });
            await File.WriteAllBytesAsync(outputPath, profile, cancellationToken).ConfigureAwait(false);

            Dictionary<string, string>? feedbackProfiles = null;
            if (stage == "mhc2-feedback-provisional")
            {
                status?.Report("Writing the closed-loop feedback probe profiles...");
                var feedbackMhc2 = IccFile.TagMap(profile).GetValueOrDefault("MHC2") ?? throw new IccProfileException("Final feedback profile requires an MHC2 tag");
                string stem = IccProfileLibrary.SafeBaseName(config.Name);
                feedbackProfiles = new Dictionary<string, string>(StringComparer.Ordinal) { ["base"] = fileName };
                async Task WriteProbeAsync(string key, string probeFileName, byte[] probe)
                {
                    var name = Library.UniqueFileName(probeFileName);
                    var path = Path.Combine(Library.Directory, name);
                    written.Add(path);
                    await File.WriteAllBytesAsync(path, probe, cancellationToken).ConfigureAwait(false);
                    feedbackProfiles[key] = name;
                }
                const double shadowDelta = WindowsHdrMhc2.CurveFeedbackDelta;
                string[] labels = ["R", "G", "B"];
                for (int channel = 0; channel < 3; channel++)
                {
                    string label = labels[channel];
                    await WriteProbeAsync(label, $"{stem}-MHC2-Final-Feedback-{label}-Probe.icc",
                        WindowsHdrMhc2.Mhc2ProfileWithCurveProbe(profile, channel, WindowsHdrMhc2.PeakFeedbackDelta, shadowDelta)).ConfigureAwait(false);
                    await WriteProbeAsync("clut_" + label, $"{stem}-cLUT-Final-Feedback-{label}-Probe.icc",
                        WindowsHdrMhc2.B2aProfileWithCurveProbe(profile, feedbackMhc2, channel, shadowDelta)).ConfigureAwait(false);
                    await WriteProbeAsync(label + "_minus", $"{stem}-MHC2-Final-Feedback-{label}-Minus-Probe.icc",
                        WindowsHdrMhc2.Mhc2ProfileWithCurveProbe(profile, channel, 0.0, -shadowDelta)).ConfigureAwait(false);
                    await WriteProbeAsync("clut_" + label + "_minus", $"{stem}-cLUT-Final-Feedback-{label}-Minus-Probe.icc",
                        WindowsHdrMhc2.B2aProfileWithCurveProbe(profile, feedbackMhc2, channel, -shadowDelta)).ConfigureAwait(false);
                }
            }

            // Self-check: the .ti3 keeps the raw characterization; the calibrated rows label the patches the profile describes.
            var ti3Path = Path.ChangeExtension(outputPath, ".ti3");
            await File.WriteAllTextAsync(ti3Path, ProfileData.MakeTi3(profileRows, description, config.MeterName), Encoding.ASCII, cancellationToken).ConfigureAwait(false);
            status?.Report("Checking the profile fit with ArgyllCMS profcheck...");
            var profcheck = await _runner.RunAsync("profcheck", ArgyllCommands.Profcheck(ti3Path, outputPath), Library.Directory,
                ArgyllCommands.ProfcheckTimeout(validationRows.Count), cancellationToken).ConfigureAwait(false);
            if (profcheck.ExitCode != 0) throw new IccProfileException("ArgyllCMS profile validation failed" + (profcheck.LastLine.Length > 0 ? ": " + profcheck.LastLine : ""));
            var validation = IccValidation.FromProfcheck(ArgyllCommands.ParseProfcheck(profcheck.Output), validationRows, profile, model, patchSet) with
            {
                Engine = "ArgyllCMS profcheck",
                ProfileQuality = config.ProfileQuality,
                B2aGrid = clut ? config.B2aGrid : null,
                ProfileType = config.ProfileType,
                TargetTransfer = null,
                CalibrationMode = mode,
                IccVersion = iccVersion,
                Mhc2 = check,
                Note = "ArgyllCMS checks the saved characterization fit. The MHC2 self-check also verifies the correction tag structure, matrix direction, adjustment curves and luminance metadata.",
            };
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
                Mhc2Readings = savedMhc2Readings,
            };
            await File.WriteAllTextAsync(outputPath + ".measurements.json", JsonSerializer.Serialize(saved, IccValidation.Json), cancellationToken).ConfigureAwait(false);

            return new IccBuildResult
            {
                FileName = fileName,
                Path = outputPath,
                Validation = validation,
                Config = config,
                Calibration = mode == "none" ? null : fitCalibration ?? calibration,
                Note = string.Join(" ", notes),
                Patches = profileRows.Count,
                WhiteNits = summary.White.Xyz[1],
                BlackNits = blackY,
                CalibratedWhiteNits = mhc2.CalibratedPeak,
                MetadataWhiteNits = metadataWhiteY,
                Mhc2PeakCodes = mhc2.Luts.Select(curve => (int)Math.Round(Math.Max(0.0, Math.Min(1.0, curve[^1])) * inputMax, MidpointRounding.ToEven)).ToList(),
                Mhc2FeedbackProfiles = feedbackProfiles,
                Mhc2FeedbackDelta = feedbackProfiles is null ? null : WindowsHdrMhc2.PeakFeedbackDelta,
                Mhc2FeedbackShadowDelta = feedbackProfiles is null ? null : WindowsHdrMhc2.CurveFeedbackDelta,
                Mhc2FeedbackContract = feedbackProfiles is null ? null : Mhc2ProfileResponseContract,
            };
        }
        catch
        {
            foreach (var leftover in written)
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
            throw;
        }
        finally
        {
            DeleteFolder(folder);
        }
    }
}
