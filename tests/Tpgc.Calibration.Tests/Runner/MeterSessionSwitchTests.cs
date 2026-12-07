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

    [Fact]
    public void StandardObserver_moves_only_an_alternate_observer_to_1931()
    {
        var standard = new MeterSettings { DisplayType = "l" };
        Assert.Same(standard, MeterSessionSwitch.StandardObserver(standard));
        var named = standard with { Observer = "1931_2" };
        Assert.Same(named, MeterSessionSwitch.StandardObserver(named));
        var alternate = standard with { Observer = "2015_10" };
        Assert.Equal(standard, MeterSessionSwitch.StandardObserver(alternate));
    }

    [Fact]
    public async Task Report_reads_reopen_a_spectrometer_on_the_1931_observer_and_restore_it()
    {
        var chosen = new MeterSettings { Observer = "1964_10" };
        var meter = new FakeSessionMeter(chosen, unattended: false);
        var before = await MeterSessionSwitch.ChangeAsync(meter, MeterSessionSwitch.StandardObserver, unattended: false, CancellationToken.None);
        Assert.Equal(chosen, before);
        Assert.Null(meter.Settings!.Observer);
        await MeterSessionSwitch.RestoreAsync(meter, before!, CancellationToken.None);
        Assert.Equal("1964_10", meter.Settings!.Observer);

        // A meter already on the standard observer is not reopened.
        var colorimeter = new FakeSessionMeter(new MeterSettings());
        Assert.Null(await MeterSessionSwitch.ChangeAsync(colorimeter, MeterSessionSwitch.StandardObserver, unattended: false, CancellationToken.None));
        Assert.Empty(colorimeter.Opened);
    }

    [Fact]
    public async Task StandardObserverHold_switches_once_for_nested_holds_and_restores_after_the_last()
    {
        var chosen = new MeterSettings { Observer = "2015_2" };
        var meter = new FakeSessionMeter(chosen, unattended: false);
        var hold = new StandardObserverHold(() => meter);

        await hold.AcquireAsync();          // Full Auto Cal run
        await hold.AcquireAsync();          // a stage inside it
        await hold.AcquireAsync();          // the report reads
        Assert.Single(meter.Opened);
        Assert.Null(meter.Settings!.Observer);

        await hold.ReleaseAsync();
        await hold.ReleaseAsync();
        Assert.Null(meter.Settings!.Observer);
        Assert.Equal(1, hold.Depth);

        await hold.ReleaseAsync();          // end of the run (also on cancel or error)
        Assert.Equal(0, hold.Depth);
        Assert.Equal(chosen, meter.Settings);
        Assert.Equal(2, meter.Opened.Count);

        await hold.ReleaseAsync();          // an extra release changes nothing
        Assert.Equal(2, meter.Opened.Count);
    }

    [Fact]
    public async Task StandardObserverHold_leaves_a_colorimeter_alone()
    {
        var meter = new FakeSessionMeter(new MeterSettings { DisplayType = "l" });
        var hold = new StandardObserverHold(() => meter);
        await hold.AcquireAsync();
        await hold.ReleaseAsync();
        Assert.Empty(meter.Opened);
    }

    [Fact]
    public async Task StandardObserverHold_does_not_restore_onto_a_meter_that_replaced_the_held_one()
    {
        IMeter current = new FakeSessionMeter(new MeterSettings { Observer = "1964_10" }, unattended: false);
        var held = (FakeSessionMeter)current;
        var hold = new StandardObserverHold(() => current);
        await hold.AcquireAsync();
        var replacement = new FakeSessionMeter(new MeterSettings { Observer = "1964_10" }, unattended: false);
        current = replacement;
        await hold.ReleaseAsync();
        Assert.Single(held.Opened);
        Assert.Empty(replacement.Opened);
    }
}
