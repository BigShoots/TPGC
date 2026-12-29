using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Tpgc.Core.Patterns;

/// <summary>An image or a video the user added to the Patterns page.</summary>
public enum DiagnosticAssetKind
{
    Image,
    Video,
}

/// <summary>An AVS HD 709 test video (SDR), played as a bundled frame sequence.</summary>
/// <param name="Name">The pattern name, as a PGenerator knows it.</param>
/// <param name="Title">Tile title.</param>
/// <param name="Group">The picture control group it sits in.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Fallback">The test image with the same purpose, for generators that cannot play video.</param>
public sealed record AvsVideo(string Name, string Title, string Group, string Description, DiagnosticPattern Fallback);

/// <summary>
/// Rules for the diagnostic images and videos of the Patterns page, matching the PGenerator's:
/// accepted file types, safe file names, size limits, and how a video becomes a short looping
/// frame sequence (8 frames a second, at most 3 seconds and 24 frames, shown 83 ms each).
/// </summary>
public static class DiagnosticAssets
{
    /// <summary>Image file types: PNG, JPEG, BMP, PPM and GIF (its first frame).</summary>
    public static IReadOnlyList<string> ImageExtensions { get; } = [".png", ".jpg", ".jpeg", ".bmp", ".ppm", ".gif"];

    /// <summary>Video file types: MP4, M4V, MOV, WEBM, MKV, AVI, raw HEVC/H.265 and H.264 streams, TS and M2TS.</summary>
    public static IReadOnlyList<string> VideoExtensions { get; } = [".mp4", ".m4v", ".mov", ".webm", ".mkv", ".avi", ".hevc", ".h265", ".h264", ".ts", ".m2ts"];

    /// <summary>Largest image accepted (64 MiB).</summary>
    public const long MaxImageBytes = 64L * 1024 * 1024;

    /// <summary>Largest video accepted (512 MiB).</summary>
    public const long MaxVideoBytes = 512L * 1024 * 1024;

    /// <summary>Frames taken per second of video.</summary>
    public const int SequenceFps = 8;

    /// <summary>Seconds of video taken from the start.</summary>
    public const int SequenceMaxSeconds = 3;

    /// <summary>Most frames in a sequence.</summary>
    public const int SequenceMaxFrames = 24;

    /// <summary>How long each frame of a sequence is shown.</summary>
    public const int FrameMilliseconds = 83;

    /// <summary>The kind of a file from its extension, or null when it is not accepted.</summary>
    public static DiagnosticAssetKind? KindOf(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (ImageExtensions.Contains(extension)) return DiagnosticAssetKind.Image;
        if (VideoExtensions.Contains(extension)) return DiagnosticAssetKind.Video;
        return null;
    }

    /// <summary>Size limit for a kind.</summary>
    public static long MaxBytes(DiagnosticAssetKind kind) => kind == DiagnosticAssetKind.Video ? MaxVideoBytes : MaxImageBytes;

