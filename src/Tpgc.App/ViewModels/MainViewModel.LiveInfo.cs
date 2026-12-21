using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Core.Patterns;
using Tpgc.Generators.MadTpg;
using Tpgc.Generators.PGenerator;
using Tpgc.Lg.Patterns;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

/// <summary>One line of the Live Information drawer; a row with an empty value is a section heading.</summary>
public sealed record LiveInfoRow(string Key, string Value)
{
    public bool IsHeading => Value.Length == 0;
}

// The Live Information drawer on the right of the main window: what the generator is sending, the
// meter in use and the patch on screen, refreshed every second while the drawer is open.
public partial class MainViewModel
{
    private DispatcherTimer? _liveTimer;

    public ObservableCollection<LiveInfoRow> LiveInfo { get; } = [];

    [ObservableProperty]
    public partial bool LiveInfoOpen { get; set; }

    partial void OnLiveInfoOpenChanged(bool value)
    {
        Settings.LiveInfoOpen = value;
        try { Store.Save(Settings); } catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException) { }
        if (value)
        {
            RefreshLiveInfo();
            _liveTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => RefreshLiveInfo());
            _liveTimer.Start();
        }
        else
        {
            _liveTimer?.Stop();
        }
    }

    [RelayCommand]
    private void ToggleLiveInfo() => LiveInfoOpen = !LiveInfoOpen;

    private void RefreshLiveInfo()
    {
        var rows = BuildLiveInfo();
        if (rows.SequenceEqual(LiveInfo)) return;
        LiveInfo.Clear();
        foreach (var row in rows) LiveInfo.Add(row);
    }

    private List<LiveInfoRow> BuildLiveInfo()
    {
        var rows = new List<LiveInfoRow> { new("Display Output", "") };
        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) rows.Add(new(key, value));
        }
        static string Num(double v, string format) => v.ToString(format, CultureInfo.InvariantCulture);

        switch (Generators.Current)
        {
            case null:
                Add("Generator", "None running");
                break;
            case PGeneratorRemoteGenerator device:
            {
                var info = device.Device;
                var c = device.CurrentConfig;
                Add("Generator", device.Info.DisplayName);
                Add("State", device.IsConnected ? "Connected" : "Not connected");
                Add("Resolution", info?.Resolution);
                if (c is not null)
                {
                    Add("Signal mode", SignalText(c.Signal) + (c.Signal == SignalMode.DolbyVision && c.DolbyVisionTransport.Length > 0 ? $" ({(c.DolbyVisionTransport == "lldv" ? "low latency" : "standard")})" : ""));
                    Add("Bit depth", c.BitDepth > 0 ? $"{c.BitDepth}-bit" : "Not reported");
                    Add("Format", c.ColorFormat switch { PGeneratorColorFormat.YCbCr444 => "YCbCr 4:4:4", PGeneratorColorFormat.YCbCr422 => "YCbCr 4:2:2", _ => "RGB" });
                    Add("Colorimetry", c.AviColorimetry switch { 9 => "BT.2020", 2 => "BT.709", 0 => "Default", var n => $"Code {n}" });
                    Add("Range", c.Range switch { SignalRange.Limited => "Limited (16-235)", SignalRange.Full => "Full (0-255)", _ => "Display default" });
                    if (c.Signal is SignalMode.Hdr10 or SignalMode.Hlg)
                    {
                        rows.Add(new("Metadata", ""));
                        Add("EOTF", c.Signal == SignalMode.Hlg ? "HLG" : "ST.2084 (PQ)");
                        var primaries = c.Raw.TryGetValue("primaries", out var p) ? p : "";
                        Add("Primaries", primaries switch { "1" => "BT.2020 / D65", "2" => "DCI-P3 / D65", "3" => "DCI-P3 / DCI", "0" => "BT.709 / custom", _ => "" });
                        Add("Mastering peak", $"{Num(c.MaxLuminance, "0")} cd/m²");
                        Add("Mastering min", $"{Num(c.MinLuminance, "0.####")} cd/m²");
                        Add("MaxCLL", $"{c.MaxCll} cd/m²");
                        Add("MaxFALL", $"{c.MaxFall} cd/m²");
                    }
                }
                Add("Software", info is { Version.Length: > 0 } ? $"PGenerator {info.Version}" : null);
                break;
            }
            case BuiltInPatchGenerator builtIn:
            {
                var s = builtIn.Status;
                Add("Generator", builtIn.IsRemote
                    ? $"TPGC Companion on {(builtIn.RemoteComputer.Length > 0 ? builtIn.RemoteComputer : builtIn.RemoteAddress)}"
                    : "Built-in");
                Add("Display", s.Display);
                Add("State", DateTimeOffset.UtcNow - s.LastSeen > TimeSpan.FromSeconds(5) ? "Not responding" : "Running");
                Add("Signal mode", s.HdrActive ? (s.Platform is "windows" or "" ? "HDR (Windows HDR on)" : "HDR") : "SDR");
                Add("Bit depth", s.OutputBitsPerColor > 0 ? $"{s.OutputBitsPerColor}-bit" : "Not reported");
                Add("Swap chain", s.SwapchainColorSpace);
                Add("Presentation", s.Presentation);
                if (s.HdrActive && s.OutputMaxLuminance > 0) Add("Display peak", $"{Num(s.OutputMaxLuminance, "0")} cd/m²");
                Add("Renderer", s.Renderer);
                Add("Active profile", s.ActiveProfile);
                Add("Profile handling", builtIn.Correction switch
                {
                    ProfileCorrection.None => "None",
                    ProfileCorrection.Clut => "Active profile cLUT" + (s.TransformReady ? "" : " (not ready)"),
                    ProfileCorrection.Matrix => "Active profile matrix" + (s.TransformReady ? "" : " (not ready)"),
                    _ => "System",
                });
                break;
            }
            case MadTpgGenerator mad:
                Add("Generator", mad.Info.DisplayName);
                Add("State", mad.IsConnected ? "Connected" : "Not connected");
                Add("madVR", mad.MadVrVersion);
                if (mad.BlackLevel is { } black && mad.WhiteLevel is { } white) Add("Output levels", $"{black} to {white}");
                break;
            case LgTvPatternGenerator tv:
                Add("Generator", tv.Info.DisplayName);
                Add("State", tv.IsConnected ? "Connected" : "Not connected");
                Add("Signal mode", "Whatever the TV is playing");
                break;
            case var other:
                Add("Generator", other.Info.DisplayName);
                break;
        }
        Add("Correction LUT", Generators.CorrectionLut is not null && Generators.CorrectionLutName.Length > 0 ? Generators.CorrectionLutName : null);

        if (Generators.LastPatch is { } patch)
        {
            rows.Add(new("Patch on screen", ""));
            Add("Code values", $"{Num(patch.R, "0.##")}, {Num(patch.G, "0.##")}, {Num(patch.B, "0.##")} of {patch.InputMax}");
            Add("Size", patch.AplPercent is { } apl ? $"10% window, {apl}% APL" : patch.WindowPercent >= 100 ? "Full field" : $"{patch.WindowPercent}% window");
            Add("Signal", SignalText(patch.Signal) + (patch.Range == SignalRange.Limited ? ", limited codes" : ""));
            Add("Name", patch.Name);
        }

        rows.Add(new("Meter", ""));
        Add("Instrument", Meters.CurrentChoice?.Label ?? "Not connected");
        if (Meters.Current is not null)
        {
            Add("Display type", Calibration.SelectedDisplayType?.ToString());
            Add("Profile", Calibration.SelectedCorrection?.ToString());
        }
        var drops = Meters.Link.RecentDrops(DateTimeOffset.Now);
        if (drops > 0) Add("Link drops (10 min)", drops.ToString(CultureInfo.InvariantCulture));

        rows.Add(new("Display control", ""));
        Add("TV", DisplayStatus);
        return rows;
    }

    private static string SignalText(SignalMode signal) => signal switch
    {
        SignalMode.Hdr10 => "HDR10",
        SignalMode.Hlg => "HLG",
        SignalMode.DolbyVision => "Dolby Vision",
        _ => "SDR",
    };
}
