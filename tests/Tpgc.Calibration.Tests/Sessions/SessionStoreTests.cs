using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Calibration.Sessions;
using Tpgc.Core.Color;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Tests.Sessions;

public class SessionStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tpgc-sessions-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static SeriesResult Result(DateTimeOffset started, string type = "greyscale", int count = 3)
    {
        var steps = Enumerable.Range(0, count).Select(i => new SeriesStep
        {
            Name = $"{i * 50}%",
            Kind = SeriesStepKind.Greyscale,
            StimulusPercent = i * 50,
            TargetChromaticity = new Chromaticity(0.3127, 0.329),
            TargetRelativeLuminance = i / 2.0,
            IsWhiteReference = i == count - 1,
            Patch = new PatchRequest { R = i * 127, G = i * 127, B = i * 127, WindowPercent = 18 },
        }).ToList();
        var series = new MeasurementSeries { Type = type, Title = "Greyscale test", Steps = steps, Signal = SignalMode.Hdr10 };
        return new SeriesResult
        {
            Series = series,
            Readings = steps.Select((step, i) => new SeriesReading(i, step, new Measurement(i * 47.5, i * 50.0, i * 54.4), 1)).ToList(),
            Completed = true,
            Started = started,
            Duration = TimeSpan.FromSeconds(12.34),
        };
    }

    [Fact]
    public void A_saved_run_is_read_back_whole()
    {
        var store = new SessionStore(_folder);
        var started = new DateTimeOffset(2026, 12, 4, 15, 30, 0, TimeSpan.Zero);
        var saved = store.Save(SessionRecord.FromResult(Result(started), "Built-in", "Simulated Meter"));

        var loaded = store.Load(saved.Id)!;
        Assert.Equal("Greyscale test", loaded.Title);
        Assert.Equal("greyscale", loaded.Type);
        Assert.Equal(SignalMode.Hdr10, loaded.Signal);
        Assert.Equal(started, loaded.Started);
        Assert.Equal(12.3, loaded.DurationSeconds);
        Assert.True(loaded.Completed);
        Assert.Equal("Built-in", loaded.Generator);
        Assert.Equal("Simulated Meter", loaded.Meter);
        Assert.Equal(3, loaded.Readings.Count);

        var last = loaded.Readings[2];
        Assert.Equal("100%", last.Name);
        Assert.Equal(SeriesStepKind.Greyscale, last.Kind);
        Assert.Equal(100, last.StimulusPercent);
        Assert.Equal(254, last.R);
        Assert.Equal(18, last.WindowPercent);
        Assert.Equal(95.0, last.X);
        Assert.Equal(100.0, last.Y);
        Assert.Equal(108.8, last.Z);
        Assert.Equal(0.3127, last.TargetX);
        Assert.Equal(1.0, last.TargetRelativeLuminance);
        Assert.True(last.IsWhiteReference);
        Assert.Null(last.TargetLuminance);
    }

    [Fact]
    public void A_measured_zero_and_a_zeroed_oled_black_keep_their_flags_and_raw_values()
    {
        var store = new SessionStore(_folder);
        var result = Result(new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero));
        var readings = result.Readings.ToList();
        readings[0] = readings[0] with { Measurement = new Measurement(0, 0, 0), RawMeasurement = new Measurement(0.0002, 0.0003, 0.0004) };
        readings[1] = readings[1] with { Measurement = new Measurement(0, 0, 0), MeasuredZero = true };
        var saved = store.Save(SessionRecord.FromResult(result with { Readings = readings }, "g", "m"));

        var loaded = store.Load(saved.Id)!;
        Assert.Equal(0.0003, loaded.Readings[0].RawY);
        Assert.Equal(0, loaded.Readings[0].Y);
        Assert.Null(loaded.Readings[0].MeasuredZero);
        Assert.True(loaded.Readings[1].MeasuredZero);
        Assert.Null(loaded.Readings[1].RawX);
        Assert.Null(loaded.Readings[2].MeasuredZero);
        Assert.Null(loaded.Readings[2].RawZ);
        // Plain readings write neither field.
        Assert.DoesNotContain("rawX", File.ReadAllText(Path.Combine(_folder, saved.Id + ".json")).Split("\"name\": \"100%\"")[1]);
    }

    [Fact]
    public void Signal_level_nominal_slot_range_and_peak_survive_a_save()
    {
        var store = new SessionStore(_folder);
        var result = Result(new DateTimeOffset(2026, 12, 5, 11, 0, 0, TimeSpan.Zero));
        var readings = result.Readings.ToList();
        var step = readings[1].Step with
        {
            SignalPercent = 50.196,
            NominalPercent = 50,
            Patch = readings[1].Step.Patch with { Range = SignalRange.Limited, Signal = SignalMode.Hdr10, MaxLuminance = 4000 },
        };
        readings[1] = readings[1] with { Step = step };
        var loaded = store.Load(store.Save(SessionRecord.FromResult(result with { Readings = readings }, "g", "m")).Id)!;
        var r = loaded.Readings[1];
        Assert.Equal((50.196, 50.0, SignalRange.Limited, 4000.0), (r.SignalPercent, r.NominalPercent, r.Range, r.MaxLuminance));
        // A full-range reading records its range too, so an HCFR export never mistakes it for unknown.
        Assert.Equal(SignalRange.Full, loaded.Readings[0].Range);
        Assert.Null(loaded.Readings[0].SignalPercent);
    }

    [Fact]
    public void A_partial_reread_replaces_its_patches_and_keeps_the_rest()
    {
        var run = SessionRecord.FromResult(Result(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero)), "g", "m") with { Session = "s1" };
        var reread = new[]
        {
            run.Readings[1] with { Y = 61.0 },
            new SessionReading { Name = "75%", Kind = SeriesStepKind.Greyscale, StimulusPercent = 75, Y = 80 },
        };
        var merged = run.Merge(reread);
        Assert.Equal(["0%", "50%", "100%", "75%"], merged.Readings.Select(r => r.Name));
        Assert.Equal(61.0, merged.Readings[1].Y);
        Assert.Equal(100.0, merged.Readings[2].Y);
        Assert.Equal(("s1", run.Started, run.Title), (merged.Session, merged.Started, merged.Title));
    }

    [Fact]
    public void Ids_come_from_start_time_and_type_and_do_not_collide()
    {
        var store = new SessionStore(_folder);
        var started = new DateTimeOffset(2026, 12, 4, 9, 5, 7, TimeSpan.Zero);
        var first = store.Save(SessionRecord.FromResult(Result(started), "g", "m"));
        var second = store.Save(SessionRecord.FromResult(Result(started), "g", "m"));

        Assert.EndsWith("-greyscale", first.Id);
        Assert.StartsWith(started.ToLocalTime().ToString("yyyyMMdd-HHmmss"), first.Id);
        Assert.Equal(first.Id + "-2", second.Id);
        Assert.Equal(2, store.List().Count);
    }

    [Fact]
    public void The_list_is_newest_first_and_skips_damaged_files()
    {
        var store = new SessionStore(_folder);
        var older = store.Save(SessionRecord.FromResult(Result(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)), "g", "m"));
        var newer = store.Save(SessionRecord.FromResult(Result(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero), "colors", 2), "g", "m"));
        File.WriteAllText(Path.Combine(_folder, "broken.json"), "{ nope");

        var list = store.List();
        Assert.Equal([newer.Id, older.Id], list.Select(s => s.Id));
        Assert.Equal(2, list[0].ReadingCount);
        Assert.Equal("colors", list[0].Type);
    }

    [Fact]
    public void A_session_loads_every_run_with_its_id_oldest_first()
    {
        var store = new SessionStore(_folder);
        SessionRecord Save(int hour, string session, string type = "greyscale") =>
            store.Save(SessionRecord.FromResult(Result(new DateTimeOffset(2026, 12, 6, hour, 0, 0, TimeSpan.Zero), type), "g", "m") with { Session = session });
        var second = Save(11, "s1", "colors");
        var other = Save(10, "s2");
        var first = Save(9, "s1");
        Save(12, "");
        var third = Save(13, "s1");

        Assert.Equal([first.Id, second.Id, third.Id], store.LoadSession("s1").Select(r => r.Id));
        Assert.Equal([other.Id], store.LoadSession("s2").Select(r => r.Id));
        Assert.Empty(store.LoadSession(""));
        Assert.Empty(store.LoadSession("none"));
        Assert.Equal("s1", store.List().First(s => s.Id == third.Id).Session);
    }

    [Fact]
    public void Saving_with_an_id_replaces_that_run()
    {
        var store = new SessionStore(_folder);
        var saved = store.Save(SessionRecord.FromResult(Result(DateTimeOffset.UtcNow), "g", "m"));
        store.Save(saved with { Notes = "after calibration" });

        Assert.Single(store.List());
        Assert.Equal("after calibration", store.Load(saved.Id)!.Notes);
    }

    [Fact]
    public void A_run_can_be_deleted()
    {
        var store = new SessionStore(_folder);
        var saved = store.Save(SessionRecord.FromResult(Result(DateTimeOffset.UtcNow), "g", "m"));
        Assert.True(store.Delete(saved.Id));
        Assert.False(store.Delete(saved.Id));
        Assert.Null(store.Load(saved.Id));
        Assert.Empty(store.List());
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("a/b")]
    [InlineData("a.b")]
    [InlineData("")]
    public void Ids_that_could_leave_the_folder_are_refused(string id)
    {
        var store = new SessionStore(_folder);
        Assert.Throws<ArgumentException>(() => store.Load(id));
        Assert.Throws<ArgumentException>(() => store.Delete(id));
    }
}
