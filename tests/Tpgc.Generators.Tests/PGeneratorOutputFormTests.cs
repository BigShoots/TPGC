using System.Text.Json;
using Tpgc.Generators.PGenerator;
using Xunit;

namespace Tpgc.Generators.Tests;

public sealed class PGeneratorOutputFormTests
{
    private static readonly PGeneratorCapabilities Tv = new()
    {
        Known = true, DeepColor30 = true, DeepColor36 = true, DeepColorYcbcr444 = true, MaxTmdsMhz = 600,
        Ycbcr444 = true, Ycbcr422 = true, Hdr10 = true, Hlg = true, DolbyVision = true,
        DvDisplay = new PGeneratorDvDisplay(813, 0.000784, "standard + low latency", true, true),
    };

    private static IReadOnlyDictionary<string, string> Wire(PGeneratorOutputForm form) =>
        form.ToChange().ToWireValues().ToDictionary(p => p.Key, p => p.Value);

    [Theory]
    [InlineData("0", 0)]
    [InlineData("9", 9)]
    [InlineData(null, 9)]
    public void Standard_dv_avi_preference_is_independent_of_the_container_and_lldv(string? stored, int avi)
    {
        var raw = new Dictionary<string,string> { ["is_std_dovi"] = "1", ["colorimetry"] = "9", ["dv_transport"] = "standard" };
        if (stored != null) raw["dv_std_colorimetry"] = stored;
        var form = PGeneratorOutputForm.FromConfig(PGeneratorConfig.FromRaw(raw));
        form.ChangeSignal("dv", Tv);
        Assert.Equal(avi, form.AviColorimetry);
        Assert.Equal("9", Wire(form)["colorimetry"]);
        Assert.Equal(stored, Wire(form).GetValueOrDefault("dv_std_colorimetry"));
        form.DvTransport = "lldv";
        Assert.Equal(9, form.AviColorimetry);
        form.DvTransport = "standard";
        Assert.Equal(avi, form.AviColorimetry);
        var edited = form.Clone();
        edited.StandardDvColorimetry = avi == 9 ? 0 : 9;
        Assert.False(form.SameAs(edited));
    }

    [Fact]
    public void Hdr10_switch_sets_pq_bt2020_p3_and_10_bit()
    {
        var form = new PGeneratorOutputForm();
        form.ChangeSignal("hdr10", Tv);
        Assert.Equal((2, 9, 2, 10), (form.Eotf, form.Colorimetry, form.Primaries, form.BitDepth));
        var wire = Wire(form);
        Assert.Equal("1", wire["is_hdr"]);
        Assert.Equal("0", wire["dv_status"]);
        Assert.Equal("2", wire["eotf"]);
        Assert.Equal("0.005", wire["min_luma"]);
    }

    [Fact]
    public void Sdr_apply_sends_bt709_and_keeps_hdr_values()
    {
        var form = new PGeneratorOutputForm { MaxLuma = 800 };
        form.ChangeSignal("sdr", Tv);
        var wire = Wire(form);
        Assert.Equal("1", wire["is_sdr"]);
        Assert.Equal("0", wire["eotf"]);
        Assert.Equal("0", wire["primaries"]);
        Assert.Equal("800", wire["max_luma"]);
    }

    [Fact]
    public void Dolby_vision_takes_the_display_peak_and_black_when_luma_is_factory()
    {
        var form = new PGeneratorOutputForm { BitDepth = 10 };
        Assert.True(form.ChangeSignal("dv", Tv));
        Assert.Equal(813, form.MaxLuma);
        Assert.Equal(0.0008, form.MinLuma, 6);
        Assert.Equal([8], form.OfferedBitDepths(Tv, 594000));
        form.BitDepth = 10; // stale preference from an earlier release
        var wire = Wire(form);
        Assert.Equal("1", wire["is_std_dovi"]);
        Assert.Equal("0", wire["color_format"]);
        Assert.Equal("8", wire["max_bpc"]);
        Assert.Equal("2", wire["rgb_quant_range"]);
        Assert.Equal("4", wire["dv_metadata"]);
    }

