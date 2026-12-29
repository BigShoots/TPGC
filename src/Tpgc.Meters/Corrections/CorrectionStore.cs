using System.Text;
using System.Text.RegularExpressions;

namespace Tpgc.Meters.Corrections;

/// <summary>What an import did.</summary>
/// <param name="FileName">Name of the file saved in the user's correction folder.</param>
/// <param name="Format">CCSS or CCMX.</param>
/// <param name="Message">A sentence for the user, for example "EDR converted to CCSS".</param>
public sealed record ImportResult(string FileName, CorrectionFormat Format, string Message);

/// <summary>The kind of file an import was given.</summary>
public enum ImportKind
{
    Ccss,
    Ccmx,
    Ti3,
    Edr,
    Csv,
}

/// <summary>
/// The user's correction folder: imports (CCSS and CCMX as they are; TI3, EDR and spectral CSV
/// converted to CCSS), renames, deletes and saved matrices.
/// </summary>
public sealed partial class CorrectionStore
{
    /// <summary>Largest file accepted for import.</summary>
    public const int MaxImportBytes = 5 * 1024 * 1024;

    private readonly IArgyllToolRunner? _tools;
    private readonly Func<DateTimeOffset> _clock;

    /// <summary>Creates a store over a folder.</summary>
    /// <param name="directory">The user's correction folder; created when a file is saved.</param>
    /// <param name="tools">Runs ccxxmake and oeminst for TI3 and packed EDR imports; null leaves those out.</param>
    /// <param name="clock">Clock for creation times; null for the system clock.</param>
    public CorrectionStore(string directory, IArgyllToolRunner? tools = null, Func<DateTimeOffset>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory = directory;
        _tools = tools;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>The folder.</summary>
    public string Directory { get; }

    /// <summary>Full path of a file in the folder.</summary>
    public string PathOf(string fileName) => Path.Combine(Directory, CheckedFileName(fileName));

    /// <summary>True when the folder holds a file of that name.</summary>
    public bool Exists(string fileName) => File.Exists(PathOf(fileName));

    /// <summary>
    /// The file name a profile name is saved under: letters, digits, dot, dash, underscore and
    /// spaces (as underscores), at most 60 characters, and the format's extension.
    /// </summary>
    public static string SafeFileName(string? name, CorrectionFormat format)
    {
        string extension = format == CorrectionFormat.Ccmx ? "ccmx" : "ccss";
        string safe = UnsafeNameRegex().Replace(name ?? string.Empty, string.Empty);
        safe = SpaceRunRegex().Replace(safe, "_");
        if (safe.Length > 60)
        {
            safe = safe[..60];
        }

        if (safe.Length == 0)
        {
            safe = "custom_" + extension;
        }

        safe = ExtensionRegex().Replace(safe, string.Empty);
        return safe + "." + extension;
    }

    /// <summary>Works out what kind of file the bytes are.</summary>
    public static ImportKind Detect(byte[] content, string? originalFileName)
    {
        ArgumentNullException.ThrowIfNull(content);
        string name = originalFileName ?? string.Empty;
        string text = Latin1(content);
        if (MatrixCorrection.LooksLikeCcmx(text) || name.EndsWith(".ccmx", StringComparison.OrdinalIgnoreCase))
        {
            return ImportKind.Ccmx;
        }

        if (CcssSignatureRegex().IsMatch(text))
        {
            return ImportKind.Ccss;
        }

        if (Ti3InstrumentRegex().IsMatch(text) && Ti3BandsRegex().IsMatch(text) && Ti3FormatRegex().IsMatch(text))
        {
            return ImportKind.Ti3;
        }

        if (name.EndsWith(".edr", StringComparison.OrdinalIgnoreCase) || Array.IndexOf(content, (byte)0) >= 0)
        {
            return ImportKind.Edr;
        }

        return ImportKind.Csv;
    }

    /// <summary>Imports a correction into the folder.</summary>
    /// <param name="content">The file's bytes.</param>
    /// <param name="originalFileName">Name of the file the user picked.</param>
    /// <param name="profileName">Name to save the profile under.</param>
    /// <param name="technologyKey">Display technology: needed to convert a TI3 file, and written into a CCSS file that does not name one.</param>
    /// <param name="overwrite">Replace a file of the same name instead of refusing.</param>
    /// <param name="cancellationToken">Stops a conversion tool.</param>
    /// <exception cref="CorrectionImportException">The file could not be imported; the message says why.</exception>
    public async Task<ImportResult> ImportAsync(
        byte[] content,
        string? originalFileName,
        string profileName,
        string? technologyKey,
        bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (string.IsNullOrWhiteSpace(profileName))
        {
            throw new CorrectionImportException("Name and file content required");
        }

        if (content.Length < 10 || content.Length > MaxImportBytes)
        {
            throw new CorrectionImportException("Invalid file size");
        }

        ImportKind kind = Detect(content, originalFileName);
        string text = Encoding.UTF8.GetString(content);
        switch (kind)
        {
            case ImportKind.Ccmx:
            {
                string? problem = MatrixCorrection.Validate(text);
                if (problem is not null)
                {
                    throw new CorrectionImportException(problem);
                }

                string name = Save(profileName, CorrectionFormat.Ccmx, text, overwrite);
                return new ImportResult(name, CorrectionFormat.Ccmx, "CCMX profile saved");
            }

            case ImportKind.Ccss:
            {
                if (!text.Contains("BEGIN_DATA", StringComparison.Ordinal) || !text.Contains("END_DATA", StringComparison.Ordinal))
                {
                    throw new CorrectionImportException("Invalid CCSS file: missing data section");
                }

                try
                {
                    SpectralCorrection.Parse(text);
                }
                catch (FormatException ex)
                {
                    throw new CorrectionImportException("Invalid CCSS file: " + ex.Message);
                }

                string named = FillUnknownHeader(CorrectionLibrary.NormalizeKeywords(text), profileName, technologyKey);
                string name = Save(profileName, CorrectionFormat.Ccss, named, overwrite);
                return new ImportResult(name, CorrectionFormat.Ccss, "CCSS profile saved");
            }

            case ImportKind.Ti3:
            {
                string ccss = await ConvertTi3Async(content, profileName, technologyKey, cancellationToken).ConfigureAwait(false);
                string name = Save(profileName, CorrectionFormat.Ccss, CorrectionLibrary.NormalizeKeywords(ccss), overwrite);
                return new ImportResult(name, CorrectionFormat.Ccss, "TI3 converted to CCSS");
            }

            case ImportKind.Edr:
            {
                string ccss;
                if (EdrFile.IsArgyllEdr(content))
                {
                    try
                    {
                        ccss = EdrFile.ToCcss(content, profileName, originalFileName, _clock());
                    }
                    catch (FormatException ex)
                    {
                        throw new CorrectionImportException(ex.Message);
                    }
                }
                else
                {
                    ccss = await ConvertPackedEdrAsync(content, cancellationToken).ConfigureAwait(false);
                }

                string name = Save(profileName, CorrectionFormat.Ccss, CorrectionLibrary.NormalizeKeywords(ccss), overwrite);
                return new ImportResult(name, CorrectionFormat.Ccss, "EDR converted to CCSS");
            }

            default:
            {
                string? ccss = SpectralCsv.ToCcss(text, profileName, originalFileName, _clock());
                if (ccss is null)
                {
                    throw new CorrectionImportException(
                        "Failed to parse the file. Supported formats: CCSS, CCMX, EDR, TI3, CSV with wavelength,R,G,B,W columns, or raw 3 or 4 row spectral CSV (380-780 nm)");
                }

                string name = Save(profileName, CorrectionFormat.Ccss, ccss, overwrite);
                return new ImportResult(name, CorrectionFormat.Ccss, "CSV converted to CCSS");
            }
        }
    }

    /// <summary>
    /// Writes the profile name and the chosen technology into a CCSS header that leaves them out or
    /// says "Unknown". What the file does name is kept.
    /// </summary>
    internal static string FillUnknownHeader(string text, string profileName, string? technologyKey)
    {
        string filled = Fill(text, DisplayRegex(), "DISPLAY", profileName);
        bool refresh = false;
        if (DisplayTechnologies.Find(technologyKey) is { Key: not "unknown" } technology)
        {
            string named = Fill(filled, TechnologyRegex(), "TECHNOLOGY", DisplayTechnologies.MatrixTechnologyName(technology.Key));
            refresh = named != filled && DisplayTechnologies.IsRefreshDisplay(technology.Key);
            filled = named;
        }

        return KeepMeterMode(text, filled, refresh);

        static string Fill(string text, Regex field, string keyword, string value)
        {
            value = DisplayTechnologies.CleanHeaderValue(value);
            Match match = field.Match(text);
            if (value.Length == 0 || (match.Success && !CorrectionLabels.IsUnknown(match.Groups[1].Value)))
            {
                return text;
            }

            string line = $"{keyword} \"{value}\"";
            if (match.Success)
            {
                return text[..match.Index] + line + text[(match.Index + match.Length)..];
            }

            // After the signature line, which has to stay first.
            int end = text.IndexOf('\n', StringComparison.Ordinal);
            return end < 0 ? text : text[..(end + 1)] + line + "\n" + text[(end + 1)..];
        }
    }

    // The meter's refresh or non-refresh mode is guessed from these fields when the file does not
    // state it. A name must not change it, so the file then states the mode it had.
    private static string KeepMeterMode(string before, string after, bool refresh)
    {
        string mode = refresh ? "c" : CorrectionLibrary.DisplayTypeFlagForHeader(before);
        if (CorrectionLibrary.DisplayTypeFlagForHeader(after) == mode)
        {
            return after;
        }

        int end = after.IndexOf('\n', StringComparison.Ordinal);
        return end < 0 ? after : after[..(end + 1)] + $"DISPLAY_TYPE_REFRESH \"{(mode == "c" ? "YES" : "NO")}\"\n" + after[(end + 1)..];
    }

    /// <summary>Saves correction text under a profile name.</summary>
    /// <returns>The file name used.</returns>
    /// <exception cref="CorrectionImportException">A file of that name exists and <paramref name="overwrite"/> is false.</exception>
    public string Save(string profileName, CorrectionFormat format, string text, bool overwrite = false)
    {
        string fileName = SafeFileName(profileName, format);
        string path = Path.Combine(Directory, fileName);
        if (!overwrite && File.Exists(path))
        {
            throw new CorrectionImportException($"A custom {(format == CorrectionFormat.Ccmx ? "CCMX" : "CCSS")} with that name already exists");
        }

        System.IO.Directory.CreateDirectory(Directory);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, text, new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);
        return fileName;
    }

