using System.Buffers.Binary;
using System.Text;

namespace Tpgc.Calibration.Profiling;

/// <summary>The B2A PQ reshaping and the MHC2 self-check of the Windows HDR profile.</summary>
public static partial class WindowsHdrMhc2
{
    /// <summary>
    /// Gives an HDR B2A table PQ-domain input shapers (32767 entries), a resampled cube of at least
    /// <paramref name="gridSize"/> nodes with a linear neutral corridor, and output shapers that carry
    /// <paramref name="incorporatedCalibration"/> (identity when null).
    /// </summary>
    /// <exception cref="IccProfileException">The profile has no usable mft2 B2A table.</exception>
    public static byte[] ReshapeB2aForPq(byte[] profile, double whiteY, double[][]? incorporatedCalibration = null, int gridSize = 65)
    {
        const int newInputEntries = 32767;
        const int newOutputEntries = 4096;
        var replacements = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        bool changed = false;
        foreach (var tag in IccFile.ReadTags(profile))
        {
            if (tag.Signature is not ("B2A0" or "B2A1") || replacements.ContainsKey(tag.Signature)) continue;
            var payload = tag.Data;
            if (payload.Length < 52 || Encoding.ASCII.GetString(payload, 0, 4) != "mft2") continue;
            int inputChannels = payload[8], outputChannels = payload[9], sourceGrid = payload[10];
            int grid = Math.Max(sourceGrid, gridSize);
            int inputEntries = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(48));
            int outputEntries = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(50));
            if (inputChannels != 3 || outputChannels != 3 || sourceGrid < 2 || inputEntries < 2 || outputEntries < 2) continue;
            var table = Mft2Table.TryParse(payload, out bool truncated);
            if (truncated || table is null) throw new IccProfileException("ICC B2A table is truncated");
            double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1];
            if (Enumerable.Range(0, 9).Any(i => Math.Abs(table.Matrix[i] - identity[i]) > 1e-5)) throw new IccProfileException("KDE HDR PQ shaping requires an identity B2A matrix");
            foreach (var t in table.Input.Concat(table.Output))
            {
                for (int i = 0; i + 1 < t.Length; i++) if (t[i] > t[i + 1]) throw new IccProfileException("ICC B2A PQ shaping requires monotonic shaper tables");
            }
            var oldClut = table.Clut;

            using var updated = new MemoryStream();
            var head = payload.AsSpan(0, 48).ToArray();
            head[10] = (byte)grid;
            updated.Write(head);
            var counts = new byte[4];
            BinaryPrimitives.WriteUInt16BigEndian(counts, newInputEntries);
            BinaryPrimitives.WriteUInt16BigEndian(counts.AsSpan(2), newOutputEntries);
            updated.Write(counts);

            var newInput = new double[3][];
            var u16 = new byte[2];
            for (int channel = 0; channel < 3; channel++)
            {
                var quantized = new long[newInputEntries];
                for (int i = 0; i < newInputEntries; i++)
                {
                    double encoded = i / (double)(newInputEntries - 1);
                    double pcs = encoded / XyzToMft;
                    double relative = Math.Max(0.0, pcs / IccD50[channel]);
                    double pq = NitsToPq(relative * whiteY);
                    quantized[i] = (long)Math.Max(0.0, Math.Min(65535.0, Math.Round(pq * 65535.0, MidpointRounding.ToEven)));
                }
                const double shadowAnchor = 0.05;
                double anchorEncoded = IccD50[channel] * PqToNits(shadowAnchor) / whiteY * XyzToMft;
                double anchorPosition = anchorEncoded * (newInputEntries - 1);
                double anchorFloor = Math.Truncate(anchorPosition);
                double anchorFraction = anchorPosition - anchorFloor;
                if (anchorFloor >= 0 && anchorFloor + 2 < newInputEntries && anchorFraction > 1e-9)
                {
                    int low = (int)anchorFloor;
                    double lowValue = quantized[low] / 65535.0;
                    double needed = (shadowAnchor - lowValue * (1.0 - anchorFraction)) / anchorFraction;
                    double lower = quantized[low] / 65535.0;
                    double upper = quantized[low + 2] / 65535.0;
                    if (lower <= needed && needed <= upper) quantized[low + 1] = (long)Math.Max(0, Math.Min(65535, Math.Round(needed * 65535.0, MidpointRounding.ToEven)));
                }
                newInput[channel] = new double[newInputEntries];
                for (int i = 0; i < newInputEntries; i++)
                {
                    BinaryPrimitives.WriteUInt16BigEndian(u16, (ushort)quantized[i]);
                    updated.Write(u16);
                    newInput[channel][i] = quantized[i] / 65535.0;
                }
            }

            double denominator = grid - 1;
            int corridorCells = Math.Max(1, (int)Math.Round(2.0 * denominator / 64.0, MidpointRounding.ToEven));
            // The PCS a node coordinate represents depends only on that axis value, so it is computed once per axis node.
            var axisPcs = new double[3][];
            for (int channel = 0; channel < 3; channel++)
            {
                axisPcs[channel] = new double[grid];
                for (int n = 0; n < grid; n++)
                {
                    double encoded = InvertTable(newInput[channel], n / denominator);
                    double relative = Math.Max(0.0, encoded / XyzToMft / IccD50[channel]);
                    double corrected = NitsToPq(relative * whiteY);
                    axisPcs[channel][n] = IccD50[channel] * PqToNits(corrected) / whiteY;
                }
            }
            var axisCoordinate = new double[3][];
            for (int channel = 0; channel < 3; channel++) axisCoordinate[channel] = axisPcs[channel].Select(p => Sample(table.Input[channel], p * XyzToMft)).ToArray();
            var cube = new byte[grid * grid * grid * 3 * 2];
            int at = 0;
            for (int red = 0; red < grid; red++)
            {
                for (int green = 0; green < grid; green++)
                {
                    for (int blue = 0; blue < grid; blue++)
                    {
                        double[] pqc = [red / denominator, green / denominator, blue / denominator];
                        int spread = Math.Max(red, Math.Max(green, blue)) - Math.Min(red, Math.Min(green, blue));
                        double[] result;
                        if (spread <= corridorCells) result = pqc;
                        else
                        {
                            var clut = Mft2Table.SampleTrilinear(oldClut, sourceGrid, [axisCoordinate[0][red], axisCoordinate[1][green], axisCoordinate[2][blue]]);
                            double[] original = [Sample(table.Output[0], clut[0]), Sample(table.Output[1], clut[1]), Sample(table.Output[2], clut[2])];
                            result = spread == corridorCells + 1
                                ? [(pqc[0] + original[0]) * 0.5, (pqc[1] + original[1]) * 0.5, (pqc[2] + original[2]) * 0.5]
                                : original;
                        }
                        for (int c = 0; c < 3; c++, at += 2) Mft2Table.WriteU16(cube, at, result[c]);
                    }
                }
            }
            updated.Write(cube);
            var curve = new byte[newOutputEntries * 2];
            for (int channel = 0; channel < 3; channel++)
            {
                for (int i = 0; i < newOutputEntries; i++)
                {
                    double position = i / (double)(newOutputEntries - 1);
                    Mft2Table.WriteU16(curve, i * 2, incorporatedCalibration is not null ? Sample(incorporatedCalibration[channel], position) : position);
                }
                updated.Write(curve);
            }
            replacements[tag.Signature] = updated.ToArray();
            changed = true;
        }
        if (!changed) throw new IccProfileException("KDE HDR calibrated profiles require an mft2 B2A transform");
        return IccFile.Rebuild(profile, replacements);
    }

    private static double ReadS15Checked(byte[] data, long offset)
    {
        if (offset < 0 || offset + 4 > data.Length) throw new IccProfileException("MHC2 fixed-point value is outside the tag");
        return S15(data, (int)offset);
    }

    /// <summary>
    /// Checks a finished Windows MHC2 profile: required tags, the saved MHC2 equal to the generated
    /// one, a zero affine column, monotonic curves without implausible jumps, the matrix round trip
    /// (a positive scalar identity with calibration, identity without) and the metadata white.
    /// </summary>
    /// <exception cref="IccProfileException">A check failed.</exception>
    public static Mhc2Check ValidateProfile(byte[] profile, byte[] expectedMhc2, double[][] physical, double[][] wire, double expectedMetadataWhite, string profileType, bool expectCalibration = true)
    {
        var tags = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var tag in IccFile.ReadTags(profile))
        {
            if (!tags.TryAdd(tag.Signature, tag.Data)) throw new IccProfileException($"ICC profile contains a duplicate {tag.Signature} tag");
        }
        var missing = new[] { "MHC2", "lumi", "wtpt", "rXYZ", "gXYZ", "bXYZ" }.Where(s => !tags.ContainsKey(s)).ToList();
        if (missing.Count > 0) throw new IccProfileException("Windows profile is missing required tags: " + string.Join(", ", missing));
        if (Encoding.ASCII.GetString(profile, 12, 4) != "mntr" || Encoding.ASCII.GetString(profile, 16, 4) != "RGB " || Encoding.ASCII.GetString(profile, 20, 4) != "XYZ ")
        {
            throw new IccProfileException("Windows profile is not an RGB display profile with XYZ PCS");
        }
        var mhc2 = tags["MHC2"];
        if (!mhc2.AsSpan().SequenceEqual(expectedMhc2)) throw new IccProfileException("Saved MHC2 data does not match the generated correction");
        if (mhc2.Length < 84 || Encoding.ASCII.GetString(mhc2, 0, 4) != "MHC2") throw new IccProfileException("MHC2 tag header is invalid");
        long entries = BinaryPrimitives.ReadUInt32BigEndian(mhc2.AsSpan(8));
        long matrixOffset = BinaryPrimitives.ReadUInt32BigEndian(mhc2.AsSpan(20));
        if (entries < 2 || entries > 4096 || matrixOffset + 48 > mhc2.Length) throw new IccProfileException("MHC2 matrix or curve count is invalid");
        var matrix = new double[3][];
        for (int r = 0; r < 3; r++)
        {
            long rowOffset = matrixOffset + r * 16;
            matrix[r] = [ReadS15Checked(mhc2, rowOffset), ReadS15Checked(mhc2, rowOffset + 4), ReadS15Checked(mhc2, rowOffset + 8)];
            if (Math.Abs(ReadS15Checked(mhc2, rowOffset + 12)) > 1.0 / 65536.0) throw new IccProfileException("MHC2 matrix affine column must be zero");
        }
        var curves = new double[3][];
        for (int c = 0; c < 3; c++)
        {
            long offset = BinaryPrimitives.ReadUInt32BigEndian(mhc2.AsSpan(24 + c * 4));
            if (offset < 36 || offset + 8 + entries * 4 > mhc2.Length || Encoding.ASCII.GetString(mhc2, (int)offset, 4) != "sf32") throw new IccProfileException("MHC2 curve offset or signature is invalid");
            curves[c] = new double[entries];
            for (int i = 0; i < entries; i++) curves[c][i] = ReadS15Checked(mhc2, offset + 8 + i * 4);
        }
        if (curves.Any(curve => Enumerable.Range(0, (int)entries - 1).Any(i => curve[i] > curve[i + 1] + 1.5 / 65536.0))) throw new IccProfileException("MHC2 correction curve is not monotonic");
        if (curves.Any(curve => Enumerable.Range(0, (int)entries - 1).Any(i => curve[i + 1] - curve[i] > 0.125))) throw new IccProfileException("MHC2 correction curve contains an implausible single-step jump");
        double scale, maximumResidual = 0;
        if (expectCalibration)
        {
            var residual = MatMul(physical, MatMul(MatInv(wire), matrix));
            if (ProfileWhite.XY != Tpgc.Core.Color.Illuminants.D65)
                residual = MatMul(residual, MatInv(ProfileWhite.Rows(profileType is "windows-hdr" or "kde-hdr")));
            scale = profileType is "windows-sdr" or "windows-hdr" ? (residual[0][0] + residual[1][1] + residual[2][2]) / 3.0 : 1.0;
            if (scale <= 0.0 || scale > 1.002) throw new IccProfileException("MHC2 correction matrix has an invalid round-trip scale");
            for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++) maximumResidual = Math.Max(maximumResidual, Math.Abs(residual[r][c] - (r == c ? scale : 0.0)));
            if (maximumResidual > 0.002) throw new IccProfileException("MHC2 correction matrix failed its round-trip identity check");
        }
        else
        {
            scale = 1.0;
            for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++) maximumResidual = Math.Max(maximumResidual, Math.Abs(matrix[r][c] - (r == c ? 1.0 : 0.0)));
            if (maximumResidual > 1.5 / 65536.0) throw new IccProfileException("No-calibration MHC2 matrix is not identity");
        }
        double minimum = ReadS15Checked(mhc2, 12);
        double peak = ReadS15Checked(mhc2, 16);
        var lumi = tags["lumi"];
        if (lumi.Length < 20 || Encoding.ASCII.GetString(lumi, 0, 4) != "XYZ ") throw new IccProfileException("ICC metadata white luminance tag is invalid");
        double metadataWhite = ReadS15Checked(lumi, 12);
        if (Math.Abs(metadataWhite - expectedMetadataWhite) > Math.Max(0.02, expectedMetadataWhite / 10000.0)) throw new IccProfileException("ICC metadata white luminance does not match its measurement");
        bool curvesIdentity = curves.All(curve => curve.Select((v, i) => Math.Abs(v - i / (double)(entries - 1)) <= 1.5 / 65536.0).All(ok => ok));
        if (!expectCalibration && !curvesIdentity) throw new IccProfileException("No-calibration MHC2 curves are not identity");
        return new Mhc2Check
        {
            Status = "passed",
            MatrixRoundTripMaxError = Math.Round(maximumResidual, 7, MidpointRounding.ToEven),
            MatrixScale = Math.Round(scale, 7, MidpointRounding.ToEven),
            Calibration = expectCalibration ? "measured correction" : "none",
            CurveEntries = (int)entries,
            Curves = curvesIdentity ? "identity" : "measured correction",
            MinLuminanceNits = Math.Round(minimum, 5, MidpointRounding.ToEven),
            PeakLuminanceNits = Math.Round(peak, 3, MidpointRounding.ToEven),
            MetadataWhiteLuminanceNits = Math.Round(metadataWhite, 3, MidpointRounding.ToEven),
        };
    }
}