    [Fact]
    public void Dolby_vision_keeps_luma_set_on_purpose()
    {
        var form = new PGeneratorOutputForm { MaxLuma = 4000 };
        Assert.False(form.ChangeSignal("dv", Tv));
        Assert.Equal(4000, form.MaxLuma);
        Assert.Contains(form.DvWarnings(Tv.DvDisplay!), w => w.StartsWith("Max Luma"));
    }

    [Fact]
    public void Low_latency_transport_is_ycbcr422_12_bit_limited()
    {
        var form = new PGeneratorOutputForm { DvTransport = "lldv", DvMapMode = 1 };
        form.ChangeSignal("dv", Tv);
        var wire = Wire(form);
        Assert.Equal(("2", "12", "1", "1", "3"), (wire["color_format"], wire["max_bpc"], wire["rgb_quant_range"], wire["is_ll_dovi"], wire["dv_metadata"]));
        Assert.Equal([12], form.OfferedBitDepths(Tv, 594000));
    }

    [Fact]
    public void A_remembered_profile_is_restored_after_the_signal_defaults()
    {
        var form = new PGeneratorOutputForm();
        form.ChangeSignal("hdr10", Tv);
        form.ApplyProfile([12, 1, 1, 9], Tv, 148500);
        Assert.Equal((12, 1, 1, 9), (form.BitDepth, form.ColorFormat, form.Range, form.Colorimetry));
        Assert.Equal([12, 1, 1, 9], form.Profile());
        Assert.True(PGeneratorOutputForm.RemembersProfile("hlg"));
        Assert.False(PGeneratorOutputForm.RemembersProfile("dv"));
    }

    [Fact]
    public void A_profile_the_link_cannot_carry_keeps_the_signal_defaults()
    {
        var form = new PGeneratorOutputForm();
        form.ChangeSignal("hdr10", Tv);
        var before = (form.BitDepth, form.ColorFormat);
        // 12-bit RGB does not fit a 594 MHz 4K60 link; 4:2:2 is 10-bit only.
        form.ApplyProfile([12, 0, 2, 2], Tv, 594000);
        Assert.Equal(before, (form.BitDepth, form.ColorFormat));
        Assert.Equal((2, 2), (form.Range, form.Colorimetry));
        form.ApplyProfile([8, 2, 7, 5], Tv, 594000);
        Assert.Equal(before, (form.BitDepth, form.ColorFormat));
        Assert.Equal((2, 2), (form.Range, form.Colorimetry));
    }

    [Fact]
    public void Formats_follow_link_bandwidth_and_422_is_10_bit_only()
    {
        // 4K60 at 594 MHz on a 600 MHz link: only 8-bit RGB/4:4:4, 10-bit 4:2:2.
        Assert.Equal([0, 1], PGeneratorOutputForm.ValidFormats(Tv, 594000, 8));
        Assert.Equal([2], PGeneratorOutputForm.ValidFormats(Tv, 594000, 10));
        Assert.Empty(PGeneratorOutputForm.ValidFormats(Tv, 594000, 12));
        Assert.Equal([8, 10], PGeneratorOutputForm.ValidBitDepths(Tv, 594000));
        Assert.Equal([0, 1], PGeneratorOutputForm.ValidFormats(Tv, 148500, 12));
    }

    [Fact]
    public void Normalise_moves_to_a_carried_encoding_and_limited_range_for_ycbcr()
    {
        var form = new PGeneratorOutputForm { BitDepth = 10, ColorFormat = 0, Range = 2 };
        form.Normalise(Tv, 594000);
        Assert.Equal((10, 2, 1), (form.BitDepth, form.ColorFormat, form.Range));
    }

    [Fact]
    public void Unknown_display_offers_everything_but_dolby_vision()
    {
        Assert.Equal(["sdr", "hdr10", "hlg"], PGeneratorOutputForm.AllowedSignals(PGeneratorCapabilities.Unknown));
        Assert.Equal(["sdr", "hdr10", "hlg", "dv"], PGeneratorOutputForm.AllowedSignals(Tv));
    }

