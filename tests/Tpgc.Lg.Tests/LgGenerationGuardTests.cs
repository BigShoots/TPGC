using Tpgc.Lg;

namespace Tpgc.Lg.Tests;

public class LgGenerationGuardTests
{
    [Fact]
    public void Older_sets_keep_the_near_neutral_lut_nodes_at_identity()
    {
        Assert.False(new LgGeneration().LegacyNeutralGuard);
        Assert.False(new LgGeneration { PlatformYear = 2022, WebOsMajor = 7, Series = "C2" }.LegacyNeutralGuard);
        Assert.True(new LgGeneration { PlatformYear = 2021 }.LegacyNeutralGuard);
        Assert.True(new LgGeneration { WebOsMajor = 6 }.LegacyNeutralGuard);
        Assert.True(new LgGeneration { Series = "c1" }.LegacyNeutralGuard);
        Assert.True(new LgGeneration { Series = "Z1" }.LegacyNeutralGuard);
        Assert.False(new LgGeneration { Series = "C12" }.LegacyNeutralGuard);
        Assert.True(new LgGeneration { DdcOnlyWhiteBalance = true }.LegacyNeutralGuard);
        Assert.True(new LgGeneration { PictureModeReadForbidden = true }.LegacyNeutralGuard);
    }
}
