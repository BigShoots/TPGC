using Tpgc.Calibration.Sessions;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Tests.Sessions;

public class FullAutoCalPreCalTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tpgc-precal-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 20, 0, 0, TimeSpan.Zero);

    private static FullAutoCalPreCal Sample() => new()
    {
        Measured = T0,
        Signal = SignalMode.Hdr10,
        PictureMode = "expert1",
        Runs = [new("21", "Greyscale 21pt", "20261206-200000-greyscale"), new("classic", "ColorChecker", "20261206-200500-colors")],
    };

    [Fact]
    public void Saved_pre_cal_reads_back()
    {
        Sample().Save(_folder);
        var back = FullAutoCalPreCal.Load(_folder)!;
        Assert.Equal((T0, SignalMode.Hdr10, "expert1"), (back.Measured, back.Signal, back.PictureMode));
        Assert.Equal(Sample().Runs, back.Runs);
        Assert.False(File.Exists(Path.Combine(_folder, FullAutoCalPreCal.FileName + ".tmp")));
    }

    [Fact]
    public void Missing_damaged_and_deleted_files_give_none()
    {
        Assert.Null(FullAutoCalPreCal.Load(_folder));
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, FullAutoCalPreCal.FileName), "{ nope");
        Assert.Null(FullAutoCalPreCal.Load(_folder));
        Sample().Save(_folder);
        FullAutoCalPreCal.Delete(_folder);
        Assert.Null(FullAutoCalPreCal.Load(_folder));
        FullAutoCalPreCal.Delete(_folder);
    }

    [Fact]
    public void Only_a_recent_pre_cal_of_the_same_signal_matches()
    {
        var saved = Sample();
        Assert.True(saved.Matches(SignalMode.Hdr10, T0.AddHours(5)));
        Assert.False(saved.Matches(SignalMode.Sdr, T0.AddHours(5)));
        Assert.False(saved.Matches(SignalMode.Hdr10, T0 + FullAutoCalPreCal.MaxAge + TimeSpan.FromMinutes(1)));
        Assert.False(saved.Matches(SignalMode.Hdr10, T0.AddMinutes(-1)));
        Assert.False((saved with { Runs = [] }).Matches(SignalMode.Hdr10, T0));
    }
}
