namespace Tpgc.Calibration.Profiling;

/// <summary>The calibrated KDE HDR build: PQ calibration curves as a VCGT, through applycal, or composed into the B2A shapers.</summary>
public sealed partial class IccProfileBuilder
{
    /// <summary>
    /// The KDE HDR calibration curves: the neutral-axis behaviour of the Windows HDR MHC2 correction
    /// (measured white-point matrix and PQ curves, no neutral headroom), or identity when the
    /// measured response cannot be inverted into a trim.
    /// </summary>
    public static (Mhc2Payload Mhc2, double[][] Calibration, bool Degenerate) KdeHdrCalibration(Mhc2Summary summary, IReadOnlyList<Mhc2Row> rows)
    {
        var wire = WindowsHdrMhc2.WireMatrix(hdr: true);
        var mhc2 = WindowsHdrMhc2.Payload(summary, rows, applyCalibration: true);
        var calibration = WindowsHdrMhc2.VcgtFromMhc2(mhc2.Matrix, mhc2.Luts, wire);
        if (WindowsHdrMhc2.TrimDeviation(calibration) <= 0.08) return (mhc2, calibration, false);
        // A calibration is a trim; a sparse set can invert into a wire-to-linear map instead.
        mhc2 = WindowsHdrMhc2.Payload(summary, rows, applyCalibration: true, lutsOverride: WindowsHdrMhc2.IdentityCurves(WindowsHdrMhc2.HdrLutEntries));
        return (mhc2, WindowsHdrMhc2.IdentityCurves(WindowsHdrMhc2.VcgtEntries), true);
    }

    /// <summary>
    /// The curves a composed (no-VCGT) KDE HDR cLUT profile carries: the primary-axis curves with an
    /// unheld tail, or the A2B-refined curves when the held and unheld tails agree and the refinement
    /// keeps at least 75% of the measured peak. Falls back to the primary-axis curves when the result
    /// is not a trim.
    /// </summary>
    /// <exception cref="IccProfileException">Every derivation is degenerate.</exception>
    public static double[][] KdeHdrComposedCalibration(byte[] rawProfile, IReadOnlyList<Mhc2Row> rows, Mhc2Summary summary, Mhc2Payload mhc2, double[][] calibration, bool degenerate)
    {
        var wire = WindowsHdrMhc2.WireMatrix(hdr: true);
        var composedPrimary = degenerate
            ? calibration
            : WindowsHdrMhc2.VcgtFromMhc2(mhc2.Matrix, WindowsHdrMhc2.HdrAdjustmentLuts(rows, summary, 256, wire, mhc2.Matrix, holdPlateau: false), wire);
        bool keepPrimary = degenerate || calibration.Zip(composedPrimary).Any(pair => Math.Abs(pair.First[^1] - pair.Second[^1]) > 1e-9);
        var modeled = composedPrimary;
        if (!keepPrimary)
        {
            var luts = WindowsHdrMhc2.ProfileAdjustmentLuts(rawProfile, rows, calibration, summary.Black, summary.White, mhc2.Matrix);
            var refined = WindowsHdrMhc2.Payload(summary, rows, applyCalibration: true, lutsOverride: luts);
            // A calibration is a trim, never a 25% peak cut.
            if (refined.CalibratedPeak >= 0.75 * summary.White.Xyz[1]) modeled = WindowsHdrMhc2.VcgtFromMhc2(refined.Matrix, refined.Luts, wire);
        }
        if (WindowsHdrMhc2.TrimDeviation(modeled) > 0.08)
        {
            // Output tables without calibration would send raw PQ codes to a panel that only tracks PQ through it.
            if (degenerate) throw new IccProfileException("This characterization lacks the dense neutral ramp a no-VCGT (composed) profile needs. Rebuild with Calibration with VCGT, or characterize with a grey ramp included.");
            modeled = WindowsHdrMhc2.Copy(composedPrimary);
        }
        return modeled;
    }

