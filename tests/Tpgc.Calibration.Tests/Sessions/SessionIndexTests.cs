using System.Text.Json;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Calibration.Sessions;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Tests.Sessions;

public class SessionIndexTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tpgc-index-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private string IndexPath => Path.Combine(_folder, SessionStore.IndexFileName);

    private static SessionRecord Run(int hour, string session = "s1", string type = "greyscale", int count = 3, string? key = "hcfr")
    {
        var steps = Enumerable.Range(0, count).Select(i => new SeriesStep
        {
            Name = $"{i * 10}%",
            Kind = SeriesStepKind.Greyscale,
            StimulusPercent = i * 10,
            Patch = new PatchRequest { R = i, G = i, B = i },
        }).ToList();
        var series = new MeasurementSeries { Type = type, Title = "Greyscale " + hour, Key = key ?? "", Steps = steps, Signal = SignalMode.Sdr };
        var result = new SeriesResult
        {
            Series = series,
            Readings = steps.Select((step, i) => new SeriesReading(i, step, new Measurement(i, i, i), 1)).ToList(),
            Completed = true,
            Started = new DateTimeOffset(2026, 12, 7, hour, 0, 0, TimeSpan.Zero),
        };
        return SessionRecord.FromResult(result, "g", "m") with { Session = session };
    }

    /// <summary>The titles the index file holds, by run id.</summary>
    private Dictionary<string, string> IndexedTitles()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(IndexPath));
        return doc.RootElement.GetProperty("runs").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetProperty("run").GetProperty("title").GetString()!);
    }

    [Fact]
    public void The_index_follows_save_rename_and_delete()
    {
        var store = new SessionStore(_folder);
        var a = store.Save(Run(9));
        var b = store.Save(Run(10));
        Assert.Equal(new Dictionary<string, string> { [a.Id] = "Greyscale 9", [b.Id] = "Greyscale 10" }, IndexedTitles());

        store.Save(store.Load(a.Id)! with { Title = "Before calibration" });
        Assert.Equal("Before calibration", IndexedTitles()[a.Id]);
        Assert.Equal("Before calibration", new SessionStore(_folder).List().Single(s => s.Id == a.Id).Title);

        Assert.True(store.Delete(b.Id));
        Assert.Equal([a.Id], IndexedTitles().Keys);
        Assert.Equal([a.Id], new SessionStore(_folder).List().Select(s => s.Id));
    }

    [Fact]
    public void The_list_comes_from_the_index_without_reading_unchanged_runs()
    {
        var store = new SessionStore(_folder);
        var saved = store.Save(Run(9));
        store.List();
        // Same size and write time: the index entry still matches, so the file is not read again.
        var path = Path.Combine(_folder, saved.Id + ".json");
        var text = File.ReadAllText(path);
        var written = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, text.Replace("Greyscale 9", "Greyscale X"));
        File.SetLastWriteTimeUtc(path, written);

        Assert.Equal("Greyscale 9", store.List().Single().Title);
        Assert.Equal(3, store.List().Single().ReadingCount);
        Assert.Equal("hcfr", store.List().Single().SeriesKey);
    }

    [Fact]
    public void A_run_file_changed_added_or_removed_outside_the_store_is_picked_up()
    {
        var store = new SessionStore(_folder);
        var a = store.Save(Run(9));
        var b = store.Save(Run(10));
        store.List();

        var path = Path.Combine(_folder, a.Id + ".json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("Greyscale 9", "Edited by hand"));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        File.Copy(Path.Combine(_folder, b.Id + ".json"), Path.Combine(_folder, "copied.json"));
        File.Delete(Path.Combine(_folder, b.Id + ".json"));

        var list = store.List();
        Assert.Equal(["copied", a.Id], list.Select(s => s.Id).OrderBy(id => id == a.Id));
        Assert.Equal("Edited by hand", list.Single(s => s.Id == a.Id).Title);
        Assert.Equal(["copied", a.Id], IndexedTitles().Keys.OrderBy(id => id == a.Id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{ not json")]
    [InlineData("{\"version\": 99, \"runs\": {}}")]
    [InlineData("")]
    public void A_missing_or_damaged_index_is_rebuilt_from_the_run_files(string? index)
    {
        var store = new SessionStore(_folder);
        var a = store.Save(Run(9));
        var b = store.Save(Run(10, "s2"));
        if (index is null) File.Delete(IndexPath);
        else File.WriteAllText(IndexPath, index);

        var list = new SessionStore(_folder).List();
        Assert.Equal([b.Id, a.Id], list.Select(s => s.Id));
        Assert.Equal("s2", list[0].Session);
        Assert.Equal(new Dictionary<string, string> { [a.Id] = "Greyscale 9", [b.Id] = "Greyscale 10" }, IndexedTitles());
        Assert.Equal([a.Id], store.LoadSession("s1").Select(r => r.Id));
    }

    [Fact]
    public void A_save_without_an_index_does_not_hide_the_other_runs()
    {
        var store = new SessionStore(_folder);
        var a = store.Save(Run(9));
        File.Delete(IndexPath);
        var b = store.Save(Run(10));

        Assert.Equal([b.Id, a.Id], store.List().Select(s => s.Id));
    }

    [Fact]
    public void The_index_is_not_listed_as_a_run_and_damaged_runs_stay_skipped()
    {
        var store = new SessionStore(_folder);
        store.Save(Run(9));
        File.WriteAllText(Path.Combine(_folder, "broken.json"), "{ nope");

        Assert.Single(store.List());
        Assert.Single(store.List());
    }

    [Fact]
    public void Renaming_a_session_renames_every_run_of_it_only()
    {
        var store = new SessionStore(_folder);
        var a = store.Save(Run(9) with { SessionName = "2026-12-07 SDR" });
        var b = store.Save(Run(10));
        var other = store.Save(Run(11, "s2") with { SessionName = "Other" });

        Assert.Equal("2026-12-07 SDR", store.SessionName("s1"));
        Assert.Equal(2, store.RenameSession("s1", "Living room C2"));

        Assert.Equal("Living room C2", store.Load(a.Id)!.SessionName);
        Assert.Equal("Living room C2", store.Load(b.Id)!.SessionName);
        Assert.Equal("Other", store.Load(other.Id)!.SessionName);
        Assert.Equal("Living room C2", store.SessionName("s1"));
        Assert.All(store.List().Where(s => s.Session == "s1"), s => Assert.Equal("Living room C2", s.SessionName));
        Assert.Equal(0, store.RenameSession("", "x"));
        Assert.Null(store.SessionName("none"));
    }

    [Fact]
    public void A_renamed_run_without_a_series_key_still_takes_its_reread()
    {
        var old = Run(9, key: null) with { Title = "My renamed run" };
        var reread = Run(10, key: null) with { Readings = Run(10).Readings.Take(1).ToList() };

        Assert.True(old.AcceptsReread(reread));
        Assert.True(old.AcceptsReread(reread, seriesPoints: 3));
        Assert.False(old.AcceptsReread(reread, seriesPoints: 5));
        Assert.True((old with { Completed = false, Readings = old.Readings.Take(2).ToList() }).AcceptsReread(reread, seriesPoints: 3));
        Assert.False(old.AcceptsReread(reread with { Type = "colors" }));
        Assert.False(old.AcceptsReread(reread with { Signal = SignalMode.Hdr10 }));
    }

    [Fact]
    public void A_run_with_a_series_key_takes_only_a_reread_of_that_key()
    {
        var run = Run(9, key: "hcfr") with { Title = "Renamed" };
        Assert.True(run.AcceptsReread(Run(10, key: "hcfr")));
        Assert.False(run.AcceptsReread(Run(10, key: "sg96")));
    }

    [Fact]
    public void Default_session_names_follow_the_date_mode_display_pattern()
    {
        var day = new DateTime(2026, 12, 3, 21, 5, 0);
        Assert.Equal("2026-12-03 HDR10 OLED65C2", SessionNames.Default(day, SignalMode.Hdr10, "OLED65C2"));
        Assert.Equal("2026-12-03 SDR", SessionNames.Default(day, SignalMode.Sdr, null));
        Assert.Equal("2026-12-03 Dolby Vision", SessionNames.Default(day, SignalMode.DolbyVision, "  "));
        Assert.Equal(SessionNames.MaxLength, SessionNames.Default(day, SignalMode.Hlg, new string('x', 200)).Length);
    }

    [Fact]
    public void Typed_session_names_are_cleaned()
    {
        Assert.Equal("Living room C2", SessionNames.Clean("  Living\troom \r\n  C2 "));
        Assert.Equal("", SessionNames.Clean(null));
        Assert.Equal(SessionNames.MaxLength, SessionNames.Clean(new string('a', 120)).Length);
    }
}
