# TPGC plan

TPGC (Test Pattern Generator and Calibrator) is a new desktop application for Windows and macOS that does what PGenerator+ does on a Raspberry Pi, with no Pi. It is written from the ground up. One installer carries the application, the patch generator (ICC Tools) and the custom ArgyllCMS build. With an LG TV's internal pattern generator selected, the only hardware the user needs is a colorimeter.

PGenerator+ is the specification: every calculation, protocol and workflow in TPGC is checked against it. None of its code runs inside TPGC.

## 1. Technology

| Part | Choice | Why |
| --- | --- | --- |
| Language and runtime | C# on .NET 10 (LTS) | One codebase for Windows and macOS, self-contained packages, strong networking and process control |
| Interface | Avalonia 12, MVVM | Native (not web) interface that runs on Windows and macOS from the same code |
| Patch generator | ICC Tools patch generator, packaged as a separate program | Already builds for Windows and macOS, already has the HDR10 output path, display picker and profile handling |
| Meter access | Custom ArgyllCMS fork, packaged command-line tools | The fork carries the changes the Pi relies on; it builds for both systems |
| Tests | xUnit, with fake devices for every external thing | Meters, TVs and generators are not available on a build machine |

Sources live on a network share, so build output is redirected to a local folder (`Directory.Build.props`, `TPGC_BUILD_ROOT`).

## 2. Solution layout

| Project | Contents |
| --- | --- |
| `Tpgc.Core` | Contracts (`IPatternGenerator`, `IMeter`), colour science, patch sets, sessions, settings. No platform code. |
| `Tpgc.PatchGenerator` | Runs the packaged patch generator and feeds it patches over a private loopback connection. |
| `Tpgc.Generators` | Network generators: PGenerator (HTTP), madTPG. |
| `Tpgc.Meters` | ArgyllCMS `spotread` driver, instrument detection, correction (CCSS/CCMX) library, simulated meter. |
| `Tpgc.Lg` | LG webOS client: connection, pairing, picture settings, calibration uploads, discovery, capability database, internal pattern generator. |
| `Tpgc.Calibration` | Measurement series runner, Auto Cal (greyscale, 3D LUT, tone map, DV profile), LUT solver, reports. |
| `Tpgc.Server` | Optional network pattern-target mode, so Calman, HCFR, DisplayCAL, LightSpace and Resolve can drive TPGC as they drive a Pi. |
| `Tpgc.App` | The Avalonia application. |
| `tools/Tpgc.DevCli` | Developer command line for exercising parts without the interface. |
| `tests/*` | One test project per library. |
| `native/` | Build scripts for the patch generator and ArgyllCMS on each platform. |
| `installer/` | Windows installer and macOS bundle. |

## 3. Pattern generators

Everything that needs a patch on screen calls `IPatternGenerator.ShowPatchAsync` and continues only when the generator has confirmed the patch is displayed. The user picks the generator on the Pattern Generator page; each generator declares what it can do and the interface hides what it cannot.

| Generator | How it works | Signal control | State |
| --- | --- | --- | --- |
| **Built-in** | TPGC starts the ICC Tools patch generator on a chosen display and serves it patches in the protocol it already speaks, so the released binary is used unchanged | SDR and HDR10 as the operating system is set; HDR metadata | Working (2026-12-04) |
| **PGenerator** | HTTP API of a PGenerator+ on the network, found by broadcast | Full: SDR, HDR10, HLG, Dolby Vision, bit depth, format | Working |
| **madTPG** | madVR network protocol | madVR | Written, not yet tried against madVR |
| **LG internal** | Calibration command to the TV over the webOS connection | None: the TV must already be in SDR, HDR10 or DV | Protocol to be confirmed on a TV |

Later work on the built-in generator, done in the ICC Tools source so the Pi product gains it too: several shapes per frame, images, frame sequences, video, text, 10-bit SDR with dithering, cursor hiding, switching the operating system's HDR mode, and a neutral window title for TPGC.

Limits set by the operating systems: an application cannot choose the HDMI pixel format, link bit depth, range or infoframes, and has no way to output Dolby Vision. On the built-in generator those settings are shown read-only with a note on where the graphics driver sets them. Dolby Vision work uses the LG internal generator or a PGenerator.

## 4. Meters

- `spotread` runs as a long-lived child process; readings are requested and parsed over its standard input and output. The custom ArgyllCMS build must read keys from standard input when it is not attached to a console (a small change in the fork) and flush its output.
- The Windows and macOS builds come from `BigShoots/ArgyllCMS_ICC4.4` (branch `feature/icc44-cicp`), extended from the three tools built today (`targen`, `colprof`, `profcheck`) to `spotread`, `ccxxmake`, `chartread`, `applycal`, `oeminst` and `dispcal`. The headless changes in `ArgyllCMS_ARM` are compared and carried over.
- Drivers: HID colorimeters (i1Display Pro and Plus, ColorMunki Display, SpyderX, Spyder 5) need none. Instruments that use libusb need the ArgyllCMS driver on Windows; the installer offers it and the Meter page says so when one is found without it. macOS needs none.
- The 214 bundled spectral corrections ship with TPGC; the display-type and correction rules match the Pi's.
- A simulated meter backs demo mode and the automated tests.

## 5. LG TVs with no Pi