    [Fact]
    public void Out_of_range_fields_are_reported()
    {
        var form = new PGeneratorOutputForm { MaxLuma = 20000, MaxFall = -1 };
        Assert.Equal(2, form.Problems().Count);
    }

    [Fact]
    public void Capabilities_are_read_from_the_reply()
    {
        using var doc = JsonDocument.Parse("{\"dc_30bit\":true,\"max_tmds\":600,\"has_dv\":true,\"has_hdr_st2084\":true,\"dv_vsvdb\":{\"low_latency\":1,\"standard\":0,\"max_nits\":813,\"min_nits\":0.0008,\"interface\":\"low latency\"},\"edid_parsed\":true}");
        var caps = PGeneratorCapabilities.FromJson(doc.RootElement);
        Assert.True(caps.Known);
        Assert.Equal(600, caps.MaxTmdsMhz);
        Assert.NotNull(caps.DvDisplay);
        Assert.True(caps.DvDisplay!.LowLatency);
        Assert.False(caps.DvDisplay.Standard);
    }

    [Fact]
    public async Task Apply_round_trips_through_the_device()
    {
        await using var fake = new FakePGenerator();
        await using var generator = new PGeneratorRemoteGenerator(new PGeneratorRemoteOptions { Host = "127.0.0.1", Port = fake.Port });
        await generator.ConnectAsync();
        var caps = await generator.GetCapabilitiesAsync();
        Assert.True(caps.DolbyVision);
        var form = PGeneratorOutputForm.FromConfig(await generator.GetConfigAsync());
        form.ChangeSignal("hdr10", caps);
        form.MaxCll = 750;
        var after = PGeneratorOutputForm.FromConfig(await generator.SetConfigAsync(form.ToChange()));
        Assert.Equal("hdr10", after.Signal);
        Assert.Equal(750, after.MaxCll);
        Assert.Equal(2, after.Primaries);
    }

    [Theory]
    [InlineData(60.0, "", "1920x1080 @ 60 Hz")]
    [InlineData(59.94, "phsync, pvsync", "1920x1080 @ 59.94 Hz (pvsync)")]
    [InlineData(60.0, "phsync, nvsync", "1920x1080 @ 60 Hz (nvsync)")]
    [InlineData(23.976, "nvsync", "1920x1080 @ 23.976 Hz (nvsync)")]
    [InlineData(60.0, "interlace", "1920x1080 @ 60 Hz")]
    public void Mode_labels_carry_the_vsync_polarity(double hz, string flags, string expected) =>
        Assert.Equal(expected, PGeneratorOutputForm.ModeLabel(new PGeneratorDisplayMode(3, "1920x1080", hz, 148500, flags)));

    [Theory]
    [InlineData(8, "Limited (16-235)", "Full (0-255)")]
    [InlineData(10, "Limited (64-940)", "Full (0-1023)")]
    [InlineData(12, "Limited (256-3760)", "Full (0-4095)")]
    public void Range_labels_follow_the_bit_depth(int bits, string limited, string full)
    {
        Assert.Equal(limited, PGeneratorOutputForm.RangeLabel(1, bits, ycbcr: false));
        Assert.Equal(full, PGeneratorOutputForm.RangeLabel(2, bits, ycbcr: false));
        Assert.Equal("Default (Limited)", PGeneratorOutputForm.RangeLabel(0, bits, ycbcr: true));
        Assert.Equal("Default", PGeneratorOutputForm.RangeLabel(0, bits, ycbcr: false));
    }

    [Fact]
    public void Dv_modes_use_the_edid_limit_or_600_mhz_when_the_edid_is_unreadable()
    {
        Assert.Equal(600_000, PGeneratorOutputForm.DvModeClockLimitKhz(PGeneratorCapabilities.Unknown));
        Assert.Equal(340_000, PGeneratorOutputForm.DvModeClockLimitKhz(Tv with { MaxTmdsMhz = 340 }));
        Assert.Equal(600_000, PGeneratorOutputForm.DvModeClockLimitKhz(Tv));
    }
}
