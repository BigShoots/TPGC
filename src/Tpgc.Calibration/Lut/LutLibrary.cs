using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tpgc.Calibration.Lut;

/// <summary>A LUT in the library.</summary>
/// <param name="Name">File name.</param>
/// <param name="Format">"cube" or "3dlut".</param>
/// <param name="Size">File size in bytes.</param>
/// <param name="Modified">Last write time.</param>
public sealed record LutLibraryEntry(string Name, string Format, long Size, DateTimeOffset Modified)
{
    /// <summary>True for madVR .3dlut files.</summary>
    public bool IsMadVr => Format == "3dlut";

    /// <summary>
    /// True when a .cube must not become a madVR .3dlut: an HDR solve named like this unit's own
    /// HDR AutoCal output works in the gamma 2.2 domain, not PQ. Converted ICC cubes are exempt.
    /// </summary>
    public bool MadVrBlocked => Format == "cube" && LutLibrary.MadVrParamsFromName(Name).Hdr && LutLibrary.IccMode(Name) is null;
}

/// <summary>
/// The folder of solved and imported LUTs (the Pi keeps the same set in its solved-LUT folder):
/// solves are written as .cube plus a .json description, and an LG upload adds the .bin payload.
/// </summary>
public sealed partial class LutLibrary
{
    /// <summary>Opens the library in a folder, creating it when needed.</summary>
    public LutLibrary(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        Directory = directory;
    }

    /// <summary>The folder.</summary>
    public string Directory { get; }

    [GeneratedRegex(@"^[A-Za-z0-9._-]+\.cube$")]
    private static partial Regex CubeName();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*\.3dlut$")]
    private static partial Regex MadVrName();

