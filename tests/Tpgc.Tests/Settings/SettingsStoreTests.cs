using Tpgc.Core.Settings;

namespace Tpgc.Tests.Settings;

public class SettingsStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tpgc-settings-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var settings = new SettingsStore(_folder).Load();
        Assert.Equal("builtin", settings.Generator);
        Assert.True(settings.BuiltInFullscreen);
        Assert.Equal(10, settings.PatchWindowPercent);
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
