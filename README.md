<p align="center">
  <img src="img/tpgc_logo_dark.png" alt="TPGC: Test Pattern Generator and Calibration" width="640">
</p>

TPGC (Test Pattern Generator and Calibration) is a desktop app for measuring, profiling, and calibrating displays. It can show test patterns on a display connected to your computer, on another computer running TPGC Companion (you type its address into TPGC), or send them through PGenerator+, madTPG, or a compatible LG TV's internal pattern generator.

## What you can do

- Measure greyscale and colour patches, compare the readings with your targets, and save a session or export a report.
- Build and export 3D LUTs or create ICC display profiles.
- Make a CCSS correction with a spectrophotometer or a CCMX correction for a specific colorimeter. You can also import existing corrections.
- Connect to a compatible LG TV for picture controls and Automatic Calibration.

## Getting started

On Windows, the installer includes the built-in pattern generator, the ICC Profile Loader, and ArgyllCMS. Leave the Argyll USB driver option checked if your meter needs that driver, as the EFI ES-2000 does.

In TPGC, open **Devices > Pattern Generator** to choose where the patches appear. In **Calibration**, select and connect your meter, choose the signal and targets, then read a patch or run a series. You can try the interface with the simulated meter.

## Build from source

Install the .NET 10 SDK, then run these commands from the repository root.

```sh
dotnet build TPGC.sln
```

Physical meter support needs the ArgyllCMS tools. The built-in Windows generator and ICC Profile Loader are separate native executables. See the [native Windows build script](native/patchgen/build-windows.sh) and the [Windows installer build script](installer/build-windows.ps1) for their inputs. The [project plan](docs/PLAN.md) describes the architecture and planned work.

The app is free to use. If it helps with your calibration work, you can [buy me a coffee](https://buymeacoffee.com/bigshoots).
