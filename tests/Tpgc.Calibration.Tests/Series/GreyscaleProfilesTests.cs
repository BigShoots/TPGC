using System;
using System.Linq;
using Tpgc.Calibration.Series;
using Xunit;

namespace Tpgc.Calibration.Tests.Series;

public class GreyscaleProfilesTests
{
    private static readonly double[] Slots11 = [0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100];

    [Fact]
    public void Empty_profile_sends_each_slot_as_is()
    {
        var profiles = new GreyscaleProfiles();
        var entries = profiles.Entries("sdr|fmt:0|bpc:8|range:2", 11, Slots11);
        Assert.Equal(Slots11, entries.Select(e => e.Stimulus));
        Assert.False(profiles.IsEnabled("sdr|fmt:0|bpc:8|range:2"));
    }

    [Fact]
    public void Save_turns_the_profile_on_and_round_trips()
    {
        var profiles = new GreyscaleProfiles();
        var values = Slots11.Select(s => s == 10 ? 9.5 : s).ToArray();
        profiles.Save("sdr|fmt:0|bpc:8|range:2", 11, Slots11, values);

        var again = GreyscaleProfiles.Parse(profiles.ToJson());
        Assert.True(again.IsEnabled("sdr|fmt:0|bpc:8|range:2"));
        Assert.Equal(9.5, again.Entries("sdr|fmt:0|bpc:8|range:2", 11, Slots11)[1].Stimulus);
        Assert.Contains("pgenerator-greyscale-profile-v2", profiles.ToJson());
    }

    [Fact]
    public void Save_refuses_values_that_go_down()
    {
        var profiles = new GreyscaleProfiles();
        var values = Slots11.ToArray();
        values[3] = 15;
        Assert.Throws<ArgumentException>(() => profiles.Save("k", 11, Slots11, values));
    }

    [Fact]
    public void Reads_a_pgenerator_file_with_channel_values_and_a_longer_signature()
    {
        const string json = """
        {
          "format": "pgenerator-greyscale-profile-v2",
          "apply_to_all_modes": false,
          "profiles": {
            "sdr|fmt:0|bpc:8|range:2|color:0|prim:0|eotf:0": {
              "enabled": true,
              "steps_11": { "10": { "slot": 10, "stimulus": 11, "r": 12, "g": 11, "b": 10 } }
            }
          }
        }
        """;
        var profiles = GreyscaleProfiles.Parse(json);
        const string key = "sdr|fmt:0|bpc:8|range:2";
        Assert.True(profiles.IsEnabled(key));
        var entry = profiles.Entries(key, 11, Slots11)[1];
        Assert.Equal(11, entry.Stimulus);
        Assert.Equal(12, entry.R);
        Assert.True(entry.HasChannelValues);

        // Editing keeps the per-channel values from the file.
        profiles.Save(key, 11, Slots11, Slots11.Select(s => s == 10 ? 10.5 : s).ToArray());
        var saved = profiles.Entries(key, 11, Slots11)[1];
        Assert.Equal(10.5, saved.Stimulus);
        Assert.Equal(12, saved.R);
    }

    [Fact]
    public void Apply_to_all_modes_uses_the_shared_profile()
    {
        var profiles = new GreyscaleProfiles { ApplyToAllModes = true };
        Assert.Equal(GreyscaleProfiles.AllModes, profiles.ActiveKey("hdr10|fmt:0|bpc:10|range:1"));
    }

    [Fact]
    public void Rejects_files_that_are_not_profiles()
    {
        Assert.Throws<FormatException>(() => GreyscaleProfiles.Parse("not json"));
        Assert.Throws<FormatException>(() => GreyscaleProfiles.Parse("[1,2]"));
        Assert.Throws<FormatException>(() => GreyscaleProfiles.Parse("""{"profiles": 3}"""));
    }

    [Fact]
    public void Slot_keys_print_like_javascript_numbers()
    {
        Assert.Equal("5", GreyscaleProfiles.SlotKey(5));
        Assert.Equal("2.5", GreyscaleProfiles.SlotKey(2.5));
        Assert.Equal("steps_100", GreyscaleProfiles.StepsKey(101));
    }
}
