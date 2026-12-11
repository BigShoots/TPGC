using Tpgc.Core.Patterns;

namespace Tpgc.Lg.Patterns;

/// <summary>One picture mode clip: a video that holds the TV in one signal mode.</summary>
/// <param name="FileName">The file name, as shipped in the ModeClips folder and copied to the USB stick.</param>
/// <param name="Signal">The signal mode the clip puts the TV in.</param>
/// <param name="Label">What the clip is, for the user.</param>
/// <param name="MasteringPeak">The HDR10 mastering peak the clip signals, in cd/m², or null.</param>
public sealed record LgPictureModeClip(string FileName, SignalMode Signal, string Label, int? MasteringPeak = null);

/// <summary>
/// The picture mode clips. The TV's internal pattern generator draws over whatever the TV is playing
/// and takes its signal mode and picture mode from it, so before calibrating with it the user plays
/// the clip for the signal mode on repeat from a USB stick and picks the picture mode to calibrate.
/// Each clip is 30 minutes of black with dim moving text (tools/mode-clips/build-mode-clips.ps1).
/// </summary>
public static class LgPictureModeClips
{
    /// <summary>The folder the clips are copied into on the USB stick.</summary>
    public const string UsbFolderName = "TPGC picture mode clips";

    /// <summary>Every clip, in the order shown to the user.</summary>
    public static IReadOnlyList<LgPictureModeClip> All { get; } =
    [
        new("1 SDR (BT.709).mp4", SignalMode.Sdr, "SDR"),
        new("2 HDR10 (1000 nits).mp4", SignalMode.Hdr10, "HDR10, 1000 cd/m² mastering", 1000),
        new("3 HDR10 (4000 nits).mp4", SignalMode.Hdr10, "HDR10, 4000 cd/m² mastering", 4000),
        new("4 HLG.mp4", SignalMode.Hlg, "HLG"),
        new("5 Dolby Vision (profile 5).mp4", SignalMode.DolbyVision, "Dolby Vision"),
        new("6 Dolby Vision (profile 8.1).mp4", SignalMode.DolbyVision, "Dolby Vision (profile 8.1)"),
    ];

    /// <summary>
    /// The clip to play for a signal mode: for HDR10 the one whose mastering peak is nearest the
    /// target's (1000 cd/m² when there is none), for Dolby Vision profile 5.
    /// </summary>
    public static LgPictureModeClip For(SignalMode signal, double? masteringPeak = null)
    {
        if (signal == SignalMode.Hdr10)
        {
            var peak = masteringPeak is > 0 and { } p ? p : 1000;
            return All.Where(c => c.Signal == SignalMode.Hdr10)
                .OrderBy(c => Math.Abs(Math.Log((double)c.MasteringPeak! / peak)))
                .First();
        }
        return All.First(c => c.Signal == signal);
    }

    /// <summary>
    /// The other Dolby Vision clip, to try when the TV does not switch to Dolby Vision with the first.
    /// The HDR10 clips differ in metadata, not in whether the TV takes them, so they have none.
    /// </summary>
    public static IReadOnlyList<LgPictureModeClip> Alternatives(LgPictureModeClip clip) =>
        clip.Signal == SignalMode.DolbyVision ? All.Where(c => c.Signal == clip.Signal && c != clip).ToList() : [];

    /// <summary>The name of a signal mode as the TV and the steps call it.</summary>
    public static string SignalName(SignalMode signal) => signal switch
    {
        SignalMode.Hdr10 => "HDR10",
        SignalMode.Hlg => "HLG",
        SignalMode.DolbyVision => "Dolby Vision",
        _ => "SDR",
    };

    /// <summary>The clips missing from <paramref name="folder"/>.</summary>
    public static IReadOnlyList<LgPictureModeClip> Missing(string folder) =>
        All.Where(c => !File.Exists(Path.Combine(folder, c.FileName))).ToList();

    /// <summary>
    /// Copies every clip from <paramref name="sourceFolder"/> into a <see cref="UsbFolderName"/> folder
    /// under <paramref name="destination"/> (the root of a USB stick). Clips already there with the same
    /// size are kept. Returns the folder written to.
    /// </summary>
    public static async Task<string> CopyAsync(string sourceFolder, string destination, IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var missing = Missing(sourceFolder);
        if (missing.Count > 0)
            throw new FileNotFoundException($"The picture mode clips are missing from this installation ({missing[0].FileName}).");
        var target = Path.Combine(destination, UsbFolderName);
        Directory.CreateDirectory(target);
        foreach (var clip in All)
        {
            var from = Path.Combine(sourceFolder, clip.FileName);
            var to = Path.Combine(target, clip.FileName);
            if (File.Exists(to) && new FileInfo(to).Length == new FileInfo(from).Length) continue;
            progress?.Report(clip.FileName);
            var partial = to + ".part";
            await using (var input = File.OpenRead(from))
            await using (var output = File.Create(partial))
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            File.Move(partial, to, overwrite: true);
        }
        return target;
    }
}
