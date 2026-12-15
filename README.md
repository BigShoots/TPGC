<p align="center">
  <img src="img/tpgc_logo_dark.png" alt="TPGC: Test Pattern Generator and Calibration" width="520">
</p>

<p align="center">
  A free desktop app for measuring, profiling and calibrating displays.
</p>

<p align="center">
  <a href="https://github.com/BigShoots/TPGC/releases/latest">Download</a> ·
  <a href="https://github.com/BigShoots/TPGC/wiki">Documentation</a> ·
  <a href="https://github.com/BigShoots/TPGC/issues">Report a problem</a>
</p>

---

TPGC (Test Pattern Generator and Calibration) shows test patterns, reads them with a USB meter and compares the readings with your targets. It can put the patterns on a display connected to your computer, on another computer running TPGC Companion, or send them through PGenerator+, madTPG or a compatible LG TV's internal pattern generator.

<p align="center">
  <img src="img/calibration.png" alt="Greyscale measurements on the Calibration tab" width="860">
</p>

## What it does

- **Measurements** of greyscale, ColorChecker and saturation series in SDR, HDR10, HLG and Dolby Vision, with live ΔE, gamma and CIE charts, saved sessions and reports.
- **Pattern generators:** a built-in generator for a display on this computer, TPGC Companion for a display on another computer, [PGenerator+](https://github.com/BigShoots/PGenerator-Plus), madVR's madTPG, and the internal generator of LG TVs.
- **Automatic calibration of LG TVs** in SDR, HDR10 and Dolby Vision: greyscale, 3D LUT and tone mapping, written straight to the TV.
- **3D LUTs** built from your measurements, for export or for loading into madVR.
- **ICC display profiles**, installed and applied by the included ICC Profile Loader.
- **Meter corrections:** create a CCSS with a spectrophotometer or a CCMX for a specific colorimeter, or import existing corrections.

## Get started

1. Download `TPGC-X.Y.Z-Setup-x64.exe` from the [latest release](https://github.com/BigShoots/TPGC/releases/latest) and run it. The installer includes the pattern generator, the ICC Profile Loader and ArgyllCMS. Leave the Argyll USB driver option ticked if your meter needs that driver, as the EFI ES-2000 does.
2. Start **TPGC** and open **Devices > Pattern Generator...** to choose where the patches appear.
3. On the **Calibration** tab, select and connect your meter, choose the signal and targets, then read a patch or run a series.

You can try the interface without a meter by choosing the simulated one. The [Installation](https://github.com/BigShoots/TPGC/wiki/Installation) and [Workflows](https://github.com/BigShoots/TPGC/wiki/Workflows) pages have the details.

## Documentation

Everything is in the [wiki](https://github.com/BigShoots/TPGC/wiki).

| | |
| --- | --- |
| **Using it** | [Workflows](https://github.com/BigShoots/TPGC/wiki/Workflows) · [Interface tour](https://github.com/BigShoots/TPGC/wiki/Interface-Tour) · [Pattern generators](https://github.com/BigShoots/TPGC/wiki/Pattern-Generators) · [Output signal](https://github.com/BigShoots/TPGC/wiki/Output-Signal) · [Diagnostic patterns](https://github.com/BigShoots/TPGC/wiki/Diagnostic-Patterns) |
| **Measuring** | [Measuring with a meter](https://github.com/BigShoots/TPGC/wiki/Measuring-with-a-Meter) · [Calibrating colour](https://github.com/BigShoots/TPGC/wiki/Calibrating-Colour) · [Calibration settings](https://github.com/BigShoots/TPGC/wiki/Calibration-Settings) · [Meter profiles](https://github.com/BigShoots/TPGC/wiki/Meter-Profiles) · [Sessions and reports](https://github.com/BigShoots/TPGC/wiki/Sessions-and-Reports) |
| **LG TVs** | [LG TV control](https://github.com/BigShoots/TPGC/wiki/LG-TV-Control) · [LG Auto Cal](https://github.com/BigShoots/TPGC/wiki/LG-Auto-Cal) · [Picture mode clips](https://github.com/BigShoots/TPGC/wiki/Picture-Mode-Clips) |
| **Profiles and LUTs** | [3D LUT](https://github.com/BigShoots/TPGC/wiki/3D-LUT) · [Display profiling](https://github.com/BigShoots/TPGC/wiki/Display-Profiling) · [Companion and ICC Profile Loader](https://github.com/BigShoots/TPGC/wiki/Companion-and-ICC-Profile-Loader) · [madVR and madTPG](https://github.com/BigShoots/TPGC/wiki/madVR-and-madTPG) |
| **Maintenance** | [Installation](https://github.com/BigShoots/TPGC/wiki/Installation) · [Preferences and updates](https://github.com/BigShoots/TPGC/wiki/Preferences-and-Updates) · [Troubleshooting](https://github.com/BigShoots/TPGC/wiki/Troubleshooting) |
| **Technical** | [Building from source](https://github.com/BigShoots/TPGC/wiki/Building-from-Source) |

## Requirements

- 64-bit (x64) Windows. A macOS build for Apple Silicon is published separately as a test build.
- For measuring and calibrating: a USB colorimeter or spectrophotometer that ArgyllCMS supports
- For LG Auto Cal: a compatible LG TV on the same network as the computer

## Build from source

Install the .NET 10 SDK, then run this from the repository root:

```sh
dotnet build TPGC.sln
```

[Building from source](https://github.com/BigShoots/TPGC/wiki/Building-from-Source) covers the native Windows generator, the ICC Profile Loader and the installer.

## Credits and licence

Measurements use [ArgyllCMS](https://www.argyllcms.com/). TPGC is an independent project and is not affiliated with the makers of any calibration software or display.

Released under the [GNU General Public License v3.0](LICENSE).

If you would like to support development: [Buy Me a Coffee](https://buymeacoffee.com/bigshoots).