    /// <summary>Deletes a file from the folder.</summary>
    /// <returns>False when there was no such file.</returns>
    public bool Delete(string fileName)
    {
        string path = PathOf(fileName);
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    /// <summary>
    /// Renames a file, keeping its extension. The DESCRIPTOR and DISPLAY of the file are changed to
    /// the new name as well, so lists that show them follow the rename.
    /// </summary>
    /// <returns>The new file name.</returns>
    /// <exception cref="CorrectionImportException">The new name is taken or the file is missing.</exception>
    public string Rename(string fileName, string newName)
    {
        string from = PathOf(fileName);
        if (!File.Exists(from))
        {
            throw new CorrectionImportException("File not found");
        }

        CorrectionFormat format = fileName.EndsWith(".ccmx", StringComparison.OrdinalIgnoreCase) ? CorrectionFormat.Ccmx : CorrectionFormat.Ccss;
        string target = SafeFileName(newName, format);
        string to = Path.Combine(Directory, target);
        bool sameFile = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
        if (!sameFile && File.Exists(to))
        {
            throw new CorrectionImportException("A profile with that name already exists");
        }

        string text = File.ReadAllText(from);
        string updated = DescriptorRegex().IsMatch(text)
            ? DescriptorRegex().Replace(text, "DESCRIPTOR \"" + DisplayTechnologies.CleanHeaderValue(newName).Replace("$", "$$") + "\"", 1)
            : text;
        updated = KeepMeterMode(text, DisplayRegex().Replace(updated, "DISPLAY \"" + DisplayTechnologies.CleanHeaderValue(newName).Replace("$", "$$") + "\"", 1), false);
        if (sameFile)
        {
            File.WriteAllText(from, updated, new UTF8Encoding(false));
            if (!string.Equals(Path.GetFileName(from), target, StringComparison.Ordinal))
            {
                // A change of letter case only: move through a temporary name.
                string temporary = from + ".rename";
                File.Move(from, temporary);
                File.Move(temporary, to);
            }

            return target;
        }

        File.WriteAllText(to, updated, new UTF8Encoding(false));
        File.Delete(from);
        return target;
    }

    private async Task<string> ConvertTi3Async(byte[] content, string profileName, string? technologyKey, CancellationToken cancellationToken)
    {
        if (_tools is null || !_tools.HasTool("ccxxmake"))
        {
            throw new CorrectionImportException("ccxxmake is not installed, so a TI3 file cannot be converted");
        }

        string? letter = CorrectionLibrary.CcxxmakeTechnology(technologyKey);
        if (string.IsNullOrEmpty(letter))
        {
            throw new CorrectionImportException("Choose a concrete display technology before importing a TI3 file");
        }

        string folder = TemporaryFolder("ti3");
        try
        {
            string input = Path.Combine(folder, "input.ti3");
            string output = Path.Combine(folder, "output.ccss");
            await File.WriteAllBytesAsync(input, content, cancellationToken).ConfigureAwait(false);
            ToolResult result = await _tools.RunAsync(
                "ccxxmake",
                ["-S", "-t", letter, "-I", DisplayTechnologies.CleanHeaderValue(profileName), "-f", "input.ti3", "output.ccss"],
                folder,
                cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0 || !File.Exists(output))
            {
                throw new CorrectionImportException(result.OneLine.Length > 0 ? result.OneLine : "ccxxmake failed to build a CCSS from the TI3 file");
            }

            return await File.ReadAllTextAsync(output, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteFolder(folder);
        }
    }

    private async Task<string> ConvertPackedEdrAsync(byte[] content, CancellationToken cancellationToken)
    {
        if (_tools is null || !_tools.HasTool("oeminst"))
        {
            throw new CorrectionImportException("oeminst is not installed, so this EDR file cannot be converted");
        }

        string folder = TemporaryFolder("edr");
        try
        {
            string input = Path.Combine(folder, "input.edr");
            await File.WriteAllBytesAsync(input, content, cancellationToken).ConfigureAwait(false);
            ToolResult result = await _tools.RunAsync("oeminst", ["-c", "input.edr"], folder, cancellationToken).ConfigureAwait(false);
            string? converted = System.IO.Directory.EnumerateFiles(folder, "*.ccss")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (result.ExitCode != 0 || converted is null)
            {
                throw new CorrectionImportException(result.OneLine.Length > 0 ? result.OneLine : "oeminst failed to convert the EDR file");
            }

            return await File.ReadAllTextAsync(converted, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteFolder(folder);
        }
    }

    private static string TemporaryFolder(string purpose)
    {
        string folder = Path.Combine(Path.GetTempPath(), "tpgc-" + purpose + "-" + Guid.NewGuid().ToString("N")[..12]);
        System.IO.Directory.CreateDirectory(folder);
        return folder;
    }

    internal static void TryDeleteFolder(string folder)
    {
        try
        {
            if (System.IO.Directory.Exists(folder))
            {
                System.IO.Directory.Delete(folder, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string CheckedFileName(string fileName)
    {
        string name = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/').Split('/')[^1]);
        if (name.Length == 0 || name.Contains("..", StringComparison.Ordinal) || !CorrectionFileRegex().IsMatch(name))
        {
            throw new CorrectionImportException("Invalid filename");
        }

        return name;
    }

    private static string Latin1(byte[] content) => Encoding.Latin1.GetString(content, 0, Math.Min(content.Length, 64 * 1024));

    [GeneratedRegex(@"[^a-zA-Z0-9._\- ]", RegexOptions.CultureInvariant)]
    private static partial Regex UnsafeNameRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SpaceRunRegex();

    [GeneratedRegex(@"\.(?:ccss|ccmx)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExtensionRegex();

    [GeneratedRegex(@"^[a-zA-Z0-9._\-()\[\] ]+\.(?:ccss|ccmx)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CorrectionFileRegex();

    [GeneratedRegex(@"^DISPLAY[ \t]+""([^""\r\n]*)""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DisplayRegex();

    [GeneratedRegex(@"^TECHNOLOGY[ \t]+""([^""\r\n]*)""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex TechnologyRegex();

    [GeneratedRegex(@"^CCSS\s", RegexOptions.CultureInvariant)]
    private static partial Regex CcssSignatureRegex();

    [GeneratedRegex(@"(?:^|\n)TARGET_INSTRUMENT\s+""[^""]+""", RegexOptions.CultureInvariant)]
    private static partial Regex Ti3InstrumentRegex();

    [GeneratedRegex(@"(?:^|\n)SPECTRAL_BANDS\s+""?[0-9]+""?", RegexOptions.CultureInvariant)]
    private static partial Regex Ti3BandsRegex();

    [GeneratedRegex(@"(?:^|\n)BEGIN_DATA_FORMAT(?:\n|\r\n)", RegexOptions.CultureInvariant)]
    private static partial Regex Ti3FormatRegex();

    [GeneratedRegex(@"^DESCRIPTOR\s+""[^""]*""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DescriptorRegex();
}

/// <summary>A correction could not be imported, saved, renamed or deleted.</summary>
public sealed class CorrectionImportException : Exception
{
    public CorrectionImportException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}
