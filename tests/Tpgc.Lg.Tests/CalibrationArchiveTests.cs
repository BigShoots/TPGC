using System.Text.Json;
using Tpgc.Lg.Calibration;
using Xunit;

namespace Tpgc.Lg.Tests;

public class CalibrationArchiveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tpgc-archive-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static int[] Dpg() => Enumerable.Range(0, 3072).Select(i => (i % 1024) * 32).ToArray();

    [Fact]
    public void Records_round_trip_newest_first_and_group()
    {
        var archive = new LgCalibrationArchive(_dir);
        int changes = 0;
        archive.Changed += () => changes++;
        var t0 = new DateTime(2026, 12, 1, 10, 0, 0);
        archive.Save(new LgCalibrationRecord { Time = t0, PictureMode = "expert1", Signal = "sdr", Kind = "greyscale", Dpg = Dpg() });
        archive.Save(new LgCalibrationRecord { Time = t0.AddMinutes(5), PictureMode = "expert1", Signal = "sdr", Kind = "3d_lut", Lut3d = new ushort[17 * 17 * 17 * 3] });
        var dv = archive.Save(new LgCalibrationRecord
        {
            Time = t0.AddMinutes(9), PictureMode = "dolbyVisionCinema", Signal = "dv", Kind = "dv_config",
            DvConfig = new LgDolbyVisionMeasurements { WhiteLuminance = 750, BlackLuminance = 0.0002, RedX = 0.68 },
        });
        var list = archive.List();
        Assert.Equal(3, list.Count);
        Assert.Equal("dv_config", list[0].Kind);
        Assert.Equal(["dv", "3d", "1d"], list.Select(LgCalibrationArchive.Group));
        Assert.Equal(750, list[0].DvConfig!.WhiteLuminance);
        Assert.Equal(0.68, list[0].DvConfig!.RedX);
        Assert.Equal("greyscale", archive.Latest("EXPERT1", "sdr")!.Kind);
        Assert.Null(archive.Latest("expert1", "sdr", needLut3d: true));
        archive.Delete(dv.Id);
        Assert.Equal(2, archive.List().Count);
        Assert.Equal(4, changes);
    }

    [Fact]
    public void Cube_text_keeps_the_lg_order_and_rejects_odd_sizes()
    {
        int n = 2;
        var payload = new ushort[n * n * n * 3];
        for (int i = 0; i < payload.Length; i++) payload[i] = (ushort)(i * 100);
        var text = LgCalibrationArchive.CubeText(payload, "Full \"x\"")!;
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("TITLE \"Full 'x'\"", lines[0]);
        Assert.Equal("LUT_3D_SIZE 2", lines[1]);
        Assert.Equal("0.000000 0.024420 0.048840", lines[4]);
        Assert.Equal(4 + 8, lines.Length);
        Assert.Null(LgCalibrationArchive.CubeText(new ushort[10], "bad"));
    }

    [Fact]
    public void Dpg_json_carries_the_curve()
    {
        var json = LgCalibrationArchive.DpgJson(new LgCalibrationRecord { Model = "OLED", PictureMode = "expert1", Signal = "hdr10", Kind = "full", Peak = 700, Dpg = Dpg() });
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(3072, doc.RootElement.GetProperty("dpg_data").GetArrayLength());
        Assert.Equal("hdr10", doc.RootElement.GetProperty("signal_mode").GetString());
        Assert.Equal(700, doc.RootElement.GetProperty("peak").GetDouble());
    }
}