    /// <summary>
    /// Builds a calibrated KDE HDR profile. VCGT mode fits the calibrated rows and stores the curves
    /// (cLUT B2A tables get PQ shapers); profile mode composes the curves with applycal, and for cLUT
    /// models fits a calibrated virtual device whose PQ-shaped B2A output shapers carry the calibration.
    /// </summary>
    private async Task<IccBuildResult> BuildKdeHdrAsync(IccBuildConfig config, IReadOnlyList<ProfileReading> readings, IProgress<string>? status, CancellationToken cancellationToken)
    {
        if (config.Mhc2Readings is not null) throw new IccProfileException("Separate MHC2 measurements require a calibrated Windows HDR profile");
        var category = config.Category;
        var model = config.Model;
        string mode = config.CalibrationMode;
        bool clut = model.IsClut;
        bool composed = mode == "profile" && clut;
        string iccVersion = IccCatalog.EffectiveIccVersion(config.IccVersion, config.ProfileType);
        var cicp = config.Cicp ?? Cicp.DefaultFor(config.ProfileType);
        if (clut && config.B2aGrid is not (33 or 65)) throw new IccProfileException("HDR B2A cube density must be 33 or 65");

        var profileRows = ProfileData.Normalize(readings, 0, category.InputMax).Where(r => !HdrMetadataWhiteNames.Contains(r.Name)).ToList();
        var rawRows = profileRows.Select(Mhc2Row.From).ToList();
        WindowsHdrMhc2.ValidateHdrNeutralResponseContinuity(rawRows);
        var summary = WindowsHdrMhc2.Summarize(rawRows);
        double whiteY = summary.White.Xyz[1];
        string patchSet = config.Quality is "small" or "medium" or "large" ? config.Quality : "custom";
        var notes = new List<string>();

        status?.Report("Deriving the HDR calibration curves...");
        var (mhc2, calibration, degenerate) = KdeHdrCalibration(summary, rawRows);
        if (degenerate) notes.Add("The measured response could not be inverted cleanly, so the calibration curves were left at identity.");
        // VCGT profiles describe the calibrated display; the others describe it raw.
        var fitRows = mode == "vcgt" ? WindowsHdrMhc2.ApplyCalibrationToRows(rawRows, calibration).Select(ToProfileRow).ToList() : profileRows;

        Directory.CreateDirectory(Library.Directory);
        var fileName = Library.UniqueFileName(IccProfileLibrary.ProfileFileName(config.Name, category, model));
        var outputPath = Path.Combine(Library.Directory, fileName);
        var description = Description(config);
        var folder = NewWorkFolder();
        try
        {
            if (iccVersion == "4.4")
            {
                var help = await _runner.RunAsync("colprof", ["-?"], folder, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
                if (!help.Output.Contains("ICC v4.4", StringComparison.Ordinal)) throw new IccProfileException("ICC v4.4 profile creation requires the ICC v4.4/CICP build of ArgyllCMS");
            }
            status?.Report("Building the ICC profile with ArgyllCMS colprof...");
            // A composed build derives its calibration from a High-quality raw forward model.
            var firstPass = composed ? config with { ProfileQuality = "high" } : config;
            var profile = await RunColprofAsync(firstPass, fitRows, description, Path.Combine(folder, "profile"), Path.Combine(folder, "profile.icc"), cancellationToken).ConfigureAwait(false);
            profile = IccFile.Rebuild(profile, new Dictionary<string, byte[]?>(StringComparer.Ordinal) { ["vcgt"] = mode == "vcgt" ? IccFile.VcgtTag(calibration) : null });
            if (clut && mode == "vcgt")
            {
                // KWin applies the VCGT; the B2A neutral corridor stays in source PQ.
                status?.Report("Shaping the BToA table for PQ...");
                profile = WindowsHdrMhc2.ReshapeB2aForPq(profile, whiteY, gridSize: config.B2aGrid);
            }
            profile = IccFile.Rebuild(profile, new Dictionary<string, byte[]?>(StringComparer.Ordinal)
            {
                ["MHC2"] = null,
                ["cicp"] = iccVersion == "4.4" ? IccFile.CicpTag(cicp) : null,
            });

            double[][]? fitCalibration = null;
            if (composed)
            {
                var rawProfile = profile;
                // The forward-model solve must succeed on this characterization even though the default
                // curve source replaces its curves below.
                _ = WindowsHdrMhc2.HdrCalibrationFromA2b(rawProfile, rawRows);
                fitCalibration = KdeHdrComposedCalibration(rawProfile, rawRows, summary, mhc2, calibration, degenerate);

                status?.Report("Building the calibrated virtual-device model with ArgyllCMS colprof...");
                var virtualRows = WindowsHdrMhc2.ApplyCalibrationToRows(rawRows, fitCalibration).Select(ToProfileRow).ToList();
                var virtualProfile = await RunColprofAsync(config, virtualRows, description, Path.Combine(folder, "virtual"), Path.Combine(folder, "virtual.icc"), cancellationToken).ConfigureAwait(false);
                // applycal composes the forward A2B; the B2A comes from the pre-applycal virtual table so
                // the calibration appears exactly once, in its output shapers.
                status?.Report("Incorporating the calibration into the profile with ArgyllCMS applycal...");
                var calibrated = await ApplyCalibrationAsync(virtualProfile, fitCalibration, folder, cancellationToken).ConfigureAwait(false);
                status?.Report("Shaping the BToA table for PQ...");
                var reshaped = IccFile.TagMap(WindowsHdrMhc2.ReshapeB2aForPq(virtualProfile, whiteY, fitCalibration, config.B2aGrid));
                var replacements = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
                foreach (var signature in new[] { "B2A0", "B2A1", "B2A2", "lumi" })
                {
                    if (reshaped.TryGetValue(signature, out var data)) replacements[signature] = data;
                }
                profile = IccFile.Rebuild(calibrated, replacements);
                profile = IccFile.Rebuild(profile, new Dictionary<string, byte[]?>(StringComparer.Ordinal)
                {
                    ["MHC2"] = null,
                    ["vcgt"] = null,
                    ["cicp"] = iccVersion == "4.4" ? IccFile.CicpTag(cicp) : null,
                });
                // The neutral corridor and the region above measured white, rebuilt from the raw characterization.
                status?.Report("Repairing the BToA neutral corridor...");
                profile = IccB2aRepair.Repair(profile, ProfileData.MakeTi3(profileRows, description, config.MeterName), fitCalibration);
            }
            else if (mode == "profile")
            {
                status?.Report("Incorporating the calibration into the profile with ArgyllCMS applycal...");
                profile = await ApplyCalibrationAsync(profile, calibration, folder, cancellationToken).ConfigureAwait(false);
            }
            profile = IccFile.Rebuild(profile, new Dictionary<string, byte[]?>(StringComparer.Ordinal)
            {
                ["pGAs"] = WindowsHdrMhc2.AssociationTag(config.ProfileType),
                ["pGCm"] = WindowsHdrMhc2.CalibrationContractTag(config.ProfileType, mode, model),
            });
            await File.WriteAllBytesAsync(outputPath, profile, cancellationToken).ConfigureAwait(false);

            // Profile mode is checked against the raw characterization, VCGT mode against the calibrated rows.
            var validationRows = mode == "profile" ? profileRows : fitRows;
            var validation = await CheckAndRecordAsync(config, readings, fileName, outputPath, profile, validationRows, description, patchSet,
                v => v with { TargetTransfer = null }, status, cancellationToken).ConfigureAwait(false);

            return new IccBuildResult
            {
                FileName = fileName,
                Path = outputPath,
                Validation = validation,
                Config = config,
                Calibration = fitCalibration ?? calibration,
                Note = string.Join(" ", notes),
                Patches = profileRows.Count,
                WhiteNits = whiteY,
                BlackNits = summary.Black.Xyz[1],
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
}
