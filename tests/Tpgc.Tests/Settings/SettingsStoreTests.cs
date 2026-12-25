using Tpgc.Core.Meters;
using Tpgc.Core.Settings;

namespace Tpgc.Tests.Settings;

public class SettingsStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tpgc-settings-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Retention_is_opt_in_and_colour_defaults_to_de2000_without_overwriting_choices()
    {
        var store = new SettingsStore(_folder);
        var settings = store.Load();
        Assert.False(settings.KeepSeriesChartData);
        Assert.Equal("de2000", settings.ColorDeltaE);
        settings.KeepSeriesChartData = true;
        settings.ColorDeltaE = "deitp";
        store.Save(settings);
        var loaded = new SettingsStore(_folder).Load();
        Assert.True(loaded.KeepSeriesChartData);
        Assert.Equal("deitp", loaded.ColorDeltaE);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(5, null)]
    [InlineData(10, null)]
    [InlineData(18, 18)]
    [InlineData(50, 50)]
    public void Apl_presets_above_ten_ask_for_a_constant_apl(int preset, int? apl)
    {
        Assert.Equal(apl, new AppSettings { PatchAplPreset = preset }.MeasurementAplPercent);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(10, null)]
    [InlineData(25, 25)]
    public void Stabilization_apl_presets_above_ten_ask_for_a_constant_apl(int preset, int? apl)
    {
        Assert.Equal(apl, new AppSettings { StabilizationAplPreset = preset }.StabilizationAplPercent);
    }

    [Fact]
    public void Apl_preset_round_trips()
    {
        var store = new SettingsStore(_folder);
        var settings = store.Load();
        settings.PatchAplPreset = 25;
        store.Save(settings);
        Assert.Equal(25, new SettingsStore(_folder).Load().PatchAplPreset);
    }

    [Fact]
    public void Theme_round_trips()
    {
        var store = new SettingsStore(_folder);
        var settings = store.Load();
        Assert.Equal("dark", settings.Theme);
        settings.Theme = "light";
        store.Save(settings);
        Assert.Equal("light", new SettingsStore(_folder).Load().Theme);
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var settings = new SettingsStore(_folder).Load();
        Assert.Equal("builtin", settings.Generator);
        Assert.True(settings.BuiltInFullscreen);
        Assert.Equal(10, settings.PatchWindowPercent);
        // The meter delay defaults to one second, and an i1 Display 3 keeps its AIO mode.
        Assert.Equal(1000, settings.SettleMilliseconds);
        Assert.False(settings.MeterDisableAio);
        Assert.False(settings.LowLightEnabled);
        Assert.Equal(IntegrationMode.Aa, IntegrationModes.FromReadCount(settings.LowLightSamples));
    }

    [Theory]
    [InlineData(2, IntegrationMode.A)]
    [InlineData(3, IntegrationMode.Aa)]
    [InlineData(4, IntegrationMode.Aa)]
    [InlineData(5, IntegrationMode.Aaa)]
    public void A_saved_low_light_choice_is_a_meter_integration_mode(int reads, IntegrationMode mode) =>
        Assert.Equal(mode, IntegrationModes.FromReadCount(reads));

    [Fact]
    public void The_aio_choice_round_trips()
    {
        var store = new SettingsStore(_folder);
        store.Save(new AppSettings { MeterDisableAio = true });
        Assert.True(store.Load().MeterDisableAio);
    }

    [Fact]
    public void Saved_settings_are_read_back()
    {
        var store = new SettingsStore(_folder);
        store.Save(new AppSettings { Generator = "lg", BuiltInDisplay = "Panel A", BuiltInFullscreen = false, SettleMilliseconds = 1200 });
        var settings = new SettingsStore(_folder).Load();
        Assert.Equal("lg", settings.Generator);
        Assert.Equal("Panel A", settings.BuiltInDisplay);
        Assert.False(settings.BuiltInFullscreen);
        Assert.Equal(1200, settings.SettleMilliseconds);
    }

    [Fact]
    public void Damaged_file_gives_defaults_and_can_be_saved_over()
    {
        var store = new SettingsStore(_folder);
        File.WriteAllText(store.FilePath, "{ not json");
        Assert.Equal("builtin", store.Load().Generator);
        store.Save(new AppSettings { Generator = "madtpg" });
        Assert.Equal("madtpg", store.Load().Generator);
    }

    [Fact]
    public void Damaged_file_is_kept_aside_and_reported()
    {
        var store = new SettingsStore(_folder);
        File.WriteAllText(store.FilePath, "{ not json");
        Assert.Equal("builtin", store.Load().Generator);
        var bad = Assert.Single(Directory.GetFiles(_folder, "settings.json.bad-*"));
        Assert.Equal("{ not json", File.ReadAllText(bad));
        Assert.False(File.Exists(store.FilePath));
        Assert.Contains(Path.GetFileName(bad), store.LoadProblem);
        Assert.Contains("Default settings", store.LoadProblem);

        // A save after the fallback does not touch the kept copy, and a clean load clears the problem.
        store.Save(new AppSettings { Generator = "madtpg" });
        Assert.Equal("{ not json", File.ReadAllText(bad));
        Assert.Equal("madtpg", store.Load().Generator);
        Assert.Null(store.LoadProblem);
    }

    [Fact]
    public void Save_keeps_the_previous_file_as_a_backup()
    {
        var store = new SettingsStore(_folder);
        store.Save(new AppSettings { Generator = "madtpg" });
        Assert.False(File.Exists(store.BackupPath));
        store.Save(new AppSettings { Generator = "pgenerator" });
        Assert.Contains("madtpg", File.ReadAllText(store.BackupPath));
        Assert.Contains("pgenerator", File.ReadAllText(store.FilePath));
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    [Fact]
    public void Damaged_file_falls_back_to_the_backup()
    {
        var store = new SettingsStore(_folder);
        store.Save(new AppSettings { Generator = "madtpg" });
        store.Save(new AppSettings { Generator = "pgenerator" });
        File.WriteAllText(store.FilePath, "");
        Assert.Equal("madtpg", store.Load().Generator);
        Assert.Contains("restored", store.LoadProblem);
        Assert.Single(Directory.GetFiles(_folder, "settings.json.bad-*"));
    }

    [Fact]
    public void A_second_damaged_file_in_the_same_second_gets_its_own_name()
    {
        var store = new SettingsStore(_folder);
        File.WriteAllText(store.FilePath, "{ one");
        store.Load();
        File.WriteAllText(store.FilePath, "{ two");
        store.Load();
        var kept = Directory.GetFiles(_folder, "settings.json.bad-*").Select(File.ReadAllText).Order().ToList();
        Assert.Equal(["{ one", "{ two"], kept);
    }
}
