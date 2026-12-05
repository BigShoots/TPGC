using Tpgc.Core.Meters;
using Tpgc.Core.Settings;

namespace Tpgc.Tests.Settings;

public class SettingsStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tpgc-settings-" + Guid.NewGuid().ToString("N"));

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
    public void Theme_and_resolve_settings_round_trip()
    {
        var store = new SettingsStore(_folder);
        var settings = store.Load();
        Assert.Equal("dark", settings.Theme);
        Assert.Equal(20002, settings.ResolvePort);
        Assert.Null(settings.ResolvePatchSize);
        settings.Theme = "light";
        settings.ResolveAddress = "calibration-pc";
        settings.ResolvePort = 20010;
        settings.ResolvePatchSize = 18;
        store.Save(settings);
        var back = new SettingsStore(_folder).Load();
        Assert.Equal(("light", "calibration-pc", 20010, (int?)18), (back.Theme, back.ResolveAddress, back.ResolvePort, back.ResolvePatchSize));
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
}