    /// <summary>Lists the LUTs, newest first.</summary>
    public IReadOnlyList<LutLibraryEntry> List(bool includeMadVr = true)
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        var list = new List<LutLibraryEntry>();
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory))
        {
            var name = Path.GetFileName(path);
            bool cube = CubeName().IsMatch(name);
            bool madvr = includeMadVr && MadVrName().IsMatch(name);
            if (!cube && !madvr) continue;
            var info = new FileInfo(path);
            list.Add(new LutLibraryEntry(name, cube ? "cube" : "3dlut", info.Length, info.LastWriteTimeUtc));
        }
        return list.OrderByDescending(e => e.Modified).ThenByDescending(e => e.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>The full path of a library file, or null when the name is not a library name or the file is missing.</summary>
    public string? PathOf(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Contains("..") || !(CubeName().IsMatch(name) || MadVrName().IsMatch(name))) return null;
        var path = Path.Combine(Directory, name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Reads a .cube from the library.</summary>
    public string ReadCube(string name) =>
        File.ReadAllText(PathOf(name) ?? throw new FileNotFoundException("LUT file not found"));

    /// <summary>
    /// Deletes a LUT. A .cube takes its .bin and .json companions with it. Returns the number of
    /// files removed.
    /// </summary>
    public int Delete(string name)
    {
        var path = PathOf(name) ?? throw new FileNotFoundException("LUT file not found");
        if (name.EndsWith(".3dlut", StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(path);
            return 1;
        }
        var stem = Path.Combine(Directory, name[..^5]);
        int removed = 0;
        foreach (var ext in new[] { ".cube", ".bin", ".json" })
        {
            if (!File.Exists(stem + ext)) continue;
            File.Delete(stem + ext);
            removed++;
        }
        return removed;
    }

    private static string SafeName(string name, string extension)
    {
        name = Regex.Replace(name ?? "", Regex.Escape(extension) + @"\s*$", "", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, "[^A-Za-z0-9._-]+", "_");
        name = Regex.Replace(name, "^[._]+", "");
        return name.Length == 0 ? "lut" : name;
    }

    private static long UnixNow() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>
    /// Adds a .cube to the library as "imported_&lt;name&gt;_&lt;unix time&gt;.cube" after checking its
    /// size and node count. Returns the stored file name.
    /// </summary>
    /// <exception cref="InvalidDataException">The text is not a usable .cube.</exception>
    public string ImportCube(string originalName, string text)
    {
        if (string.IsNullOrEmpty(text)) throw new InvalidDataException(".cube body required");
        var sizeMatch = Regex.Match(text, @"^\s*LUT_3D_SIZE\s+(\d+)\s*$", RegexOptions.Multiline);
        if (!sizeMatch.Success) throw new InvalidDataException(".cube missing LUT_3D_SIZE");
        int size = int.Parse(sizeMatch.Groups[1].Value, CultureInfo.InvariantCulture);
        if (size < 2 || size > 129) throw new InvalidDataException("Unsupported LUT_3D_SIZE");
        int rows = Regex.Matches(text, @"^\s*[-0-9.eE]+\s+[-0-9.eE]+\s+[-0-9.eE]+\s*$", RegexOptions.Multiline).Count;
        int want = size * size * size;
        if (rows != want) throw new InvalidDataException($".cube node count {rows} does not match LUT_3D_SIZE {size} ({want})");
        System.IO.Directory.CreateDirectory(Directory);
        var file = "imported_" + SafeName(originalName, ".cube") + "_" + UnixNow() + ".cube";
        File.WriteAllText(Path.Combine(Directory, file), text);
        return file;
    }

    /// <summary>Adds a madVR .3dlut to the library after checking its header. Returns the stored file name.</summary>
    /// <exception cref="InvalidDataException">The file is not a usable .3dlut.</exception>
    public string ImportMadVr(string originalName, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!originalName.EndsWith(".3dlut", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Select a madVR .3dlut file");
        if (data.Length > 160 * 1024 * 1024) throw new InvalidDataException("The .3dlut is larger than 160 MB");
        if (CubeFile.Validate3dlut(data) is { } problem) throw new InvalidDataException(problem);
        var name = SafeName(originalName, ".3dlut");
        if (name.Length > 80) name = name[..80];
        System.IO.Directory.CreateDirectory(Directory);
        var file = "imported_" + name + "_" + UnixNow() + ".3dlut";
        File.WriteAllBytes(Path.Combine(Directory, file), data);
        return file;
    }

    /// <summary>The signal mode token ("sdr" or "hdr10") of an ICC-converted cube name, or null.</summary>
    public static string? IccMode(string name)
    {
        var s = Regex.Replace((name ?? "").ToLowerInvariant(), @"\.[a-z0-9]+$", "");
        if (!s.StartsWith("icc_", StringComparison.Ordinal)) return null;
        var m = Regex.Match(s, @"_(sdr|hdr10)_\d+$");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>The madVR header gamut and PQ flag guessed from a LUT file name.</summary>
    public static (string Gamut, bool Hdr) MadVrParamsFromName(string name)
    {
        var s = Regex.Replace((name ?? "").ToLowerInvariant(), @"\.[a-z0-9]+$", "");
        var icc = IccMode(name ?? "");
        bool hdr = icc is not null ? icc == "hdr10" : Regex.IsMatch(s, "(?:^|_)(hdr10|dv|pq)(?:_|$)");
        string gamut = "bt709";
        if (icc is not null) gamut = icc == "hdr10" ? "bt2020" : "bt709";
        else if (Regex.IsMatch(s, "(?:^|_)bt2020(?:_|$)")) gamut = "bt2020";
        else if (Regex.IsMatch(s, "(?:^|_)p3d65(?:_|$)")) gamut = "p3d65";
        else if (Regex.IsMatch(s, "(?:^|_)p3dci(?:_|$)")) gamut = "p3dci";
        else if (hdr) gamut = "bt2020";
        return (gamut, hdr);
    }

    // ---- Solve export ----

    private static string Sanitize(string? text)
    {
        text = Regex.Replace(text ?? "", "[^A-Za-z0-9_.-]+", "_").Trim('_');
        return text.Length == 0 ? "lg" : text;
    }

    /// <summary>Label of a gamut key in titles.</summary>
    public static string GamutLabel(string gamut) => gamut switch
    {
        "p3d65" => "P3-D65",
        "p3dci" => "P3-DCI",
        "bt2020" => "BT.2020",
        _ => "BT.709",
    };

    /// <summary>Label of a curve key in titles.</summary>
    public static string GammaLabel(string gamma) => gamma switch
    {
        "bt1886" => "BT.1886",
        "srgb" => "sRGB",
        "st2084" => "ST2084",
        _ => gamma,
    };

    /// <summary>The files a solve was written to.</summary>
    public sealed record ExportResult(string CubeName, string CubePath, string MetadataPath, string? PayloadPath);

    /// <summary>
    /// Writes a solve as "&lt;stamp&gt;_[model_]&lt;signal&gt;_&lt;method&gt;_&lt;picture&gt;_&lt;gamut&gt;_&lt;gamma&gt;" .cube and
    /// .json, plus the .bin payload when one is given (LG AutoCal).
    /// </summary>
    /// <param name="result">The solve.</param>
    /// <param name="pictureMode">The LG picture mode, or null for "active".</param>
    /// <param name="displayModel">The TV model for LG AutoCal names, or null.</param>
    /// <param name="payload">LG payload values (red fastest), or null.</param>
    /// <param name="now">The time stamp; null for now.</param>
    public ExportResult Export(LutSolveResult result, string? pictureMode = null, string? displayModel = null, ushort[]? payload = null, DateTime? now = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        System.IO.Directory.CreateDirectory(Directory);
        var stamp = (now ?? DateTime.Now).ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var method = Sanitize(result.Method);
        var picture = Sanitize(string.IsNullOrEmpty(pictureMode) ? "active" : pictureMode);
        var model = string.IsNullOrEmpty(displayModel) ? "" : Sanitize(displayModel);
        bool solveOnly = payload is null;
        var signal = result.SignalMode;
        var stem = stamp + "_" + (model.Length > 0 ? model + "_" : "") + Sanitize(signal) + "_" + method + "_" + picture + "_"
            + Sanitize(result.TargetGamut) + "_" + Sanitize(result.TargetGamma);
        var signalLabel = signal == "hdr10" ? "HDR10" : "SDR";
        var title = solveOnly
            ? $"PGenerator {signalLabel} {method} {GamutLabel(result.TargetGamut)} {GammaLabel(result.TargetGamma)}"
            : $"PGenerator LG{(model.Length > 0 ? " " + model : "")} {signalLabel} {method} {picture} {GamutLabel(result.TargetGamut)} {GammaLabel(result.TargetGamma)}";
        var basePath = Path.Combine(Directory, stem);
        string? payloadPath = null;
        int payloadSize = 0;
        if (payload is not null)
        {
            payloadSize = payload.Length == 17 * 17 * 17 * 3 ? 17 : payload.Length == 33 * 33 * 33 * 3 ? 33 : 0;
            if (payloadSize == 0) throw new ArgumentException("LG 3D LUT payload has an unsupported value count", nameof(payload));
            var bytes = new byte[payload.Length * 2];
            for (int i = 0; i < payload.Length; i++) { bytes[2 * i] = (byte)(payload[i] & 0xFF); bytes[2 * i + 1] = (byte)(payload[i] >> 8); }
            payloadPath = basePath + ".bin";
            File.WriteAllBytes(payloadPath, bytes);
        }
        File.WriteAllText(basePath + ".cube", CubeFile.ToCubeText(result.CubeValues, result.CubeSize, title), new UTF8Encoding(false));
        var meta = new JsonObject
        {
            ["status"] = "ok",
            ["method"] = method,
            ["picture_mode"] = picture,
            ["display_model"] = model,
            ["signal_mode"] = signal,
            ["target_gamut"] = result.TargetGamut,
            ["target_gamma"] = result.TargetGamma,
            ["title"] = title,
            ["solve_only"] = solveOnly,
            ["lut_size"] = result.CubeSize,
            ["cube_lut_size"] = result.CubeSize,
            ["payload_lut_size"] = payloadSize,
            ["payload_bits"] = payload is null ? 0 : 12,
            ["payload_endianness"] = payload is null ? null : "little-endian uint16",
            ["payload_axis_order"] = payload is null ? null : "R fastest, G middle, B slowest",
            ["payload_channel_order"] = payload is null ? null : "RGB values per node",
            ["cube_axis_order"] = "R fastest, G middle, B slowest (standard .cube)",
            ["neutral_axis_source"] = result.NeutralAxisSource,
            ["solve_mode"] = result.Report.Mode,
            ["profile_nodes"] = result.ProfileNodes,
        };
        File.WriteAllText(basePath + ".json", meta.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return new ExportResult(stem + ".cube", basePath + ".cube", basePath + ".json", payloadPath);
    }
}
