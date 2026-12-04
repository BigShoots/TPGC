# TPGC port plan

TPGC (Test Pattern Generator and Calibrator) is PGenerator+ as an installed Windows application. It is a standalone desktop program: one installer, one Start Menu entry, its own window. The pattern generator and ArgyllCMS are inside the package; nothing else has to be installed and no browser is involved. The PC replaces the Raspberry Pi: it runs the calibration software, reads the meter, talks to the TV, and shows patterns through whichever pattern generator the user selects. With an LG TV's internal pattern generator selected, the only hardware needed is a colorimeter.

## 1. Approach

**Decision: run the existing PGenerator+ application code on a bundled POSIX runtime (MSYS2), with one Windows platform layer, and keep the code shared with the Pi product.**

PGenerator+ is about 156,000 lines: a threaded Perl daemon with a hand-written HTTP server, 260 API routes, 4,600 lines of bash around the meter, 45,000 lines of Perl calibration workers, Python profile builders and a 50,000 line web UI. It leans on fork, FIFOs, PTYs, `/proc`, `flock`, `pkill` and about 900 hard-coded Unix paths. A native rewrite would take many months and would fall behind the Pi version at once, because the Pi version changes every few days.

The MSYS2 runtime provides all of those POSIX pieces on Windows. Its root directory plays the part of the Pi's root file system, so `/usr/share/PGenerator`, `/etc/PGenerator`, `/var/lib/PGenerator` and `/tmp` exist as real folders inside the install and the hard-coded paths work unchanged.

Proven on 2026-12-04: with a 30-line platform file and a pass-through `sudo`, the unmodified daemon starts on Windows, opens ports 80, 85, 2100 and 2101, and serves the complete web UI.

What stays shared and what is new:

| Layer | Source |
| --- | --- |
| Web UI, HTTP API, sessions, charts, reports | Shared, unchanged |
| Meter series, LG Auto Cal, 3D LUT, DV profile workers | Shared; small changes so the pattern source is selectable |
| Network pattern protocols (classic port 85, GCI 2100, Resolve, madTPG, discovery) | Shared, unchanged |
| Pi hardware (DRM/KMS, HDMI signal, CEC, Wi-Fi AP, Bluetooth, fan, OTA) | Replaced or hidden by `platform_windows.pm` |
| Pattern renderer | New: `tpgc-renderer.exe`, built from the ICC Tools patch renderer |
| ArgyllCMS tools | The custom fork, built for Windows |
| Launcher, tray icon, installer, updater | New |

### Repository layout

- `app/` holds the PGenerator+ files, imported by `tools/import_upstream.sh` onto the `upstream` branch and merged into `main`. Re-importing a newer PGenerator+ commit and merging brings its changes across.
- `app/usr/share/PGenerator/platform_windows.pm` redefines the Pi-hardware subs after the shared modules load. The shared modules themselves are edited as little as possible, and every edit is one that could go back into PGenerator+ unchanged.
- `platform/windows/root/` is overlaid on the runtime root (shims such as `sudo`, `ip`, `lsusb`).
- `platform/windows/renderer/`, `launcher/`, `installer/` hold the new native parts.
- `tools/` holds the import, dev-deploy and build scripts; `tests/` holds the Windows test suite.

## 2. Processes on Windows

