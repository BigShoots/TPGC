using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Tpgc.Core.Patterns;
using Tpgc.Lg.Patterns;

namespace Tpgc.App.ViewModels;

public partial class MainViewModel
{
    private readonly HashSet<string> _pictureModeClipsShown = new(StringComparer.Ordinal);
    private object? _pictureModeGenerator;

    /// <summary>
    /// Shows the picture mode reminder (signal, HDR10 mastering peak, what the TV reports now);
    /// true to go on. Set by the main window.
    /// </summary>
    public Func<SignalMode, double?, string?, Task<bool>>? ShowPictureModeClip { get; set; }

    /// <summary>
    /// With the TV's own pattern generator, tells the user to play the picture mode clip for
    /// <paramref name="signal"/> on the TV and choose the picture mode before anything is measured.
    /// Shown once per clip while the same TV generator runs; true straight away for other generators.
    /// </summary>
    public async Task<bool> ConfirmTvPictureModeAsync(SignalMode signal, double? masteringPeak)
    {
        if (Generators.Current is not LgTvPatternGenerator tv || ShowPictureModeClip is not { } show) return true;
        if (!ReferenceEquals(tv, _pictureModeGenerator))
        {
            _pictureModeGenerator = tv;
            _pictureModeClipsShown.Clear();
        }
        var clip = LgPictureModeClips.For(signal, masteringPeak);
        if (_pictureModeClipsShown.Contains(clip.FileName)) return true;

        string? state = null;
        try
        {
            if (Lg.IsConnected)
            {
                var status = await Lg.GetStatusAsync();
                var playing = status.Signal switch { "hdr10" => "HDR", "dv" => "Dolby Vision", "" => "", _ => "SDR" };
                if (playing.Length > 0)
                    state = $"The TV reports {playing} video in picture mode {Lg.PictureModeLabel(status.PictureMode, status.Signal)}.";
            }
        }
        catch (Exception)
        {
            // The reminder does not depend on the TV answering.
        }

        if (!await show(signal, masteringPeak, state)) return false;
        _pictureModeClipsShown.Add(clip.FileName);
        return true;
    }
}