    /// <summary>
    /// The name a file is stored under: the base name with only letters, digits, dot, underscore,
    /// hyphen (spaces become underscores, at most 80 characters), and an accepted extension.
    /// </summary>
    public static string SafeFileName(string name, DiagnosticAssetKind kind)
    {
        name = (name ?? "").Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        var dot = name.LastIndexOf('.');
        var extension = dot >= 0 && name.Length - dot <= 11 ? name[dot..].ToLowerInvariant() : "";
        var allowed = kind == DiagnosticAssetKind.Video ? VideoExtensions : ImageExtensions;
        if (!allowed.Contains(extension)) extension = kind == DiagnosticAssetKind.Video ? ".mp4" : ".png";
        var stem = dot > 0 ? name[..dot] : dot == 0 ? "" : name;
        var kept = new StringBuilder();
        foreach (var c in stem)
            if (char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ' ') kept.Append(c);
        var safe = string.Join('_', kept.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        while (safe.Contains("__", StringComparison.Ordinal)) safe = safe.Replace("__", "_", StringComparison.Ordinal);
        if (safe.Length > 80) safe = safe[..80];
        if (safe.Length == 0) safe = kind == DiagnosticAssetKind.Video ? "custom_video" : "custom_image";
        return safe + extension;
    }

    /// <summary>The AVS HD 709 videos, in tile order.</summary>
    public static IReadOnlyList<AvsVideo> AvsVideos { get; } =
    [
        new("avs_hd_709_black_clipping", "Black Clipping", "Brightness",
            "AVS HD 709 Black Clipping (SDR video). Set Brightness so the bars from 17 up flash and the bars below video black do not.",
            DiagnosticPattern.BlackClipping),
        new("avs_hd_709_white_clipping", "White Clipping", "Contrast",
            "AVS HD 709 White Clipping (SDR video). Set Contrast so the bars up to 234 flash. The bars from 235 up are brighter than reference white: over YCbCr a display that shows levels above white flashes them too, and that is correct. Over RGB they stay still.",
            DiagnosticPattern.WhiteClipping),
        new("avs_hd_709_apl_clipping", "APL Clipping", "Contrast",
            "AVS HD 709 APL Clipping (SDR video). Checks black and white clipping while an average picture level load is on screen.",
            DiagnosticPattern.WhiteClipping),
        new("avs_hd_709_flashing_color_bars", "Flashing Color Bars", "Color",
            "AVS HD 709 Flashing Color Bars (SDR video). For Color and Tint with a blue filter or the display's blue-only mode: the flashing boxes should disappear into the bars.",
            DiagnosticPattern.ColorBars),
        new("avs_hd_709_sharpness_overscan", "Sharpness & Overscan", "Picture size",
            "AVS HD 709 Sharpness & Overscan (SDR video). Checks that the whole picture is shown and that edges have no artificial sharpening halos.",
            DiagnosticPattern.Overscan),
    ];

    /// <summary>
    /// ffmpeg arguments that write a video's first seconds as PNG frames f001.png, f002.png, ...
    /// In limited range the frames are scaled to 16-235 so below-black and above-white detail survives.
    /// </summary>
    public static IReadOnlyList<string> FfmpegArguments(string input, string outputDirectory, bool limitedRange)
    {
        var filter = $"fps={SequenceFps.ToString(CultureInfo.InvariantCulture)},format=rgb24";
        // Rounded, as the WebUI scales frames (16 + round(v·219/255)); the lut filter alone truncates.
        if (limitedRange) filter += ",lutrgb=r='16+round(val*219/255)':g='16+round(val*219/255)':b='16+round(val*219/255)'";
        return
        [
            "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
            "-t", SequenceMaxSeconds.ToString(CultureInfo.InvariantCulture),
            "-i", input,
            "-vf", filter,
            "-frames:v", SequenceMaxFrames.ToString(CultureInfo.InvariantCulture),
            "-start_number", "1",
            Path.Combine(outputDirectory, "f%03d.png"),
        ];
    }

    /// <summary>The frames of a sequence folder (f001.png, f002.png, ...) in order.</summary>
    public static IReadOnlyList<string> FramePaths(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.png").Where(f => Path.GetFileName(f).StartsWith('f')).Order(StringComparer.Ordinal).ToList()
            : [];

    /// <summary>
    /// Finds ffmpeg: TPGC_FFMPEG, the given folders, the PATH, then the usual install places
    /// (winget's Gyan.FFmpeg package on Windows, Homebrew on macOS). Null when it is not installed.
    /// </summary>
    public static string? FindFfmpeg(IEnumerable<string?>? folders = null)
    {
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        if (Environment.GetEnvironmentVariable("TPGC_FFMPEG") is { Length: > 0 } chosen && File.Exists(chosen)) return chosen;
        var candidates = new List<string?>(folders ?? []);
        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        if (OperatingSystem.IsWindows())
        {
            var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
            try
            {
                if (Directory.Exists(winget))
                    candidates.AddRange(Directory.EnumerateDirectories(winget, "Gyan.FFmpeg*")
                        .SelectMany(p => Directory.EnumerateDirectories(p, "ffmpeg-*"))
                        .Select(p => Path.Combine(p, "bin")));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // An unreadable package folder only removes one place to look.
            }
        }
        else
        {
            candidates.AddRange(["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin"]);
        }
        foreach (var folder in candidates)
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            var path = Path.Combine(folder.Trim(), name);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    /// <summary>
    /// Writes the frame sequence of a video into <paramref name="outputDirectory"/> (emptied first)
    /// with ffmpeg. Returns the number of frames; throws <see cref="InvalidOperationException"/> when
    /// ffmpeg fails or writes nothing.
    /// </summary>
    public static async Task<int> ExtractFramesAsync(string ffmpeg, string input, string outputDirectory, bool limitedRange, CancellationToken cancellationToken = default)
    {
        if (Directory.Exists(outputDirectory)) Directory.Delete(outputDirectory, recursive: true);
        Directory.CreateDirectory(outputDirectory);
        var start = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var argument in FfmpegArguments(input, outputDirectory, limitedRange)) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg could not be started.");
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        _ = process.StandardOutput.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        var message = (await errors.ConfigureAwait(false)).Trim();
        var count = FramePaths(outputDirectory).Count;
        if (process.ExitCode != 0 || count == 0)
            throw new InvalidOperationException("ffmpeg could not decode the video" + (message.Length > 0 ? ": " + message.Split('\n')[^1].Trim() : "."));
        return count;
    }

    /// <summary>Reads a binary (P6) or text (P3) PPM image with up to 16-bit samples.</summary>
    public static PatternImage ReadPpm(byte[] data)
    {
        var position = 0;
        string Token()
        {
            while (position < data.Length)
            {
                if (data[position] == '#') { while (position < data.Length && data[position] != '\n') position++; }
                else if (char.IsWhiteSpace((char)data[position])) position++;
                else break;
            }
            var begin = position;
            while (position < data.Length && !char.IsWhiteSpace((char)data[position]) && data[position] != '#') position++;
            return Encoding.ASCII.GetString(data, begin, position - begin);
        }
        var magic = Token();
        if (magic is not ("P6" or "P3")) throw new InvalidDataException("Not a PPM image (P3 or P6).");
        if (!int.TryParse(Token(), NumberStyles.None, CultureInfo.InvariantCulture, out var width) || width <= 0 || width > 16384
            || !int.TryParse(Token(), NumberStyles.None, CultureInfo.InvariantCulture, out var height) || height <= 0 || height > 16384
            || !int.TryParse(Token(), NumberStyles.None, CultureInfo.InvariantCulture, out var max) || max <= 0 || max > 65535)
            throw new InvalidDataException("The PPM header is invalid.");
        var image = new PatternImage(width, height);
        var samples = width * height * 3;
        if (magic == "P6")
        {
            position++;
            var bytesPer = max > 255 ? 2 : 1;
            if (data.Length - position < samples * bytesPer) throw new InvalidDataException("The PPM image is truncated.");
            for (var i = 0; i < samples; i++)
            {
                var value = bytesPer == 2 ? (data[position + i * 2] << 8) | data[position + i * 2 + 1] : data[position + i];
                image.Rgb[i] = (byte)Math.Round(value * 255.0 / max);
            }
        }
        else
        {
            for (var i = 0; i < samples; i++)
            {
                if (!int.TryParse(Token(), NumberStyles.None, CultureInfo.InvariantCulture, out var value)) throw new InvalidDataException("The PPM image is truncated.");
                image.Rgb[i] = (byte)Math.Round(Math.Clamp(value, 0, max) * 255.0 / max);
            }
        }
        return image;
    }
}
