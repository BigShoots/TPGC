using System;
using Tpgc.Calibration.Analysis;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;
using Xunit;

namespace Tpgc.Calibration.Tests.Analysis;

public class MeasuredSignalTests
{
    private static readonly RgbColorSpace Space = RgbColorSpace.Bt709;

    [Fact]
    public void A_grey_on_a_gamma_curve_comes_back_as_its_own_code()
    {
        double Curve(double s) => 100 * Math.Pow(s, 2.4);
        var signal = 128 / 255.0;
        var nits = Curve(signal);
        var measured = Space.ToXyz(new LinearRgb(nits, nits, nits));
        var patch = new PatchRequest { R = 128, G = 128, B = 128 };
        var codes = MeasuredSignal.Codes(measured, Space, SignalMode.Sdr, Curve, 100, 0, patch)!.Value;
        Assert.Equal((128, 128, 128), codes);
    }

    [Fact]
    public void A_red_patch_on_target_reads_its_codes_in_limited_10_bit()
    {
        double Curve(double s) => 100 * Math.Pow(s, 2.2);
        var nits = Curve(0.75);
        var measured = Space.ToXyz(new LinearRgb(nits, 0, 0));
        var patch = new PatchRequest { R = 64 + 0.75 * 876, G = 64, B = 64, InputMax = 1023, Range = SignalRange.Limited };
        var codes = MeasuredSignal.Codes(measured, Space, SignalMode.Sdr, Curve, 100, 0, patch)!.Value;
        Assert.Equal(((int)Math.Round(patch.R), 64, 64), codes);
    }

    [Fact]
    public void Pq_channels_use_the_pq_encoding()
    {
        var measured = Space.ToXyz(new LinearRgb(100, 100, 100));
        var patch = new PatchRequest { R = 0, G = 0, B = 0, InputMax = 1023, Range = SignalRange.Full };
        var codes = MeasuredSignal.Codes(measured, Space, SignalMode.Hdr10, _ => 0, 1000, 0, patch)!.Value;
        var expected = (int)Math.Round(TransferFunctions.PqEncode(100) * 1023);
        Assert.Equal(expected, codes.R);
        Assert.Equal(expected, codes.B);
    }

    [Fact]
    public void No_codes_without_light() =>
        Assert.Null(MeasuredSignal.Codes(new CieXyz(0, 0, 0), Space, SignalMode.Sdr, s => s, 100, 0, new PatchRequest { R = 0, G = 0, B = 0 }));
}
