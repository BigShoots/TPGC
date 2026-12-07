using Tpgc.Calibration.Runner;
using Tpgc.Core.Meters;

namespace Tpgc.Calibration.Tests.Runner;

public class MeterSessionSwitchTests
{
    private sealed class FakeSessionMeter(MeterSettings settings, bool unattended = true) : ISeriesMeter
    {
        public List<MeterSettings> Opened { get; } = [];
        public MeterSettings? Settings { get; private set; } = settings;
        public bool CanRestartUnattended { get; } = unattended;
        public MeterInfo? Info => null;
        public bool IsOpen { get; private set; } = true;

        public Task OpenAsync(MeterSettings settings, CancellationToken cancellationToken = default)
        {
            Opened.Add(settings);
            Settings = settings;
            IsOpen = true;
            return Task.CompletedTask;
        }

        public Task CloseAsync(CancellationToken cancellationToken = default)
        {
            IsOpen = false;
            return Task.CompletedTask;
        }

        public Task<Measurement> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new Measurement(0, 0, 0));
        public Task<Measurement> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken = default) => ReadAsync(cancellationToken);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static readonly SeriesRunOptions LowLight = new() { LowLightIntegration = IntegrationMode.Aa, LowLightTrigger = 5 };

    [Fact]
    public void LowLightMode_applies_below_the_trigger_only()
    {
        Assert.Equal(IntegrationMode.Aa, MeterSessionSwitch.LowLightMode(0.3, LowLight));
        Assert.Equal(IntegrationMode.Aa, MeterSessionSwitch.LowLightMode(0, LowLight));
        Assert.Equal(IntegrationMode.Off, MeterSessionSwitch.LowLightMode(5, LowLight));
        Assert.Equal(IntegrationMode.Off, MeterSessionSwitch.LowLightMode(null, LowLight));
        Assert.Equal(IntegrationMode.Off, MeterSessionSwitch.LowLightMode(0.3, LowLight with { LowLightIntegration = IntegrationMode.Off }));
        Assert.Equal(IntegrationMode.Off, MeterSessionSwitch.LowLightMode(0.3, LowLight with { LowLightTrigger = 0 }));
    }

    [Fact]
    public async Task ChangeAsync_reopens_with_the_new_settings_and_RestoreAsync_puts_them_back()
    {
        var original = new MeterSettings { DisplayType = "l" };
        var meter = new FakeSessionMeter(original);
        var before = await MeterSessionSwitch.ChangeAsync(meter, s => s with { Integration = IntegrationMode.Aaa }, unattended: true, CancellationToken.None);
        Assert.Equal(original, before);
        Assert.Equal(IntegrationMode.Aaa, meter.Settings!.Integration);

        // Already in the wanted state: left alone.
        Assert.Null(await MeterSessionSwitch.ChangeAsync(meter, s => s with { Integration = IntegrationMode.Aaa }, unattended: true, CancellationToken.None));
        Assert.Single(meter.Opened);

        await MeterSessionSwitch.RestoreAsync(meter, original, CancellationToken.None);
        Assert.Equal(original, meter.Settings);
        Assert.Equal(2, meter.Opened.Count);
    }

    [Fact]
    public async Task ChangeAsync_unattended_leaves_a_spectrometer_session_alone()
    {
        var meter = new FakeSessionMeter(new MeterSettings(), unattended: false);
        Assert.Null(await MeterSessionSwitch.ChangeAsync(meter, s => s with { Integration = IntegrationMode.A }, unattended: true, CancellationToken.None));
        Assert.Empty(meter.Opened);
    }
}