1. **TPGC.exe (the application).** This is what the user starts. It shows a splash while the engine starts, then the interface in its own window with its own icon and title: no address bar, no tabs, no browser. Closing the window (or Exit in the tray menu) stops the engine, the renderer and any meter process. It restarts the engine if it stops answering (this replaces the Pi's cron watchdog). One instance only.

   The interface inside the window is the existing PGenerator+ interface, drawn by the WebView2 component that ships with Windows 10 and 11, talking to the engine over a loopback port that nothing outside the PC can reach. That is an implementation detail in the way it is for most current desktop programs; to the user it is an installed program. Rewriting the 50,000 lines of interface in a native toolkit would add months and split it from the Pi version for no functional gain.
2. **Daemon (`PGeneratord.pl`).** Unchanged process model: pattern servers, discovery threads, HTTP lanes.
3. **tpgc-renderer.exe.** Started and stopped by the daemon in place of `PGeneratord`.
4. **Workers.** `meter_series.sh`, `meter_session.sh`, the LG workers, `pgen-madtpg.pl`, the automation runner: started by the daemon as on the Pi.

Ports: the web UI binds 127.0.0.1 by default (a setting opens it to the LAN so a tablet can drive it, as with the Pi). The pattern-target ports (85, 2100, 2101, discovery) open only when "Act as a network pattern generator" is on, since they trigger a firewall prompt.

## 3. Pattern generators

Today every caller ends at `POST /api/pattern` or writes `operations.txt` for the Pi renderer, and the meter scripts pick between `local`, `madtpg` and `companion` in `post_patch()`. TPGC makes the generator one setting, `pattern_generator`, honoured by every caller.

| Generator | How it shows a patch | Signal mode control | State |
| --- | --- | --- | --- |
| **Built-in (default)** | `tpgc-renderer.exe` on a chosen Windows display | Windows HDR on/off; HDR10 metadata through DXGI | New |
| **PGenerator (Pi)** | HTTP API of a PGenerator+ on the network | Full, through the Pi's `/api/config` | New client, small |
| **madTPG** | Existing `PGMadTPG.pm` client | madVR | Exists |
| **LG internal (iTPG)** | Calibration command to the TV over the existing websocket | None: the TV must already be in SDR, HDR10 or DV | New |
| Resolve / DisplayCAL, Calman, HCFR, LightSpace as the *driver* | They connect to TPGC as they do to a Pi, and TPGC draws with the built-in renderer | As above | Exists (server side) |

Work items:

- **One choke point.** A `pattern_generator_show()` routine in the daemon behind `/api/pattern`, with a backend per generator. Callers that bypass `post_patch()` today (listed in the survey: the LG workers, `spotread_wrapper.sh`, pattern insertion, the automation runner, `ccss_create_patch.sh`, the idle screen) all already go through `/api/pattern`, so routing inside the daemon covers them without touching each one.
- **Capabilities per generator.** Each backend reports what it can do (window sizes, APL backgrounds, images, video, HDR, DV, bit depth, signal switching). The UI hides or disables what the selected generator cannot do, with the reason shown.
- **Acknowledgement.** Backends return only when the patch is on screen (the renderer's ack, the Pi's reply, the TV's reply), so settle timing starts from the right moment.

### Built-in renderer

`tpgc-renderer.exe` is the ICC Tools patch renderer with its patch source changed from HTTP polling of a Pi to the daemon's own contract: the `operations.txt` pattern file, the `return` trigger file, and the signal keys in `PGenerator.conf`. Pairing, tokens and the server address go away.

What it keeps from ICC Tools: display picker, borderless topmost window, per-monitor DPI, native HDR10 swapchain (10-bit PQ, BT.2020), HDR metadata, NVIDIA source colour-space calls, 3D LUT application, keep-awake, profile handling through the Profile Loader.

What it must gain to match the Pi renderer:

- Multiple shapes per frame: rectangle, circle, triangle, with position, size and background (the full `DRAW=` set).
- Images (`DRAW=IMAGE`, PNG) for the diagnostic plates, and text.
- Multi-frame sequences (`FRAME=` blocks with durations) for the AVS HD clips.
- Video for uploaded diagnostic clips (ffmpeg decoding into the same window).
- 10-bit SDR with dithering, cursor hiding, and a "pattern is up" capture for the UI preview.
- Turning Windows HDR on and off itself when the signal mode changes (today only the Profile Loader does this).

ICC profiling (the Display Profiler workspace) keeps working: the "companion" on the same PC is now the built-in renderer, with no pairing step, and a remote PC can still pair as before.

### What Windows does not allow

An application cannot set the HDMI pixel format (RGB or YCbCr), link bit depth, quantisation range, or the AVI and HDR infoframes; the GPU driver owns them. Dolby Vision output has no public API. So on the built-in generator:

- Colour format, bit depth and range become read-only fields showing what the GPU reports, with a note on where to change them in the driver panel. NVAPI and AMD ADL can set some of them and are a later, per-vendor addition.
- Dolby Vision patterns from the PC are not possible. DV calibration on TPGC uses the LG internal generator or a PGenerator Pi.
- The infoframe viewer, EDID Dolby block editor and DV transport settings are shown only for the PGenerator (Pi) generator.

## 4. Meter and ArgyllCMS

- **Build the custom fork for Windows.** `BigShoots/ArgyllCMS_ICC4.4` (branch `feature/icc44-cicp`) already builds `targen`, `colprof` and `profcheck` with mingw in the ICC Tools workflow. Extend that build to `spotread`, `ccxxmake`, `chartread`, `applycal`, `oeminst` and `dispcal`, which bring in the instrument and USB code. The ARM fork (`ArgyllCMS_ARM`) carries headless changes to `ccxxmake` and `oeminst` that must be compared and carried over.
- **Console input.** The scripts drive `spotread` through a PTY (`script -qfc`) and a FIFO. A native Windows `spotread` reads keys with console calls, which do not work on a pipe. The fork gets a small change: when stdin is not a console, read keys from stdin. This also makes it testable.
- **Drivers.** HID meters (i1Display Pro / Plus, ColorMunki Display, SpyderX, Spyder 5) work with no driver. Others (i1 Pro, ColorChecker Display variants on libusb, K-10, CR-250 serial) need the ArgyllCMS WinUSB driver; the installer offers it and the Meter workspace says so when such a meter is found without it.
- **Scripts.** `meter_series.sh`, `meter_session.sh` and `spotread_wrapper.sh` run as they are on the runtime. Linux-only pieces get shims: `lsusb` (VID:PID list from Windows), `meter_usb_reset.sh` (device restart through `pnputil`), `/proc/uptime` timing (already provided by the runtime), `dmesg` power checks (skipped).
- **Simulated meter.** `spotread_sim` already exists and runs here; it is the basis of the automated tests.
- **CCSS creation and OEM import** (`ccss_create.py`, `oeminst`): PTY use moves to the same stdin path.

## 5. LG Auto Cal with no Pi

The LG control side (pairing, picture settings, 1D and 3D LUT upload, tone map, DV profile, history) is network-only and carries over. TLS to the TV goes through `socat`, which the runtime has. What changes is everything that assumed the Pi's HDMI output.

- **Patterns from the TV (iTPG).** New commands in `pgenerator-lg` to enable the internal generator and set a patch (window and full-field, 10-bit codes). The wire format has to be confirmed against a real TV; this is the main research item. Which models have it (2019 and later is expected) goes into the capability database.
- **Putting the TV in the right mode.** With no HDMI signal from TPGC, the TV's mode comes from what it is playing. The wizard tells the user to plug in a USB stick and play the matching sample clip on repeat: SDR, HDR10 or Dolby Vision. TPGC ships the three clips and a "Save sample clips to a USB drive" button. It then reads the TV's picture mode and refuses to start until the mode matches the calibration being run (the code already infers SDR, HDR10 or DV from the picture mode name).
- **Input scoping.** Picture settings are stored per input, and the code maps the Pi's HDMI port to `hdmiN` through CEC. On USB playback the scope is the TV's media player. The input is read from the TV (`getForegroundAppInfo` and current input) in place of CEC, and "Apply to All Inputs" on the finish screen becomes the default suggestion, since a calibration made on the media player is otherwise not used on HDMI.
- **Checks that used Pi hardware.** CEC power state becomes a websocket power-state query. The 10-bit output promotion, DV map-mode check, DV tunnel codes and infoframe checks apply only to the PGenerator (Pi) generator.
- **With the built-in generator instead.** A PC connected to the TV by HDMI works as the Pi did for SDR and HDR10, within the Windows limits above.
- **Solver.** `pgen_lut_solve` is plain C (`src/lut_solver`), built for Windows with mingw.

## 6. Every current feature, and what happens to it

| Area | On TPGC |
| --- | --- |
| Output workspace: resolution, refresh | Kept for built-in (Windows display modes) and Pi; hidden for iTPG and madTPG |
| Signal mode SDR / HDR10 / HLG | Built-in: SDR and HDR10 (HLG later, if the display accepts it); Pi: all |
| Dolby Vision, DV transport, EDID DV override | Pi generator only |
| Bit depth, colour format, colorimetry, range | Read-only on built-in; full on Pi |
| HDR metadata (MaxCLL, MaxFALL, mastering) | Built-in: through DXGI, with a note that the driver decides what reaches the wire |
| HDMI port drawing | Replaced by a display picker (monitor name, resolution, HDR state) |
| Idle screen / screensaver | Kept on built-in (off by default on a desktop) |
| Patterns workspace, diagnostic plates, uploads, video | Built-in and Pi; plates are generated by the same Perl code (needs ImageMagick, bundled) |
| Calibration workspace: reads, series, charts, sessions, reports | Unchanged |
| 3D LUT workspace: import, solve, export | Unchanged |
| Display Profiler (ICC) | Unchanged workflow; the local renderer is the patch window; profile install through the Profile Loader |
| Meter Profiler (CCSS / CCMX creation) | Unchanged once `ccxxmake` is built |
| LG Display workspace | Unchanged; CEC items hidden unless a Pi is the generator |
| Full Auto Cal, Shadow Fix, DV profile | As section 5 |
| Automation (queues across modes) | Kept; a signal switch becomes "ask the user to change the clip" on iTPG |
| Network generator for Calman, HCFR, DisplayCAL, LightSpace, Resolve | Kept, off by default (firewall) |
| madTPG client | Unchanged (and now usually on the same PC) |
| Connectivity: Wi-Fi client/AP, Bluetooth, USB gadget, DirectLAN | Removed; the page shows the PC's addresses and the LAN-access switch |
| System: fan, GPU memory, boot settings, reboot, power | Removed |
| Software update | Replaced by an installer-based updater (check GitHub releases, download, run) |
| Backup, export, import of settings and sessions | Kept (zip of the data folder); "Backup to USB" becomes "Save backup as" |
| Submit logs, diagnostic report | Kept, with Windows system details |
| Serial control, console menu | Removed |
| mDNS name `pgenerator.local` | Becomes `tpgc.local`, only with LAN access on |

## 7. Data, install and updates

- **Install.** Per-user, no admin, to `%LOCALAPPDATA%\Programs\TPGC` (as ICC Tools does today). Contents: the trimmed runtime (Perl, bash, coreutils, socat, Python with numpy, ImageMagick, ffmpeg), the app tree, `tpgc-renderer.exe`, the Profile Loader, ArgyllCMS, the launcher.
- **Data.** Settings, sessions, LUTs, pairing keys and history live in `%LOCALAPPDATA%\TPGC\data`, mounted into the runtime as `/var/lib/PGenerator` and `/etc/PGenerator`, so an update or reinstall never touches them. `/tmp` maps to a per-user temp folder that is cleared at start.
- **Updates.** The launcher checks the GitHub releases feed and runs the new installer. The Pi's migration scripts are replaced by a versioned data-migration step run by the daemon at start.
- **Licences.** GPLv3 for the application; AGPLv3 ArgyllCMS, SDL3 (zlib), MSYS2 components and ffmpeg ship with their licence texts and a source offer.
- **Signing.** Unsigned builds raise SmartScreen; code signing is a release decision, not a build blocker.

## 8. Testing

- The Pi project's regression tests (Perl and Node) run against `app/` on the runtime, so shared behaviour stays locked.
- New Windows tests: daemon start and stop, every API route answering, pattern file to renderer round trip with a screen capture compared numerically, simulated-meter series end to end, generator routing (each backend receives the patch), LG flows against a recorded TV.
- Hardware checks that need the user's equipment: real meter reads, HDR output on a real display measured against the Pi, LG iTPG on a real TV, sample-clip mode detection.

## 9. Milestones

| # | Milestone | State |
| --- | --- | --- |
| 1 | Runtime, repository, import tool, daemon serving the UI on Windows | Done 2026-12-04 |
| 2 | `TPGC.exe`: the application window, engine start and stop, tray icon | Next |
| 2b | Platform layer complete: no Pi-only call reachable, appliance pages hidden, Windows system info | |
| 3 | `tpgc-renderer.exe`: patches from the pattern file, SDR then HDR10, display picker | |
| 4 | Simulated-meter series end to end on the built-in generator | |
| 5 | ArgyllCMS fork for Windows: `spotread` and friends, stdin key input, real meter read | |
| 6 | Generator setting and backends: built-in, Pi, madTPG | |
| 7 | Renderer parity: shapes, images, sequences, video, text | |
| 8 | LG: connect, pair, picture settings, LUT upload from Windows | |
| 9 | LG iTPG generator, sample clips, mode check, Auto Cal with no Pi | |
| 10 | ICC profiling with the local renderer and Profile Loader | |
| 11 | Installer (one package: application, pattern generator, ArgyllCMS, runtime), updater, data migration | |
| 12 | Network pattern-target mode, LAN access, firewall handling | |
| 13 | Rebrand (names, logo, mDNS), documentation, first release | |

## 10. Risks and open questions

- **LG iTPG command format and model coverage.** Unverified until tested on a TV. If a model lacks it, that model needs the built-in generator over HDMI or a Pi.
- **Calibrating on USB playback versus HDMI.** The TV may process media-player video differently from HDMI video (decoder range, per-source settings). The first real calibration must be verified on HDMI afterwards.
- **Runtime size and start time.** The untrimmed runtime is 260 MB and the daemon takes about 10 s to answer; both need trimming for an installed product. fork on this runtime is slow, which matters for the per-request LG helper.
- **HDR accuracy through Windows.** The compositor and driver sit between the renderer and the wire. The ICC Tools renderer already handles this for profiling; it has to be measured for calibration patches against the Pi as reference.
- **Antivirus.** A bundled POSIX runtime that forks and opens ports can draw false positives; signing helps.
- **Keeping in step with PGenerator+.** Each import is a merge. The fewer shared files TPGC edits, the cheaper this stays; Windows conditions that have to live in shared files should be upstreamed.
