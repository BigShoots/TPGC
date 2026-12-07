using Tpgc.Core.Meters;
using Xunit;

namespace Tpgc.Tests.Meters;

public class MeterRefreshSettingTests
{
    [Fact]
    public void Match_display_is_the_default_and_uses_the_active_mode()
    {
        Assert.Equal(59.94, MeterRefreshSetting.Resolve(MeterRefreshSetting.MatchDisplay, 59.94));
        Assert.Equal(60, MeterRefreshSetting.Resolve(null, 60));
    }

    [Fact]
    public void Match_display_falls_back_to_the_meter_when_the_mode_is_unknown()
    {
        Assert.Null(MeterRefreshSetting.Resolve("", null));
        Assert.Null(MeterRefreshSetting.Resolve("", 0));
        Assert.Null(MeterRefreshSetting.Resolve("", double.NaN));
    }

    [Fact]
    public void Auto_never_overrides_and_a_fixed_rate_is_kept()
    {
        Assert.Null(MeterRefreshSetting.Resolve("auto", 60));
        Assert.Null(MeterRefreshSetting.Resolve("AUTO", 60));
        Assert.Equal(23.976, MeterRefreshSetting.Resolve("23.976", 60));
        Assert.Null(MeterRefreshSetting.Resolve("nonsense", 60));
    }
}