- The webOS client is rewritten in C#: secure websocket, prompt and PIN pairing, key store, picture settings with readback, calibration mode, 1D and 3D LUT upload, colour matrices, tone map, Dolby Vision configuration, discovery and the model capability database.
- **Patterns from the TV.** The internal pattern generator is driven through the same connection. Its command format and the models that have it must be confirmed on a real TV before the LG generator is offered.
- **Putting the TV in the right mode.** With no video signal from TPGC, the TV's mode comes from what it is playing. The wizard asks the user to plug in a USB stick and play the matching sample clip on repeat (SDR, HDR10 or Dolby Vision). TPGC ships the clips, saves them to a USB drive on request, reads the TV's picture mode, and refuses to start until the mode matches the calibration being run.
- **Input scope.** Picture settings are stored per input. On USB playback the scope is the TV's media player, read from the TV. "Apply to All Inputs" is suggested at the end so HDMI inputs use the result.
- With the built-in generator and an HDMI cable from the computer to the TV, Auto Cal works as on the Pi for SDR and HDR10.

## 6. Functions carried over from PGenerator+

| PGenerator+ | TPGC |
| --- | --- |
| Output settings (resolution, signal mode, bit depth, format, HDR metadata) | Pattern Generator page; controls depend on the generator |
| Patterns, diagnostic plates, uploaded images and video | Patterns page (built-in and PGenerator) |
| Meter reads, series, charts, Chart Focus | Calibration page |
| Sessions with history, HCFR import and export | Session page; stored in the user's data folder |
| Before and after reports | Calibration page |
| 3D LUT import, solve, export | 3D LUT page |
| ICC display profiling | Display Profiler page; the patch generator is local, so there is no pairing step |
| CCSS and CCMX creation, OEM correction import | Meter Profiler page |
| LG connect, picture settings, LUT upload, history | LG Display page |
| Full Auto Cal, Shadow Fix, DV profile, automation queues | Calibration and LG pages |
| Network generator for Calman, HCFR, DisplayCAL, LightSpace, Resolve | Optional mode, off by default (firewall prompt) |
| madTPG client | madTPG generator |
| Backup and restore of settings | Settings page (zip of the data folder) |
| Submit logs, diagnostic report | Settings page |
| Software update | Check GitHub releases, download and run the installer |
| Wi-Fi, Bluetooth, fan, GPU memory, boot settings, serial console | Not applicable on a computer; dropped |

## 7. Packaging

- **Windows.** Per-user installer, no administrator rights: the application (self-contained .NET), `patchgen\` (patch generator, Profile Loader, SDL3), `argyll\` (tools and corrections), sample clips. Start Menu entry and uninstaller.
- **macOS.** Signed and notarised `.app` bundle in a disk image, with the same tools inside the bundle. Universal or Apple silicon first.
- **Data.** Settings, sessions, LUTs, pairing keys and history live in the per-user data folder, untouched by updates.
- **Licences.** GPLv3 application; ArgyllCMS (AGPLv3) and SDL3 (zlib) ship with their licence texts and a source offer.

## 8. Testing

- Colour maths: results compared with the PGenerator+ Perl and JavaScript run on the same inputs, plus published reference values.
- Protocols: fake PGenerator, madTPG, webOS TV and patch generator programs inside the test suite.
- Meter driver: recorded `spotread` transcripts.
- End to end without hardware: simulated meter plus a simulated display model, running a full series and a full Auto Cal.
- Needs the user's hardware: real meter reads, HDR accuracy of the built-in generator against a Pi, the LG internal generator, sample-clip mode detection.

## 9. Milestones

| # | Milestone | State |
| --- | --- | --- |
| 1 | Solution, contracts, application window with navigation | Done |
| 2 | Built-in generator running the packaged patch generator, test patches from the interface | Done |
| 3 | Colour science library checked against PGenerator+ | Done |
| 4 | PGenerator and madTPG generators | Done (PGenerator read-only checked on a device; madTPG against a fake only) |
| 5 | Meter driver, detection, corrections, simulated meter | Done (no real meter read yet) |
| 6 | LG webOS client | Done against a fake TV; search checked on a real TV, connection not yet |
| 7 | ArgyllCMS fork built for Windows with all tools; real meter read | Tools built; real read waits for a meter |
| 8 | Calibration page: single read, series, greyscale and gamut charts, sessions | In progress (read, series picker, greyscale charts, saved sessions; gamut chart to do) |
| 9 | LG Display page and Auto Cal on the built-in generator | In progress (connect and status page; Auto Cal to do) |
| 10 | LG internal generator, sample clips, mode check: Auto Cal with only a colorimeter | In progress (generator written, not yet tried on a TV) |
| 11 | 3D LUT, Display Profiler, Meter Profiler pages | |
| 12 | Patterns page; patch generator gains shapes, images, video | |
| 13 | Network pattern-target mode | |
| 14 | Windows installer, updater | |
| 15 | macOS build, bundle, signing | |

## 10. Risks and open questions

- **LG internal generator**: command format and model coverage are unverified.
- **Calibrating on USB playback versus HDMI**: the TV may treat media-player video differently; the first result must be verified on HDMI.
- **HDR accuracy through the operating system**: the compositor and driver sit between the patch generator and the wire; it has to be measured against a Pi.
- **Size of the rewrite**: the calibration workers are about 45,000 lines of Perl. They are ported stage by stage, each checked against the Pi's results on recorded data.
- **macOS**: built and tested only once a Mac is available; no Mac-specific code is written blind beyond what .NET and Avalonia abstract.

## 11. Reference branch

`reference/posix-runtime` holds an earlier experiment that ran the unmodified PGenerator+ daemon on Windows through a POSIX runtime. It is not part of the product. It is kept because it gives a running copy of the original on this PC to compare results against.
