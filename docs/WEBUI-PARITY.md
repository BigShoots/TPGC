# PGenerator+ WebUI parity inventory

This document lists every control, chart and table in the PGenerator+ WebUI and says whether TPGC has it. It is the checklist for making TPGC a complete replacement. Sections follow the WebUI's desktop workspace order (Output, Patterns, Calibration, Automation, 3D LUT, Display Profiler, Meter Profiler, LG Display, Connectivity, UI Settings, Session, System), with the application shell first and the Live Information drawer last.

Source of truth: `usr/share/PGenerator/` in the PGenerator+ repository (`webui-body.html`, `webui-lg-card.html`, `webui-automation.html`, `icc_profile.html` for markup; `webui-app.js`, `webui-workspace.js`, `webui-lg.js`, `webui-automation.js`, `icc_profile.js`, `hcfr_chc.js` for behaviour; `webui.pm`, `lg.pm`, `PG*.pm` for the `/api/*` endpoints). Inventory taken 2026-12-04.

## How to read this document

Each table row is one control or display:

- **Control**: label in the WebUI, with its element id where useful.
- **Type**: dropdown, checkbox, number, button, chart, table and so on.
- **Options / default / range**: every dropdown option as `value=Label`, defaults, limits and units; for charts the axes and series.
- **Action / endpoint / data shown**: what it does, with the HTTP method and endpoint, or the local function when it never leaves the browser.
- **TPGC status**: judged from the TPGC `src/Tpgc.App/ViewModels` and `src/Tpgc.App/Views` as of this date.
  - **Done in TPGC**: the TPGC interface offers it.
  - **Partial**: TPGC offers a reduced version (fewer options, fixed values, different place).
  - **Missing**: not in the TPGC interface. "engine exists" in Notes means a TPGC library (`Tpgc.Lg`, `Tpgc.Calibration`, `Tpgc.Meters`, `Tpgc.Generators`) already implements it and only the UI is missing.
  - **N/A (not planned)**: deliberately left out of TPGC (the Automation workspace only; LG Auto Cal is in scope).
  - **N/A (Pi only)**: belongs to the Raspberry Pi itself (Wi-Fi, access point, Bluetooth, Pi HDMI DRM properties, boot config, fan, GPU memory, OS updates, web layout). "Remote PGenerator" in Notes means TPGC could still offer it as a setting of a PGenerator it drives over the network.
- **Notes**: TPGC page it belongs on, engine status, design differences.

TPGC differs from the WebUI in ways that change how some items map:

- TPGC has no Pi. Output signal settings apply to the selected generator: a remote PGenerator (full control through POST /api/config), the built-in generator (the operating system owns resolution, bit depth, format, range and infoframes, so these are read-only there), madTPG, or the LG internal generator (the TV's mode comes from the content it is playing).
- The Patch Companion pairing used by the WebUI is not needed: TPGC runs the patch generator locally.
- TPGC has no Automation workspace. Batch automation (queues) stays on the PGenerator and is not planned for the Windows application.

## Workspace map

| WebUI workspace | TPGC page | TPGC state today |
|---|---|---|
| Output | Generator | Generator choice, start/stop and a test-patch panel; no output signal settings |
| Patterns | Patterns | Placeholder |
| Calibration | Calibration | Meter connect, single read, nine fixed series, four greyscale charts, readings table |
| Automation | Calibration and LG Display | None |
| 3D LUT | 3D LUT | Placeholder |
| Display Profiler | Display Profiler | Placeholder |
| Meter Profiler | Meter Profiling | Correction library list, spectral and matrix viewer, import, export, rename, delete and profile creation; feeds the Calibration display types |
| LG Display | LG Display | Find, connect (prompt pairing), read-only TV status |
| Connectivity | Settings (Resolve only), otherwise not applicable | None |
| UI Settings | Settings | None (fixed dark theme) |
| Session | Sessions | Saved runs list, readings table, delete |
| System | Settings (backup and logs only), otherwise not applicable | Data folder, tool paths, About |

## Status summary

Rows per status: **Done in TPGC 606**, **Partial 0**, **Missing 0**, **N/A 255** (861 rows).

| Section | Done in TPGC | Partial | Missing | N/A |
|---|---|---|---|---|
| 0. Application shell (header, navigation, global overlays) | 15 | 0 | 0 | 12 |
| 1. Output | 23 | 0 | 0 | 6 |
| 2. Patterns | 19 | 0 | 0 | 0 |
| 3. Calibration | 248 | 0 | 0 | 8 |
| 4. Automation | 0 | 0 | 0 | 165 |
| 5. 3D LUT | 72 | 0 | 0 | 1 |
| 6. Display Profiler | 91 | 0 | 0 | 7 |
| 7. Meter Profiler | 33 | 0 | 0 | 0 |
| 8. LG Display | 84 | 0 | 0 | 5 |
| 9. Connectivity | 0 | 0 | 0 | 23 |
| 10. UI Settings | 3 | 0 | 0 | 1 |
| 11. Session | 12 | 0 | 0 | 1 |
| 12. System | 4 | 0 | 0 | 16 |
| 13. Live Information drawer and secondary cards | 2 | 0 | 0 | 10 |

## 0. Application shell (header, navigation, global overlays)

### Header and status bar

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Logo + version `verDisplay` | Display | "v<version>" | From GET /api/info (version) | Done in TPGC | TPGC shows its own version in the title bar |
| Layout switch (header) | Two-button toggle | tablet=Tablet (default); desktop=Desktop (needs a window at least 1024 px wide) | `pgSetLayoutPreference()`, browser-local (localStorage) | N/A (Pi only) | Web layout modes; TPGC is a desktop app with one layout |
| Update Available `updateBtn` | Button (hidden until an update is found) | | Scrolls to the Software Update card (`showUpdateCard`) | Done | When a network PGenerator is connected, TPGC runs its update check once; a newer release shows a "PGenerator x.y available" badge in the status bar that opens the device's web page to install it |
| Power `pwrBtn` | Icon button | Online/offline colour | Confirm, then POST /api/power (shuts the Pi down) | N/A (Pi only) | Remote PGenerator: could be offered as "Shut down PGenerator" |
| Reboot `rebootBtn` | Icon button | | Confirm, then POST /api/reboot | N/A (Pi only) | Remote PGenerator |
| Connection status `statusDot`/`statusText` | Status dot + text | Online / Offline | Polled GET /api/ping and /api/stats | Done in TPGC | Status bar, every page: generator dot (green when connected) and name; click opens the Pattern Generator window |
| CPU temperature `tempDisplay` | Text | "<n>°C" | GET /api/info (temperature) | N/A (Pi only) | |
| Calibration software status `calStatusWrap` | Dot + text | "Cal: none" or the software name (green) | GET /api/info (calibration.connected, software) | N/A | Resolve was removed from TPGC: PGenerator has its own Resolve server, and HCFR/DisplayCAL drive PGenerator and madTPG directly, so TPGC does not relay calibration software patches |
| Meter status `meterStatusWrap` | Dot + text | Hidden until a meter is seen; meter name | GET /api/meter/status | Done in TPGC | Status bar, every page: meter dot and name; click goes to Calibration |
| Display (LG) status `lgTopStatusWrap` | Dot + text | Hidden until an LG TV is configured; connected/disconnected | LG status poll | Done in TPGC | Status bar, every page: TV name (model), "calibration mode" while held, or "No TV control"; click opens the LG TV window |
| Patch Companion status `iccCompanionTopStatusWrap` | Dot + text | Hidden unless a Companion is connected | Companion status poll | N/A (Pi only) | TPGC runs the patch generator locally |
| Wrong HDMI Port badge `hdmiWarnBadge` | Warning badge | Shown when the cable is on the secondary HDMI port | Opens the Wrong HDMI Port overlay | N/A (Pi only) | |
| USB Unstable badge `meterUsbWarnBadge` | Warning badge | Shown when the meter USB link drops repeatedly | Info | Done | Status bar badge "USB unstable" after 2 dropped meter links within 10 minutes (tool exit, no answer, instrument lost); the tooltip gives the count, last error and cabling advice |

### Workspace navigation (desktop sidebar)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Workspace buttons | Nav list | output=Output; patterns=Patterns; calibration=Calibration; automation=Automation; 3d-lut=3D LUT; icc-profile=Display Profiler; meter-profile=Meter Profiler; display-control=LG Display; connectivity=Connectivity; ui-settings=UI Settings; session=Session; system=System | `pgSelectDesktopWorkspace()`, local | Done | Section tabs Calibration, 3D LUT, Display Profiling, Meter Profiling, Patterns plus Devices (Pattern Generator, Output Signal, LG TV), Sessions and Preferences windows. Automation is left out by decision; Connectivity is Pi only |
| Collapse sidebar `desktopSidebarToggle` | Icon toggle | Default expanded; remembered in localStorage | Local | N/A | TPGC has no sidebar: sections are tabs under the menu bar and devices open in their own windows |
| "Showing" bar `diagNowGlobal` | Status bar + Stop button | Shown on every workspace while a diagnostic pattern is up | Stop: POST /api/pattern {name:"stop"} | Done in TPGC | Green strip under the menu on every page while a Patterns page pattern is up: "Showing: <pattern>" and Stop |
| Tablet card dashboard (drag-to-reorder, collapse cards) | Layout behaviour | Order and collapsed state in localStorage | Local | N/A (Pi only) | Web tablet layout |

### Global overlays and modals

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Wrong HDMI Port overlay `hdmiOverlay` | Modal | Shows the required port name; Ignore; "I've switched - Recheck" | Recheck: POST /api/restart then waits about 15 s | N/A (Pi only) | |
| Interface update notice `uiUpdateNotice` | Banner + Reload | Shown when the device serves a newer UI | Reloads the page | N/A (Pi only) | |
| Device Offline mask `offlineMask` | Full-page mask | Shown while /api/ping fails | Locks settings until the device returns | Done | Output Signal window pings the PGenerator every 3 s; after two misses a "PGenerator offline" mask locks the settings, and they are read again with a notification when it answers |
| Toast `toast` | Transient message | Info or error | Local | Done | Notification box in the main window corner (success or error, auto-hides, dismissible) for saved files, exports, reports, LUT uploads and failed output changes; pages keep their inline status as well |
| Applying Settings modal | Modal (spinner, then check) | Title "Applying Settings"; hint "The display will go black for a moment" | Follows POST /api/config restart token until the renderer runs | Done | Output Signal window: Applying Settings overlay with spinner and the black-screen hint while the PGenerator restarts its renderer, then a check before it closes |
| Meter Stop modal `meterStop*` | Modal (spinner) + Cancel | "Waiting for the meter to stop" | Waits on GET /api/meter/stop/status | Done | After Stop, a strip with a spinner reads "Waiting for the meter to stop" until the run has ended; Stop is disabled meanwhile |
| Meter Setup wizard `meterSpectroSetupModal` | Modal, step text + Continue/Cancel | Steps reported by the meter (for example "place on the white tile", "place on the screen") | Continue: POST /api/meter/setup/ack; Cancel stops | Done | A strip under the menu bar, shown on every page: the step (cover the sensor, white tile, calibration failed, device ready?) with Continue / Device ready and Cancel. The refresh-rate patch (80 % full field) is shown without asking |
| DV Config done modal `dvProfileDone*` | Modal + OK | "Dolby Vision configuration uploaded" + status | Shown after a DV Config pass | Done in TPGC | Inline box on the Auto Cal tab until OK: "Dolby Vision configuration uploaded" / "DV Config pass failed" with the message |
| Diagnostic upload modal `diagUploadModal` | Modal with per-file progress list | Close; Upload | See Patterns | Done | Patterns page: Adding files overlay with per-file range, progress and state; Upload / Close |
| Site footer | Links | GitHub; Buy Me a Coffee | External links | N/A | The footer links are the PGenerator project's own; TPGC has Help > About and the About card in Preferences |

## 1. Output

All Output settings are held in the form until **Apply & Restart**, which sends one POST /api/config and restarts the renderer. Defaults (the "Defaults" button, `resetDefaults()`): Resolution = the device's preferred mode, Signal Mode SDR, 8-bit, RGB, BT.709, Range Full, EOTF SDR Gamma, Primaries Custom/BT.709, Max Luma 1000, Min Luma 0.005, MaxCLL 1000, MaxFALL 400, DV Standard transport, DV Map Mode Relative.

The web page polls GET /api/config (`syncRemoteConfig()`) and reloads the form unless it holds unsaved edits. TPGC's Output Signal window does the same while it is open: it reads the settings every 5 s, and at once when a run's readback changes the signal, range or depth (`PatchFormatChanged`). An untouched form shows the new settings; a form with edits keeps them, takes the new settings as the applied state and says so, so Apply knowingly replaces them.

For TPGC every item here applies to the **PGenerator** generator (remote PGenerator: `PGeneratorRemoteGenerator.SetConfigAsync` already sends POST /api/config). With the **Built-in** generator the operating system owns resolution, bit depth, format, range and infoframes, so TPGC should show those read-only (plan section 3). Dolby Vision output is only possible through a PGenerator or the LG internal generator.

### Display Settings (`displaySettingsCard`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Defaults | Button | | Loads the defaults above into the form (local); Apply still needed | Done in TPGC | Remote PGenerator |
| HDMI port picture `hdmiPortVisual` | Display | Hidden unless the port matters | Shows which Pi HDMI port to use | N/A (Pi only) | |
| Resolution `mode_idx` | Dropdown (dynamic) | One option per connector mode from GET /api/modes: value=mode idx, label "<W>x<H> @ <Hz>" (refresh trimmed, e.g. 23.976, 24, 59.94, 60) plus "(pvsync)"/"(nvsync)" when the mode reports its vsync polarity (`formatModeLabel()`); default = preferred mode. An empty list is read again quietly up to 6 times, 2 s apart (`loadModes()`). With Dolby Vision only modes within the display's TMDS limit are offered, 600 MHz when the EDID is unreadable | Saved as mode_idx | Done in TPGC | Remote PGenerator: same labels with the vsync polarity, the same 6 x 2 s retry of an empty list, and the DV filter with the 600 MHz fallback (`PGeneratorOutputForm.ModeLabel`, `DvModeClockLimitKhz`, tested). Built-in: read-only (desktop mode of the chosen display) |
| Signal Mode `signal_mode` | Dropdown | sdr=SDR (default); hdr10=HDR10 (PQ); hlg=HLG; dv=Dolby Vision | Changing it sets per-mode defaults: SDR -> EOTF 0, BT.709, RGB, 8-bit, primaries 0; HDR10 -> EOTF 2, BT.2020, primaries 2 (P3 D65), 10-bit; HLG -> EOTF 3, BT.2020, primaries 1, 10-bit; DV -> transport defaults, EOTF 2, BT.2020, primaries 1, Max/Min Luma from the display's DV block if still at factory values. Also resets the calibration target gamut, gamma and pattern-insertion defaults | Done in TPGC | Output Signal window, Signal mode: SDR, HDR10, HLG and Dolby Vision with these defaults. The Pattern Generator window's test patches never switch a PGenerator's mode: they are drawn in the output's current mode, and the HDR check box there shows that mode (read-only while a PGenerator runs) |
| Bit Depth `max_bpc` | Dropdown | 8=8-bit (default); 10=10-bit; 12=12-bit. Filtered by `updateDropdowns()` (YCbCr 4:2:2 is 10/12-bit only; the DV RGB tunnel forces its own depth) | Saved as max_bpc | Done in TPGC | Remote PGenerator; Built-in read-only |
| Color Format `color_format` | Dropdown | 0=RGB (default); 1=YCbCr 4:4:4; 2=YCbCr 4:2:2 | Saved; `uiEnforceQuantRangeForColorFormat()` forces Limited range for YCbCr | Done in TPGC | Remote PGenerator; Built-in read-only |
| Colorimetry `colorimetry` | Dropdown | 2=BT.709 (default for SDR); 9=BT.2020 (automatic for HDR10/HLG/DV) | Saved; sent in the AVI infoframe | Done in TPGC | Remote PGenerator |
| Range `rgb_quant_range` | Dropdown | 0=Default; 1=Limited (16-235); 2=Full (0-255) (default). The labels follow Bit Depth (`uiUpdateQuantRangeLabels()`): 64-940 / 0-1023 at 10-bit, 256-3760 / 0-4095 at 12-bit | Saved; patches are encoded to match | Done in TPGC | Remote PGenerator, with the same bit-depth labels (`PGeneratorOutputForm.RangeLabel`, tested) |

### HDR Metadata (`hdrCard`, shown for HDR10 and HLG)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| EOTF `eotf` | Dropdown | 0=SDR Gamma (default); 1=HDR Gamma; 2=ST.2084 (PQ); 3=HLG | Saved as eotf (DRM infoframe) | Done in TPGC | Remote PGenerator. Built-in: OS HDR switch only |
| Primaries `primaries` | Dropdown | 0=Custom / BT.709 (default); 1=BT.2020 / D65; 2=DCI-P3 / D65; 3=DCI-P3 / DCI | Mastering display primaries in the DRM infoframe; also picks the automatic target gamut | Done in TPGC | engine exists (SeriesOptions.Primaries) |
| Max Luma (nits) `max_luma` | Number | default 1000; 0-10000; step 1 | Mastering display max luminance; also the PQ target peak | Done in TPGC | TPGC has AppSettings.HdrMasteringPeakNits (1000) for the PQ roll-off, no UI |
| Min Luma (nits) `min_luma` | Number | default 0.005; 0-100; step 0.0001 | Mastering display min luminance | Done in TPGC | engine exists (SeriesOptions.MinLuminance) |
| MaxCLL `max_cll` | Number | default 1000; 0-10000; step 1 | Content light level | Done in TPGC | engine exists (SeriesOptions.MaxCll) |
| MaxFALL `max_fall` | Number | default 400; 0-10000; step 1 | Frame-average light level | Done in TPGC | engine exists (SeriesOptions.MaxFall) |
| Field validation | Behaviour | Invalid values flagged and not sent | Local | Done in TPGC | |

### Dolby Vision (`dvCard`, shown for Dolby Vision)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Transport `dv_transport` | Dropdown | standard=Standard (default; RGB 8-bit tunnel); lldv=Low Latency (LLDV; YCbCr 4:2:2 12-bit) | Sets is_std_dovi/is_ll_dovi, colour format, depth and range on Apply | Done in TPGC | Remote PGenerator only. engine exists (SeriesOptions.DvInterface) |
| Map Mode `dv_map_mode` | Dropdown | 2=Relative (Calibration) (default); 1=Absolute (Mastering) | Selects dv_metadata and the calibration gamma target | Done in TPGC | engine exists (SeriesOptions.DvMapMode) |
| Max Luma (nits) `dv_max_luma` | Number | default 1000; 0-10000 | DV mastering peak | Done in TPGC | Remote PGenerator |
| Min Luma (nits) `dv_min_luma` | Number | default 0.005; 0-100; step 0.0001 | DV mastering black | Done in TPGC | Remote PGenerator |
| MaxCLL `dv_max_cll` | Number | default 1000; 0-10000 | | Done in TPGC | Remote PGenerator |
| MaxFALL `dv_max_fall` | Number | default 400; 0-10000 | | Done in TPGC | Remote PGenerator |
| Display DV block `dvDisplayInfo` | Display | Facts from the display EDID Dolby Vision block (peak, black, interfaces) + warnings list | From GET /api/capabilities | Done in TPGC | Remote PGenerator (reads the TV EDID) |
| Use display peak & black `dvUseDisplayBtn` | Button | | Copies the EDID peak/black into DV Max/Min Luma (local; Apply needed) | Done in TPGC | Remote PGenerator |

### Idle Screen (`idleCardPanel`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Signal Output Screensaver `idleCardEnabled` | Checkbox | default on | POST /api/config {screensaver_enabled:"1"/"0"} | N/A (Pi only) | Remote PGenerator setting. The TPGC built-in window could offer its own dim idle screen |
| Idle time `idleCardDelay` | Dropdown | 30=30 seconds (default); 60=1 minute; 120=2 minutes; 300=5 minutes; 600=10 minutes; 900=15 minutes; 1800=30 minutes | POST /api/config {screensaver_delay_s} | N/A (Pi only) | Remote PGenerator |
| Show now / Hide `idleCardShowBtn` | Button (toggles) | | POST /api/pattern {name:"screensaver"} or {name:"stop"} | N/A (Pi only) | Remote PGenerator |
| Preview `idleCardPreviewBtn` | Toggle button | Collapsed | Shows GET /api/idle-card/preview.png (brightened) | N/A (Pi only) | |
| Status `idleCardStatus` | Status text | "Checking the display"; waiting / showing / off; "shows in N s" | Polled GET /api/idle-card | N/A (Pi only) | |

### Apply bar (`applyBar`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| "Settings changed" + Apply & Restart | Bar + button | Shown when the form differs from the saved config | `applySettings()`: if a series or continuous read is running, asks "Stop & apply"; then POST /api/config with mode_idx, max_bpc, color_format, colorimetry, rgb_quant_range and the per-mode HDR/DV keys (is_sdr, is_hdr, eotf, primaries, max_luma, min_luma, max_cll, max_fall, is_ll_dovi, is_std_dovi, dv_status, dv_interface, dv_metadata, dv_map_mode, dv_color_space); waits for the renderer restart; reloads config, info and modes; refreshes the LG picture mode | Done in TPGC | Remote PGenerator. While a page measures (Calibration, Display Profiling, Meter Profiling or 3D LUT, tracked by `MeasurementActivity`, tested), Apply shows an inline "A measurement is running (...). Stop it and apply?" with Stop & Apply and Cancel; Stop & Apply stops every run, waits up to 60 s for the meter to finish its reading, then applies (nothing is applied if a run has not ended by then) |

## 2. Patterns

The WebUI Patterns workspace is the Diagnostic Patterns card. Every tile calls POST /api/pattern {name:<pattern>} (custom media adds filename, signal_mode, max_luma); clicking the active tile again, or Stop, sends {name:"stop"}. In TPGC the built-in generator and a remote PGenerator would both need this; the TPGC Patterns page is a placeholder today.

### Diagnostic Patterns card

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Intro text | Text | "Set the TV's basic picture controls before calibrating..." | Info | Done in TPGC | |
| Now showing `diagNow` + Stop `diagStopBtn` | Status line + button | "No diagnostic pattern" / name of the pattern; Stop disabled when idle | Stop: POST /api/pattern {name:"stop"} | Done in TPGC | Patterns page: Now showing and Stop; pressing the showing tile again also stops |
| Pattern info `diagInfo` | Info panel | Details of the selected pattern (what to look for) | Local | Done in TPGC | |
| AVS SDR note `diagAvsHd709SdrNote` | Warning | Shown when an AVS video is chosen outside SDR | "Switch Signal Mode to SDR and apply" | Done | Note on the Patterns page when the PGenerator is outside SDR (AVS tiles then disabled) or the TV is the generator |
| Brightness: Black Clipping (test image) | Tile | black_clipping | POST /api/pattern | Done in TPGC | Built-in and remote PGenerator |
| Brightness: Black Clipping (AVS video, SDR) | Tile | avs_hd_709_black_clipping | POST /api/pattern | Done | AVS frame sequence (24 frames, 8 fps) played by the local pattern window; avs_hd_709_* on a PGenerator |
| Contrast: White Clipping (test image) | Tile | white_clipping | POST /api/pattern | Done in TPGC | |
| Contrast: White Clipping (AVS video, SDR) | Tile | avs_hd_709_white_clipping | POST /api/pattern | Done | Video tile, as above |
| Contrast: APL Clipping (AVS video, SDR) | Tile | avs_hd_709_apl_clipping | POST /api/pattern | Done | Video tile, as above |
| Color: Color Bars (test image) | Tile | color_bars | POST /api/pattern | Done in TPGC | |
| Color: Flashing Color Bars (AVS video, SDR) | Tile | avs_hd_709_flashing_color_bars | POST /api/pattern | Done | Video tile, as above |
| Gradation: Gray Ramp (test image) | Tile | gray_ramp | POST /api/pattern | Done in TPGC | |
| Picture size: Overscan (test image) | Tile | overscan | POST /api/pattern | Done in TPGC | Not available through the LG internal generator (lines finer than its smallest box) |
| Picture size: Sharpness & Overscan (AVS video, SDR) | Tile | avs_hd_709_sharpness_overscan | POST /api/pattern | Done | Video tile, as above |
| Tile thumbnails | Display | Built-in thumbnails per tile (`diagAddBuiltinThumbs`) | Local | Done in TPGC | |
| Your patterns grid `diagCustomGrid` | Tile grid | One tile per uploaded image or video, with Delete | Show: POST /api/pattern {name:"uploaded_diag_image" or "uploaded_diag_video", filename, signal_mode, max_luma}; Delete: confirm, POST /api/diagnostic/delete {kind, filename} | Done | Your patterns card: image/video tiles with Delete (confirm); shown locally or uploaded to and shown by the PGenerator |
| + Add images or videos `diagAddTile` | Tile + file picker (multiple) | Accepts PNG, JPEG, BMP, PPM, GIF, MP4, M4V, MOV, WEBM, MKV, AVI, HEVC/H.265, H.264, TS, M2TS | Upload in 192 KiB base64 chunks to POST /api/diagnostic/upload {kind, upload_id, filename, offset, total_size, is_final, content}. Videos are also decoded in the browser into a PNG frame sequence (limited range unless full), each frame POST /api/diagnostic/video-sequence | Done | Add images or videos… picker with the same extensions; 192 KiB chunked upload and ffmpeg 8 fps / 3 s frame extraction (limited or full range) |
| Download all `diagDownloadAllBtn` | Button (shown when there are uploads) | | POST /api/diagnostic/download-all, returns a zip | Done in TPGC | Open folder |
| Upload status `diagUploadStatus` + Adding files modal | Progress text / modal list | Per-file progress, Close, Upload | Local | Done | Per-file progress and state in the Adding files overlay; auto-closes after success |

## 3. Calibration

The Calibration workspace is one large card (`meterCard`). It is split here into 3a settings and actions, 3b results and charts, and 3c the LG Auto Cal wizard overlay.

### 3a. Settings, series and actions


Every setting in this card is saved by `saveMeterSettings()` (POST /api/meter/settings). Keys include display_type, ccss_override, pattern_provider, correction_lut, low_light_*, measurement_meter_port, target_gamut, delay, pattern_delay, patch_size, grey_two_point_low/high, patch_insert_*, stabilization_pattern_*, refresh_rate, grey_patch_profiles_json, custom_series_json, target_gamma, custom_d65_enabled, target_white_x/y, hdr_bt2390, hdr_diffuse_white and hdr_diffuse_white_auto. Some UI-only state is kept in localStorage: the collapse state, series beep, target levels and low-light settings.

#### Card header

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Card title "Calibration" + drag handle | Header | n/a | Drag the card to reorder it in the desktop workspace | N/A (Pi only) | WebUI layout feature. TPGC uses fixed pages |
| Collapse settings (▾) `meterConfigToggle` | Toggle button | Default expanded | Collapses/expands the meter and target settings grid. State kept in localStorage (`meterToggleConfiguration`) | Done in TPGC | ▾/▸ on the Meter card folds the instrument and display type and the whole Targets card into a one-line summary (correction · signal · EOTF · colour space); remembered in the settings |
| Meter `meterMeasurementPort` | Dropdown | Filled from the detected meter inventory: one option per connected meter (value=port number, label=meter name). Placeholder "Meter". Disabled when no meters. Keeps the current choice, else the detected meter, else the first | Selects the meter for Read Once, Continuous and series (`meterPopulateRoleSelects`). Saved as measurement_meter_port | Done in TPGC | TPGC has an instrument combo + "Look for meters" |
| Meter help tip (?) | Tooltip | "Used for Read Once, Continuous, and series measurements." | Info only | Done in TPGC | ? beside the Meter heading |
| Display Type `meterDisplayType` | Dropdown (optgroups) | Measurement mode: non_refresh=Non-refresh display (default, first option); refresh=Refresh display. OLED and emissive: oled=OLED; qdoled=QD-OLED; amoled=AMOLED; oled_generic=WOLED; plasma=Plasma; crt=CRT. LCD: lcd=LCD; lcd_ccfl=CCFL; lcd_ccfl_ips=CCFL IPS; lcd_ccfl_pva=CCFL PVA; lcd_ccfl_tft=CCFL TFT; lcd_wgccfl=Wide Gamut CCFL; lcd_wgccfl_ips=Wide Gamut CCFL IPS; lcd_wgccfl_pva=Wide Gamut CCFL PVA; lcd_wgccfl_tft=Wide Gamut CCFL TFT; lcd_wled=White LED; lcd_wled_ips=White LED IPS; lcd_wled_pva=White LED PVA; lcd_wled_tft=White LED TFT; lcd_rgbled=RGB LED; lcd_rgbled_ips=RGB LED IPS; lcd_rgbled_pva=RGB LED PVA; lcd_rgbled_tft=RGB LED TFT; lcd_rgphosphor=RG Phosphor; lcd_rgphosphor_ips=RG Phosphor IPS; lcd_rgphosphor_pva=RG Phosphor PVA; lcd_rgphosphor_tft=RG Phosphor TFT; lcd_pfsphosphor=PFS Phosphor; lcd_pfsphosphor_ips=PFS Phosphor IPS; lcd_pfsphosphor_pva=PFS Phosphor PVA; lcd_pfsphosphor_tft=PFS Phosphor TFT; lcd_gbled=GB-R Phosphor; lcd_gbled_ips=GB-R Phosphor IPS; lcd_gbled_pva=GB-R Phosphor PVA; lcd_gbled_tft=GB-R Phosphor TFT. Projector: projector_ccss=DLP Projector; projector_rgb=DLP Projector, RGB Filter Wheel; projector_rgbw=DLP Projector, RGBW Filter Wheel; projector_rgbcmy=DLP Projector, RGBCMY Filter Wheel. Other: unknown=Unknown | Panel technology (ArgyllCMS -t technologies). Changing it resets Meter Profile to Auto (the technology default) and sets a default patch size: QD-OLED 2%, OLED/AMOLED 10%, LCD/projector/refresh modes 100%. Saved as display_type | Done | Meter card Display type: Mode: Non-refresh/Refresh, then all ArgyllCMS technologies by group (OLED and emissive, LCD families with IPS/PVA/TFT, Projector, Other). Changing it resets Meter profile to Auto and sets the patch size (QD-OLED 2%, OLED/AMOLED 10%, LCD/projector/modes 100%). Saved as MeterDisplayType; old combined settings migrate (DisplayTypeList.Migrate, tested). |
| Meter Profile (CCSS / CCMX) `meterCcssProfile` | Dropdown | custom_editor=Profile Editor... (opens the Meter Profiler editor); ""=Auto (<technology default label>) (default), e.g. "Auto (WOLED family (built-in))", "Auto (QD-OLED (built-in))", "Auto (LCD, no built-in correction)"; none=No Correction (disabled for SpyderX); then one option per library file from GET /api/ccss/all (value ccss_<file> or custom_<file>, label "[CCSS] name" / "[CCMX] name" + " (custom)", sorted by name). Incompatible files are listed but disabled (SpyderX: CCSS disabled; a CCMX made for another meter is disabled) | Correction applied to reads. Saved as ccss_override. For spectrophotometers it is disabled with an explanation and the Auto label reads "Spectrophotometer native (no correction)". For SpyderX the Auto label reads "SpyderX native: <mode>" | Done | Meter card Meter profile: Auto (<technology default>, e.g. 'Auto (WOLED family (built-in))', 'Auto (SpyderX native: ...)', 'Auto (Spectrophotometer native, no correction)'), No correction (disabled for SpyderX), then [CCSS]/[CCMX] files with (custom); SpyderX CCSS and CCMX made for another meter are listed disabled; disabled for spectrometers with a note. Saved as MeterCorrection, applied through CorrectionLibrary.Select. Profile Editor lives on the Meter Profiling tab. |
| SpyderX capability note `meterCcssCapabilityNote` | Text | Hidden unless SpyderX | "SpyderX supports matching CCMX profiles, but not CCSS profiles." | Done | Meter card note when the chosen meter is a SpyderX (CCMX only; CCSS falls back to its built-in calibration). |
| Patch Generator `meterPatternProvider` | Dropdown | local=PGenerator+ output (default); companion=PGenerator+ Patch Companion (disabled until a paired Companion is running); madtpg=madTPG (madVR) | Chooses where calibration patches go. Patch endpoint: local POST /api/pattern; companion POST /api/icc/companion/pattern; madtpg POST /api/madtpg/pattern (`meterCalibrationPatternProviderChanged`). Saved as pattern_provider | Done | Meter card 'Patches' line shows the running generator (red when none) with Change... opening the Pattern Generator window (Built-in / PGenerator / madTPG / LG internal). The Companion is replaced by TPGC's built-in window. |
| madTPG gear `meterMadTpgGear` | Gear popover | Shown only when provider=madtpg | Opens "madTPG (madVR) Settings" | Done | madTPG settings live in the Pattern Generator window's madTPG card. |
| madVR PC address `meterMadTpgHost` | Text input | Empty; placeholder "IP address or PC name"; Enter = Connect | Host for madTPG | Done in TPGC | TPGC madTPG address on the Generator page |
| Connect `meterMadTpgConnectBtn` | Button | | POST /api/madtpg/connect | Done in TPGC | TPGC Start |
| Disconnect `meterMadTpgDisconnectBtn` | Button | | POST /api/madtpg/disconnect | Done in TPGC | TPGC Stop |
| Fullscreen | Button | | POST /api/madtpg/fullscreen (on) | Done | Pattern Generator window, madTPG card: Fullscreen (EnterFullscreen). |
| Window | Button | | POST /api/madtpg/fullscreen (off) | Done | Pattern Generator window, madTPG card: Window (LeaveFullscreen). |
| madTPG note | Text | Run madTPG with LAN Access enabled in the madVR tray menu; make it fullscreen; madVR maps levels and switches madTPG to HDR for HDR10 patches | Info | Done | Info box in the madTPG card. |
| madTPG status `meterMadTpgStatus` | Status line | Polled from GET /api/madtpg/status | Connection state and host | Done | Generator status line and the Calibration card Patches line. |
| Companion gear `meterCompanionGear` | Gear popover | Shown only when provider=companion | Opens "PGenerator+ Patch Companion Settings" | Done | TPGC's built-in patch window does the Companion's job; its settings are the Built-in card of the Pattern Generator window. |
| Display mode `meterCalibrationCompanionWindowMode` | Dropdown | window=Resizable window, patch fills window (default); fullscreen=Borderless fullscreen, controlled patch size | POST /api/icc/companion/settings {window_mode, patch_size, correction_mode, correction_signal_mode, correction_lut} | Done | Built-in card: 'Cover the whole display' off = movable window the patch fills, on = borderless fullscreen with controlled patch size. |
| Patch size `meterCalibrationCompanionPatchSize` | Dropdown | Same list as Patch Size (2-100% windows, APL options). Shown only in fullscreen mode | POST /api/icc/companion/settings | Done | Window size slider / measurement patch size and APL options. |
| Display mode note | Text | "Each patch fills the movable Companion window." (different text in fullscreen mode) | Info | Done | Built-in card note changes with the mode. |
| Profile correction `meterCalibrationCompanionCorrectionMode` | Dropdown | system=Windows profile handling (default); none=No correction (raw output); clut=Active profile cLUT in Companion; matrix=Active profile matrix/TRC fallback | POST /api/icc/companion/settings (correction_mode) | N/A | The built-in window always sends raw values (no ICC conversion), which is what measurement needs; the profile cLUT/matrix modes exist only to preview a profile in the Companion. Display Profiling verifies profiles separately. |
| Download ICC Tools | Button | | Opens the ICC Tools GitHub latest-release page in a new tab | N/A | TPGC is the desktop app. |
| Companion status `meterCalibrationCompanionStatus` | Status line | From GET /api/icc/companion/status | Companion connection and pairing state | Done | Pattern Generator status line and the Calibration card Patches line. |
| Pair requests `meterCalibrationPairRequests` | List with buttons | One row per pending Companion pairing request (name, meta, code) with Approve / Deny | POST /api/icc/companion/pair-decide | N/A | The built-in window runs in-process; there is nothing to pair. |
| Correction LUT `meterCorrectionLut` | Dropdown | ""=None (default; reads "No LUTs in the library" when empty); then one option per LUT from GET /api/3d-lut/luts?include=3dlut, newest first, labelled "<name>" or "madVR: <name>" for a .3dlut | Applies a .cube/.3dlut to every measurement patch, for a before/after check. Blocked while a measurement runs. Saved as correction_lut and pushed to the Companion | Done | Targets card: None/library .cube and madVR .3dlut (resampled to 33-pt), newest first, refresh button; every patch goes through it in GeneratorService; blocked while measuring; saved as CorrectionLut. No Companion push (Companion rows handled separately). |

#### Meter Settings gear popover (`meterProfileGear`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Meter settings gear | Gear popover | | Opens "Meter Settings". The Meter Delay and Refresh Rate fields are moved in here at runtime (`meterRelocateProfileControls`) | Done | Options menu > Measurement Options, or Options... on the Measure card (Measurement Options window) |
| Meter Delay `meterDelay` | Text (decimal) | Default 1.0 sec; formatted on blur | Wait before each meter reading. Saved as delay (ms) | Done | Meter delay (s) in the Pattern Generator window (Patches and timing card), default 1.0 s. The first patch of a series gets 2 s more; SDR LG AutoCal ladder rungs settle 3 s (100 %), 6 s (up to 10 %) or 3.2 s (up to 25 %) when that is longer |
| Refresh Rate `meterRefreshRate` | Dropdown | auto=Auto (meter detects); ""=Match Display Setting (default); 23.976=23.976 Hz; 24=24 Hz; 25=25 Hz; 29.97=29.97 Hz; 30=30 Hz; 50=50 Hz; 59.94=59.94 Hz; 60=60 Hz; 100=100 Hz; 120=120 Hz | Refresh-sync rate passed to the meter. Match Display Setting resolves the active output mode's refresh (`getMeterRefreshRate()`), so spotread gets -Y R:<hz>; Auto sends no override. Saved as refresh_rate | Done | Measurement Options window, stored the same way: "" = Match display (default), auto = Auto (meter detects), else a fixed rate. Match display uses the running PGenerator's active mode refresh and falls back to the meter's own detection when it is not known (`MeterRefreshSetting.Resolve`, tested). A saved "" (TPGC's old meter-default) now means Match display, the reference default; without a PGenerator mode it still lets the meter detect. A connected meter restarts with a new rate once nothing is measuring (the reference's session signature), also after an Output Signal Apply changes the mode |
| Refresh capability note | Text | Shown for SpyderX | "Automatic (SpyderX native); manual refresh override is not supported." | Done | Same SpyderX note: refresh is automatic, no manual override. |
| Low Light Handler: Enabled `meterLowLightEnabled` | Checkbox | Default off | Below the trigger, the patch is read once with the meter's low-light integration (the tooltip still says averaging; the server maps every mode to one physical read). Off for spectrophotometers. Saved as low_light_enabled | Done | Measurement Options window; colorimeters only |
| Low Light Handler: Mode `meterLowLightMode` | Dropdown | off=Off (single read) (default); a=2 reads (a); aa=3 reads (aa); aaa=5 reads (aaa) | The spotread -Y a/aa/aaa integration; the meter session restarts with it for each step below the trigger and without it for the others. Saved as low_light_mode | Done | Mode a, aa or aaa (saved as 2, 3 or 5); one reading per patch |
| Low Light Handler: Trigger `meterLowLightTrigger` | Number | Default 5.0 cd/m²; min 0.1, max 1000, step 0.1 | Compared, before the read, with the step's expected target luminance (absolute target, or target_Yn x the series target white; a zero target is the target black). Saved as low_light_trigger | Done | Below (cd/m²), 0.1-1000; white is the fixed Target white, so with the white following the measurement only absolute and zero targets switch |
| Disable AIO `disable_aio` | Settings/API key (no control on the page) | Default off | Starts spotread with I1D3_DISABLE_AIO=1 (i1 Display 3 family). Saved as disable_aio | Done in TPGC | Measurement Options, Meter card: "Disable i1 Display AIO mode"; a connected meter restarts with it once nothing is measuring |

#### Banners (above settings)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Meter disconnected banner `meterResetRow` | Warning banner | Hidden unless the meter dropped | "Meter disconnected, USB may need a reset" | N/A (Pi only) | |
| Reset USB | Button | | POST /api/meter/reset | N/A (Pi only) | Power-cycles the Pi's USB |
| No-meter banner `meterNoMeterBanner` | Info banner | Shown when no meter is detected | Explanatory text | Done | Info banner in the Meter card after a search finds no instrument |
| Use Simulated Meter `meterSimToggleBtn` | Toggle button | Default off | POST /api/meter/simulate (turns the simulated meter on/off for demos and testing) | Done | The simulated meter is always in the instrument list; the banner has a Use simulated meter button that connects it |

#### Meter Profiler panel (`customCcssPanel`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Summary text | Text | "Import CCSS, CCMX, TI3, EDR, or spectral CSV files and manage custom profiles." (changes with display type) | Info | Done | Meter card shows the profile summary for the selected display type and meter |
| Open Editor `customCcssPanelBtn` | Button | | Opens the Meter Profiler / CCSS editor modal (`meterOpenCustomCcssEditor`; covered in the CCSS modals section) | Done | Open Editor next to the meter profile summary opens the Meter Profiling workspace |

#### Patterns & Measurement group

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Patch Size `meterPatchSize` | Dropdown | 2=2% Window; 5=5% Window; 10=10% Window (default); 18=18% Window; 25=25% Window; 50=50% Window; 75=75% Window; 100=100% Full Field; (disabled separator "APL"); apl_5=5% APL (window on black); apl_10=10% APL (window on black); apl_18=18% APL (window on grey); apl_25=25% APL (window on grey); apl_50=50% APL (window on grey) | Measurement patch area. APL options add a background to hold a constant APL. Set automatically by Display Type. Saved as patch_size | Done in TPGC | Pattern Generator window, Patches and timing card: 2-100 % windows, a custom window of 1-100 % (TPGC addition), plus 5 % / 10 % APL (window on black) and 18 / 25 / 50 % APL (10 % window on a grey surround set per patch for constant APL), used by every calibration and 3D LUT series. The display-type patch-size default is tracked on the Display Type row |
| Pattern Delay `meterPatternDelay` | Text (decimal) | Default 0 sec; the series endpoint clamps it to 0-120 s (webui.pm) | Wait after a new pattern appears, before Meter Delay starts. Saved as pattern_delay (ms) | Done | Pattern Generator window (Patches and timing card), 0-120 s; every use (the run options and the Display Profiling run signature) clamps at 120 s |
| Observer `meterChromaticityChart` | Dropdown | cie1931_2=CIE 1931 xy (2°) (default); cie1964_10=CIE 1964 xy (10°); cie1976_2=CIE 1976 u′v′ (2°); cie1976_10=CIE 1976 u′v′ (10°); cie2015_2=CIE 170-2 xF yF (2°); cie2015_10=CIE 170-2 xF yF (10°); ciemb_2=MacLeod-Boynton lMB sMB (2°); ciemb_10=MacLeod-Boynton lMB sMB (10°); cieopp_2=Cone-Opponent Polar (2°) | Sets the ArgyllCMS observer for new readings and the chromaticity view the charts use (`meterOnChromaticityChartChange`). Existing readings are not converted. MacLeod-Boynton unlocks the MB-only series | Done | Observer for new readings: Measurement Options (CIE 1931 2°, 1964 10°, 170-2 2° and 10° for spectrometers); a connected meter restarts with a new observer once nothing is measuring. Chart views: Color chart diagram list has CIE 1931 xy, CIE 1976 u′v′, MacLeod-Boynton lMB sMB (2° and 10°, CIE 170-2 fundamentals, relative cone trolands) and threshold-scaled cone-opponent (2°), each with its locus and fill. A note says when readings were taken with a non-170-2 observer and are projected approximately (TPGC has no per-reading observer stamp, so readings are projected rather than hidden). |
| Pattern Insertion `meterPatchInsert` | Checkbox | Default on | Inserts neutral patches between measurement patterns to stabilise the display. Saved as patch_insert | Done | Measurement Options window |
| Pattern insertion gear | Gear popover | Shown when Pattern Insertion is on | Opens the insertion options | Done | Options shown inline in the Measurement Options window |
| Time `meterPatchInsertTimeEnabled` | Checkbox | Default on | Time-based insertion | Done | "Every so often" |
| Time: Frequency `meterPatchInsertTimeFrequency` | Text (decimal) | Default 45 sec in SDR, 5 sec in HDR10/HLG/DV; clamped to 120 s by the series endpoint | How often to insert | Done | Separate SDR and HDR intervals (45 s / 5 s); TPGC allows 1-3600 s, and 0-600 s for the insert durations, so every reference value up to 120 s fits and longer saved values are kept |
| Time: Duration `meterPatchInsertTimeDuration` | Text (decimal) | Default 5 sec | How long the insert shows | Done | |
| Time: Level `meterPatchInsertTimeLevel` | Number | Default 25 %; 0-100 step 1 | Insert stimulus | Done | |
| Patch `meterPatchInsertPatchEnabled` | Checkbox | Checked in the HTML; the mode default is off in SDR and on in HDR10/HLG/DV | Insert after every N patches | Done | Separate SDR (off) and HDR (on) checkboxes |
| Patch: Patches `meterPatchInsertPatchEvery` | Number | Default 1; 1-999 step 1 | Every N patches | Done | |
| Patch: Duration `meterPatchInsertPatchDuration` | Text (decimal) | Default 1 sec | Insert duration | Done | |
| Patch: Level `meterPatchInsertPatchLevel` | Number | Default 10 %; 0-100 step 1 | Insert stimulus | Done | |
| Stabilization Pattern `meterStabilizationEnabled` | Checkbox | Default off (disabled until applicable) | Keeps a neutral patch on the generator while calibration is idle. Saved as stabilization_pattern_enabled | Done | Measurement Options: the neutral patch goes up when a run ends and after each read made with the measurement-patch-only option |
| Stabilization gear | Gear popover | | Note: "Uses a 100% full-field pattern by default at the selected stimulus whenever no measurement patch is displayed." | Done | Options shown inline in the Measurement Options window |
| Stabilization: Stimulus `meterStabilizationStimulus` | Number | Default 25 %; 0-100 step 1 | Level of the idle patch | Done | |
| Stabilization: Patch Size `meterStabilizationSize` | Dropdown | Same list as Patch Size, with the APL presets (apl_5 to apl_50); default 100=100% Full Field | Size of the idle patch | Done | Same list as the measurement patch size, APL presets included (5 and 10 % are the window on black, 18 % and up a 10 % window on a constant-APL grey surround); saved as StabilizationWindowPercent and StabilizationAplPreset |
| Only display measurement patch when being read `meterStabilizationMeasurementOnly` | Checkbox | Default off | When on, clicking a thumbnail leaves the stabilization patch up; the measurement patch shows only while it is being read | Done | Measurement Options, under the stabilization pattern: selecting a thumbnail leaves the stabilization patch up; Read shows the selected patch, waits the delays, reads it and puts the stabilization patch back. Saved |
| Series Complete Beep `meterSeriesBeepEnabled` | Checkbox | Default off | Beeps when a manual Read Series / Read Selection finishes (not for single or continuous reads, AutoCal or the profiler). Kept in localStorage | Done | Measurement Options window; beeps when Measure series finishes |

#### Targets group

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Target Colorspace `meterTargetGamut` | Dropdown | auto=Auto (match signal); bt709=BT.709 (default); bt2020=BT.2020; p3d65=DCI-P3 / D65; p3dci=DCI-P3 / DCI | Target primaries for analysis and chart references (does not change DV transport). Saved as target_gamut | Done in TPGC | Targets card: Colour space (Auto follows the signal). Fixed in TPGC |
| Target Gamma `meterTargetGamma` | Dropdown | bt1886=BT.1886 (2.4) (default); 2.2=Gamma 2.2; 2.4=Gamma 2.4; st2084=ST 2084; srgb=sRGB | Reference transfer curve for greyscale luminance targets and errors. Refreshes the charts (`meterOnGreyRefChange`). ST 2084 shows the HDR fields | Done in TPGC | Targets card: Gamma / EOTF. TPGC is fixed at gamma 2.2 for SDR and PQ for HDR |
| Custom D65 `meterCustomD65Enabled` | Checkbox | Default off | Uses a measured or entered white point for D65 target colourspaces. Saved as custom_d65_enabled | Done in TPGC | Targets card: Custom white point check box. |
| Custom D65 gear | Gear popover | | Opens Target White x / y | Done in TPGC | The x and y fields sit inline under the check box instead of in a pop-over. |
| Target White x `meterTargetWhiteX` | Number | Empty (placeholder 0.3127); 0.001-0.999 step 0.0001 | Custom white x for the CIE target, greyscale white and colour analysis | Done in TPGC | |
| Target White y `meterTargetWhiteY` | Number | Empty (placeholder 0.3290); 0.001-0.999 step 0.0001 | Custom white y | Done in TPGC | |
| Use measured values | Button | | Copies the measured white chromaticity into x/y (`meterUseMeasuredWhiteTarget`, local) | Done in TPGC | Use measured button. |
| HDR Roll-off: BT.2390 `meterHdrApplyBT2390` | Checkbox | Default on. Visible only for a PQ chart or the ST 2084 target | Applies BT.2390 tone mapping to PQ targets instead of a hard clip. Saved as hdr_bt2390 | Done | Targets card: HDR roll-off (BT.2390) check box with the mastering peak; off clips at the display peak. Saved |
| Diffuse White `meterHdrDiffuseWhite` | Number | Default 92.2457 cd/m²; 1-200 step 0.1; disabled while Auto is on | HDR reference white used to scale PQ chart targets (ColorChecker and saturation luminance). Saved as hdr_diffuse_white | Done | Targets card, PQ only: Diffuse white (cd/m², 1-200), disabled while Auto is on. A set value scales every PQ target (greyscale curve before roll-off, ColorChecker and saturation luminance) by its ratio to the native value. Saved |
| Diffuse White Auto `meterHdrDiffuseWhiteAuto` | Checkbox | Default on | Auto = target luminance of the encoded 50% PQ patch at the active bit depth and range (e.g. about 92.25 for 10-bit Limited, about 94.38 for 8-bit Limited) | Done | Auto check box: shows the luminance of the 50 % PQ code as sent (92.2457 cd/m² at 10-bit limited); targets unscaled. Saved |
| Target White `meterTargetWhite` | Number | Empty; min 0 step 0.01 cd/m²; disabled while Use measured is on | Peak luminance that anchors the top of the target EOTF (`meterSetTargetLevels`, localStorage) | Done in TPGC | White (cd/m²) with a Measured check box. |
| Target White Measure | Button | | Shows white, takes one reading (POST /api/meter/read, polls /api/meter/read/result) and stores its luminance as a fixed Target White | Done in TPGC | |
| Target White Use measured | Checkbox | Default on | Follow the series white reading | Done in TPGC | |
| Target Black `meterTargetBlack` | Number | Empty; min 0 step 0.001 cd/m²; disabled while Use measured is on | Black floor that anchors the bottom of the target EOTF | Done in TPGC | Black (cd/m²) with a Measured check box. |
| Target Black Measure | Button | | Shows black, takes one reading and stores it as a fixed Target Black | Done in TPGC | |
| Target Black Use measured | Checkbox | Default on | Follow the series black reading | Done in TPGC | |

#### Series Measurements: tabs and series pickers

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Greyscale tab | Tab button | Default active | `meterSetSeriesTab('greyscale')` | Done | Measure card Greyscale tab with its own greyscale series list |
| Color tab | Tab button | | `meterSetSeriesTab('color')` | Done | Measure card Color tab with the colour series list |
| 3D LUT tab | Tab button | | `meterSetSeriesTab('3dlut')` | Done | Measure card 3D LUT tab with Select series, Custom Series, Build 3D LUT and LUT Tools shortcuts |
| Display Profiler tab | Tab button | | Opens the ICC profile builder (`meterOpenIccProfileBuilder`) | Done | Measure card Profiler tab; Open Display Profiler goes to the Display Profiling workspace |
| Auto Cal tab | Tab button | | `meterSetSeriesTab('autocal')` | Done in TPGC | Measure card third tab with Greyscale (▶ Auto Cal, ▶ Full Auto Cal), 3D LUT, DV Config and Tone Map (Measure & Upload, Shadow Fix); the simulated meter is refused with the WebUI message |
| Greyscale Series `meterGreyscaleSeriesSelect` | Dropdown | custom=Custom Series (hidden; shown when a custom series is loaded); custom-manager=Custom Series… (opens the manager); 2=Greyscale 2pt; 11=Greyscale 11pt; 21=Greyscale 21pt (default); 30=Greyscale HDR 30pt (HDR only); 26=Greyscale 26pt (shown only while AutoCal is active); 100=Greyscale 101pt | Selects the series. Each series keeps its own measurement cache (`meterSelectGreyscaleSeries`) | Done in TPGC | Greyscale 2 / 11 / 21 / HDR 30 (HDR10) / 101 point, plus Custom Series... and the loaded Custom Series. The 26 pt LG ladder comes with Auto Cal |
| Loaded custom series name (grey) | Text | Hidden unless a custom series is loaded | Name of the loaded custom series | Done | "Loaded: <name>" under the drop-down while Custom Series is selected |
| Color Series `meterColorCheckerSeriesSelect` | Dropdown (optgroups) | custom=Custom Series (hidden); custom-manager=Custom Series…; ColorChecker: 30=Classic + Primaries (30) (default); 800024=Classic (24); 29=HCFR GCD + Primaries (30); 800124=HCFR GCD Classic (24); 800096=ColorChecker SG (up to 96); 800019=SG Skin Tones (up to 19); PQ signals only: 800050=HDR Content Colours (up to 50); 800120=HDR Content Colours Extended (up to 120). Saturation: 24=Sat Sweep (24); 25=HCFR Constant Luminance Sat Sweep (30). MacLeod-Boynton: 800137=MacLeod-Boynton Hue Circle (37); 800008=MacLeod-Boynton Focal Colours (8) (MB observer only); 800064=MacLeod-Boynton OSA-UCS Map (64) (MB observer only) | Selects the colour verification series (`meterSelectBuiltinSeries`). SG sets are Bradford-adapted to the target white and patches outside the target gamut are dropped | Done | ColorChecker Classic + primaries (30), Classic (24), HCFR GCD + primaries (30), HCFR GCD Classic (24), ColorChecker SG (up to 96; Bradford-adapted, out-of-gamut dropped), SG skin tones (up to 19), saturation sweep, HCFR constant-luminance sweep, custom series, and the MacLeod-Boynton hue circle (37), focal colours (8, out-of-gamut flagged) and OSA-UCS map (64, deterministic). Choosing an MB series switches the chart to the MB or cone-opponent diagram; all three are offered whatever the diagram. |
| Loaded custom series name (color) | Text | Hidden unless a custom series is loaded | | Done | "Loaded: <name>" under the drop-down while Custom Series is selected |
| 3D LUT: Select series… `meter3dLutSelectSeriesBtn` | Button | | Opens the 3D LUT profiling series chooser modal (lattice/skeleton/hybrid) (`meterOpenLg3dSelectSeriesModal`) | Done | 3D LUT tab button opens the 3D LUT workspace's Select 3D LUT Series dialog |
| 3D LUT: Custom Series `meterCustomSeriesBtn3dLut` | Button | | Opens the Custom Series manager for lattices | Done | Opens the 3D LUT workspace's custom lattice series manager |
| 3D LUT: Build 3D LUT `meter3dLutWorkspaceBuildBtn` | Button | | Measure-and-solve flow (`meterDesktop3dLutBuildFlow`; POST /api/meter/series, then /api/3d-lut/solve) | Done | Opens the 3D LUT workspace and starts its Build 3D LUT flow |
| 3D LUT: LUT Tools `meterLutToolsBtn` | Button | | Opens LUT Tools to view, import and download LUTs (GET /api/3d-lut/luts) | Done | Opens the 3D LUT workspace, where the LUT tools are inline |
| Auto Cal: Full Auto Cal `meterFullAutoCalBtn` | Button | Shown when a capable LG TV is connected | Opens the Full Auto Cal wizard (greyscale + 3D LUT + tone map + shadow fix): POST /api/config, /api/pattern, POST /api/meter/lg-autocal, /api/meter/lg-3d-autocal/start, /api/lg/hdr-tone-map/upload; report via /api/meter/full-autocal/report-state | Done in TPGC | ▶ Full Auto Cal next to ▶ Auto Cal: display type, the workflow dialog, Pre-Cal, the greyscale steps, then greyscale -> 3D LUT (SDR, HDR10 matrix + tone map + optional Shadow Fix) or greyscale -> Dolby Vision profile, results, Apply to All Inputs and the Post-Cal report |
| Auto Cal: Greyscale | Choice button | | Selects greyscale AutoCal, which uses the 26pt series (`meterSelectAutoCalGreyscale`) | Done in TPGC | Greyscale choice with ▶ Auto Cal, which opens the LG Auto Cal wizard on the 26-point ladder (SDR), the 20-point HDR10 ladder or the Dolby Vision ladder |
| Auto Cal: 3D LUT | Choice button | Hidden in DV signal mode | Selects 3D LUT AutoCal | Done in TPGC | Hidden in Dolby Vision; ▶ 3D LUT AutoCal opens the 3D LUT page's AutoCal dialog |
| Auto Cal: DV Config | Choice button | Shown only in DV signal mode, in place of 3D LUT | Selects the Dolby Vision panel-profile (DOLBY_CFG_DATA) upload | Done in TPGC | Dolby Vision only, in place of 3D LUT |
| Auto Cal: Tone Map | Choice button | HDR only | Selects the HDR tone-map stage and shows the Tone Map panel | Done in TPGC | HDR10 only; shows the tone-map panel |

#### Tone Map panel (`meterToneMapPanel`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Explanation text (2 paragraphs) | Text | | (1) A short 100% white flash measures peak, then the tone map is written to the TV. (2) Shadow Fix measures the 5-65% greys and trims the tone curve; allow 5-10 min | Done in TPGC | Both paragraphs: the white-flash tone map, and what Shadow Fix does and how long it takes |
| 100% white luminance `meterToneMapLiveY` | Readout | "--" cd/m² | Live peak reading | Done in TPGC | "100% WHITE LUMINANCE" readout, 2 decimals, -- until read |
| Luminance bar `meterToneMapLuminanceFill` | Horizontal bar | 0-100% width | Peak shown as a relative fill | Done in TPGC | White bar on a 0 to 2000 cd/m² scale |
| Status text `meterToneMapStatusText` | Text | "Select Measure & Upload to measure peak and upload the tone map." | Progress messages | Done in TPGC | Auto Cal status line, red on error, with the WebUI's idle, measuring, uploading and failure texts |

#### 2pt Levels (`meterTwoPointControls`, shown for Greyscale 2pt)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Low Patch `meterTwoPointLow` | Number | Default 30 %; 0-99 step 0.1 | Low stimulus for the 2-point series. Saved as grey_two_point_low | Done | Measure card, shown for Greyscale 2 point |
| Low RGB Code `meterTwoPointLowCode` | Number | Default 77; 0-255 step 1 (follows signal format, range and bit depth) | Code for the low patch, linked to the % value | Done | Linked both ways to the %; follows the signal range and bit depth |
| High Patch `meterTwoPointHigh` | Number | Default 100 %; 1-100 step 0.1 | High stimulus. Saved as grey_two_point_high | Done | |
| High RGB Code `meterTwoPointHighCode` | Number | Default 255; 0-255 step 1 | Code for the high patch | Done | |
| Hint `meterTwoPointCodeHint` | Text | "RGB codes follow the active signal format, range, and bit depth. Defaults use the common 30 / 100 two-point workflow." | Info | Done | |

#### Action buttons (`meterReadBtnRow`; which ones show depends on the tab, the meter and the signal mode)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Calibrate Meter `meterCalibrateBtn` | Button | Shown for meters that need a manual (dark/white tile) calibration | Runs meter calibration: POST /api/meter/read, /api/meter/setup/ack, /api/meter/series/ready; polls /api/meter/read/result | Done | Meter card: "Calibrate meter", shown for instruments with their own calibration (spectrometers, Spyder); the steps appear in the meter setup strip |
| Clear Chart Data `meterClearChartBtn` | Button (danger) | | POST /api/meter/clear. Resets readings and charts; saves the session via /api/sessions/save | Done in TPGC | Clear button. |
| Read Once `meterReadOnce` | Button | Hidden on the 3D LUT tab and during Continuous | Shows the current patch, POST /api/meter/read, polls /api/meter/read/result. Spectro setup prompts go through /api/meter/setup/ack and /api/meter/read/ready | Done in TPGC | TPGC "Read (single)" |
| Continuous `meterContinuous` | Toggle button | Hidden on the 3D LUT tab | Repeats /api/meter/read until toggled off (`meterToggleContinuous`) | Done in TPGC | Continuous button; Stop ends it. |
| Read Series `meterReadSeriesBtn` | Button | Label changes with context (e.g. Build on the 3D LUT tab) | POST /api/meter/series, polls GET /api/meter/series/status; prompts via /api/meter/series/ready | Done in TPGC | TPGC "Measure series" |
| Read Selection `meterReadSelectionBtn` | Button | Shown when 2 or more thumbnails are selected | Runs the series on the selected thumbnails only (`meterRunSelectedPatches`) | Done | Beside the strip, with the selected count; readings merge into the charts and tables |
| Auto Cal `meterAutoCalBtn` | Button (primary) | Auto Cal tab, Greyscale choice | Starts LG greyscale AutoCal: POST /api/meter/lg-autocal, polls /api/meter/lg-autocal/status; stopping calls /api/meter/lg-autocal/stop and /api/lg/autocal/run/end | Done in TPGC | Opens the wizard; the run is LgGreyscaleAutoCal (port of the greyscale solver: peak lock, gamma refine, reverts, near-black skip, low-end smoothing) with 1D LUT uploads in calibration mode and a final commit; Stop cancels and ends calibration mode |
| 3D LUT AutoCal `meterLg3dAutoCalBtn` | Button (primary) | Auto Cal tab, 3D LUT choice | Opens the 3D LUT AutoCal modal: POST /api/meter/lg-3d-autocal/start, polls /api/meter/lg-3d-autocal/status; retry via /api/meter/lg-3d-autocal/retry-upload | Done in TPGC | Opens the 3D LUT AutoCal dialog on the 3D LUT page |
| Measure & Upload (tone map) `meterToneMapMeasureUploadBtn` | Button (primary) | Tone Map choice, HDR signal | Flashes 100% white via /api/pattern, takes a fast peak reading, then POST /api/lg/hdr-tone-map/upload | Done in TPGC | 100% HDR white (940/1023) flashed, settle 250 ms + delay capped at 350 ms, one read, white cleared, then UploadToneMapAsync([peak, 1000, 70, 4000, 60, 10000, 50]) to the HDR picture mode |
| Shadow Fix `meterToneMapShadowFixBtn` | Button | Tone Map choice, HDR | Reloads the calibrated picture mode, measures the 5-65% greys and trims the HDR tone curve: /api/pattern, /api/lg/hdr-tone-map/upload, plus the 3D AutoCal shadow stage | Done in TPGC | Tone Map panel button with a confirm box: reloads the newest saved HDR10 curve, peak and 3D LUT of the picture mode (TPGC calibration archive), measures the peak first when it is missing, runs LgShadowFix (zone probe, correction passes, mid-tone trim) and commits the 3D LUT and the tone map with the smoothed curve |
| Measure & Upload DV Config `meterDvProfileMeasureUploadBtn` | Button (primary) | DV Config choice, DV signal | Measures black/white/R/G/B: POST /api/lg/dv-profile/start, polls /api/lg/dv-profile/status; stop via /api/lg/dv-profile/stop | Done in TPGC | Black, white (settle at least 3 s), red, green, blue as 12-bit legal codes (256/3760 of 4095) at the measurement patch size; DOLBY_CFG_DATA descriptor (Tmax, Tmin, primaries, LMS-to-RGB matrix) uploaded with AI picture and energy saving off |
| Stop `meterStopBtn` | Button (danger) | Shown while anything is running | POST /api/meter/stop (polls /api/meter/stop/status). Also stops AutoCal, 3D LUT and DV runs | Done in TPGC | |
| Device Ready `meterDeviceReadyBtn` | Button | Shown when a spectro must be repositioned or confirmed ready | POST /api/meter/series/ready | Done | The meter setup strip asks "device ready?" after calibration with a Device ready button |
| Continue Meter Setup `meterManualPromptBtn` | Button | Shown during manual meter setup prompts | POST /api/meter/setup/ack or /api/meter/read/ready | Done | Continue button of the meter setup strip |

#### Custom greyscale values bar (`meterGreyProfileBar`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Use custom greyscale values `meterUseCustomGreyscale` | Checkbox | Default off | Use per-mode custom stimulus values for the greyscale points | Done | Kept per signal mode in the settings |
| Current mode label | Text | Signal-mode signature | Which mode's profile is being edited | Done | For example "SDR · RGB · 8-bit · Full", or "All modes" |
| Edit Values | Button | Shown when the checkbox is on | Opens the Custom Greyscale Values modal (11 or 21 pt) | Done | |
| Export | Button | | Downloads the greyscale profile JSON (local) | Done | Same pgenerator-greyscale-profile-v2 JSON, so files move between the two |
| Import | Button + hidden file input | Accepts .json | Loads a greyscale profile JSON, saved via POST /api/meter/settings | Done | Reads PGenerator+ files, including per-channel r/g/b values; a profile saved under a longer PGenerator+ signature applies to the same signal mode |

#### Patch thumbnails (`meterThumbsWrap`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Scroll left / right | Buttons | | Pages the thumbnail strip (`meterThumbsPage`) | Done | The strip scrolls horizontally |
| Patch thumbnail strip `meterPatchThumbs` | Swatch strip | One coloured tile per series step, labelled (e.g. "50%" or the patch name). States: idle, selected (blue ring), reading (pulsing), done (green ring) | Click = select and show that patch (POST /api/pattern, /api/icc/companion/pattern or /api/madtpg/pattern); click again = deselect; Ctrl/Cmd-click = add/remove from selection; Shift-click = range; drag = marquee range select with auto-scroll. Disabled while a series or AutoCal runs | Done | Above the charts: click shows the patch, Ctrl-click toggles, Shift-click selects a range, drag selects the run from the pressed tile to the pointer (Ctrl-drag adds) with edge auto-scroll; selected, reading and done states |

#### Live reading (`meterLiveReading`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Label `meterLiveReadingLabel` | Text | "Patch Reading" | Current patch name | Done | Patch name, or "Patch reading" for a manual read |
| Luminance `meterLum` + target | Readout | cd/m², target shown beside it | Measured Y vs target luminance | Done | Measured, target and ΔY % |
| CCT `meterCCT` + target | Readout | K | Measured CCT vs target CCT | Done | |
| CIE x / y `meterCIEx` / `meterCIEy` + targets | Readouts | | Measured xy vs target xy | Done | With Δx and Δy |
| RGB measured / Wire `meterLiveRgbMeasured`, `meterLiveRgbWire` | Readouts | Triplets in the output bit depth | Measured RGB response and the exact codes sent | Done | Live panel: Wire RGB with bit depth and range, and Measured RGB (each channel in the analysis gamut taken back through the target curve, PQ or the HLG triplet inverse, on the wire code scale) |
| Measured XYZ / Target XYZ | Readouts | | | Done | |
| Δx / Δy, ΔY, u′/v′, ΔE | Readouts | | Deviations from target | Done | ΔE badge coloured by the 1/3 thresholds; Δu′v′ distance |
| Live RGB bars (`meterRGBCanvas`) | Vertical bar chart | R/G/B balance bars drawn inside the active chart | Live RGB balance | Done | Bars around 100 % in the live reading panel rather than inside the chart |

#### Progress and Shadow Fix panel

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Progress `meterProgress` | Label + progress bar + percent | "Ready" | Series/AutoCal progress | Done in TPGC | |
| Shadow Fix panel `meterShadowFixPanel` | Status panel | Hidden unless the Shadow Fix stage runs | Title "Tone Mapping Shadow Fix", stage text, a note (5-30% greys, then mid-tones, about 20 min), a grid of per-patch cells and an activity line | Done in TPGC | Title, stage line (Step n of 3 ...), note, one cell per grey (Zone found / Waiting, % of target with on target / being trimmed / from pass n) and the Now: activity line; on the card for a standalone run and inside the wizard during Full |

#### Modal: Custom Greyscale Values (`meterGreyProfileModal`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| 11pt / 21pt | Toggle buttons | Starts at the current series' point count | Switches the editor's point count | Done | |
| Apply to all modes `meterGreyApplyAll` | Checkbox | Default off | Edits the shared "__all__" profile instead of the current signal mode's | Done | |
| Table: Step / Default / Custom stimulus | Editable table | One row per point (0%, 5%, 10%...). Custom stimulus is a number, 0-100 step 0.1, default = the step % | The stimulus actually sent for each labelled step | Done | |
| Reset Defaults | Button | | Restores the template values | Done | |
| Cancel / Save | Buttons | | Save: POST /api/meter/settings (grey_patch_profiles_json) | Done | Save refuses values that go down from one step to the next |

#### Modal: Custom Series editor (`meterCustomSeriesModal`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Title / mode label | Text | "Custom Series", current mode | | Done | "New Custom Greyscale Series", "Edit Custom Color Series" and so on, mode line "SDR · saved per signal mode" |
| Series name `meterCustomSeriesNameInput` | Text | Max 96 chars | | Done | |
| Range `meterCustomSeriesRangeInput` | Dropdown | limited=Limited (legal); full=Full. Default = the current output range | The series is offered only while the display outputs this range | Done | Defaults to the Calibration page output range (SDR Full, HDR Limited) |
| Patch table | Editable table | Columns: drag handle; Patch name (max 40); greyscale: 8-bit, 10-bit; colour: R/G/B 8-bit, R/G/B 10-bit, Tgt x, Tgt y (0-1 step 0.0001, blank = auto); HDR: Target Y cd/m² (0-10000 step 0.1, blank = auto); remove button. 8-bit is 0-255 and 10-bit is 0-1023; editing one converts the other | Patch codes and optional explicit targets. Drag rows to reorder | Done | Same columns and live 8/10-bit conversion. Drag the handle to reorder |
| + Add Patch | Button | | Appends a row | Done | |
| Delete Series | Button (danger) | Shown when editing an existing series | Removes the series | Done | Inline confirmation instead of a browser dialog |
| Export CalMAN CSV | Button | | Downloads a CSV of 8-bit RGB triplets | Done | Save dialog, same file content and name |
| Export ColourSpace CSV | Button | | Downloads a 10-bit CSV with a Bitdepth/Range header | Done | Save dialog, same file content and name |
| Cancel / Save | Buttons | | Save writes to the custom series store, persisted via POST /api/meter/settings (custom_series_json) | Done | Saved to the TPGC settings (CustomSeriesJson, same pgenerator-custom-series-v1 format). Cancel or closing the window asks first when there are unsaved changes |

#### Modal: Custom Series manager (`meterCustomSeriesManagerModal`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Close | Button | | Closes the modal | Done | |
| Status/error box | Text | Hidden unless there is an error | | Done | Error line plus a status line (imports, exports) |
| New Greyscale | Button | | Opens the editor for a new greyscale series | Done | Shown in the greyscale manager |
| New Color | Button | | Opens the editor for a new colour series | Done | Shown in the colour manager |
| New 3D LUT Lattice… | Button | | Opens the lattice generator | Done | New 3D LUT Lattice... in the Calibration custom series manager closes it and opens the 3D LUT workspace's Generate Lattice Series dialog (lattices live in lut-series.json) |
| Import… | Button | | Opens the Import Patch Series wizard | Done | |
| Scope text | Text | | Describes the current mode/range filter | Done | Same wording, including the "N other-mode/range series hidden" count |
| Show all modes & ranges `meterCustomSeriesManagerShowAll` | Checkbox | Default off | Off: only series that match the current signal mode and range. On: every series across SDR/HDR/DV and Limited/Full | Done | |
| Series table | Table | Columns: Name, Category (Greyscale/Color/3D LUT), Mode (SDR/HDR/DV badge), Range badge, Patches. Row buttons: Load, Edit, CalMAN (export), CSpace (export), Delete | List from GET /api/meter/custom-series. Load closes the manager and loads the series into the charts | Done | Same columns and row buttons; Delete uses an inline confirmation. Load closes the manager, selects "Custom Series" and shows its patches |

#### Modal: Import Patch Series (`meterImportWizardModal`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Close | Button | | | Done | |
| Format | Radio group | calman_csv=CalMAN CSV (default); colourspace_csv=ColourSpace CSV; calman_ccfx=CalMAN CCFX (multiple series) | Chooses the parser | Done | |
| Choose file… | Button + hidden file input | | Parses the file locally and shows its name | Done | Native open dialog |
| CSV review: Series name / Bit depth / Mode / Range | Text + dropdowns | Bit depth: 8=8-bit; 10=10-bit; 12=12-bit (detected from the filename, default 10). Mode: sdr=SDR; hdr=HDR (detected). Range: limited=Limited (legal); full=Full (detected from the CSV) | Codes are used as-is at the chosen depth and range | Done | Same detection of bit depth, mode and range from the file name and CSV header |
| CCFX review table | Table | Per set: import checkbox (default on), name, bit depth, mode, range, patch count. Plus a "Select all" checkbox | Picks which series to import | Done | |
| Import / Import series | Button (primary) | | Adds the series to the custom store (saved via POST /api/meter/settings) and reports any truncation | Done | Reports the number imported and any series capped at 3000 patches |

### 3b. Results and charts


All charts are hand-drawn HTML canvas (no chart library). They draw in webui-workspace.js, with helpers in webui-app.js. Shared background #0d0d15. Shared colour conventions: R #f44, G #4caf50, B #42a5f5. Delta E bars are green under 1, orange #ff9800 under 3, red #f44/#ff4444 at 3 and above. Dashed threshold lines at dE 1 (#4caf5080) and dE 3 (#ff980080). Analysis selects and checkboxes are recalculated in the browser (no API call). They persist in localStorage key `pgen.meter.colorPrefs` (meterSaveColorPrefs) and are also injected into the saved meter config (webui_meter_settings_load).

#### Two-point greyscale result footer (end of the two-point panel)
| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Grey ΔE (meterTwoPointDeltaEForm) | select | deitp=ΔE ITP (default); deluv76=ΔE76 (Luv); de2000=ΔE2000; de94=ΔE94; de76lab=ΔE76 (Lab); decmc=ΔE CMC(1:1); de2000_jnd=ΔE2000 JND | meterOnTwoPointDeltaEFormChange(): local. Changes the Delta E shown as the 4th bar in each Low/High two-point result | Done in TPGC | Two-point panel: Low and High results as R/G/B balance bars plus a ΔE bar; Grey ΔE picks the formula of that bar (all greyscale formulas), saved separately from the chart ΔE |
| Hint text | static text | "Each result shows RGB balance and Delta E." | - | Done in TPGC |  |

#### Greyscale charts wrapper (chartsGreyscaleFullWrap), live RGB rail
| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Legacy RGB bars (meterRGBCanvasGrey, in meterGreyRgbLegacyWrap) | canvas 100x220, vertical delta bars | Always hidden now (meterUpdateGreyTvWidgetMode sets display:none). Draws horizontal at ≤700 px | drawDeltaBarsVertical(spec from meterRgbDeltasForLive). R/G/B bars show the % deviation from 100, plus an optional ΔE bar. Min half-range 5 %, headroom 1.6x. Labels show the absolute % value. A bar inside meter noise is drawn at 40 % alpha | N/A | Superseded: hidden in the WebUI; the live panel's RGB balance bars replace it |
| RGB / LG RGB widget (meterGreyTvWidget, title meterGreyTvTitle) | HTML widget 180x220, vertical columns R/G/B (+ optional Brightness) | Title "RGB" (not connected) or "LG RGB" (LG connected). Column scale from meterGreyTvHalfRange | Read-only mode (no LG): each column shows the live RGB balance deviation of the selected or latest greyscale reading, coloured R #f44 / G #4caf50 / B #42a5f5. The tooltip says "within meter noise" when the deviation is inside the noise band | Done | Live panel RGB balance bars (with meter-noise note) for the selected or latest greyscale reading. The LG RGB controls were removed (see the next row) |
| LG channel ▲ / ▼ buttons (per R, G, B) | buttons | Step METER_LG_GREY_TV_MENU_STEP = 1 menu unit | meterGreyAdjustCurrentStepChannel(ch, ±1) → POST /api/lg/picture-settings/set (whiteBalanceRed/Green/Blue for the current 22-pt slot). Current values are read with POST /api/lg/picture-settings. Disabled while busy or during a series run. Read-only for 26-pt AutoCal DDC slots and the 0 % slot | N/A | Removed by decision (2026-12-07). Measured on a 2022 C2 (fw 43.21.94): the TV accepts and reads back the 22-point white-balance values but never applies them to the picture, so the panel changed numbers without changing the image. Per-step white balance is left to Greyscale Auto Cal |
| LG channel value input (per R, G, B) | text input (decimal) | Current TV value | Enter key → meterGreyTvInputKeydown → meterGreyTvApplyInput → POST /api/lg/picture-settings/set with an absolute value | Done | Value box per channel, Enter writes the absolute value (clamped ±50) |
| LG Brightness (per-point luminance) ◀ / ▶ + input | buttons + track + text input | Step 1 | Adjusts `adjustingLuminance` for the slot (same endpoint). Shown only if the TV exposes per-point brightness (meterGreyTvSupportsLuminance) | Done | Bright column, shown only when the TV returns adjustingLuminance |
| LG meta line (meterGreyTvMeta) | status text | "LG <pictureMode> - <slot>%", "LG <slot>% read-only", "applying", "LG pairing required", "LG read failed", "LG <n>% · no WB control", "LG paused", "No greyscale patch selected." | Status of the LG white-balance link for the selected step | Done | Status line: LG <mode> - <slot>%, applying, read-only, pairing required, read failed, no WB control, No greyscale patch selected |

#### RGB Balance chart (chartRGB)
| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| RGB balance chart (chartRGB) | canvas line chart 800x220, horizontally scrollable (meterRgbChartScroller, scroll-synced with the other greyscale charts) | X: category axis, one column per series step (IRE % label, rotated when dense), including 0 %. Y: RGB balance %, centred on 100, half-range at least ±5 (auto: data span + 15 % margin, widened by noise up to 2x), 4 grid steps, 1 dp | drawRGBChart: 3 lines R #f44, G #4caf50, B #42a5f5 (2 px). Dashed #555 reference at 100 %. R/G/B end labels. A no-chroma black sits on 100. Off-range values are clamped and get a direction triangle in the channel colour. With no white reference it draws a preset empty grid | Done in TPGC | Centred on 100 with at least ±5, R/G/B end tags, hover read-out. TPGC has an RGB balance % chart without noise whiskers, off-scale markers, zoom or formula choice |
| Meter-noise whiskers on chartRGB | overlay | Shown when Meter noise ≠ Off | meterDrawRgbBalanceNoiseWhiskers: error bars per measured step (meter k·σ converted to balance %); open ends when clipped | Done | Whiskers at 100±k·σ per step under the traces (one neutral bar, or R/G/B when they differ by a pixel), open ends when clipped, legend 'meter noise, k=2 (model)'; hover line 'Meter noise ±x (model..., k=2): R, G within noise'; live panel note |
| Hover tooltip (chartTooltip, shared by the 5 greyscale charts) | floating tooltip | Hit radius 25 px around a step column | Shows step %, Read Y and Target Y cd/m², CCT K, x and y (4 dp), R/G/B balance (3 dp) or "no chroma at this level", perceptual gain (Perceptual mode), meter noise ± and channels within noise, Gamma (or "at panel clip (excluded)"), the selected ΔE (with a chroma + luminance split when the split is on), Reference ΔE 2000 (when the form is not 2000). On chartDeltaE it adds Y error % | Done | All greyscale charts (luminance, RGB balance, gamma, EOTF, ΔE bars): step, Read Y and Target Y, CCT, x/y, R/G/B (3 dp) or 'no chroma at this level', perceptual gain, meter noise with channels within noise, gamma with its target or 'at panel clip (excluded)', selected ΔE with chroma + luminance split, Reference ΔE 2000; ΔE bars add Y error %. Click selects the step (focus) |
| Click on a chart point | click | Ignored while a series runs | chartHandleClick → meterSelectPatchFromInteraction(step,{pin:true}): selects that patch (pattern shown, live panels updated) | Done | Click on any greyscale line chart point or ΔE bar selects that patch (pinned), shows it and fills the live panel with its last reading |
| Chart Focus (all greyscale charts) | visual state | On by default; turned off by UI Settings > Chart Focus (pgChartFocus) | meterChartFocusApply: when a patch is selected by hand, the rest of the plot is dimmed (42 % veil), each series gets a dot at that step, and an accent tab sits under the x-axis. Off during series runs and Auto Cal | Done | Veil outside the focused step, accent-ringed dots on each line, accent tab under the axis; also on the colour ΔE bars and a ring on the CIE chart. Off during runs; switch in Preferences |
| Box zoom (chartRGB, chartDeltaE, chartGammaValue, chartEOTF, chartGamma) | mouse drag | Left-drag a rectangle inside the plot | Zooms the X and Y view (blue overlay rectangle). Double-click inside the plot resets | Done | Every line chart and the ΔE bar charts: left-drag a box inside the plot (blue overlay) to zoom X and Y, nested; a short drag is still a click that selects the step; double-click the plot resets; 'Zoomed · double-click to reset' note; grid re-steps with enough decimals |
| Y-axis zoom (chart* canvases; CIE excluded, EOTF/Luminance use top-only zoom) | wheel on Y axis / touch drag on the axis zone | Double-click on the axis resets | meterAdjustChartYZoom. A "?" help glyph drawn near the axis shows zoom help | Done | Wheel on the Y axis zooms vertically 1.18x per notch (bar charts lower the top, zero stays); double-click the axis resets; '?' glyph by the axis opens the help text on hover |
| Live patch marker | overlay canvas | During reads | meterLivePlotPublish/meterLiveRefreshSurfaces: marks the patch being measured on each chart without redrawing the plot. The axis mapping is also embedded in report images (data-pg-plot) | Done | Breathing accent band with a tab at the step being read on every greyscale line chart and on the ΔE bars, drawn on a light timer without rebuilding the chart data. Every series step is laid out from the start, and unmeasured bars show a grey tick |

#### Delta E block (meterDeltaEBlock), analysis controls row
| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Grey ref (meterGreyRefMode) | select | absolute=Relative Y; eotf=Absolute Y w/gamma; relative=Absolute Y w/o gamma (default) | meterOnGreyRefChange(): clears the dE/gamma caches and redraws (local). Relative Y normalises each patch to its own luminance; w/gamma includes target gamma/EOTF luminance error; w/o gamma cancels the gamma error | Done in TPGC | Analysis card. Note the inverted value/label naming (value "absolute" is labelled Relative Y) |
| Grey World (meterGrayWorld) | select | 1=Off (default); 0.15=Gray (0.15); 0.05=Near-black (0.05) | meterOnGreyRefChange(). Near-black luminance weighting that scales the luminance term before ΔE. The chart label gets a "· GW n" suffix | Done in TPGC | Analysis card. |
| RGB bal (meterRgbBalanceFormula) | select | absolute=Absolute (default); perceptual=Perceptual; hcfr=Chromaticity | meterOnRgbBalanceFormulaChange(): redraws chartRGB and the live bars. Perceptual magnifies L* channel deviations up to 20x near black, back to 1x at 100 IRE. Absolute is unweighted L*. Chromaticity is linear RGB normalised to the target white | Done | Analysis card: RGB bal (Absolute L* default, Perceptual with shadow gain up to 20x, Chromaticity linear unit-Y); saved |
| Meter noise (meterNoiseFloorMode) | select | auto=Auto (meter model) (default); measured=Measured; off=Off | meterOnNoiseFloorModeChange(). Auto uses the per-meter repeatability model (k=2). Measured uses the spread from 4 or more consecutive reads of the same patch (first dropped as warm-up), never below the model. Off hides the whiskers and the "within noise" dimming. Plotted values never change | Done | Analysis card 'Meter noise': Auto (meter model; per-family σ = a + b·Y, low-light averaging), Measured (repeat-read bursts per step, 1.4826·MAD, first read dropped, never below the model, cleared on view/target/meter change), Off; saved |
| Meter noise status (meterNoiseFloorModeStatus) | status text | Hidden when Off | Shows the model family (Auto) or the number of measured steps (Measured) | Done | Status under the select: '<model> model' or 'n steps measured', tooltip with σ formula |
| Grey ΔE (meterDeltaEForm) | select | deitp=ΔE ITP (default); deluv76=ΔE76 (Luv); de2000=ΔE2000; de94=ΔE94; de76lab=ΔE76 (Lab); decmc=ΔE CMC(1:1); de2000_jnd=ΔE2000 JND | meterOnGreyRefChange(): changes the greyscale ΔE formula. At 0 % only black-level luminance is scored | Done in TPGC | Analysis card. TPGC uses one fixed dE |
| ΔE chart label (chartDeltaELabel) | dynamic text | e.g. "ΔE ITP (Absolute Y w/o gamma + luminance split · GW 0.15)" | Shows the current form, grey ref, split and GW | Done in TPGC | Chart title follows the formula and Grey ref. |
| Separate Luminance Error (meterSeparateLumError) | checkbox | Default off. Visible only when Grey ref = Absolute Y w/gamma | meterOnGreyRefChange(): splits each ΔE bar into a chroma-only base (coloured by its own dE) and a glowing luminance cap | Done | Analysis card, shown with Grey ref = Absolute Y w/gamma: each greyscale ΔE bar becomes a colour-only base (coloured by its own ΔE) with a light-blue luminance cap; the tooltip gives both parts and the chart title says "+ luminance split". Saved |
| Greyscale ΔE chart (chartDeltaE) | canvas bar chart 800x180, scroll-synced | X: category per series step (IRE labels). Y: ΔE 0..yMax, yMax = max(2, ceil(max dE·1.2 to 0.5)), 5 when empty, ≤5 grid steps, top-zoomable | drawDeltaEChart: one bar per step coloured <1 green, <3 orange, else red, with the value (2 dp) above. Unmeasured steps get a small grey tick. Dashed dE=1 and dE=3 lines. Header "Min / Avg / Max" (0 % excluded, noted "excl. 0%"), plus top-left white point "CCT K  Δxy 0.xxxx" vs the target white | Done in TPGC | Bars per step coloured by threshold, values on top, 1 and 3 guides, CCT and Δxy of white, hover read-out. TPGC has "one Delta E line" (line, not bars; no thresholds or summary) |

#### Gamma block (meterGammaBlock)
| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Gamma label (chartGammaValueLabel) | dynamic text | "Gamma" / "Gamma (PQ-equivalent)" / "Gamma (HLG-equivalent)" | Set by the signal mode | Done | 'Gamma', 'Gamma (PQ-equivalent)' or 'Gamma (HLG-equivalent)' by signal mode |
| Per-channel Y (meterPerChannelGamma) | checkbox | Default off | Redraws all charts. Overlays per-channel gamma lines R #ff5555, G #55dd55, B #5588ff (1.5 px) | Done | "Per-channel Y" on the Gamma chart header: red, green and blue gamma, each channel against the same channel of white in the analysis gamut (ChannelResponse). Saved setting |
| Show above peak (meterGammaShowAbovePeak) | checkbox | Default off. Hidden unless the readings roll off into the panel's peak (clip detected) | Plots steps above the clip onset. They are still left out of the Avg | Done | Gamma chart header: shown only when an HDR clip onset is found (a step below 100 % within 2 % of white); plots the clipped steps, the average still leaves them out; annotation 'panel clip from N% excluded / shown, not averaged'; table shows 'clip', CSV leaves the gamma out; saved |
| Gamma chart (chartGammaValue) | canvas line chart 800x180, scroll-synced | X: category per step (or a fixed 0-100 axis in steps of 10 for the LG AutoCal 26-pt view); 100 % excluded. Y: point gamma, axis centred on the target (meterGammaAxisCenteredOnTarget), 4 grid steps, 2 dp, Y-zoomable | drawGammaValueChart: measured point gamma line + dots #7ecbff (2 px). Target gamma dashed #ffb74d (per-step target, e.g. BT.1886 or PQ/HLG-equivalent). Legend (drawGammaLegend) shows the target label and "Avg: x.xx (panel clip from N% excluded / shown, not averaged)" | Done | Log-ratio gamma ln(Y/Yw)/ln(V) against measured white in SDR and HDR; dashed per-step target (BT.1886 with raised black droops, PQ/HLG-equivalent in HDR); HDR axis fitted to the data, SDR centred on the target, round grid steps |

#### EOTF block (meterEotfBlock)
| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| EOTF label (chartEotfLabel) | dynamic text | "EOTF Tracking, absolute" / "EOTF" (normalised), with " (diffuse)" when an HDR diffuse-white override is set | Tooltip explains the tracking view | Done in TPGC | Gamma / EOTF switch above the chart. |
| Absolute (meterEotfAbsolute) | checkbox | Default ON | meterRedrawEotfChart(). On: plots each reading as the signal % the target EOTF needs for its luminance (inverse EOTF), so on-target readings lie on the dashed line. Off: normalised bowed curve (L/Lw 0..1) | Done in TPGC | |
| Per-channel (meterEotfPerChannel) | checkbox | Default off | Overlays R/G/B EOTF curves (#ff5555/#55dd55/#5588ff, 1.25 px) | Done | "Per-channel" on the EOTF header: R/G/B curves on the same axis (percent of white or cd/m², linear or log). Saved setting |
| Log scale (meterEotfLogScale) | checkbox | Default off | Logarithmic Y axis (display only) | Done in TPGC | |
| EOTF chart (chartEOTF) | canvas line + dots 500x350, half-width grid cell | X: stimulus % 0..axisMax, labels every 10. Y: absolute = signal %; normalised = relative luminance 0..1 (2 dp); top-zoomable, linear or log | drawEOTFChart: target curve dashed #666 (1.8 px). Measured line #ffeb3b (1.25 px) + dots (2.2). Lifted-black label. Top-right "Measured max: n cd/m²". Readings below the target black are null (line stops) | Done in TPGC | Measured against the target curve in % of white or cd/m². TPGC's luminance chart is the closest; there is no EOTF tracking chart |

#### Luminance block (meterLuminanceBlock)
| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Log scale (meterLuminanceLogScale) | checkbox | Default off | meterRedrawLuminanceChart(). Log Y axis | Done in TPGC | |
| Luminance chart (chartGamma) | canvas line + dots 500x350, half-width | X: stimulus % 0..axisMax (labels every 10). Y: luminance cd/m², top = ceil(max(measured, target peak)·1.1 to 10), nice ticks, top-zoomable, linear or log | drawGammaChart: target luminance curve dashed #666 (BT.1886/gamma/PQ/HLG with roll-off and black lift). Measured #ffeb3b line + dots. Labels "100% target: n cd/m² (DW n)", bottom-left "Min cd/m²: <black>", bottom-right "Max cd/m²", contrast ratio label | Done in TPGC | TPGC has luminance vs target (fixed 2.2 SDR or PQ roll-off); no target choice, log or zoom |

#### Colour charts wrapper (chartsColorWrap; shown for colour, saturation and lattice series)
| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Chart title (chartCIELabel) | dynamic text | Follows the chromaticity diagram mode (select meterChromaticityChart, set elsewhere): cie1931_2 "CIE 1931 Chromaticity (2°)" (default); cie1964_10; cie1976_2/_10 "CIE 1976 UCS" (u′,v′); cie2015_2/_10 "CIE 170-2:2015" (xF,yF); ciemb_2/_10 MacLeod-Boynton L/(L+M) vs S/(L+M); cieopp_2 cone-opponent polar | 3D titles e.g. "CIE 1931 XYZ (2°, 3D)" or "CIE 1931 xyY (2°, 3D)" | Done in TPGC | |
| 3D View (meterCie3dView) | checkbox | Default off | meterOnCie3dViewChange(): switches chartCIE to a 3D view. Left-drag rotates, right-drag pans, wheel zooms, double-click resets the camera, left-click selects a point | Done | Calibration Color chart header 3D toggle: orbit camera (left-drag rotate, right-drag pan, wheel zoom, double-click reset), click a mark to focus that patch; persisted (Scatter3DChart). |
| xyY axes (meterCie3dXyY) | checkbox | Default off. Shown only in 3D when the mode supports it | meterOnCie3dXyYChange(): floor = chromaticity, vertical = Y cd/m². Off = native tristimulus axes (X, Z floor, Y up) | Done | 3D toggle 'xyY axes': floor = chromaticity with locus and gamut, vertical = Y; off shows XYZ (X/Z floor, Y up). Persisted. |
| Targets (meterCieOptTargets) | checkbox | Default ON | meterCieViewOptChange(): target squares, including unmeasured targets | Done | CIE header switch; hides target squares and the target-to-measured lines |
| Drop lines (meterCieOptDropLines) | checkbox | Default ON (3D only) | Vertical lines from each point to the floor | Done | 3D-only 'Drop lines' toggle, default on: dashed verticals from each mark to the floor. Persisted. |
| Gamut (meterCieOptGamut) | checkbox | Default ON | Dashed target gamut triangle (R/G/B labels) plus the measured gamut outline | Done | Dashed target gamut with R/G/B labels plus the measured gamut outline (from the full primaries when the series has them) |
| Locus (meterCieOptLocus) | checkbox | Default ON | Spectral locus outline and chromaticity gradient fill | Done | CIE header switch; hides the locus outline and colour fill |
| ΔY rings (meterCieOptLumRings) | checkbox | Default ON | Luminance-error gauge rings/stems (only when Include luminance error is on) | Done | ΔY rings header switch (default on): ring sized by |ΔY| %, green under 1 %, orange under 3 %, red beyond, ▲ brighter / ▼ dimmer; drawn when Include luminance error (color) is on. Corner label Ring = |ΔY|% or Chroma only |
| RGB Cube view (chartCubeView, in meterCubeViewWrap) | canvas 3D scatter 640x480 (shown 600x450) | Shown only for lattice/cube series. Axes are signal R/G/B, with cube corners labelled R/G/B/W | meterDrawCubeViewNow: lattice nodes at their signal RGB, in the patch colour. Hollow square = not measured, filled = measured. Footer "N nodes · M measured · filled = measured". Drag rotates, wheel zooms, double-click resets | Done | Shown for full N^3 lattice series: nodes coloured by signal, filled = measured, hollow = pending, cube edges and R/G/B/W corner labels, live during a run, click to focus. |
| Cube expand button (chartCubeExpandBtn) | button | Toggle | meterToggleChartExpand('cube'): full width / collapse | Done | Expand button on the cube card toggles full width / collapse. |
| CIE chart (chartCIE) | canvas scatter 640x600 (shown 450 px tall) | X/Y: chromaticity coordinates per mode (x,y default). Auto-framed on the gamut, with a grid. Wheel zoom, drag pan, double-click reset; zoom text "n.n× · wheel zoom · drag pan · dbl-click reset" | drawCIEChart: locus, target gamut triangle, D65 dot, target squares (stroked in the target colour), dashed target→measured connector, measured dots filled in the measured colour, ΔY rings (green <1, orange <3, red beyond; ▲ brighter / ▼ dimmer). Corner label: gamut name, "Ring = \|ΔY\|%" or "Chroma only". Zoomed inset top-right for the focused patch (hidden on phones). MacLeod-Boynton full-locus inset when zoomed | Done | CIE 1931 xy or 1976 u′v′ (header choice), auto-framed with a round-step grid, wheel zoom about the pointer, drag pan, double-click reset, zoom text; locus fill, target gamut, white point, target squares, dashed target→measured lines, measured dots, ΔY rings, corner label, zoomed inset for the focused patch |
| CIE hover / click | tooltip / click | - | Tooltip: name, Target (x,y), Measured (x,y), Δx Δy, Target Y, Measured Y, ΔY cd/m² (%). Click selects the patch (meterSelectPatchFromInteraction, pin) | Done | Tooltip: name, target and measured xy, Δx Δy, target/measured Y and ΔY cd/m² (%). Click selects the patch |
| CIE expand button (chartCIEExpandBtn) | button | Toggle | meterToggleChartExpand('cie') | Done | ⤢ in the CIE header: full width of the chart row (ΔE bars hidden) / collapse |
| RGB bars (meterRGBCanvasColor) | canvas vertical bars 180x450 | Half-range at least 5 %, headroom 1.6x | drawDeltaBarsVertical: live R/G/B % (glowing rounded bars) + a ΔE bar coloured by threshold, for the selected or live colour reading | Done | Live panel, colour patches: R/G/B balance against the target (ColorPatchBalance, a port of the WebUI maths: chroma only or with luminance per the Include luminance option) plus a ΔE bar coloured by threshold. Same autoscale (at least 5, headroom 1.6). Plain bars, no glow |
| xyY bars (meterXYYCanvasColor) | canvas vertical bars 180x450 | Half-range at least 5 | Bars x (#f4b) and y (#fd4) = Δ·1000 shown as 100+Δ %. Y (#8df) = luminance error % vs the target (colour series: relative to the target Y; greyscale: relative to the peak) | Done | Beside the RGB bars: x, y as 100+Δ·1000 and Y as 100+ΔY % of the target Y, in the WebUI colours |
| Colour reading detail (colorReadingDetail / colorDetailContent) | info panel 205x450 | Placeholder "Select a color to see details" | Name with swatch, Target vs Measured colour swatches, then a table: Wire RGB (exact emitted codes), Target/Measured x, Target/Measured y, Target Y, Measured Y, ΔY cd/m², ΔY %, Δx, Δy, ΔE (+Y). Colour-coded | Done | The live panel holds the detail: Target/Measured swatches, Wire RGB with bit depth and range, measured/target/deviation of Y, x, y, u′v′ and CCT, ΔY cd/m² and %, ΔE badge coloured by threshold. Clicking a thumbnail or chart point shows that patch |

#### Colour ΔE section (meterColorDeltaESection)
| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Colour ΔE label (chartColorDELabel) | dynamic text | "<form> (Color Accuracy, Chroma Only)" or "<form> (Color Accuracy + Luminance[, separated])" | - | Done in TPGC | |
| Include luminance error (meterColorIncludeLumError) | checkbox | Default off | meterOnColorIncludeLumChange(): Off = chroma-only ΔE (target Y matched to measured; colour ref mode 'absolute'). On = full ΔE with luminance (mode 'eotf'), ΔY rings in 2D/3D CIE, ΔY stems in 3D. Clears the dE cache and redraws | Done in TPGC | Analysis card. |
| Separate Luminance Error (meterColorSeparateLumError) | checkbox | Default off. Visible only when Include luminance error is on | Splits each colour ΔE bar into a chroma base and a luminance cap | Done | Analysis card, shown with Include luminance error: colour ΔE bars split the same way; title "(Color Accuracy + Luminance, separated)". Saved |
| Color ΔE (meterColorDeltaEForm) | select | de2000=ΔE2000 (default, first); de94=ΔE94; de76lab=ΔE76 (Lab); deluv76=ΔE76 (Luv); decmc=ΔE CMC(1:1); de2000_jnd=ΔE2000 JND; deitp=ΔE ITP | meterOnGreyRefChange(): formula for colour and saturation-sweep ΔE | Done in TPGC | Analysis card. |
| Colour ΔE chart (chartColorDE) | canvas bar chart 800x180 | X: one category per patch name in series order (rotated labels; white reference excluded). Y: ΔE 0..max(2, ceil(max·1.2 to 0.5)), top-zoomable | drawColorDeltaE2000Chart: bars coloured <1 green, <3 orange, else red, value above. Dashed dE 1/3 lines. "Min / Avg / Max" summary. Hover tooltip and click-to-select (colorChartHandleClick) | Done in TPGC | Bars with values, threshold guides, target and measured swatches under each bar, average and max. TPGC working tree (uncommitted): per-patch ΔE bar chart with 1 and 3 guides; single ΔE formula |

#### Series Averages table (colorSeriesAveragesWrap; colour and saturation series, hidden for lattice)
| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Series Averages table (colorSeriesAveragesTable) | table | Columns: Group, n, Avg Δx, Avg Δy (headers follow the chart axis, e.g. Δu′), Avg Y cd/m², Avg ΔE, Max ΔE | drawColorSeriesAverages: one row per group (saturation sweeps grouped by colour, otherwise by name); mean of \|Δx\|, \|Δy\|, Y and ΔE | Done | Averages tab under the colour charts; Δx/Δy headers stay xy (no u′v′ chart view yet) |

#### Color Readings table (colorReadingsTableWrap)
| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Color Readings table (colorReadingsTable) | table, rows clickable | Columns: Color (swatch + name), Tgt x, x, Tgt y, y, Tgt Y, Y cd/m², Δx, Δy, ΔE 2000 (the last header follows the selected form; x/y headers follow the axis). Footer row "Average" ΔE | drawColorReadingsTable: Δx/Δy coloured green <0.005, orange <0.01, red beyond; ΔE coloured by threshold. Row click → colorTableRowClick → selects the patch. The selected row is highlighted | Done in TPGC | Results table: swatches, Y, x, y, targets, Y error, ΔE coloured by threshold. TPGC readings table has patch, cd/m², x, y, CCT, XYZ but no targets, deltas or ΔE |

#### Export / Report row (meterExportRow, shown once there are readings)
| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Export CSV | button | Asks for a file name (default "pgenerator_measurements.csv") | meterExportCSV(): builds the file in the browser and downloads it (no API). Needs a 100 % white reading. Black/white refs are added if missing. Columns: Step, Name, IRE, R_code, G_code, B_code, X, Y, Z, x, y, Luminance, CCT, Gamma, R_bal, G_bal, B_bal, dEuv, dEuv_wY, dE2000, dE2000_wY, dEITP, dEITP_wY (each dE without and with luminance). Detects the code range (full/limited) and bit depth (8/10/12-bit) | Done in TPGC | Same columns as the WebUI export (codes, XYZ, xy, CCT, gamma, balance, dEuv/dE2000/dEITP with and without Y). |
| Generate Report | button | - | meterOpenReportDialog(): opens the report modal | Done | Generate report... button beside Export CSV; enabled once a series has been measured this session |

#### Generate Measurement Report modal (meterReportOverlay)
| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Include Series Data (meterReportSeriesList) | checkbox list (built dynamically) | One checkbox per series, all checked by default: greyscale-2=Greyscale 2pt; greyscale-100=Greyscale 101pt; greyscale-21=Greyscale 21pt (label varies); greyscale-30=Greyscale HDR 30pt; greyscale-26=Greyscale 26pt (label varies); greyscale-11=Greyscale 11pt; colors-29=HCFR ColorChecker; colors-30=ColorChecker; saturations-24=Sat Sweep; saturations-25=HCFR Constant Luminance Sat Sweep | Each row shows "N readings" or "No data yet" from the cached series snapshots | Done | One checkbox per series measured this session (all checked), with "N readings · time" |
| Output Format | radio | html=HTML (default); pdf=PDF | - | Done | HTML (default) / PDF radio buttons, plus "Open the report when it is saved" |
| Close / Cancel | buttons | - | meterCloseReportDialog() | Done | Cancel |
| Generate (meterReportGenerateBtn) | button | Asks for a file name (default "pgenerator_measurement_report.html" or ".pdf") | meterGenerateReport(): for each chosen series it restores that series and re-renders. Builds a self-contained HTML document with summary cards (greyscale: Average ΔE (excl. 0%), Peak Luminance, Black Level, Contrast Ratio, Average CCT; colour: Peak Luminance, Readings) and chart images (PNG from the canvases): Two-point Low/High RGB Balance, RGB Balance (max ±%), ΔE (max), Gamma (avg), EOTF and Luminance (peak), the Greyscale Measurements table (Patch, Y cd/m², x, y, CCT, Gamma, R%, G%, B%, ΔE), CIE 1931 Chromaticity, Colour ΔE, Series Averages and Color Readings tables. HTML is downloaded. PDF opens a new window and calls print() (needs pop-ups). Error: "No reportable series data found" | Done | Save picker (tpgc_measurement_report.html/.pdf). Same summary cards, charts (drawn by the page chart controls), greyscale table, CIE 1931, colour ΔE, Series Averages and Colour Readings tables. PDF printed by headless Edge/Chrome, no pop-up needed. Same "No reportable series data found." error. Unlike the WebUI, TPGC does not re-score each series at report time: a section keeps the scores from when its series was last on the charts, and its subtitle names what they were scored with (ΔE formula and reference, RGB balance formula, Grey World, EOTF, gamut, white point). The series list holds the current session only (cleared by New session, Clear chart data, Open and Continue) |

#### Shared chart chrome
| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Scroll-synced chart strips (.meter-scroll-sync) | layout | Dense ladders (e.g. 101 pt) widen the canvases | meterUpdateGreyscaleChartScrollLayout: horizontal scroll kept in sync across RGB/ΔE/Gamma/EOTF/Luminance | Done | Greyscale ladders over 33 steps widen the four charts (14 px per step); scrolling one scrolls the others to the same offset, and the live or focused step is scrolled into view during a run. |
| Theme colours | CSS vars | --chart-bg, --chart-annotation, --chart-label, --chart-eotf-measured, --chart-gamut-line, --accent | All canvases read pgThemeColor; the light theme changes CIE marker strokes | Done in TPGC | Shared chart theme matching the application theme. |
| Hidden anchor (meterBuild3dLutCieHome) | hidden span | - | Placeholder used when the 3D LUT builder borrows the CIE chart | N/A (Pi only) | Internal layout anchor, not a user control; nothing to port |

### 3c. LG Auto Cal wizard

The LG Auto Cal wizard is a full-screen overlay (`meterAutoCalOverlay`) opened from the Calibration card's Auto Cal and Full Auto Cal buttons. Steps appear one at a time in the same card. Run endpoints: greyscale POST /api/meter/lg-autocal (status GET /api/meter/lg-autocal/status, stop POST /api/meter/lg-autocal/stop); 3D LUT POST /api/meter/lg-3d-autocal/start (status, stop, retry-upload); session bracket POST /api/lg/autocal/run/begin and /end; Full Auto Cal report state /api/meter/full-autocal/report-state. TPGC: the greyscale wizard is in CalibrationPageViewModel.GreyAutoCal.cs over Tpgc.Lg.Calibration.Greyscale (ladders, solver, DPG curve) and LgCalibrationSession (uploads).

#### LG Auto Cal wizard (`meterAutoCalOverlay`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Status line `meterAutoCalStatusText` | Status text | "Preparing...", then step/progress text | Local, from the status polls | Done in TPGC | Status line under the step title, red on error; live point, attempt, reading and ΔE during the run |
| Use case step `meterAutoCalUseCase` | Radio group | pc=PC Monitor (RGB, Full 0-255, 10-bit); tv=TV / Movies (YCbCr 4:4:4, Limited 16-235 with super-white to 254, 10-bit); console=Game Console (RGB, Full, 10-bit); keep=Keep current output settings (default) | Sets the output format the calibration is built on (POST /api/config when not "keep"); HDR10 note recommends YCbCr 4:4:4 Limited | Done in TPGC | Four radios; anything but Keep writes colour format, range and 10-bit to the PGenerator and waits for the output to settle; HDR10 note shown |
| Gamma target step `meterAutoCalGammaTarget` | Radio group | bt1886=BT.1886 (pure 2.4 on OLED); 2.2=Gamma 2.2; srgb=sRGB | Sets the greyscale target and the verification grading gamma (SDR only; HDR target fixed) | Done in TPGC | BT.1886 / 2.2 / sRGB radios, SDR only; HDR skips the step |
| Panel technology `meterAutoCalDisplayTypeSelect` | Dropdown (dynamic) | Panel technologies from the display-type list (drives WRGB white-subpixel compensation and the spotread refresh flag) | Saved with the meter settings | Done in TPGC | Panel technology and meter correction are one list in TPGC (the Correction choices); OLED sets a 10% window with 45/5/5/25 insertion, LCD/QNED a 10% APL pattern; saved with the settings |
| Meter profile (CCSS) `meterAutoCalCcssProfile` | Dropdown | custom_editor=CCSS Editor...; ""=Auto (technology default) (default); then library profiles | Correction used for the run | Done in TPGC | Covered by the same Correction list as the panel technology (technology defaults plus the CCSS library) |
| Display type summary | Text | What the choice means | Local | Done in TPGC | Text under the list says what the choice sets (window, insertion, OLED or LCD handling) |
| Picture mode reset required (disclaimer) | Step box + Reset button | | Reset: POST /api/lg/autocal/run/begin (resets the active picture mode and greyscale DDC state) | Done in TPGC | Reset step: picture mode reset, white balance zeroed (SDR), Brightness 50 / Contrast 85, identity colour matrix, 3D LUT reset and an identity 1D LUT, all before Continue is enabled |
| Luminance setup: live 100 % white | Big readout + bar | "<n> cd/m²", fill bar | Continuous meter read of 100 % white | Done in TPGC | SDR: 100% white shown (940/235 or full code), continuous reads, big cd/m² readout and a bar with an auto-growing scale |
| Panel light `meterAutoCalPanelLightRange` / `Input` | Slider + number | 0-100, step 1; label "OLED pixel brightness" or "Backlight" by panel | Writes the TV setting via POST /api/lg/picture-settings/set, then re-reads white | Done in TPGC | Slider + number box, labelled OLED Pixel Brightness or Backlight from the TV's controls; writes are debounced and the next read waits for them; read-only or missing controls are reported. Panel-light writes carry no dimension and, when refused, walk the reference route ladder (bridge with dimension, bridge with mode dimension, bridge plain, scoped settings, scoped bridge); a route counts only when a plain re-read shows the value, and the working route is remembered for the session |
| Confirm step: description and summary | Text | Target peak, gamma, derived 109 % point | Local | Done in TPGC | Workflow text plus the setup luminance and panel light |
| Target ΔE `meterAutoCalTarget` | Number | default 0.5; 0.1-10; step 0.1 | Convergence target for greyscale iterations | Done in TPGC | 0.1-10, step 0.1, default 0.5 |
| Dark Detail `meterAutoCalDarkDetailEnabled` | Checkbox | default off | Adds dark-end filler patches (about +20 min) | Done in TPGC | Options step; adds the SDR and HDR filler points |
| Full Auto Cal confirm: stages | Text list | 1 Greyscale (top/body, then shadows low-to-high); 2 colour-only 3D LUT with probe-gated upload; 3 optional cleanup | Info | Done in TPGC | Numbered stage list per signal (SDR, HDR10, DV) under the lead line |
| Calibrate into (picture mode) `meterFullAutoCalPictureMode` | Dropdown (dynamic) | ""=Select mode, then the calibratable LG picture modes for the current signal (SDR/HDR10/HLG/DV) | Selects the picture mode to calibrate | Done in TPGC | The TV's calibratable modes for the signal (same token rule), current mode preselected; Continue switches the TV with readback and stops when a reporting TV did not switch; no-mode hint per signal |
| "The TV is set to this picture mode" `meterFullAutoCalPictureModeConfirm` | Checkbox (shown when the mode cannot be read back) | default off | Must be ticked to continue | Done in TPGC | Shown when the TV cannot report its mode (profile flag, else 2016-2021 OLED model rule); Continue stays disabled until ticked |
| Calibration level `meterFullAutoCalLevel` | Dropdown | fast=Fast; standard=Standard (default); thorough=Thorough; advanced=Advanced (Dolby Vision: Standard and Thorough only) | Sets Dark Detail, the Shadow Fix and the 3D LUT builder. Standard fine tunes the matrix LUT with 36 (SDR) or 50 (HDR10) colours and adds the Shadow Fix in HDR10; Thorough adds Dark Detail and measures 96 or 93 colours. Advanced shows the options below | Done in TPGC | Same levels and texts; the last level is remembered and shared with the 3D LUT AutoCal dialog |
| Dark Detail (Full) `meterFullAutoCalDarkDetailEnabled` | Checkbox (Advanced only) | default off | As above | Done in TPGC | Feeds the greyscale ladder of the Full run |
| Tone Mapping Shadow Fix `meterFullAutoCalShadowFixEnabled` | Checkbox (HDR only, Advanced only) | default off | Measures the greys from 5% to the roll-off with tone mapping on and corrects the curve in either direction (about +5 min) | Done in TPGC | HDR10 only, default off; runs the Shadow Fix after the 3D LUT and tone map |
| 3D LUT profiling `meterFullAutoCalProfilingMethod`, HDR10 builder `meterFullAutoCalHdrBuilder` | Dropdown (Advanced only) | finetune=Matrix + Fine tune (default); thorough=Matrix + Thorough fine tune; matrix=Matrix only (5 patches); SDR also: skeleton=Skeleton WRGB (45 patches); hybrid3=Hybrid 3³ (63 patches); hybrid5=Hybrid 5³ (161 patches); hybrid9=Hybrid 9³ (765 patches); lattice=Lattice series... (N³ only) | Chooses the profiling set; upload size 17³ or 33³ set by TV model | Done in TPGC | SDR only: Matrix, Skeleton WRGB, Hybrid 3³ (default), 5³, 9³, Lattice series; remembered; HDR10 forced to matrix; hint names the TV's 17³/33³ upload size |
| Lattice series `meterFullAutoCalLatticeSeries` | Dropdown (shown for lattice) | Saved lattice series | | Done in TPGC | Second list shown for Lattice: the 3D LUT page's built-in and custom cube series |
| Progress bar `meterAutoCalProgressFill` | Progress bar | 0-100 % | From status polls | Done in TPGC | Progress bar by point during the run |
| Results: summary, duration, worst patch | Text | Average/max ΔE, run time, worst point | From the final status | Done in TPGC | Result summary (average and max ΔE ITP with the worst point, white and black), run time, and a per-point table (Y, target, ΔE coloured pass/fail, attempts); HDR10 offers the tone-map upload |
| Apply to All Inputs (next step) | Button | | `lgApplyAllInputsNow()` -> POST /api/lg/picture-settings/apply-all-inputs | Done in TPGC | Next-step note with the button after a Full run; inline status from the TV's answer |
| 3D LUT not committed: detail + Retry upload | Panel + buttons | Retry upload; Close | POST /api/meter/lg-3d-autocal/retry-upload | Done in TPGC | Shown when the 3D upload was not verified: detail text, Retry upload (the exact solved payload) and Close |
| Back / Cancel / Reset / Continue (per step) / Start / Skip Pre-Cal | Buttons | Shown per step | Advance the wizard; Start launches the run; Skip Pre-Cal skips the pre-calibration read | Done in TPGC | Per-step footer buttons including ▶ Measure Pre-Cal / Skip Pre-Cal; ■ Stop cancels |
| Generate Post-Cal Report | Button | | Runs the post-cal verification series and builds the report | Done in TPGC | Ends calibration mode (3 tries), reads Greyscale 21pt, ColorChecker and Sat Sweep, then writes one HTML report with the Pre-Cal (or the skipped notice) and Post-Cal sections and opens it. The Pre-Cal run ids, signal and time are kept in full-autocal-precal.json in the data folder (48 h, same signal only), so after a restart mid-run the Pre-Cal step says a saved Pre-Cal exists, Skip Pre-Cal keeps it, and the report rebuilds the before side from those runs with a notice; the file is removed once the report is written |
| Stop `meterAutoCalStopOverlayBtn` | Button | | POST /api/meter/lg-autocal/stop (or 3D stop) then /api/lg/autocal/run/end | Done in TPGC | ■ Stop cancels the luminance loop or the run; the run ends calibration mode without committing |

## 4. Automation

The Automation workspace (card `#automationCard`, desktop workspace "automation") runs batches ("queues") of LG TV calibration jobs end to end. Markup is in webui-automation.html, behaviour in webui-automation.js, endpoints under `/api/automation/*` in webui.pm (runner, plan, ETA and launch logic in PGAutomation*.pm). The workspace only appears while an LG TV is connected or a run is live. TPGC will not have an Automation workflow: the owner decided on 2026-12-04 that batch automation stays on the PGenerator and is not ported to the Windows application, so every row here is marked N/A (not planned). The Notes column keeps the page an item would have gone to, for reference. Engines: Tpgc.Calibration (series builder, runner, sessions) and Tpgc.Lg (calibration session, 1D/3D LUT upload, DV config, capability database, picture modes) cover parts of this, but no UI exposes them.

### Card header, notices, progress box and activity log

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Automation state badge (`pgAutomationState`) | Status badge | Idle (default); Checking; Starting; Running; Paused; Stopping; Completing; Interrupted; Complete; Complete with warnings; Stopped; Failed; Blocked | Shows the run status from the `GET /api/automation/runs/current` poll (about every 2 s). Colours: green = complete; accent = active; orange = paused, interrupted or complete with warnings; red = failed or blocked | N/A (not planned) | Calibration page. TPGC shows only a series status line |
| Intro text | Static text | "Configure each TV setup, then run the batch in order. Every item keeps its own results." | Static | N/A (not planned) | Calibration page |
| Notice banner (`pgAutomationNotice`) | Status/alert box | Hidden when empty. Levels: info (grey), warning (orange), error (red) | Shows the result of the last action. Info notices clear on the next status change after 5 s, or after 2 min when idle | N/A (not planned) | Calibration page |
| Progress box: title and message | Status block | Title examples: "Job N of M: name · status"; "Checking the whole queue"; "Last readiness check passed / did not pass"; "Last batch <status> · <queue>" | Built from the run's `active_item`, `operation_progress.message`, `worker_status.message` and the latest runner log entry | N/A (not planned) | Calibration page. TPGC has a progress bar for one series only, with no batch title or stage message |
| Progress box: stage progress bar | Progress bar | value = stage_completed, max = stage_total. Unit is patches, checks or steps | Label shows the stage name (for example Initial checks, Before readings, Calibrating the 1D LUT, 3D LUT profiling, Dolby Vision profiling, Applying TV settings, Setting 100% white luminance) and "N of M <unit>", or the held state (Paused, Interrupted, Stopped, Failed, Status unavailable) | N/A (not planned) | Calibration page. TPGC has one progress bar for a series |
| Progress box: whole-queue bar | Thin progress bar | Fraction = progress.completed / progress.total (stages) | "Whole queue · N of M stages" | N/A (not planned) | Calibration page |
| Readout: elapsed | Numeric readout | Whole-minute clock, "Xh MMm" or "Mm" | Time since run (or check) created. Updates every 1 s, but the text changes once a minute | N/A (not planned) | Calibration page |
| Readout: this stage | Numeric readout | Whole-minute clock | Time since `stage_started_at` | N/A (not planned) | Calibration page |
| Readout: ETA for job (or checks) left | Numeric readout | Range text rounded outward, for example "5–10 min" or "1–1.5 h". Minimum 1 min. Steps are 1, 5 or 30 min. Label suffixes: estimating / paused / updating / waiting for the runner / timed stages only | Comes from server `run.time_estimate` (PGAutomationETA): job_remaining_seconds and `ranges.job.low/high`, counted down locally. Becomes "updating" when stale (>180 s) | N/A (not planned) | Calibration page. ETA model is server-side |
| Readout: whole batch left | Numeric readout | Same range format. "timed stages only" means the figure is a floor | Uses time_estimate.batch_known_seconds and batch_unknown_stages | N/A (not planned) | Calibration page |
| Live connection indicator | Dot + text | Live (green pulse); Updates delayed (orange; poll late or heartbeat >60 s); Connection lost (red; 3 missed polls) | Health of the browser poll and runner heartbeat | N/A (not planned) | Calibration page. For a local runner this becomes runner-alive state |
| Jobs complete / checked count | Text | "N of M jobs complete" or "N of M jobs checked" | Counted from run items | N/A (not planned) | Calibration page |
| ETA note | Text | For example "Batch estimate covers X of Y remaining stages"; "Estimates adjusted to this run's measured progress"; "Starting estimates use recorded calibration timings"; "Estimates use timings from similar jobs" | From time_estimate flags | N/A (not planned) | Calibration page |
| Problems / warnings disclosure | Details list | Open by default when there are errors. Items are levelled error (red), warning (orange) or note (grey) | Run failure, item failures, item warnings, heartbeat-lost warning, readiness issues. Includes a "Technical details" JSON block | N/A (not planned) | Calibration page |
| Recorded warnings disclosure | Details list | "N recorded warnings" | Unique run and item warnings | N/A (not planned) | Calibration page |
| Clear last batch / Clear last check | Button | Shown only when the last run is terminal | `POST /api/automation/runs/{id}/control/clear` | N/A (not planned) | Calibration page |
| Dismiss previous check | Button | Shown for a saved readiness result (ready, blocked, failed or interrupted) | `POST /api/automation/readiness/dismiss` {request_id}. Does not bypass future checks | N/A (not planned) | Calibration page |
| Activity log (`pgAutomationActivity`) | Collapsible log panel | Closed by default. Height 240 px, monospace. Shows up to 500 entries | Each entry: time · source (Runner / Observed in browser / Activity) · Job N · message, coloured by level (error, warning, note, info, ok). Data comes from `activity.entries` in runs/current (incremental cursor). In History the log shows that run's saved activity | N/A (not planned) | Calibration page |
| Activity log entry count | Text | "· N entries" | Count | N/A (not planned) | Calibration page |
| Log context label | Text | Queue name, or "Startup checks and batch output". Prefixed "History · " for saved runs | Static/derived | N/A (not planned) | Calibration page |
| Jump to latest | Button | n/a | Opens the log, scrolls to the end and turns follow on (local) | N/A (not planned) | Calibration page |
| Follow state | Text | "Following latest" / "Scroll paused". Scrolling up pauses follow | Local | N/A (not planned) | Calibration page |
| Log limit note | Text | Explains the cap of 500 entries and 64 KiB of runner output; the full log stays saved with the run | Static/derived | N/A (not planned) | Calibration page |
| View tabs | Tab strip | Queue (shows job count; default); Saved Recipes; Live Run; History. Arrow keys, Home and End switch tabs | Switches panel. History refreshes the lists; Live Run triggers a poll | N/A (not planned) | Calibration page (sub-tabs) |

### Queue tab

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Selected queue | Dropdown | "<draft name> · N jobs" (unsaved draft, shown only when the draft has no saved queue); reference-settings = "Reference settings · 6 jobs" (built in); saved:<id> = "<name> · N jobs[ · unsaved]" for each saved queue | Loads the chosen queue into the draft. Asks for confirmation if the draft has unsaved edits. Saved list comes from `GET /api/automation/queues`. The draft is kept in browser localStorage `pgen.automation.queueDraft` | N/A (not planned) | Calibration page. A TPGC equivalent would store queues in its data folder |
| + New queue | Button | n/a | Opens the Queue name dialog (new empty queue) | N/A (not planned) | Calibration page |
| Delete queue | Button | Disabled for an unsaved draft or the Reference queue (tooltip gives the reason) | Confirm, then `POST /api/automation/queues/delete` {id} | N/A (not planned) | Calibration page |
| When the batch finishes | Dropdown | restore-original = Restore original signal and picture mode where readable (default); keep-last = Leave the final calibrated mode selected | Stored as `queue.finish_policy`. Temporary protection settings are restored in both cases | N/A (not planned) | LG Display page (TV state) |
| Run queue | Primary button | Disabled while a run is occupied, checks are running or a start is pending. Text changes to "Checking and Starting…" | `POST /api/automation/runs/start` {queue, request_id} (timeout 300 s). Rechecks every job, then calibrates. Switches to Live Run | N/A (not planned) | Calibration page. Engine exists (Tpgc.Calibration runner) but has no queue concept |
| Check Readiness | Button | Confirm dialog: "Check all jobs" | `POST /api/automation/readiness` {scope:'queue', confirm_mode_switches:true, items, queue_name, request_id}. Switches signals and picture modes temporarily, then restores them. No calibration. May create a preflight-only run | N/A (not planned) | LG Display page (compatibility) + Calibration page |
| Save Pending Changes | Primary button | Visible only while editing a live run's pending jobs | `POST /api/automation/runs/{id}/edit` {first_pending, items} | N/A (not planned) | Calibration page |
| Action blocker note | Text + "Open Live Run" button | Hidden unless blocked | Reasons: cleanup required, checks in progress, previous batch still active, start pending | N/A (not planned) | Calibration page |
| Readiness results (`pgAutomationReadiness`) | Grouped check list | Summary line "N checks · X failed · Y to check · Z manual". Groups: Equipment and queue, then Job N · name | Each failed or warning check is listed with its stage label and message. Opens automatically when errors exist. Shows a notice if the result belongs to a different queue | N/A (not planned) | LG Display page + Calibration page |
| Explanatory text | Static | Explains that Run queue is the only action that calibrates | Static | N/A (not planned) | Calibration page |
| Jobs heading | Text | "N jobs in <queue name>" plus save state: Not saved yet / Saved queue / Unsaved changes / Reference settings · copy this queue to make your own / Reference copy · unsaved changes / Editing pending jobs | Derived | N/A (not planned) | Calibration page |
| Save queue / Save changes / Copy queue | Button | The label depends on state. Disabled when the queue is saved and unchanged, or when editing a run | `POST /api/automation/queues` {queue}. New and Reference queues open the name dialog first | N/A (not planned) | Calibration page |
| Queue options → Rename | Menu button | n/a | Opens the name dialog, then `POST /api/automation/queues` | N/A (not planned) | Calibration page |
| Queue options → Save a copy | Menu button | n/a | Opens the name dialog, then `POST /api/automation/queues` (new id) | N/A (not planned) | Calibration page |
| Queue options → Discard changes | Menu button | Disabled for an unsaved draft | Reloads the selected saved queue (local) | N/A (not planned) | Calibration page |
| Queue context | Text + "Stop editing" button | Shown while editing a live run's pending items | "Editing pending items for <run id>. Active and completed items are locked." Stop editing releases the binding | N/A (not planned) | Calibration page |
| Reorder status | Text | e.g. "<job> moved to job N." | Local | N/A (not planned) | Calibration page |
| Job row | List row | Shows: number badge, ⠿ drag handle (pointer drag; Arrow Up/Down moves the job), name, drift badge, summary ("SDR · Filmmaker" plus steps such as "Before readings → 1D LUT + hybrid3 3D LUT → After readings"), and a "Settings and targets" disclosure (pills plus targets and TV settings list) | Locked rows (already run in a live batch) show their status instead of actions | N/A (not planned) | Calibration page |
| Drift badge | Pill (orange) | "Differs from recipe/reference · N fields". Tooltip lists field: was → now | Compares the job against its source recipe or reference template, field by field (picture_mode, signal, gamma, gamut, ΔE target and formula, colour format, bpc, range, patch size, delay, settle, display type, observer, white xy, panel-light policy and value, panel protection, calibration method/profile/lattice/cube size, and so on) | N/A (not planned) | Calibration page |
| Job → Configure | Button | n/a | Opens the item editor for this job | N/A (not planned) | Calibration page |
| Job → More → Move up / Move down | Menu buttons | Disabled at the ends or next to locked jobs | Reorders (local draft) | N/A (not planned) | Calibration page |
| Job → More → Duplicate job | Menu button | n/a | Inserts a "(copy)" below | N/A (not planned) | Calibration page |
| Job → More → Remove job | Menu button | n/a | Removes the job (local draft) | N/A (not planned) | Calibration page |
| Empty state | Text | "No jobs in this queue" | Static | N/A (not planned) | Calibration page |
| + Add job | Primary button | n/a | Opens the item editor with new-job defaults (see editor) | N/A (not planned) | Calibration page |
| Add from saved recipe → Saved recipe | Dropdown | "" = Choose a saved recipe… (default); one option per saved recipe name | Picks a recipe | N/A (not planned) | Calibration page |
| Add from saved recipe → Add job | Button | Shows an error if no recipe is chosen | Appends a snapshot of the recipe, stamped with source_recipe | N/A (not planned) | Calibration page |
| Footer note | Static | "Later items in the same picture mode replace its settings and calibration…" | Static | N/A (not planned) | LG Display page |

### Built-in "Reference settings" queue (preset)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Reference queue jobs | Preset (6 jobs) | dv-filmmaker = Dolby Vision Filmmaker (dolbyVisionFilmMaker); dv-cinema = Dolby Vision Cinema Home (dolbyVisionCinemaBright); hdr-filmmaker = HDR10 Filmmaker (hdrFilmMaker); hdr-cinema = HDR10 Cinema (hdrCinema); sdr-filmmaker = SDR Filmmaker (filmMaker); sdr-cinema = SDR Cinema (cinema) | Built locally by `pgAutomationReferenceItems` (template reference-settings-v5) | N/A (not planned) | LG Display page (picture presets) + Calibration page. Engine exists (Tpgc.Lg picture modes) |
| Reference per-job defaults | Preset values | Stages: AutoCal + Apply to All Inputs on; before/after readings off. Gamma: SDR Filmmaker BT.1886, SDR Cinema 2.2, HDR/DV ST 2084. Gamut: SDR BT.709, HDR/DV P3-D65. White D65 (0.3127, 0.3290). ΔE target 0.5, ΔE ITP. Method: SDR hybrid3 (with per-node residuals), HDR/DV matrix. Lattice 3, export cube 33. Dark detail on. Shadow fix on for HDR10. Panel light fixed: 95 (SDR Filmmaker) or 100. Display type WOLED (oled_generic), observer CIE 1931 2°. Delay 1000 ms, patch 10 %, settle 8 s. Low-light mode a, trigger 1. Pattern insertion: every 5 s for 5 s at 25 %, plus 1 s at 10 % after every patch. Output: DV RGB 8-bit Full; SDR/HDR YCbCr 4:4:4 10-bit Limited. Quality checks off (SDR limits avg 2, max 3) | Values copied into each job | N/A (not planned) | Calibration page |
| Reference TV picture pins | Preset values | brightness 50; contrast 85 (SDR) or 100; blackLevel auto; sharpness 0; color 50; tint 0; peakBrightness off (SDR) or high; dynamicContrast, dynamicColor, superResolution, noiseReduction, mpegNoiseReduction, smoothGradation, realCinema and energySaving all off; colorGamut auto (not DV); gamma follows target (SDR); hdrDynamicToneMapping off (HDR10); panel light (backlight / oledLight / oledPixelBrightness) 95 or 100 | Written to the TV per job | N/A (not planned) | LG Display page. Engine exists (Tpgc.Lg) |
| Reference manual checks / setup notes | Text | "TruMotion: verify Off in the TV menu" plus template notes (AI Brightness, Motion Eye Care, Near Black Detail 0, generator 1080p24, Pattern Delay 0.75 s, HDR metadata 1000/0.005/MaxCLL 1000/MaxFALL 400, DV transport Standard) | Shown in "Setup notes" | N/A (not planned) | LG Display page |

### Queue name dialog

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Title | Text | New queue / Rename / Save a copy | n/a | N/A (not planned) | Calibration page |
| Queue name | Text input | Required, max 120 chars. Default is the current name or "TV calibration queue" | n/a | N/A (not planned) | Calibration page |
| Help / error text | Text | n/a | Validation errors in red | N/A (not planned) | Calibration page |
| Cancel | Button | n/a | Closes (blocked while a save is in flight) | N/A (not planned) | Calibration page |
| Save queue | Primary submit | n/a | `POST /api/automation/queues` {queue} | N/A (not planned) | Calibration page |

### Saved Recipes tab

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| + New Recipe | Primary button | n/a | Opens the item editor in recipe mode ("Configure Saved Recipe", button "Save Recipe") | N/A (not planned) | Calibration page |
| Note | Static | "Editing a recipe does not change items already in a queue." | Static | N/A (not planned) | Calibration page |
| Recipe list | List | One row per recipe: name, pills and targets, TV settings. Empty: "No recipes saved yet…" | From `GET /api/automation/recipes` | N/A (not planned) | Calibration page |
| Recipe → Edit | Button | n/a | Opens the editor, then `POST /api/automation/recipes` {recipe} (keeps id) | N/A (not planned) | Calibration page |
| Recipe → Duplicate | Button | n/a | Opens the editor with a "(copy)" and no id, then saves as new | N/A (not planned) | Calibration page |
| Recipe → Delete | Button | Confirm "Delete recipe" | `POST /api/automation/recipes/delete` {id}. Queued copies remain | N/A (not planned) | Calibration page |

### Item editor dialog (Add Queue Item / Configure Item N / Configure Saved Recipe)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Title + Close | Text + button | Add Queue Item / Configure Item N / Configure Saved Recipe | Close cancels the edit | N/A (not planned) | Calibration page |
| Error box | Alert text | n/a | Validation and server errors | N/A (not planned) | Calibration page |
| Item name | Text input | Max 120 chars. Default is the picture-mode label (for example "SDR Filmmaker") and follows mode changes | Saved as item.name | N/A (not planned) | Calibration page |
| Signal format | Dropdown | sdr = SDR (default for new); hdr10 = HDR10; hlg = HLG; dv = Dolby Vision | Re-lists picture modes and applies signal defaults: gamma/gamut, method (HDR10 matrix, otherwise hybrid3), output (DV: RGB, Full, 8-bit; otherwise YCbCr 4:4:4, Limited, 10-bit). HLG turns AutoCal off | N/A (not planned) | Calibration page (TPGC has an HDR checkbox and HDR10 series only; no HLG or DV) |
| Picture mode | Dropdown | From the LG mode list for the signal (`lgPictureModesForSignal`). Fallbacks: SDR cinema, filmMaker, expert1, expert2; HDR10 hdrCinema, hdrFilmMaker; DV dolbyVisionCinemaBright, dolbyVisionFilmMaker. Default is the Filmmaker mode. After a compatibility check the list becomes the TV's catalogue, and modes not allowed for AutoCal get " — readings only" and are disabled while AutoCal is ticked | Re-applies reference picture defaults for the signal and mode; a per-mode draft is remembered | N/A (not planned) | LG Display page. Engine exists (Tpgc.Lg picture modes) |
| Mode eligibility note | Status text | e.g. "This mode is available for readings, not AutoCal." | From settings-plan calibration_mode contract | N/A (not planned) | LG Display page |
| TV compatibility panel | Status panel | States: Check required (default); Checking…; Checked; Checked — review limits; Check failed — action needed; Action needed. Detail text includes the TV model · signal · mode | Runs automatically when the editor opens and when signal or mode changes | N/A (not planned) | LG Display page. Engine exists (Tpgc.Lg capability database) |
| Check / Refresh / Retry TV compatibility | Button | Disabled while a check is running | `POST /api/automation/settings-plan` {signal_mode, picture_mode, settings} (60 s timeout). Returns automatic, manual and blocked keys, panel_light binding, and the calibration_mode contract | N/A (not planned) | LG Display page |
| Workflow help | Text | Depends on signal and stages. DV: "Before readings → reset greyscale → HDR greyscale / 1D LUT → Dolby Vision panel profile upload → after readings"; HLG: measurements only; no AutoCal: "Measurements only…" | Derived | N/A (not planned) | Calibration page |
| Before Readings | Checkbox (stage card) | Default off for new jobs and reference jobs | Stage pre_readings: measures the existing calibration with this item's settings | N/A (not planned) | Calibration page. Engine exists (series runner) |
| AutoCal | Checkbox (stage card) | Default as recipe (reference: on). Disabled and cleared for HLG | Stage calibration: greyscale (1D LUT), then a 3D LUT or DV panel profile | N/A (not planned) | Calibration page + LG Display page. Engine exists (Tpgc.Lg LUT upload) |
| Apply to All Inputs | Checkbox | Reference default on. Enabled only with AutoCal | Stage apply_all: copies the calibration to all TV inputs | N/A (not planned) | LG Display page |
| After Readings | Checkbox (stage card) | Default off | Stage post_readings: measures the result and checks quality limits | N/A (not planned) | Calibration page |
| Readings hint | Text | Shown when neither readings stage is ticked | Static | N/A (not planned) | Calibration page |
| Measurement Sweeps table | Checkbox grid | Rows: Greyscale · 21 points (greyscale-21); ColorChecker · 30 patches (colors-30); Saturation · 24 patches (saturations-24). Columns Before / After. All ticked by default. Shown only if a readings stage is ticked | Becomes pre_series / post_series. At least one sweep is required per enabled stage | N/A (not planned) | Calibration page. TPGC series combo has Greyscale 21, ColorChecker Classic and Saturation sweep as single runs |
| Switch off panel protection (TPC/GSR) while measuring | Checkbox | Default off | panel_protection.disable. Sent to 2020+ LG OLEDs only, with no readback; restored at the end | N/A (not planned) | LG Display page |
| Dark Detail | Checkbox | Reference default on. Shown only with AutoCal (not HLG) | calibration.dark_detail: extra shadow patches between greyscale points (about +20 min) | N/A (not planned) | Calibration page |
| Tone Mapping Shadow Fix | Checkbox | Shown and enabled only for HDR10 + AutoCal. Reference HDR10 default on | calibration.shadow_fix: measures and trims the 5–30 % shadow band after tone mapping (about +20 min) | N/A (not planned) | Calibration page (tone map) |
| 3D LUT profiling | Dropdown | hybrid3 = Hybrid 3³ · 63 patches (default SDR/DV); hybrid5 = Hybrid 5³ · 161 patches; hybrid9 = Hybrid 9³ · 765 patches; matrix = Matrix · 5 patches (forced for HDR10); skeleton = Skeleton · 45 patches; lattice = Lattice (volume only); ramp = Ramp (legacy recipe). Shown only for SDR + AutoCal | calibration.method / profile_source / lattice_size | N/A (not planned) | Calibration page (3D LUT). Engine exists (lattice/cube builder) |
| Lattice size | Dropdown | 3 = 3³ · 27 patches; 5 = 5³ · 125 patches (default); 9 = 9³ · 729 patches. Shown only when method = lattice | calibration.lattice_size | N/A (not planned) | Calibration page. Engine exists |
| LUT help | Text | Explains the chosen method (DV profile / HDR matrix / per-method text) | Derived | N/A (not planned) | Calibration page |
| How will this display be used? | Dropdown | keep = Keep this item's output settings; pc = PC Monitor · RGB Full, 10-bit; tv = TV / Movies · YCbCr 4:4:4 Limited, 10-bit (default for new jobs); console = Game Console · RGB Full, 10-bit. Section hidden for DV | Sets colour format, range and bit depth. For SDR it also sets gamma (tv: BT.1886, others: 2.2) | N/A (not planned) | Generator page (output format) / Calibration page |
| Panel technology | Dropdown | Copied from the meter card list. Measurement mode: non_refresh = Non-refresh display, refresh = Refresh display. OLED and emissive: oled = OLED, qdoled = QD-OLED, amoled = AMOLED, oled_generic = WOLED, plasma = Plasma, crt = CRT. LCD: lcd = LCD; lcd_ccfl, _ips, _pva, _tft = CCFL variants; lcd_wgccfl (+_ips/_pva/_tft) = Wide Gamut CCFL; lcd_wled (+variants) = White LED; lcd_rgbled (+variants) = RGB LED; lcd_rgphosphor (+variants) = RG Phosphor; lcd_pfsphosphor (+variants) = PFS Phosphor; lcd_gbled (+variants) = GB-R Phosphor. Projector: projector_ccss = DLP Projector; projector_rgb = DLP Projector, RGB Filter Wheel; projector_rgbw = DLP Projector, RGBW Filter Wheel; projector_rgbcmy = DLP Projector, RGBCMY Filter Wheel. Other: unknown = Unknown. Default: the meter card's current type (reference jobs: oled_generic; fallback lcd) | Resets patch window to 10 % and pattern insertion. OLED: on, interval 45 s (SDR) or 5 s (HDR), 5 s at 25 %, and for HDR also 1 s at 10 % after every patch. LCD: insertion off | N/A (not planned) | Calibration page. TPGC display-type combo has 7 types that auto-pick a CCSS |
| Meter profile (CCSS / CCMX) | Dropdown | "" = Auto (technology default) (default); none = No correction; plus each installed profile (copied from the meter card, excluding "Profile Editor…") | Stored as ccss_override for this item only | N/A (not planned) | Calibration page. TPGC auto-picks a CCSS per type with no manual override. Engine exists (Tpgc.Meters correction library) |
| Display help | Text | OLED or LCD conditioning summary | Derived | N/A (not planned) | Calibration page |
| Gamma / transfer function | Dropdown | bt1886 = BT.1886 (2.4) · TV / Movies (SDR default); 2.2 = Gamma 2.2 · PC / Console; srgb = sRGB · Desktop; 2.4 = Gamma 2.4; st2084 = ST 2084 (PQ) (HDR10/DV, locked); hlg = HLG (HLG, locked). Disabled for non-SDR | target_gamma. With SDR "gamma follows target", it also pins TV Gamma (2.2→medium, 2.4→high1, BT.1886→high2; sRGB is not pinned) | N/A (not planned) | Calibration page. TPGC targets are fixed (2.2 / PQ) |
| Target gamut | Dropdown | bt709 = BT.709 (SDR default); p3d65 = DCI-P3 / D65 (HDR/DV default); bt2020 = BT.2020 | target_gamut | N/A (not planned) | Calibration page |
| Gamma heading / help | Text | "Gamma Target" for SDR, otherwise "Calibration and Verification Targets", with explanatory text | Derived | N/A (not planned) | Calibration page |
| Target white x | Number input | Default 0.3127, min 0.01, max 0.9, step 0.0001 (inside "Target White Point" disclosure) | target_white.x. x + y must be < 1 | N/A (not planned) | Calibration page |
| Target white y | Number input | Default 0.3290, min 0.01, max 0.9, step 0.0001 | target_white.y | N/A (not planned) | Calibration page |
| Use TV Settings | Button | Text changes to "Reading Controls…" while reading | `POST /api/lg/picture-settings` {keys:[candidates, pictureMode], picture_mode, signal_mode, category:'picture', include_current_input:true}. Copies readable values and pins writable keys, then reruns settings-plan. Fails if the TV is in a different picture mode | N/A (not planned) | LG Display page. Engine exists (Tpgc.Lg) |
| Restore Reference Defaults | Button | n/a | Re-applies the reference picture defaults for the signal and mode (local), then reruns settings-plan | N/A (not planned) | LG Display page |
| Settings status | Text | "N picture controls pinned · …" | Derived | N/A (not planned) | LG Display page |
| Picture Controls — Defaults and Overrides | Disclosure with a grid of pin checkbox + input per control | Keys come from LG_DISPLAY_CONTROL_KEYS (see LG section), excluding panel-light aliases. hdrDynamicToneMapping is HDR10 only; colorGamut is not shown for DV; TV Gamma is SDR only (low = Gamma 1.9, medium = Gamma 2.2, high1 = Gamma 2.4, high2 = BT.1886). Each input is a select, number or text per control metadata. Unpinned inputs are disabled. Controls not available on the TV are disabled with a reason | Pinned values become item.settings. Number range is validated | N/A (not planned) | LG Display page. Engine exists (Tpgc.Lg) |
| Select All / Clear Selection | Buttons | Select All pins every control with a value | Local | N/A (not planned) | LG Display page |
| Manual settings list | Text | "Set <control> to <value> in the TV menu (<reason>)." Includes blocked controls and a non-writable panel light | From settings-plan manual and blocked lists. Saved as manual_checks | N/A (not planned) | LG Display page |
| Panel brightness policy | Radio pair | fixed = Fixed Backlight / OLED Brightness (default); target = Target 100% White Luminance (SDR + AutoCal only, and only if the panel control can be read back) | panel_light.policy | N/A (not planned) | LG Display page + Calibration page |
| TV-selected panel control | Status text | "Identifying TV…", or the bound control label (Backlight / OLED Light / OLED Pixel Brightness), with help text (readback confirmed / from matrix / target unavailable) | From settings-plan panel_light (wire_key, writable, target_available) | N/A (not planned) | LG Display page |
| Fixed backlight / OLED brightness | Slider + number input | 0–100, step 1. Default 80 for a new SDR job; reference jobs 95 or 100 | panel_light.fixed_value, also pinned to the panel key | N/A (not planned) | LG Display page |
| Setup 100% white luminance (cd/m²) | Number input | Default 100, min 1, max 10000. Shown only for the target policy | panel_light.target_luminance / target_luminance. The runner adjusts panel light to hit it before SDR AutoCal | N/A (not planned) | Calibration page |
| Luminance help | Text | Explains fixed vs target behaviour | Derived | N/A (not planned) | Calibration page |
| 1D LUT / greyscale target ΔE | Number input | Default 0.5, min 0.1, max 10, step 0.1. Shown only with AutoCal | calibration.target_delta_e | N/A (not planned) | Calibration page |
| ΔE formula | Dropdown | deitp = ΔE ITP (default); de2000 = ΔE2000 | delta_e_formula (also used by quality limits) | N/A (not planned) | Calibration page |
| Output color format | Dropdown | 0 = RGB; 1 = YCbCr 4:4:4 (new-job default); 2 = YCbCr 4:2:2. Disabled for DV (RGB). Inside the "Measurement Options" disclosure | color_format. Changing it resets the use case to "keep" | N/A (not planned) | Generator page |
| Patch window (%) | Number input | Default 10, min 1, max 100 | patch_size | N/A (not planned) | Calibration page. TPGC Settings page has a patch window size % |
| Patch delay (ms) | Number input | Default 1000, min 0, max 30000 | delay_ms | N/A (not planned) | Calibration page. TPGC Settings page has settle time ms |
| Mode settle time (seconds) | Number input | Default 8, min 0, max 600 | settle_seconds (wait after a signal or picture-mode switch) | N/A (not planned) | Calibration page |
| Signal range | Dropdown | 1 = Limited (new-job default); 2 = Full. DV is locked to Full | signal_range, pattern_signal_range, transport_signal_range and rgb_quant_range | N/A (not planned) | Generator page |
| Bit depth | Dropdown | 10 = 10 bit (default); 8 = 8 bit. DV is locked to 8 | max_bpc | N/A (not planned) | Generator page |
| Export cube size | Dropdown | 17 = 17³ (editor default); 33 = 33³ (reference). TV upload stays 17³ or 33³ depending on the TV model. Hidden for DV and HLG | calibration.solve_cube_size | N/A (not planned) | Calibration page (3D LUT). Engine exists |
| Per-Node Corrections | Checkbox | Default on. Shown for SDR + AutoCal with a non-matrix method | calibration.lattice_residuals | N/A (not planned) | Calibration page |
| Enable Quality Checks | Checkbox | Default off. Inside the "Post-Reading Quality Limits" disclosure, shown only with After Readings | quality.enabled | N/A (not planned) | Calibration page |
| Acceptance policy | Dropdown | audit = Audit only — retain existing workflow (default); enforce = Enforce before Apply to All Inputs | quality.policy. Enforce needs After Readings and checks enabled, and blocks Apply-all unless every sweep passes | N/A (not planned) | Calibration page |
| Quality limits table | Number inputs | Greyscale, ColorChecker and Saturation × Average ΔE (default 2) / Maximum ΔE (default 5). Min 0, step 0.1 | quality.limits[series].avg / .max | N/A (not planned) | Calibration page |
| Save button | Primary button | Label: Add to Queue / Save Item / Save Recipe. Disabled while saving, when the compatibility check failed, or when the mode is blocked for AutoCal | Validates the form. Queue mode updates the local draft. Recipe mode, or a ticked "Also Save as a Recipe", calls `POST /api/automation/recipes` {recipe} | N/A (not planned) | Calibration page |
| Also Save as a Recipe | Checkbox | Default off. Hidden in recipe mode | Also saves the item as a recipe | N/A (not planned) | Calibration page |
| Save help footer | Text | "Checking TV compatibility…" / "check failed…" / block message | Derived | N/A (not planned) | Calibration page |
| Cancel | Button | n/a | Closes the editor | N/A (not planned) | Calibration page |

### Live Run tab

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Pause After Stage | Button | Enabled only while running (not during a queue check or preflight-only run) | `POST /api/automation/runs/{id}/control/pause`. Pauses at the next stage boundary | N/A (not planned) | Calibration page |
| Resume | Primary button | Enabled when paused or interrupted, and cleanup is not required | `POST /api/automation/runs/{id}/control/resume`. If readiness fails, results are shown on the Queue tab | N/A (not planned) | Calibration page |
| Stop / Retry cleanup | Danger button | Enabled for active runs. Label becomes "Retry cleanup" when cleanup_required | `POST /api/automation/runs/{id}/control/stop` | N/A (not planned) | Calibration page. TPGC has Stop for a series only |
| Edit Pending Items | Button | n/a | `GET /api/automation/runs/{id}/edit` loads pending jobs into the Queue tab. Completed and active jobs are locked | N/A (not planned) | Calibration page |
| Run header | Text | "<queue> · <status>", "Job N of M · <stage label>", worker patch name "· step / total" | From runs/current | N/A (not planned) | Calibration page |
| Heartbeat warning | Text (orange) | Shown if no heartbeat for >60 s | heartbeat_age | N/A (not planned) | Calibration page |
| Checkpoint line | Text | "Saved checkpoint: <name> · Heartbeat Ns ago" | run.checkpoint, heartbeat_age | N/A (not planned) | Calibration page |
| Batch summary | Text | Shown for 2+ jobs: "N jobs · X complete · Y incomplete · Z not run · W with warnings" | Derived | N/A (not planned) | Calibration page |
| Job list | Button list | One row per job: "N. name", figure (greyscale avg ΔE), status. The current job is highlighted. Clicking selects it and stops following live | The selected job's section index (Overview, Setup, Checks, each measurement section, with absent planned sections greyed as "Not recorded") is shown under its row, with jump links | N/A (not planned) | Calibration page |
| Empty state | Text | "No active batch. Completed and stopped runs are in History." / checking text | Static | N/A (not planned) | Calibration page |
| Job detail: nav | Text / button | "Following live job" / "Saved job results" / "Back to live job" | Local | N/A (not planned) | Calibration page |
| Job detail: meta | Text | Job name, status, "Results saved HH:MM" | `GET /api/automation/runs/{id}/jobs/{n}` (every 5 s while live, 30 s otherwise; not refetched once settled) | N/A (not planned) | Calibration page |
| Job detail: verdict strip | Stat cells | Average ΔE (latest greyscale phase); Peak luminance; Black level; Contrast; Average CCT; Readings count; Checks verified / N unverified; Incomplete | From report summary stats | N/A (not planned) | Calibration page |
| Job detail: Before / Final (Latest / after) toggles | Checkboxes | Both on by default. Before is shown only if pre readings exist | Filters graph sections | N/A (not planned) | Calibration page |
| Expand all / Collapse all | Buttons | n/a | Opens or closes all sections and charts. Fold state persists in localStorage `pgen.ui.automationSections` | N/A (not planned) | Calibration page |
| Live measurement status | Text | "Retrying invalid measurement…" (orange) or "<message> · Last valid measurement HH:MM:SS" | From live snapshot | N/A (not planned) | Calibration page |
| Section: Overview | Collapsible | Closed by default. Figure: "ΔE 0.5 · BT.709" | Pills (signal, mode, sweeps, LUT type, All inputs, TPC/GSR off) and targets line | N/A (not planned) | Calibration page |
| Section: Setup | Collapsible | Closed by default. Figure: "N settings" | Pinned TV settings list, setup notes, Apply-all confirmation note | N/A (not planned) | LG Display page |
| Section: Checks | Collapsible | Opens when settings are flagged. Figure: "N checks" | TV settings verification: manual checks, LUT-managed/expected states, problems (Requested vs TV reported, reason, stage), plus an "All setting checks" table (Setting / Requested / TV reported / Result-reason / Checked at) | N/A (not planned) | LG Display page |
| Measurement sections | Collapsible, one per snapshot | Order: greyscale, 3D/DV profile, colours, saturations; Before → calibration → After. Names: "Before · Greyscale", "1D LUT", "3D LUT", "Dolby Vision profile", "After · ColorChecker", etc. Figure: "N readings" or a live "ΔE x" | Each section shows summary stats, then charts reused from the meter card report renderer (drawn on open). Greyscale sections: Low RGB Balance, High RGB Balance (two-point), RGB Balance, ΔE, Gamma, EOTF, Luminance charts, plus a greyscale readings table. Colour sections: CIE 1931 Chromaticity (2D), Colour ΔE (ΔE 2000 or chosen formula) chart, averages table and readings table. Each chart is a collapsible card | N/A (not planned) | Calibration page. TPGC greyscale charts cover luminance vs target, RGB balance %, gamma/luminance error and one ΔE line, plus a readings table. No CIE or colour ΔE charts |
| Transport-inferred caveat | Notice | Shown when a legacy snapshot lacks transport settings | Static text inside the section | N/A (not planned) | Calibration page |
| Before/after note | Text | Shown for a finished job without readings stages | Static | N/A (not planned) | Calibration page |

### History tab

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Refresh History | Button | n/a | `GET /api/automation/recipes`, `GET /api/automation/queues`, `GET /api/automation/runs`. Auto-retries while job digests are pending | N/A (not planned) | Calibration page (TPGC Sessions page has Refresh) |
| Error + Retry | Alert + button | Shown when the runs list fails | Retries refresh | N/A (not planned) | Calibration page |
| Run row | List row | Title: "date · [Readiness check] · N jobs: names (1D + 3D) · status · ΔE x.xx"; subtitle: queue · run id; notes for readiness-only runs and complete-with-warnings | From the runs list digest | N/A (not planned) | Calibration page. TPGC Sessions page lists saved runs |
| Job details disclosure | Details | Lazy-loaded | `GET /api/automation/runs/{id}/digest`. Per job: signal · mode · input; stages; outcome; greyscale ΔE (final); 1D LUT uploaded yes/no; 3D LUT uploaded yes/no; peak cd/m²; post-readings count; "Saved to LG Calibration History" list of 1D/3D LUT artifact buttons | N/A (not planned) | Calibration page + LG Display page |
| Artifact button | Button | One per saved LUT (1D LUT / 3D LUT, variant) | Opens the LG Calibration History modal at that entry | N/A (not planned) | LG Display page (calibration history) |
| Open | Button | n/a | `GET /api/automation/runs/{id}`. Renders the detail below and loads the run's activity into the log | N/A (not planned) | Calibration page (TPGC shows a readings table for the selected run) |
| Delete | Button | Confirm "Delete run" | `POST /api/automation/runs/{id}/delete` | N/A (not planned) | Calibration page (TPGC Sessions has Delete) |
| Run detail header | Text | "<queue> · <status>", warnings, failure problems with technical details | From the run record | N/A (not planned) | Calibration page |
| Copy this run to an editable queue | Button | Confirm if the draft is not empty | `GET /api/automation/runs/{id}/queue`. Replaces the draft (does not start anything) | N/A (not planned) | Calibration page |
| Protection restore warnings | Text (orange/red) | "TV protections sent but not confirmed…" / "TV protections were not restored…" | run.hazard_restore_unverified / hazard_restore_failures | N/A (not planned) | LG Display page |
| Historical job list + job detail | Same as Live Run job list and detail | First job is selected on open | `GET /api/automation/runs/{id}/jobs/{n}`. Saved series artifacts are at `/api/automation/runs/{id}/artifact/items/{n}/{pre\|post}/{series}.json` | N/A (not planned) | Calibration page |

### Batch calibration observer card (Calibration workspace)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Card visibility | Card | Hidden unless a run is occupied. While shown, the manual meter card is made inert (read-only) | Driven by the runs/current poll | N/A (not planned) | Calibration page (lock manual controls during a batch) |
| Badge | Status badge | "Automation active · Read-only" (also starting, paused, interrupted, stopping, finishing, complete, complete with warnings, stopped, failed) | run.status | N/A (not planned) | Calibration page |
| Progress block | Text | Eyebrow "Job N of M" / "Queue check"; title = job name; stage · patch name · "Patch x / y"; last activity | worker_status, active_stage | N/A (not planned) | Calibration page |
| View in Automation | Button | n/a | Switches to the Automation workspace Live Run tab and focuses the current job | N/A (not planned) | Calibration page |
| Return to manual calibration | Button | Shown only after the run ends | Hides the observer and re-enables the meter card | N/A (not planned) | Calibration page |
| Help text | Text | Per status, e.g. "Batch paused. Resume or stop the run in Automation." | Static per status | N/A (not planned) | Calibration page |
| Live measurement detail | Job detail panel | Same verdict, sections and charts as the Live Run job detail, showing only the current stage's live data plus saved calibration/post snapshots | `GET /api/automation/runs/{id}/jobs/{n}` every 5 s | N/A (not planned) | Calibration page. TPGC shows live greyscale charts for its own single series |

## 5. 3D LUT

Desktop layout: workspace card `meter3dLutWorkspaceCard` (nav target `3d-lut`, always visible even with no meter). On entry it moves the Calibration page's 3D LUT series group (`meterSeriesGroup3dLut`) into `meter3dLutSeriesWorkspaceHost` and the whole LUT Tools modal body (`meterLutToolsModal`) into `meter3dLutToolsWorkspaceHost`, then reloads the solved LUT list. Tablet layout keeps the series group on the Calibration 3D LUT tab and LUT Tools as a modal.

### 3D LUT workspace: Profiling series

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Intro text | Static text | "Select a profiling series, measure it and generate a 3D LUT..." | Explains the workflow | Done | 3D LUT tab: each card (Profiling series, Build, LG TV, madVR) carries a short explanation |
| Select series... | Button | Opens Select 3D LUT Series modal | `meterOpenLg3dSelectSeriesModal()`; tooltip becomes "Selected: <name>" once chosen | Done | Select Series... opens the Select 3D LUT Series modal; tooltip shows "Selected: <name>" |
| Custom Series | Button | Opens custom series manager filtered to 3D LUT | `meterOpenCustomSeriesManager('3dlut')`: load/create/edit/import/export custom lattice series (stored in meter settings) | Done | Custom Series... lists, creates (New Lattice), edits, deletes, imports and exports custom lattice series (lut-series.json in the data folder; files are tagged JSON, values clamped on import, new identifiers assigned) and uses them for the build. Empty list shows how to start. |
| Build 3D LUT | Button (primary) | Disabled if no series selected, no meter, unsaved generator settings, or any meter job running; text becomes "Building..." | `meterDesktop3dLutBuildFlow()` -> confirm dialog (below) -> measure the series via the normal series run -> POST `/api/3d-lut/solve` -> poll GET `/api/3d-lut/solve/status` -> Solved modal | Done | Disabled with no series or while busy; a missing meter or generator is named under the button; text becomes "Building..." |
| Loaded series label | Text | Hidden until a custom series is loaded | Custom series name (`meterCustomSeriesLoaded3dLut`) | Done | "Custom series: <name>" under the status |
| LUT Tools | Button | Mainly Tablet (desktop shows tools inline) | `meterOpenLutTools()` opens the LUT Tools modal | Done | Desktop layout: the LUT Tools are inline on the page, no separate button |
| Workspace status | Text | Default "Select a profiling series to begin." | "Selected: <Matrix (5-point) / Hybrid / Skeleton / Lattice / custom name>" | Done | "Select a profiling series to begin." / "Selected: <name> (N patches)" |

### Build 3D LUT confirm dialog (generic choice modal)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Body text | Text | "Measure N patches for "<series>" (SDR/HDR10), then solve a corrective 3D LUT for download. Nothing is uploaded to the display..." | Info | Done | |
| Patches from | Radio | local=PGenerator+ output (Pi HDMI) (default unless the current provider is companion/madTPG); companion=PGenerator+ Patch Companion on the connected computer (disabled if not connected); madtpg=madTPG through madVR with its 3D LUT bypassed (disabled if not connected) | Sets the calibration Patch Generator (`meterPatternProvider`) and saves meter settings; for companion it forces the Companion correction mode to OS handling | Done | Build dialog radios: built-in patch generator on this computer, PGenerator at the saved address, madTPG on the saved host with madVR's 3D LUT bypassed (disabled until an address is set), plus Keep <current> when another generator such as the LG TV is running. Defaults to the running generator; Start Measurement starts the chosen one if it is not running (the Pattern Generator window follows). TPGC has no Patch Companion. |
| Export cube size | Radio | 17=17³ (4,913 nodes) faster; 33=33³ (35,937 nodes) denser (default 33; last choice remembered in localStorage `pgen.meter.solveCubeSize`; 65 also accepted internally) | Sent as `solve_cube_size` | Done | 17/33, default 33, last choice remembered in lut-workspace.json |
| Include greyscale / white in 3D LUT | Checkbox | Default checked | Sent as `include_greyscale` 1/0 (0 = force identity greys) | Done | Default checked; sent as IncludeGreyscale of the solve |
| Start measurement / Cancel | Buttons | | Start runs the series through the meter worker, then auto-solves | Done | Measures with SeriesRunner, then solves automatically |

### Measuring 3D LUT profile modal (meterBuild3dLutMeasureModal, desktop)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Status counter | Text | "Starting meter..." | "<patch name> · patch i of N" from the series status poll | Done | "<patch name> · patch i of N" |
| Progress track | Progress bar | 0-100 % | current_step / total_steps | Done | |
| CIE chart host | Chart (reparented `chartCIEBox`) | | Live CIE chromaticity plot of readings with luminance | Done | CieChart of the readings against the target gamut, live |
| Cancel | Button (danger) | | `meterStop()` stops the series run | Done | Stops the run; nothing is solved |

### Building 3D LUT progress modal (lutSolveProgressModal)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Spinner + title | Display | "Building 3D LUT" | | Done | "Solving 3D LUT" with a progress bar (no spinner) |
| Message | Text | "Starting solve..." | Solver phase text from GET `/api/3d-lut/solve/status` | Done | Solver phase text from LutSolver progress |
| Progress bar | Progress bar | starts at 8 % | Solve progress from status | Done | Starts at 8 % |
| Detail line | Text | | Extra solve detail | Done | "<size>³ export · N profile nodes · p%" |

### 3D LUT solved modal (lutSolveDoneModal)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Summary | Text | | LUT file name; "<size>³ export (<nodes> nodes) · <mode>" where mode = measured inverse from N nodes / matrix + residuals from N nodes, residual RMS x% signal / matrix only (reason) | Done | Same wording from LutSolveReport.Describe(); LUT saved to the library (luts folder) with its .json |
| Download .cube | Button (primary) | | Download via GET `/api/3d-lut/cube?file=<name>` | Done | Save dialog |
| Download .3dl | Button (primary) | | Fetches the .cube, converts in the browser to Autodesk/Kodak .3dl | Done | CubeFile.To3dl, save dialog |
| View in 3D | Button | | `meterLutSolveView3d()` opens LUT Tools and loads the cube in the viewer | Done | Loads it into the viewer on the page |
| Close | Button | | Closes the modal | Done | |

### 3D LUT Tools (meterLutToolsModal; desktop: inline in the workspace)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Close | Button | Hidden in the desktop workspace | `meterCloseLutTools()` | N/A | Tools are inline on the page |
| Import .cube (preview) | Button + file input (.cube) | | Parses the .cube locally (title, size, domain, neutral axis, monotonic check); not applied to the display | Done | Parsed with CubeFile.Parse; unlike the Pi a usable cube is also stored in the library as imported_<name>_<time>.cube so AutoCal can upload it |
| Import madVR .3dlut | Button + file input (.3dlut) | | Chunked upload (2 MB base64 chunks) POST `/api/3d-lut/import-3dlut` {upload_id, filename, offset, total_size, is_final, content}; adds it to the LUT library for the Patch Companion | Done | Header checked (CubeFile.Validate3dlut), then copied into the library |
| .cube preview panel | Info panel | Hidden until an import | Title, size³ (nodes), domain min -> max, value range, neutral axis black/mid/white, "Neutral monotonic: yes/NO", "Preview only" note | Done | Title, size, domain, value range, neutral axis mid node, monotonic check |
| Preview: View in 3D | Button | | Loads the previewed cube into the viewer | Done | |
| Preview: Download as .3dl | Button | | Browser-side .cube -> .3dl conversion | Done | |
| Preview: Download as .3dlut (madVR) | Button | | Browser-side conversion to madVR .3dlut (fixed 256³, ~96 MB) | Done | CubeFile.ToMadVr3dlut, 256³ |
| Preview: .3dlut Gamut | Dropdown | bt709=Rec. 709 (default); p3d65=P3-D65; p3dci=DCI-P3; bt2020=Rec. 2020 | Written into the .3dlut header | Done | |
| Preview: HDR10 (PQ transfer) | Checkbox | Default off | Marks the .3dlut header as HDR10/PQ | Done | |
| 3D LUT Cube header | Text + help tip | Default "Select a solved LUT" | "<name> (<size>³)" | Done | |
| Targets | Checkbox | Default checked | Shows hollow input-node boxes and displacement connectors; off = only output dots | Done | |
| Full lattice | Checkbox | Default off (draws a ≤9-per-axis subset including both ends) | Draws every node (slow for 33³/65³) | Done | |
| Marker size | Number | Default 1, min 0.2, max 5, step 0.1 | Scales boxes/dots; saved locally | Done | Slider 0.2 to 5 step 0.1, saved in lut-workspace.json |
| Cube viewer canvas | 3D canvas (640x480) | Camera default yaw 0.9, pitch 0.5, scale 1 | Unit RGB cube wireframe with R/G/B/W corner labels; per node: hollow square at the input coordinate, filled dot (node colour) at the LUT output, connector if moved >0.004; footer "N³ LUT · showing k³ subset". Drag = rotate (pitch clamped ±1.2), wheel = zoom 0.3-4x, double-click = reset | Done | LutCubeView control: same projection, markers, connectors, labels, footer and mouse handling; fills the page |
| Solved LUTs list | List | Newest first; "No solved LUTs yet..." if empty | GET `/api/3d-lut/luts?include=3dlut`; each row has a name + date button that loads it into the viewer via GET `/api/3d-lut/cube?file=` | Done | Newest first, with Refresh; View loads a row into the viewer |
| Row: .cube | Button | | Download via GET `/api/3d-lut/cube?file=` | Done | |
| Row: .3dl | Button | | Browser conversion to .3dl | Done | |
| Row: .3dlut | Button | Disabled for HDR auto-cal LUTs (gamma-2.2 domain, not PQ-correct) | Browser conversion to madVR .3dlut (~96 MB) | Done | Disabled for HDR names unless icc_ (LutLibrary.MadVrParamsFromName) |
| Row: -> madVR | Button (primary) | Only when calibration uses madTPG | Converts, then POST `/api/madtpg/load-lut` {file, slot, save} | Done | "To madVR" when the generator is madTPG: converts and calls MadTpgGenerator.Load3dLutAsync, slot by gamut (0 BT.709, 3 BT.2020, 4 P3), "Keep sent LUTs" checkbox = save; not yet tried against a live madVR |
| Row: X (delete) | Button (danger) | Confirm "Delete LUT?" | POST `/api/3d-lut/delete` {file}; also removes .bin/.json companions | Done | Confirm "Delete LUT?"; removes .bin/.json companions |
| madVR .3dlut rows | List rows | Name button disabled (the viewer reads .cube only) | .3dlut download, -> madVR, delete | Done | View, .cube and .3dl hidden |

### 3D LUT AutoCal start modal (meterLg3dStartModal)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Intro | Text | Says greyscale/1D should already be calibrated; the TV upload is 17³ or 33³ 12-bit (set by the TV model) | | Done | Plus the TV 3D LUT grid and calibration mode state |
| Calibration level | Dropdown | Fast, Standard (default), Thorough, Advanced | Chooses the method; Advanced shows the method list | Done | Shared with the Full Auto Cal wizard |
| Profiling method | Dropdown (Advanced only) | finetune=Matrix + Fine tune (default); thorough=Matrix + Thorough fine tune; matrix=Matrix only (5 patches); skeleton=Skeleton (multi-level WRGB) — 45 patches; hybrid3=Hybrid 3³ — 63 patches ; hybrid5=Hybrid 5³ — 161 patches; hybrid9=Hybrid 9³ — 765 patches; lattice=Lattice series — full N³ volume only; imported=Imported .cube — upload only (0 profile patches) | Shows explanation + count; HDR forces matrix (imported still allowed); last choice remembered | Done | Same methods; HDR10 offers matrix and imported; last choice remembered |
| Lattice series | Dropdown | Shown for lattice; Cube 3³ (27); Cube 5³ (125, default); Cube 9³ (729); Cube 17³ (4,913); plus custom lattices "(N patches)" | Selects the series id | Done | |
| .cube to upload | Dropdown | Shown for imported; list from GET `/api/3d-lut/luts` | Chosen solved/imported LUT; a live preview may be saved first via POST `/api/3d-lut/import?name=` | Done | Library cubes (imports are stored on import) |
| Method explanation | Text box | | Multi-paragraph description per method (patch maths, e.g. 45+27-9=63) | Done | |
| Count line | Text | | "Profile measurements: N patches... Output: full 17³/33³ LUT upload" | Done | |
| Export cube size | Radio | 17=17³ (4,913 nodes) recommended (AutoCal first-run default); 33=33³ (35,937 nodes) | Host-export cube size; TV upload size unaffected | Done | Default 17, remembered |
| Cancel | Button | | Close | Done | |
| Start 3D LUT AutoCal | Button (primary) | | `meterStartLg3dAutoCal` -> POST `/api/meter/series/ready` (meter prep), POST `/api/meter/lg-3d-autocal/start` {method, lattice series, profile source, solve cube size} | Done | Imported: resamples to the TV grid (CubeFile.ToLgPayload) and uploads. Measured: resets the TV LUT to unity, measures (volume profiles read W/R/G/B drift anchors at the start, every 180 s or 40 patches and at the end, and the readings are drift corrected as on the Pi), solves in the AutoCal domain, saves with the .bin payload and uploads. The Pi meter prep call is not needed (TPGC reads the meter itself); greyscale runs in Greyscale AutoCal / Full Auto Cal. Post-check stays off as in the WebUI. Not yet run against a real TV |

### Select 3D LUT Series modal (meterLg3dSelectSeriesModal)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Profiling method | Dropdown | matrix=Matrix (5-point) — 5 patches, fastest; skeleton=Skeleton (multi-level WRGB) — 45 patches; hybrid3=Hybrid 3³ — 63 patches (recommended) (default); hybrid5=Hybrid 5³ — 161 patches; hybrid9=Hybrid 9³ — 765 patches; lattice=Lattice series — full N³ volume only | HDR10 forces matrix | Done | HDR10 offers matrix only |
| Lattice series | Dropdown | Shown for lattice; same list as the AutoCal modal | | Done | |
| Explanation | Text box | | Per-method description | Done | |
| Count | Text | | "N patches" / "5 patches (matrix)" | Done | |
| Cancel | Button | | Close | Done | |
| Load series | Button (primary) | | Loads the series into Calibration charts/thumbnails (local, no solve/upload); matrix -> toast "use Build 3D LUT" | Done | Load Series selects the series for Build 3D LUT and loads its patches into the Calibration Color tab as the custom colour series "3D LUT <name>" (replaced on the next load): thumbnails, charts and, for full lattices, the RGB cube view. Nothing is measured, solved or uploaded. Matrix shows the "use Build 3D LUT" toast; series above 3,000 patches or a running measurement are reported instead. |

### Generate Lattice Series modal (meterLatticeGenModal)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Title | Text | "Generate Lattice Series" / "Edit Lattice Series" | | Done | |
| Series name | Text | max 48 chars; blank -> "Lattice N³"; [ ] { } " \ stripped | | Done | |
| Cube size (per axis) | Number | Default 9, min 3, max 50, step 1 | | Done | |
| Greyscale points (0 = off) | Number | Default 0, min 0, max 101, step 1 | Adds a greyscale ramp | Done | |
| Skip below luminance % | Number | Default 0, min 0, max 50, step 0.5 | Drops dark nodes | Done | |
| Measurement order | Dropdown | spread=Spread (thermal-safe) (default); grid=Grid order | | Done | |
| Node spacing | Dropdown + help | signal=Signal-uniform (default); light=Light-uniform | Light-uniform spaces nodes in decoded light (PQ to the mastering peak in HDR, 2.4 power in SDR) | Done | |
| Reverse order | Checkbox | Default off | | Done | |
| Count readout | Text | | "N patches ≈ <duration> to measure" (N × (settle delay + 1.5 s)) | Done | "N patches, about <duration> to measure" |
| Cancel | Button | | Close (returns to the manager if opened from it) | Done | |
| Save | Button (primary) | | Saves a custom series (kind lattice, category color, current signal mode) in meter settings and selects it | Done | Saved to lut-series.json in the data folder (not meter settings) and selected |


## 6. Display Profiler

Opened from the Calibration workspace series tabs ("Display Profiler" button, `meterOpenIccProfileBuilder()`); on desktop layout it is its own workspace (`icc-profile`), on mobile a full-screen modal with a Close button. On open it copies Calibration controls into its linked selects, restores UI settings from localStorage (`pgen.iccUiSettings.v1`, last run `pgen.iccLastRun.v1`, build timing `pgen.iccBuildTiming.v2`), polls `GET /api/icc/companion/status` every 2 s, checks for a rebuildable last run and loads the profile history. Markup: icc_profile.html; behaviour: icc_profile.js; endpoints: PGICCProfile.pm / webui.pm. TPGC's Display Profiling page covers profile building, measurement, the self-check report and the history; fine-tuning and OS install are still Missing. ArgyllCMS targen/colprof/profcheck run on the Pi, or are offloaded to the Companion. TPGC can run them locally because it has an ArgyllCMS path setting.

### Header

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Title "Display Profiler" + intro | Static text | "Create a display profile from Patch Companion or PGenerator+ HDMI measurements, then download the finished file." | - | Done in TPGC | Display Profiling tab with a short intro in the Profile card |
| Close | Button | Hidden in desktop layout | `meterCloseIccProfileBuilder()`: cancels a pending reuse prompt, hides the modal, stops the 2 s Companion poll | N/A | The desktop layout hides it; TPGC's Display Profiling is a section page, so there is nothing to close |
| Top status bar "PGenerator+ Patch Companion [client]" | Status pill (global header) | Shown only when the Companion is connected; amber dot while a build is offloaded | Updated from `GET /api/icc/companion/status` | N/A (Pi only) | TPGC's local generator status already exists on the Generator page |

### 1 Profile

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Profile name | Text input | maxlength 80, placeholder "Living Room Display", no default | Used for the ICC description tag and file name; required ("Enter a profile name") | Done in TPGC | |
| Profile category | Select | sdr=SDR (default); kde-hdr=HDR; windows-sdr=SDR with MHC2; windows-hdr=HDR with MHC2 | `meterIccProfileTypeChanged()`: MHC2 types disable models without MHC2 support and fall back to clut; sets Calibration to "profile" for MHC2 types and "vcgt" for the others; resets the CICP defaults; the help tip shows description, compatibility and install text per type | Done in TPGC | HDR categories send HDR10 patches through the selected generator |
| Profile category help (?) | Tooltip | Text per type (description / compatibility / install steps for Windows Advanced Color or KDE Plasma 6.5.3+ / 6.7+) | `meterIccProfileInfo()` | Done in TPGC | Tooltip on the drop-down and the ? marker |
| Target response curve | Select (shown only for sdr/windows-sdr when Calibration is not "none") | srgb=sRGB (Windows default) (default); gamma22=Gamma 2.2; gamma24=Gamma 2.4; bt1886=BT.1886 | `meterIccSyncUi()`; the tip shows the note for the chosen curve | Done in TPGC | BT.1886 uses the measured black and white |
| Algorithm type | Select | clut=XYZ cLUT + matrix (recommended) (default); xyz_clut=XYZ cLUT only; lab_clut=Lab cLUT only; xyz_clut_debug_matrix=XYZ cLUT + debug matrix; matrix=Shaper + matrix; matrix_only=Matrix only; single_curve_matrix=Single shaper + matrix; gamma_matrix=Gamma + matrix; single_gamma_matrix=Single gamma + matrix | `meterIccProfileModelChanged()` re-applies the patch preset for the model family (clut or matrix). Options without MHC2 support (xyz_clut, lab_clut, xyz_clut_debug_matrix, matrix_only) are disabled for MHC2 categories | Done in TPGC | colprof -a options; MHC2 categories list only models with matrix fallback tags |
| B2A cLUT cube | Select (only for HDR category + clut-family model) | 33=33³; 65=65³ (default) | Grid of the explicit HDR B2A cLUT; does not change the MHC2 matrix or curves | Done in TPGC | |
| Table resolution | Select | low=Low; medium=Medium; high=High (default); ultra=Ultra | colprof quality / table size; presets also set it (small=medium, medium/large=high) | Done in TPGC | colprof -q l/m/h/u |
| Measurement deviation (%) | Number | min 0, max 5, step 0.05, blank by default (placeholder "0.50 (ArgyllCMS default)") | colprof -r (expected meter noise) | Done in TPGC | colprof -r |
| Calibration | Select | vcgt=Calibration with VCGT (default for non-MHC2); profile=Calibration without VCGT (default for MHC2 types); none=No calibration | `meterIccCalibrationModeChanged()`; "none" hides Target response curve and keeps the MHC2 identity | Done in TPGC | All three modes are built for every category: SDR, SDR with MHC2, HDR (KDE: PQ calibration curves in the VCGT, folded in with applycal for matrix models, or carried in the PQ-shaped BToA output shapers of a calibrated cLUT model) and HDR with MHC2 (the MHC2 tag carries the measured primaries, white and PQ correction); MHC2 types default to Calibration without VCGT, the others to Calibration with VCGT |
| ICC format and CICP | Collapsible details | Collapsed | Groups the five rows below | Done in TPGC | Expander |
| ICC profile version | Select | auto=Automatic (recommended) (default: v4.4 for kde-hdr, v2.2 for others); 2.2=ICC v2.2; 4.4=ICC v4.4 with CICP | A note shows the effective version; CICP fields shown only when the effective version is 4.4 | Done in TPGC | |
| Colour primaries (CICP) | Select | 1=1 - BT.709; 5=5 - BT.470 BG; 6=6 - SMPTE 170M; 9=9 - BT.2020 (markup default); 11=11 - DCI-P3; 12=12 - Display P3 D65 | `meterIccCicpChanged()`. On category change it resets to 9 for HDR types and 1 for SDR types | Done in TPGC | Describes the measured signal only |
| Transfer characteristics (CICP) | Select | 1=1 - BT.709; 4=4 - Gamma 2.2; 5=5 - Gamma 2.8; 8=8 - Linear; 13=13 - sRGB; 14=14 - BT.2020 10-bit; 15=15 - BT.2020 12-bit; 16=16 - ST 2084 PQ (markup default); 18=18 - HLG | Default: HDR=16, SDR=13 | Done in TPGC | |
| Matrix coefficients (CICP) | Select | 0=0 - Identity RGB (default); 1=1 - BT.709 YCbCr; 5=5 - BT.470 BG YCbCr; 6=6 - SMPTE 170M YCbCr; 9=9 - BT.2020 non-constant; 10=10 - BT.2020 constant | Default 0 for all types | Done in TPGC | |
| Signal range (CICP) | Select | 1=1 - Full range (default); 0=0 - Narrow range | Default 1 | Done in TPGC | |

### 2 Patch generator

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Patch generator | Select | companion=PGenerator+ Patch Companion on the target computer (default); local=PGenerator+ HDMI output | `meterIccPatternProviderChanged()` switches between the Companion and HDMI setup blocks and re-checks rebuild availability | Done | Patch generator card radios: built-in patch generator on this computer (the Companion equivalent, measuring through the OS/GPU path), PGenerator at the saved address, madTPG (madVR 3D LUT bypassed), or Keep <current> for another running generator. The chosen generator starts with Start profiling; shared with the 3D LUT build dialog. |
| Companion display mode | Select (Companion only) | window=Resizable window, patch fills window (default); fullscreen=Borderless fullscreen, controlled patch size | `meterIccCompanionDisplaySettingsChanged()` → `POST /api/icc/companion/settings` (window mode, patch size, correction); mirrored to the Calibration workspace selector; the note and tip update | Done | Display mode Window / Fullscreen radios under the built-in choice; a running built-in window switches mode in place and the choice is saved with the Generator setting. |
| Correction note | Static note | "Profile builds always measure the uncorrected display path..." | The Companion is forced to correction "none" for the whole run, then restored afterwards | Done | The note is shown, and for the whole run TPGC sets the Correction LUT aside and switches the built-in generator's profile correction to none, restoring both afterwards. Corrections outside TPGC (PGenerator, madVR, the TV) are named in the note. |
| Download ICC Tools | Button | - | Opens the latest ICC Tools release page on GitHub in a new tab | N/A | TPGC is the desktop app. |
| Release hint | Text | "Look for the Windows installer / Windows portable zip / KDE/Linux zip." | Guessed from the connected Companion's platform, otherwise from the browser | N/A (Pi only) | |
| Companion status | Status line with dot | Red "Companion not connected" / green "Connected: client on display using renderer [swapchain, presentation, N-bit, peak/full-frame cd/m2] correction [...] (vX)" / amber while targen or colprof is offloaded to the Companion | `GET /api/icc/companion/status` every 2 s; 12 s grace period; adds a warning when the Companion is older than the latest GitHub release (GitHub API lookup, cached 6 h) | N/A (Pi only) | TPGC should still show the local display's HDR state, bit depth and peak luminance (Missing equivalent) |
| Pair requests | Dynamic rows | Per request: "client (platform) wants to pair..." + 6-digit code + Approve / Deny | `POST /api/icc/companion/pair-decide` {request, action: approve or deny}; also rendered in the Calibration workspace | N/A (Pi only) | No pairing step in TPGC |
| HDMI setup note | Static note (HDMI only) | "Connect PGenerator+ HDMI to the display being profiled..." | Uses this unit's output mode, range and patch size. At Start, if the output mode does not match the category (SDR vs HDR10), or settings are unsaved, a "Switch output mode?" / "Apply output settings?" modal offers Switch / Apply & Restart | N/A (Pi only) | For "remote PGenerator" in TPGC the output-mode check still applies |
| Patch size | Select (HDMI, or Companion fullscreen) | Copied from Calibration Patch Size: 2=2% Window; 5=5% Window; 10=10% Window (default); 18=18% Window; 25=25% Window; 50=50% Window; 75=75% Window; 100=100% Full Field; apl_5=5% APL (window on black); apl_10=10% APL (window on black); apl_18=18% APL (window on grey); apl_25=25% APL (window on grey); apl_50=50% APL (window on grey) | `meterIccLinkedPatchSizeChanged()` writes it back to the Calibration Patch Size and pushes it to the Companion | Done in TPGC | Same choices including the APL modes; a window size is written back to the shared patch window setting |
| Input-switch delay in seconds | Number | default 0, min 0, max 300, step 1 | Countdown "Waiting to start" before the first patch | Done in TPGC | Countdown shown as Waiting to start |

### 3 Profiling test targets

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Preset | Select | small=Small; medium=Medium (default); large=Large; custom=Custom. Labels rewritten live as "Medium, N patches, M neutral" | `meterIccPatchPresetChanged()`. Presets per family: matrix small 55 / medium 95 / large 225 patches; clut small 175 / medium 425 / large 1000. Each preset also sets the white/black/grey/single-channel counts, emphasis, auto-precondition (on for clut) and table resolution | Done in TPGC | Changing any option below switches the preset to Custom |
| Options | Collapsible details | Collapsed | Advanced targen options | Done in TPGC | Expander |
| Total patches | Range + number pair | default 425, min 34, max 11106, step 1; label "Total patches: N" | targen -f; the run summary warns when below the structured minimum and Start is disabled | Done in TPGC | |
| White test patches | Number | default 4, 1-32, step 1 | targen -e | Done in TPGC | |
| Black test patches | Number | default 4, 1-32, step 1 | targen -B | Done in TPGC | |
| Grey / neutral axis steps | Number | default 49, 2-257, step 1; label shows "(N final patches)" | targen -g | Done in TPGC | |
| Single channel steps | Number | default 17, 0-129, step 1 | targen -s | Done in TPGC | |
| Multidimensional cube steps | Number | default 0, 0-21, step 1 | targen -m (full device cube; 0 = off) | Done in TPGC | Engine has lattice/cube series builders |
| Cube surface steps | Number | default 0, 0-21, step 1 | targen -M | Done in TPGC | Deliberate difference: the reference builder hard-codes -m0 and never passes -M or -b, so its cube settings have no effect; TPGC passes all three as the labels promise. |
| Body centered cubic steps | Number | default 0, 0-21, step 1 | targen -b | Done in TPGC | |
| Neutral axis concentration | Range | 0-100 %, default 50 %, step 1 | targen -N (sent as a fraction) | Done in TPGC | |
| Dark region concentration | Range | 0-100 %, default 20 %, step 1 | targen -V | Done in TPGC | Deliberate difference: the reference builder reads a top-level dark_emphasis the page never sends, so colprof always gets -V1.600; TPGC passes the chosen value to targen and colprof. SDR VCGT is derived directly from the gains rather than through the reference's PQ round trip (mid-tone values differ by a fraction of a percent). |
| Generate good optimized points rather than fast | Checkbox | Checked | targen -q (good vs fast OFPS) | Done in TPGC | |
| Optional device ICC / pre-conditioning profile | Select | ""=None (default) + every stored profile (fine-tuned ones listed last, suffixed " - fine-tuned") | targen -c guide profile; filled from `GET /api/icc/profiles` | Done in TPGC | |
| Auto-optimize from a 34-patch display pre-read | Checkbox | Checked (ignored when a pre-conditioning profile is chosen) | Measures 34 patches first (`POST /api/icc/precondition-patches`), then generates the optimized set (`POST /api/icc/patches`) | Done in TPGC | |

### 4 Meter

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Display type | Select | Copied from the Calibration workspace Display type list (same options and selection) | `meterIccLinkedDisplayTypeChanged()` writes it back to the Calibration control | Done | Meter card selector bound to the Calibration tab's Display type list and selection (same options; changes write back); enabled while the meter is disconnected, as on the Calibration tab. |
| Meter profile (CCSS / CCMX) | Select | Copied from the Calibration CCSS list, excluding custom_editor | `meterIccLinkedMeterProfileChanged()` writes it back; sent as ccss_override | Done | Meter card selector bound to the Calibration tab's meter profile list (unavailable entries disabled) and selection, written back and recorded with the readings. |
| Pattern insertion | Checkbox | Mirrors the Calibration "Pattern insertion" (default unchecked) | `meterIccLinkedPatternInsertionChanged()`; uses the Calibration timing and level settings | Done in TPGC | Own checkbox on this page; when on, the Measurement Options time and patch insertion timing and levels apply, as in the reference. Profiling and fine-tune reads also use the shared low light, stabilization and the pattern delay from the Pattern Generator window. |

### 5 Review and build

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Run summary | Text | - | "<generator> output: SDR/HDR10. Algorithm: X at Y table resolution. B2A cLUT: N³. ICC vX ..." or "Increase total patches to at least N..." | Done in TPGC | |
| Progress | Label + "n / N" count + bar | Hidden until a run starts; indeterminate during the build | Labels include "Preparing display pre-read", "Optimizing patch set", "Waiting to start", "Reusing N patches; starting meter", "Building ICC profile". Polls `GET /api/meter/series/status` every 1 s, with an ETA and a build time estimate (localStorage) | Done | Label, n / N count and bar; while measuring the count adds an ETA from the average time per patch ("11 / 34 · about 25 s left"); during the build a time estimate learned from earlier builds. |
| Status | Text (role=status) | - | Stage messages for the multi-stage Windows HDR MHC2 flow (null MHC2 seed → apply → active MHC2 path measurement → peak probe → final feedback) | Done | Build stage messages and the result summary; a Windows HDR cLUT run appends the 177 active-path patches (sentinels, flushes, grey, axis, Jacobians, peak sweep), checks sentinel drift and fits MHC2 from them; the closed-loop refine reports each stage (null MHC2 seed, peak probe, peak measure and refine, feedback profiles, MHC2 and cLUT probes, final build) with progress and ETA. Builder matches the Python builder exactly on a synthetic display; not yet run on a real Windows HDR display |
| Rebuild Last Run (N Measurements) | Button (shown when ≥16 compatible saved readings with the required anchors exist) | - | `meterIccRetryBuild()`: `GET /api/icc/reusable?signature=...` then `POST /api/icc/build` using the current algorithm and table resolution | Done in TPGC | Also works with no meter connected, from the newest saved readings of the category |
| Stop | Button (danger; shown while running) | - | `meterIccStop()` → `POST /api/meter/stop` | Done in TPGC | TPGC Stop exists on the Calibration page |
| Start Profiling | Button (primary) | Disabled with no meter, meter settings still loading, Companion missing, busy, or patch count too low (hover gives the reason); label changes to "Profiling..." / "Building Profile..." | `meterIccStart()`: checks name and meter; Companion settings → correction "none"; patch generation via `POST /api/icc/patches` or `/api/icc/precondition-patches`; `POST /api/meter/series` (custom colours series, observer 1931_2; for the Companion: signal_mode, full range, max_luma 1000); poll; then `POST /api/icc/build` (long timeout). Afterwards opens Profile Check and refreshes history | Done in TPGC | targen, measurement through the selected generator and meter (SeriesRunner), colprof and profcheck all run locally |

### Reuse Previous Test Patch Read Results? (modal)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Message | Text | - | Explains how many saved patches match exactly, for the pre-read case and the final set (data from `GET /api/icc/reusable`) | Done in TPGC | Match by signature: display, input, meter, correction, settings |
| Cancel | Button | - | Aborts the start | Done in TPGC | |
| Start All New Test Patch Reads | Button | - | Measures everything fresh | Done in TPGC | |
| Reuse ... (dynamic label) | Button (primary) | "Reuse N Matching Reads" / "Reuse as Display Pre-read" / "Reuse N + Measure M" / "Use Pre-read + Reuse N" | Reuses the matching readings | Done in TPGC | |

### Profile History

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Profile list | List rows, newest first | "Loading profiles..." / "No ICC profiles have been created yet." / "Could not load created profiles." | `GET /api/icc/profiles` (name, mtime, finetune, tunable, has_mhc2, has_clut, validation, tune_mode, tune_color) | Done in TPGC | icc-profiles folder in the data folder, with Open folder |
| Name + "fine-tuned" badge + date | Text | Date as locale short date and time, or "date unknown" | - | Done in TPGC | Also shows signal mode and the tags the profile holds |
| Download | Button | - | `GET /api/icc/download?file=` | Done in TPGC | Save as... copies the profile |
| Install & Apply | Button (only when the Companion v1.4.11+ is connected) | - | `POST /api/icc/companion/profile-install` {file}, then polls `GET /api/icc/companion/profile-install-status?job=` every 750 ms for up to 120 s, then cycles the Companion fullscreen | Done | History row button (enabled while the built-in patch generator runs). The generator's own profile loader installs the profile in the OS colour system and applies it to the display its window is on (Windows WCS with MHC2/advanced colour, macOS ColorSync, Linux KWin), through the same install job protocol; the loader message is shown, failures as errors. |
| Fine tune | Button (disabled unless profile.tunable; Companion v1.4.11+ only) | - | `meterIccFineTuneOffer()`. Profiles with MHC2 + cLUT open the Fine-tune mode modal (data from `GET /api/icc/measurements?file=`). Otherwise runs grey/colour passes: apply profile → `POST /api/meter/series` → `POST /api/icc/finetune` | Done | History row button (disabled unless the profile is tunable and the built-in patch generator and meter are connected; installs need generator 1.4.11+). MHC2 + cLUT profiles open the mode choice. The session (IccFineTuneLoop) installs the profile, reads the 66% canary then the grey ladder and the 30-patch ColorChecker through it, runs the C# port of icc_finetune.py, checks convergence, keeps the best pass and applies it again |
| Self-check | Button (disabled when there is no saved validation) | - | Opens Profile Check via `GET /api/icc/validation?file=` | Done in TPGC | Shows the saved profcheck report in the Profile check panel |
| 3D LUT | Button (disabled unless has_clut) | - | `POST /api/icc/to-cube` {file, size: 65} → opens the 3D LUT Created modal; adds the LUT to the 3D LUT library | Done in TPGC | 65-point .cube into the 3D LUT library; also for matrix/TRC profiles |
| × (delete) | Button (danger) | - | `POST /api/icc/delete` {file} | Done in TPGC | Delete, with a confirmation |

### Profile Check (validation modal)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| File name | Text | - | Profile file | Done in TPGC | Shown in a panel beside the history instead of a modal |
| Download Profile | Button | - | `GET /api/icc/download?file=` | Done in TPGC | Save as... on the history row |
| Install & Apply | Button (Companion v1.4.11+ only) | - | Same as the history row | Done | Install & Apply in the Profile check panel header, same as the history row. |
| Close | Button | - | `meterIccCloseValidation()` | Done in TPGC | Not needed: the report is an always-visible panel |
| Rating | Text, coloured | Excellent / Good / Fair / Poor "profile fit" | Excellent ≤1.0 avg, ≤1.5 RMS, ≤4.0 peak; Good ≤2.0/2.5/7.0; Fair ≤3.0/4.0/10.0; otherwise Poor | Done in TPGC | |
| Stat tiles | 5 tiles | Average ΔE00, RMS ΔE00, Peak ΔE00, Median ΔE00, 95th percentile (3 decimals) | From profcheck results | Done in TPGC | |
| Meta line | Text | - | Model label; table resolution; characterization patch count; engine | Done in TPGC | Plus a line with the build settings, meter and measurement date |
| Profile structure | Text | - | ICC version, class, colour space → PCS, rendering intent, tag count, ... | Done in TPGC | Details tab |
| Saved characterization | Text | - | White xy + cd/m2, black cd/m2, ... | Done in TPGC | Details tab |
| Fit distribution | Text | - | % of patches at ΔE00 ≤1, ≤2, ≤3 | Done in TPGC | Details tab and the fit distribution chart |
| Rating scale | Text | Static thresholds | - | Done in TPGC | Details tab |
| MHC2 check | Green panel (only when the MHC2 check passed) | - | Matrix round-trip max error, headroom scale %, curve point count, metadata white | Done in TPGC | |
| Largest profile-fit errors | Table | Columns: Patch, RGB %, ΔE00 | worst_patches; "No per-patch error details were returned." | Done in TPGC | Every patch, largest first, with a colour swatch; plus a bar chart of the largest |
| Note | Text | - | result.note | Done in TPGC | Details tab |

### Fine-tune mode (modal)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| File + explanation | Text | Closed-loop-unavailable reason shown when applicable | - | Done | Fine-tune mode dialog with the file, explanation and the closed-loop reason |
| Cancel | Button | - | Cancels | Done |  |
| Grey and colour loop | Button | - | `meterIccFineTuneProfile()` (standard fine tune) | Done | Runs the standard session |
| Closed-loop MHC2 refine | Button (primary; disabled without saved measurements: ≥16 readings + ≥48 MHC2 readings) | - | `meterIccStartClosedLoopFineTune()`: rebuild from saved characterization, measure peak drive and curve-feedback patches through applied profiles | Done | Enabled when the profile has saved readings with the five anchors and at least 48 active-path MHC2 readings, the built-in generator and a meter; rebuilds the seed and peak probe from the saved characterization, measures 7 peak candidates and 7 refine patches through the seed, applies the 13 feedback profiles in turn (MHC2 through system handling, cLUT through the patch window's own cLUT correction), builds Name-ClosedLoop, applies it, removes the intermediate profiles, and reapplies the parent on failure or Stop. Not yet run on a real Windows HDR display |

### Fine-tune Progress (modal)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Pass label | Text | "Pass n of up to N" (default max 4) / "Preparing session..." | - | Done |  |
| Cancel and Close | Button (danger) | - | Stops the session (`POST /api/meter/stop`) and keeps the best pass so far | Done | Cancels after the current step; the best measured checkpoint is restored |
| Hide | Button | - | Hides the modal; the session continues and the Fine tune button shows progress | Done | The history card shows the session state with a Show button while hidden |
| Step list | Checklist (○ pending, ● active, ✓ done, ✕ error, — skipped) | Steps: Apply profile on target computer; Read grey ladder; Read colour patches (skipped when grey-only); Compute corrections and update profile; Evaluate convergence; Keep best measured pass | - | Done |  |
| History notes | Text | - | Per-pass notes | Done |  |

### Fine-tune report (dynamic overlay)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Title | Text | "Fine-tune converged" / "Fine-tune complete"; new file "from" parent | - | Done |  |
| Session passes | Table | Columns: Pass, In-range mean/max, Rolloff mean/max, Colour mean, State (kept/converged/measured) | dE ITP vs absolute PQ in range, D65 balance in rolloff | Done |  |
| Kept pass / corrections summary | Text | - | Best pass and score, worst grey dE ITP; or mean/max correction % | Done |  |
| Colour patches | Table (top 4) | Columns: Patch, Target, Measured, dE2000 | Mean dE2000 before the pass + method note (MHC2 matrix and/or cLUT) | Done |  |
| Self-check before/after | Table | Rows Before/After × Average/Peak ΔE00 | profcheck vs characterization | Done | Runs profcheck when ArgyllCMS is installed |
| Measured grey error | Table | Columns: Level %, Target cd/m2, Before %, After (predicted) % | - | Done |  |
| Close | Button | - | Removes the overlay | Done |  |

### 3D LUT Created (modal)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Summary | Text | - | "Converted file (SDR/HDR10, BToA cLUT or matrix/TRC) into N×N×N name..." | Done in TPGC | |
| Close | Button | - | Closes | Done in TPGC | |
| View in 3D LUT Workspace | Button | - | Opens LUT Tools with the LUT loaded in the cube viewer | Done | 3D LUT created box: View in 3D LUT Workspace switches to the 3D LUT section and loads the new LUT into the cube viewer |
| Download .cube | Button (primary) | - | `GET /api/3d-lut/cube?file=` | Done in TPGC | Save .cube... |

### Charts / gamut views

The Display Profiler has no gamut chart or plots. Results appear as text and tables (Profile Check, fine-tune report). Gamut and 3D cube views live in the 3D LUT workspace. TPGC adds four charts to its profile check: largest profile-fit errors, fit distribution, measured primaries and white on CIE 1931 xy, and the grey response against the target with the VCGT curves.

## 7. Meter Profiler

Desktop layout: workspace card `meterProfileCard` (nav target `meter-profile`); on entry the `customCcssEditorModal` body is moved into `meterProfileWorkspaceHost`. Tablet keeps it as a modal (opened from the Calibration display-type "custom editor" entry). No separate OEM (i1D3) import control exists in the WebUI; EDR/TI3/CSV imports are converted to CCSS by the upload endpoint.

### Meter Profiler editor (customCcssEditorModal)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Title + intro | Text | "Meter Profiler"; "Import CCSS spectral corrections or meter-specific CCMX matrices. TI3, EDR, and spectral CSV imports are converted to CCSS." | | Done in TPGC | Meter Profiling page; intro on the Import card |
| Create Profile | Button | | Opens the Create Meter Profile modal | Done in TPGC | The Create profile card is always shown on the page (no modal) |
| Close | Button | Hidden in the desktop workspace | `meterCloseCustomCcssEditor()` | Done in TPGC | Not needed: the editor is a page |
| Import file | File input | accept .ccss, .ccmx, .edr, .csv, .ti3 | Prefills Profile name from the filename; enables Upload | Done in TPGC | Browse button; same file types; prefills the profile name |
| Profile name | Text | Placeholder "Profile name" | | Done in TPGC | |
| Upload | Button | Disabled until a file is chosen | POST `/api/ccss/upload` {name, content (base64), filename, display_type}; on success refreshes the catalog and selects it for the active meter if compatible | Done in TPGC | "Import": converts EDR/TI3/CSV to CCSS (ccxxmake for TI3), saves in the corrections folder of the data folder, selects it in the list; a CCSS also becomes the Calibration display type |
| Upload status | Text | Clears after 5 s | "Uploading...", result message (green/red) | Done in TPGC | Clears after 5 s (errors after 12 s) |
| Custom profiles list | List of buttons | "No custom profiles" if empty | GET `/api/ccss/list`; each name button (✓ when active) -> POST `/api/ccss/validate` {ccss_file:"custom/<f>"}, then selects it as the meter correction and previews it | Done in TPGC | One list with a "Custom profiles" filter; check mark on the profile in use; "Use for measurements" sets the Calibration display type |
| Custom profile X | Button | confirm() "Delete <file>?" | POST `/api/ccss/delete/<filename>` | Done in TPGC | "Delete profile" with a confirmation |
| Profile Viewer | Dropdown | ""=Choose installed meter profile... (default); optgroup Custom: "[CCSS\|CCMX] <label> (custom)"; optgroup Installed: "[CCSS\|CCMX] <label>" | Catalog from GET `/api/ccss/all`; selecting POSTs `/api/ccss/preview` {filename, source} | Done in TPGC | Filterable, searchable list (format, name, technology, reference, source) instead of a drop-down; also rename and open folder |
| Lock X axis (380-780 nm) | Checkbox | Default checked | Fixes the wavelength axis to 380-780 nm; off = the profile's own start/end nm | Done in TPGC | |
| Export format | Dropdown | ccss=Export CCSS (default); ccmx=Export CCMX; csv=Export CSV; edr=Export EDR; disabled until a profile is selected; CCMX profiles always export as CCMX | | Done in TPGC | |
| Export | Button | Disabled until a selection | POST `/api/ccss/export` {filename, source, format} -> file download (Content-Disposition name) | Done in TPGC | Save dialog |
| Delete Profile | Button (red) | Enabled only for custom profiles | Same delete as the list X | Done in TPGC | |
| Export status | Text | Default "Select a meter profile to download. Custom profiles can also be deleted here." | | Done in TPGC | |
| Preview meta | Text | Default "Select a CCSS to inspect its spectral curves or a CCMX to inspect its matrix." | CCSS: description · technology · Ref: reference · N bands · min-max nm. CCMX: description \| Meter: instrument \| Reference: reference | Done in TPGC | |
| Preview chart | Canvas line chart (760x320) | | CCSS: X = Wavelength (nm), 8 steps; Y = Relative spectral power (0..max, 5 steps); one line per sample set over a faint spectrum gradient. CCMX: text rendering "XYZ correction matrix" with 3 rows | Done in TPGC | LineChart with a faint spectrum band; CCMX shows the matrix rows |
| Legend | Chips | | Per sample: colour dot, label (or "Combined RGB" for an RGB-without-white set), "Peak <nm> nm / <value>" | Done in TPGC | |

### Create Meter Profile modal (meterCcssCreateModal)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Title + intro | Text | Intro changes with type/method | | Done in TPGC | Create profile card |
| Profile Type | Dropdown | ccss=CCSS - spectral display correction (default); ccmx=CCMX - meter correction matrix | Toggles sections; help text below | Done in TPGC | |
| CCMX Creation Method | Dropdown | CCMX only; measure=Measure with a reference meter (default); json=Import an XYZ correction matrix JSON; manual=Enter a 3x3 correction matrix | | Done in TPGC | |
| Display Technology | Dropdown (optgroups) | OLED and emissive: oled=OLED; qdoled=QD-OLED; amoled=AMOLED; oled_generic=WOLED (default); plasma=Plasma; crt=CRT. LCD: lcd=LCD; lcd_ccfl=CCFL; lcd_ccfl_ips=CCFL IPS; lcd_ccfl_pva=CCFL PVA; lcd_ccfl_tft=CCFL TFT; lcd_wgccfl=Wide Gamut CCFL; lcd_wgccfl_ips=Wide Gamut CCFL IPS; lcd_wgccfl_pva=Wide Gamut CCFL PVA; lcd_wgccfl_tft=Wide Gamut CCFL TFT; lcd_wled=White LED; lcd_wled_ips=White LED IPS; lcd_wled_pva=White LED PVA; lcd_wled_tft=White LED TFT; lcd_rgbled=RGB LED; lcd_rgbled_ips=RGB LED IPS; lcd_rgbled_pva=RGB LED PVA; lcd_rgbled_tft=RGB LED TFT; lcd_rgphosphor=RG Phosphor; lcd_rgphosphor_ips=RG Phosphor IPS; lcd_rgphosphor_pva=RG Phosphor PVA; lcd_rgphosphor_tft=RG Phosphor TFT; lcd_pfsphosphor=PFS Phosphor; lcd_pfsphosphor_ips=PFS Phosphor IPS; lcd_pfsphosphor_pva=PFS Phosphor PVA; lcd_pfsphosphor_tft=PFS Phosphor TFT; lcd_gbled=GB-R Phosphor; lcd_gbled_ips=GB-R Phosphor IPS; lcd_gbled_pva=GB-R Phosphor PVA; lcd_gbled_tft=GB-R Phosphor TFT. Projector: projector_ccss=DLP Projector; projector_rgb=DLP Projector, RGB Filter Wheel; projector_rgbw=DLP Projector, RGBW Filter Wheel; projector_rgbcmy=DLP Projector, RGBCMY Filter Wheel. Other: unknown=Unknown | ArgyllCMS ccxxmake -t technology written into the profile | Done in TPGC | Same keys and labels. Deliberate difference: a projector CCMX reads the target colorimeter in its LCD base mode (-y l), because -y p fails on the i1 Display Pro without a projector CCSS installed (the reference notes the same failure in meter_session.sh). |
| Reference Meter / Reference Spectrophotometer | Button list | CCSS: spectros only; CCMX measure: spectros, then colorimeters; hidden for a supplied matrix | Selects the reference (✓ marks active); status e.g. "Selected reference: <meter>" / "No spectrophotometer detected..." | Done in TPGC | Drop-down plus "Look for meters" |
| High-resolution spectrum | Checkbox | Default off; enabled only for CCSS with a compatible spectro (i1Pro family etc.) | ArgyllCMS -H, ~3.3 nm reconstructed sampling; help explains why it is unavailable | Done in TPGC | |
| Target Colorimeter | Button list | CCMX only; colorimeters excluding the reference | Selects the target; the created CCMX is auto-selected for it | Done in TPGC | Drop-down; the new CCMX becomes the Calibration display type |
| XYZ Correction Matrix JSON | File input | .json, .txt; CCMX + json only | Parses {matrix:[[3x3]]} or a bare 3x3 array into the grid | Done in TPGC | |
| 3x3 XYZ Correction Matrix | 9 number inputs | Identity default (1/0/0, 0/1/0, 0/0/1), step 0.0001 | corrected XYZ = matrix x measured XYZ | Done in TPGC | Identity button resets the grid |
| Profile Name | Text | Placeholder "Ex. LG G4 WRGB OLED"; required | | Done in TPGC | |
| Progress / status | Text | Default "Select a profile type and the required meter or meters, then start." | Block reasons (no meter, no name, Apply & Restart first, meter busy) and worker messages from GET `/api/ccss/create/status` (polled every 2 s) | Done in TPGC | Block reasons include "disconnect the meter on the Calibration page" and "start a pattern generator" |
| Close | Button | | Closes the modal | Done in TPGC | Not needed: the form is a page card |
| Stop | Button (danger) | Visible while a job runs | POST `/api/ccss/create/stop` | Done in TPGC | |
| Continue | Button (success) | Visible at setup steps; label from the step (calibrate / aim) | POST `/api/ccss/create/setup/ack` {step_id} | Done in TPGC | Shown with the instrument prompt (calibrate, aim) |
| Start Creation / Create CCMX | Button (primary) | Disabled with a tooltip reason until ready; label "Create CCMX" for a supplied matrix | Measure: POST `/api/ccss/create/start` {name, format, display_type, profiling_meter_port, target_meter_port, high_resolution, + signal context}. Supplied matrix: builds the CCMX text locally, POST `/api/ccss/upload`, selects it for the target | Done | Supplied-matrix CCMX built locally. Measured CCSS/CCMX runs spotread on each meter, shows the patches through the active generator and builds the file with ccxxmake. Not yet tried with a real spectrophotometer |

## 8. LG Display

Sources: webui-lg-card.html (card + modals), webui-lg.js (behaviour), webui-body.html (header status, LG Connect modal, Auto Cal entry points), webui-workspace.js / webui-app.js (Auto Cal LG calls), lg.pm + PGLGCapabilities.pm + tv/lg/*.json (endpoints, capability database). The card lives in the desktop workspace `display-control` ("LG Display"); on tablet layout Display Control and History open as modals. All TV traffic goes through the daemon's single "tv" lane (LG webOS SSAP helper over WebSocket, ports 3000/3001). There are no remote-control key buttons anywhere in the WebUI (the only "use the remote" path is a toast telling the operator to pick a picture mode on pre-2022 sets).

### Header status bar: "Display" line

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Display status line (`lgTopStatusWrap`) | Status dot + label | Hidden until paired/connected and no PIN pending | Shows "<TV name> [address]"; dot green when on, orange when `tv_power` is off/standby; tooltip "Display: name \| Power: x". Fed by every `/api/lg/status` render (renderLgTopStatus) | Done in TPGC | Status bar: TV name and model, calibration-mode note; no address shown |

### Detected-TV prompt (modal `lgConnectPrompt`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Prompt trigger | Auto modal | Shown once per detection key when status says `detected` (CEC/mDNS) and there is no saved key or pairing; dismissal remembered in localStorage | Text: "<model> detected on HDMI <phys addr> at <address>. Choose a TV from the scan or enter its IP." | Done | When nothing is paired, a network search runs once at start; a TV it finds gets an LG TV detected card on the LG page and a toast. Not Now is remembered per TV (CEC detection is Pi-only) |
| Found TVs (`lgPromptDeviceList`) | Listbox select (size 1-4) | Rows "name (address) — saved pairing"; first selected | Populated from `GET /api/lg/scan/saved` then `GET /api/lg/scan`; CEC/mDNS match pre-selected | Done in TPGC | TPGC found list |
| TV IP (`lgPromptManualIp`) | Text | IPv4 placeholder; free text | Typing deselects the list; copied to the card's TV IP on Connect | Done in TPGC | |
| Scan status | Text | "Scanning the local network..." | Scan progress/result message | Done | Find shows Scanning the local network… then the count found or a hint |
| Scan Again | Button | | lgScanTvs(true): `GET /api/lg/scan/saved` (4 s) then `GET /api/lg/scan` (20 s) | Done in TPGC | TPGC "Find" |
| Not Now | Button | | Hides prompt, marks detection key handled | Done | Hides the prompt and saves the TV in LgDismissedDetections |
| Connect / Pair With PIN | Button | Label "Connect" if key saved, else "Pair With PIN" | Copies selected IP into card, runs lgConnect() | Done | Prompt button reads Connect with a saved key, else Pair With PIN; both paths exist on the LG page |

### LG Display card: header and status

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Status badge (`lgStatusBadge`) | Badge | Checking... / Enter PIN / Pairing (orange) / Connected (green) / Disconnected (grey) / Paired (green) / Ready to Pair (orange) / Detected (orange) / Needs IP (grey) | From `GET /api/lg/status` (8 s timeout). While a PIN is pending the badge is clickable and reopens PIN entry (lgConnect) | Done in TPGC | Connection badge: Checking..., Enter PIN, Pairing, Connected, Paired, Ready to Pair, Needs IP |
| History | Button (tablet only; hidden on desktop) | | Opens Calibration History modal and loads history | N/A | Tablet-only button; on the desktop the history is a section of the LG TV window, as in PGenerator+. |
| Display Control | Button (title bar on tablet, under title on desktop) | | Opens Display Control modal, renders grid, refreshes values | Done in TPGC | A section on the LG page rather than a modal |
| Command banner (`lgCommandStatus`) | Spinner + text + elapsed | Hidden when idle | "Communicating with LG TV..." or the current command label (e.g. "Changing LG picture mode") with elapsed seconds while any LG command holds the TV lane | Done in TPGC | Shows the current LG command and elapsed seconds |
| Status text (`lgStatusText`) | Text | "Checking current CEC state for an LG TV..." | `message` from `/api/lg/status` | Done | Connected to <name> / Connecting… / accept-on-TV message / Not connected |
| Status meta (`lgStatusMeta`) | Text, " \| " separated | | CEC OSD name; CEC TV vendor; HDMI physical address; Manual/Stored/Auto IP; Host (mDNS); TV name or Model; SW version; Pairing mode; "Client key saved"; "Disconnected"; Transport (WS/WSS); Detect source | Done | TV name | model | SW | address source (stored/remembered/found/manual) | Client key saved | WSS/WS port | pairing | Disconnected. CEC/HDMI fields are N/A off-Pi |

### LG Display card: connection and mode fields

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| TV IP (`lgManualIp`) | Text | IPv4 placeholder; auto-filled with manual/stored/auto IP; validated as a dotted quad on Connect | Saved automatically on a successful connect (no Save button). Server also has `/api/lg/manual-ip` | Done in TPGC | TPGC address box |
| Picture Mode (`lgPictureMode`) | Select | Disabled with "Connect display" until connected; first option "Select mode". Options follow the generator's OUTPUT signal mode (sdr/hdr10/hlg/dv; see the three list rows below). Selected = TV readback, else last remembered mode per signal (localStorage) | onchange lgSetPictureMode: `POST /api/lg/picture-settings/set` {settings:{pictureMode}, picture_mode, signal_mode, readback_keys:[pictureMode]} (50 s). Succeeds only if the TV reads the mode back; pre-2022 sets answer `manual_confirmation_required`/`virtual_picture_settings` (mode kept as DDC target only; toast says to select it with the remote). Clears meter step-noise history, refreshes grid. Auto-read via `POST /api/lg/picture-settings` {keys:[pictureMode]} on connect and after output changes | Done in TPGC | Options follow the signal the TV is in (TPGC cannot tell HDR10 from HLG and offers the HDR list); a selection counts only when the TV reads the mode back. A label that is not a known mode for the signal is refused before anything is sent. 2021-and-older sets switch over the palm, then luna bridge (then the input-scoped forms); an accepted switch the TV cannot report is shown as switched, with a prompt to confirm it on the TV |
| Picture mode list (current generation, C2 and later) | Option list | SDR: expert1=SDR Expert Bright; expert2=SDR Expert Dark; cinema=SDR Cinema; filmMaker=SDR Filmmaker; game=SDR Game Optimizer; normal=SDR Standard; eco=SDR Auto Power Save; sports=SDR Sports; vivid=SDR Vivid; personalized=SDR Personalised Picture. HDR10: hdrCinema=HDR Cinema; hdrCinemaBright=HDR Cinema Home; hdrFilmMaker=HDR Filmmaker; hdrGame=HDR Game Optimizer; hdrStandard=HDR Standard; hdrEco=HDR Auto Power Save; hdrVivid=HDR Vivid; hdrPersonalized=HDR Personalised Picture. HLG: same tokens as HDR10, labelled "HLG ...". DV: dolbyVisionCinemaBright=DV Cinema Home; dolbyVisionFilmMaker=DV Filmmaker; dolbyVisionGame=DV Game Optimizer; dolbyVisionVivid=DV Vivid; dolbyVisionStandard=DV Standard; dolbyVisionPersonalized=DV Personalised Picture | Precedence: (1) C8/C9 table; (2) catalogue from the TV's resolved capability profile (`generation_profile.picture_mode_catalogue`, rows with `offered`; cached per model); (3) CX/C1 table; (4) this default table. The stored and current modes are added if missing | Done in TPGC | Same precedence; Tpgc.Lg LgPictureModeMenu |
| Picture mode list (CX/C1) | Option list | As current generation without Personalised Picture and HDR/HLG Auto Power Save; DV: dolbyVisionFilmMaker=DV Cinema; dolbyVisionCinemaBright=DV Cinema Home; dolbyVisionGame=DV Game Optimizer; dolbyVisionStandard=DV Standard; dolbyVisionVivid=DV Vivid | Chosen by model-name pattern OLED..(A/B/C/E/G/R/W/Z)(X or 1) | Done in TPGC | engine exists |
| Picture mode list (C8/C9) | Option list | SDR: expert1; expert2; cinema; technicolor=SDR Technicolor Expert; game=SDR Game; normal; eco; sports; vivid. HDR10/HLG: hdrCinema; hdrCinemaBright; hdrTechnicolor=Technicolor Expert; hdrGame=Game; hdrStandard; hdrVivid. DV: dolbyVisionFilmMaker=DV Cinema; dolbyVisionCinemaBright=DV Cinema Home; dolbyVisionGame=DV Game; dolbyVisionStandard=DV Standard; dolbyVisionVivid=DV Vivid | Model-name pattern ...(8 or 9) | Done in TPGC | engine exists |
| Current Input (`lgCurrentInput`) | Read-only display | "Connect display" / "Checking..." / input name / "Not reported by TV" (orange) | From `current_input_display` in picture-settings replies (`include_current_input:true`); tooltip shows the webOS app id | Done in TPGC | "Not reported by TV" in orange when missing |
| Calibration mode (`lgCalibrationMode`) | Checkbox | Unchecked and disabled until connected; mirrors `calibration_mode` from status | `POST /api/lg/calibration-mode` {enabled, picture_mode, signal_mode} (18 s); refused while PIN pending or disconnected; reverts on failure | Done in TPGC | Reverts on failure; mirrors the calibration session this app holds. Turning it off always sends CAL_END: without a picture mode when none is known or the mode does not map to a calibration name |
| Found LG TVs (`lgDeviceList`) | Clickable list (90 px, scrolls when more than 3) | Rows "name (address) — saved pairing"; first selected | Click copies the IP into TV IP. On page load `GET /api/lg/scan/startup` is polled every 0.6 s for up to 25 s | Done in TPGC | |
| Scan status + Scan | Text + button | "N LG TVs found. Click one to use its IP." | Same as Scan Again. Server scan: mDNS lookup of `lgwebostv.local`, broadcast ping, ARP/neighbour table, TCP probe of webOS ports 3000/3001 | Done | Find shows Scanning the local network… then the count found or a hint |

### LG Display card: action buttons

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Connect / Pair With PIN / Finish Pairing / Enter PIN | Button | Label depends on state | lgConnect(): opens LG Connect modal at once; with a saved key `POST /api/lg/connect`; without one `POST /api/lg/pair-pin/start` {ip, pairing_mode} (15 s), then waits for a PIN | Done | Separate Connect (accept prompt) and Pair With PIN buttons |
| Disconnect | Button | Disabled unless connected with a saved key | `POST /api/lg/disconnect`; pairing kept | Done in TPGC | |
| Refresh | Button | | loadLgStatus(): `GET /api/lg/status` | Done in TPGC | TPGC "Read again" |
| Forget Pairing | Button (danger) | | `POST /api/lg/forget` {ip: selected list entry, or active TV}; then rescans | Done in TPGC | With confirmation |
| Workflow hint (`lgWorkflowHint`) | Text | | e.g. "Enter the PIN shown on the LG TV to finish pairing.", "Saved LG pairing is available...", "LG TV auto-detected via <host>.", "No LG TV IP is available yet." | Done in TPGC | |

### LG Connect modal (`lgConnectOverlay`, webui-body.html)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Spinner / check + title + status | Progress display | "Connecting to LG TV" / "Contacting the LG TV..." | Green check on success; red with message on error. Handshake can take 5-70 s | Done in TPGC | Inline status, busy banner and result line on the page |
| PIN shown on TV (`lgConnectPinInput`) | Text (numeric) | 4-8 digits, maxlength 8; hidden until the TV shows a PIN | Enter or Submit: `POST /api/lg/pair-pin/submit` {pin, ...}, then connect | Done in TPGC | PIN box appears on the page when the TV shows its PIN |
| Submit | Button | | Same as Enter | Done in TPGC | |
| Cancel | Button | | lgConnectModalHide(): aborts the in-flight connect | Done in TPGC | |

### Calibration History (desktop inline `lgCalHistoryDesktop`; tablet modal `lgCalHistoryModal`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| History list | Grouped list | Sections "1D LUTs (n)", "3D LUTs (n)", "DV Configs (n)"; "None" / "No final uploaded AutoCal artifacts found yet." | `GET /api/lg/calibration-history` (120 s) + `GET /api/automation/artifact-links`. Loads on entering the workspace (desktop) or opening the modal | Done | LG TV window Calibration History: sections '1D LUTs (n)', '3D LUTs (n)', 'DV Configs (n)', 'None' per empty section; empty-state text. Fed by LgCalibrationArchive (Greyscale/Full/Shadow Fix/3D LUT uploads and DV Config), refreshes when a record is saved. |
| Item row | Text | | Type, label, local time, signal mode, picture mode, "best dE x.xxx", "From run <id> (job, date)" (optionally "matched by time and picture mode"), orange note | Done | Kind, local time, signal, picture mode, model, peak, 'with 3D LUT'; orange note line (run summary). |
| Reupload | Button per item (when reuploadable) | Confirm dialog | DV items first switch DV map mode to Relative; `POST /api/lg/calibration-history/reupload` {id, picture_mode, signal_mode, enable_calibration:true, disable_calibration:true} (180 s): enables calibration mode, uploads, disables | Done | Confirm, then the reference checks before the TV is touched: the record must hold data; a 1D record needs its saved picture mode and an SDR/HDR10/DV signal; with a PGenerator connected its output signal must match the record, and a DV record needs DV map mode Relative (2). The confirm text asks for the matching generator signal. Then one calibration session: 3D LUT (if any) then the 1D DPG (HDR10: tone map at the saved peak) or the DV configuration, always bracketed by CAL_START/CAL_END (CAL_END is sent even after a failed upload or entry; an unconfirmed exit is reported). The automatic switch to Relative map mode is not ported: the reupload refuses and says to select it |
| Fine tune | Button per 3D LUT (SDR and HDR10) | Confirm dialog | Loads the LUT, measures colours through it, corrects it up to twice and keeps a correction only when the average error goes down and the highest does not go up | Done | Same engine and patch sets as the Auto Cal fine tune; the original stays in the history |
| Download | Button per item | 3D: `.cube`; 1D: JSON | 3D: item.download or `GET /api/3d-lut/cube?file=<base>.cube`; 1D: `POST /api/lg/calibration-history/download` {id} -> saves `<model>_<run>_dpg.json` (dpg_data array) | Done | 3D: .cube; 1D: <model>_<mode>_<kind>_<time>_dpg.json with dpg_data (plus the 3D LUT as .cube when the record has one); DV: configuration JSON. |
| Close | Button (modal) | | Closes modal | N/A | The history is a section of the LG TV window, which closes normally. Delete per item added. |

### Display Control modal (`lgDisplayControlModal`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Status badge + status line | Badge + text | "Idle"; "Connect display" / "Picture controls loaded." (+ "HDR modes share their settings with the SDR modes of the same name on this TV" when the profile says so) / cached-during-automation notes / error | Grid dims to 60 % opacity when values came from another input/signal/mode context | Done in TPGC | Busy/Ready/Refresh/Connect badge and shared-settings note |
| Refresh Settings | Button | Disabled while busy or disconnected | `POST /api/lg/picture-settings` {keys:[pictureMode + the 32 grid keys], picture_mode, signal_mode, include_current_input:true, category:"picture", ignore_calibration_picture_mode:true} (65 s). Reply: picture_settings, supported_picture_keys, unsupported_picture_keys, setting_contracts, logical_controls, generation_profile. During an automation run the daemon answers from cache and pollers pause 60 s | Done in TPGC | engine exists |
| Verify this TV | Button | | Read-only scan: refresh, require `settings_matrix.context_confirmed`, then repeated `POST /api/lg/picture-settings` {tv_input, picture_mode, signal_mode, expected_tv_input, expected_profile_hash, keys:[pictureMode + 10 keys], verification_scan:true} over up to 128 keys (grid keys + profile read keys + wire keys). Aborts if input, mode or profile hash changes | Done | Display Control > TV verification: refreshes, needs a confirmed input and mode, then reads up to 128 scan keys (grid + profile read keys + wire keys) 10 at a time; stops if the picture mode or input changes. Read-only (LgVerification, VerificationTests) |
| Test panel-light write + restore | Button | Enabled only after a complete scan and when `logical_controls.panel_light.writable` | Confirm, then `POST /api/lg/verify-panel-light` {context, confirm_reversible_test:true} (240 s): steps panel brightness one step, reads back, restores, verifies; evidence saved server-side | Done | Enabled after a complete scan when the panel-light binding is writable: confirm, step one unit, read back, restore, verify; the row evidence becomes Write + restoration verified or Restoration needs attention |
| Reset Picture Mode | Button (warning) | Confirm dialog | `POST /api/lg/picture-settings/reset` {picture_mode, signal_mode, require_white_balance_reset:false} (120 s): restores core picture defaults; does NOT wipe greyscale DDC calibration. Reports best-effort / partial / unverified outcomes | Done in TPGC | Confirmation dialog, then the reference workflow: needs the one_d_lut platform contract and a picture mode (asked from the TV when it can report one); resets only keys the capability database lists or the TV reports; white balance / luminance adjustment and panel light are reset in passes of their own; on SDR the recipe's brightness and contrast are written as BRIGHTNESS_UI_DATA / CONTRAST_UI_DATA inside their own CAL_START/CAL_END; when brightness or contrast is still not reset, the mode's stored values are deleted, then the TV's factory defaults are written, then the recipe's levels. Reports refused keys, partial and unverified outcomes. Not ported: the DDC wipe (the WebUI button does not ask for it), the HDR externalpq reset fallback, and the saved-DDC-mode fallback for an empty mode |
| Apply to All Inputs | Button | Opens warning modal | First reads the live mode (`POST /api/lg/picture-settings` {keys:[pictureMode]}) to name it | Done in TPGC | Reads the live mode, then the warning dialog |
| Verification report | Section + collapsible table | | "<model> · <input> · <picture mode> · <SIGNAL>"; "N readable · N write-verified · N API keys checked"; table API key / evidence (e.g. "Write + restoration verified", "Write verified by readback", "Readable; this TV refuses changes", "Refused by this TV in this picture mode", "Not offered by this TV", "Not applicable to this signal", "Alternate API name; uses <key>", "No value returned; write unverified") | Done | Header model · input · mode · SIGNAL, status, N readable · N write-verified · N API keys checked, and a collapsible key/evidence list with the WebUI evidence wording |
| Close | Button | | Closes modal | N/A (Pi only) | A section on the page, nothing to close |

### Display Control grid (`lgDisplayControlGrid`): how it is generated

The grid starts from a fixed list of 32 controls (`LG_DISPLAY_CONTROL_ITEMS` in webui-lg.js) and the capability database filters and retypes it per TV:

1. Database: `usr/share/PGenerator/tv/` (schema-v1.json, sources.json, lg/index.json, library version 2026.09.18.1). Profiles merge from least to most specific: base/conservative.json -> picture-modes/catalogue.json -> settings/webos-2020-common.json, context-operations.json, legacy-best-available.json -> models/oled-2020-2026.json -> platforms/webos-2020-2026.json (the internal HE_DTV platform outranks the retail model) -> firmware/known-oled-catalogues.json + known-oled-values.json -> series/g3.json -> per-TV observations in /var/lib/PGenerator/lg/capabilities (keyed by TV, firmware, signal, picture mode, input, category, channel). Recipes (recipes/autocal-sdr, -hdr10, -dolby-vision.json) hold the Auto Cal target values. A malformed library falls back to the conservative base. The resolved profile is cached by identity + library signature.
2. Each control's contract carries `value_schema` (type, minimum, maximum, known_values), `signals`, `availability` (available / read_only / hidden_in_mode / unsupported), `read_decision`/`write_decision` (blocked / not_applicable), `hidden`, and observations (verify / roundtrip status). Policy: inventory writes need verified readback; unknown writes need a preflight read; unsupported is blocked.
3. Rendering: controls with `hidden:true` are dropped. If `logical_controls.panel_light` exists, Backlight / OLED Light / OLED Pixel Brightness collapse into one "Panel brightness" cell on the bound wire key (preferred `backlight`). Integer schemas render a range slider + number box with the schema min/max, step 1. Enum schemas render a select with `known_values`; an unknown current value is prepended. A control with no read value is disabled, shows "--" and a reason ("This TV did not report a value for this control.", "...read-only or unsupported.", "...does not apply to the current signal mode.", optionally "Panel brightness is available as <label>.").
4. Commit: select change, or slider/number change -> `POST /api/lg/picture-settings/set` {settings:{key:value}, picture_mode, signal_mode, tv_input, category:"picture", ignore_calibration_picture_mode:true, readback_keys:[key, pictureMode]} (30 s). It counts as success only when `verification_state==="verified"`; otherwise the value reverts and the grid re-reads. Writes to measurement-affecting keys clear the meter's step-noise history.

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Brightness (`brightness`) | Slider + number | 0-100 step 1 | Grid commit (set endpoint above) | Done in TPGC | engine exists |
| Contrast (`contrast`) | Slider + number | 0-100 | Grid commit | Done in TPGC | engine exists |
| Black Level / Range (`blackLevel`) | Select | JS fallback: auto; low; high; limited; full. DB: auto; low; high (enum_or_legacy_map; an object value reads its `unknown` member) | Grid commit | Done in TPGC | engine exists |
| Black Level Adjust (`blackLevelAdjust`) | Slider + number | 0-100 | Grid commit | Done in TPGC | |
| Backlight (`backlight`) / Panel brightness | Slider + number | 0-100 | Grid commit; becomes the merged "Panel brightness" cell when a panel_light binding exists | Done in TPGC | Becomes the merged "OLED Pixel Brightness" cell on OLED sets. Grid writes send integers as JSON numbers even where the TV reports text, add `current_app` when the control's contract asks for it, and put `pictureMode` inside `settings` for white-balance writes (refused for picture modes that are not white-balance writable unless the contract marks the keys available) |
| OLED Light (`oledLight`) | Slider + number | 0-100 | Grid commit; hidden when merged | Done in TPGC | |
| OLED Pixel Brightness (`oledPixelBrightness`) | Slider + number | 0-100 | Grid commit; hidden when merged | Done in TPGC | |
| Peak Brightness (`peakBrightness`) | Select | off; low; medium; high | Grid commit | Done in TPGC | |
| Color (`color`) | Slider + number | 0-100 | Grid commit | Done in TPGC | |
| Color Depth (`colorDepth`) | Slider + number | 0-100 | Grid commit | Done in TPGC | |
| Tint (`tint`) | Slider + number | -50 to 50 | Grid commit | Done in TPGC | |
| Sharpness (`sharpness`) | Slider + number | 0-50 | Grid commit | Done in TPGC | |
| H Sharpness (`hSharpness`) | Slider + number | 0-50 | Grid commit | Done in TPGC | |
| V Sharpness (`vSharpness`) | Slider + number | 0-50 | Grid commit | Done in TPGC | |
| Gamma (`gamma`) | Select | JS fallback: 1.9; 2.2; 2.4; bt1886; BT.1886. DB (SDR only): low; medium; high1; high2 | Grid commit; not applicable in HDR/DV | Done in TPGC | |
| Color Temperature (`colorTemperature`) | Select or slider | DB integer_or_enum: slider -50 to 50 when the TV reports a number, else cool; medium; warm; warm1; warm2; warm3; expert1; expert2 | Grid commit | Done in TPGC | |
| Color Gamut (`colorGamut`) | Select | auto; native; extended; wide (not DV) | Grid commit | Done in TPGC | |
| Energy Saving (`energySaving`) | Select | JS: off; minimum; medium; maximum; auto; screenOff. DB: off; min; med; max; auto; screenOff | Grid commit | Done in TPGC | |
| Dynamic Contrast (`dynamicContrast`) | Select | off; low; medium; high | Grid commit | Done in TPGC | |
| HDR Dynamic Tone Mapping (`hdrDynamicToneMapping`) | Select | JS: off; on; hGiG. DB: off; on; HGIG (not DV) | Grid commit | Done in TPGC | |
| Dynamic Color (`dynamicColor`) | Select | off; low; medium; high | Grid commit | Done in TPGC | |
| Local Dimming (`localDimming`) | Select | off; low; medium; high | Grid commit | Done in TPGC | |
| Noise Reduction (`noiseReduction`) | Select | off; low; medium; high; auto | Grid commit | Done in TPGC | |
| MPEG Noise Reduction (`mpegNoiseReduction`) | Select | off; low; medium; high; auto | Grid commit | Done in TPGC | |
| Smooth Gradation (`smoothGradation`) | Select | off; low; medium; high | Grid commit | Done in TPGC | |
| Super Resolution (`superResolution`) | Select | off; low; medium; high | Grid commit | Done in TPGC | |
| Real Cinema (`realCinema`) | Select | off; on | Grid commit | Done in TPGC | |
| Eye Comfort Mode (`eyeComfortMode`) | Select | off; on | Grid commit | Done in TPGC | |
| Black Frame Insertion (`blackFrameInsertion`) | Select | off; low; medium; high | Grid commit | Done in TPGC | |
| TruMotion Mode (`truMotionMode`) | Select | off; cinematicMovement; natural; smooth; user | Grid commit | Done in TPGC | |
| De-Judder (`deJudder`) | Slider + number | 0-10 | Grid commit | Done in TPGC | |
| De-Blur (`deBlur`) | Slider + number | 0-10 | Grid commit | Done in TPGC | |
| DB-only keys (not grid cells) | n/a | pictureMode (string); whiteBalanceRed/Green/Blue (-50 to 50, int or array); whiteBalanceIre (0-109); whiteBalanceMethod (2; 10; 20; 22; 22code); adjustingLuminance (-50 to 50); DDC controls: the same WB keys + ddc_layout | Used by greyscale Auto Cal (2/10/20/22-point WB) and the Verify scan | Done | pictureMode and the whiteBalance*/adjustingLuminance tables remain in the LG library (LgWhiteBalancePoints, picture-settings writes); the app no longer offers manual per-step white balance. DDC keys are used by Auto Cal |

### Apply to All Inputs warning modal (`lgApplyAllInputsModal`)

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Warning text | Text | Names the live picture mode | Every other input's settings for that mode are overwritten irreversibly; the TV never reports which inputs changed | Done in TPGC | |
| Cancel | Button | | Closes | Done in TPGC | |
| Apply to All Inputs (confirm) | Button (warning) | | `POST /api/lg/picture-settings/apply-all-inputs` {} (75 s); green toast only if `confirmed`/`acknowledged`/`confirmation_unavailable` | Done in TPGC | Success only when confirmed, acknowledged or confirmation unavailable |

### LG Auto Cal, LUT, DV and tone-map entry points (outside this card)

These controls sit on the Calibration (meter) card's Auto Cal panel and belong to that section's inventory; they are listed here so LG coverage is complete.

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Greyscale / Full Auto Cal (1D LUT, WB DDC) | Workflow | | `POST /api/lg/autocal/run/begin`, picture-settings read/set, `POST /api/lg/autocal/run/end` {complete or aborted}; `/api/lg/1d-dpg/upload` and `/api/lg/1d-dpg/read` are used by the Auto Cal helper | Done in TPGC | Wizard on the Auto Cal tab over LgGreyscaleAutoCal and LgCalibrationSession; Full chains the 3D LUT page or DV Config |
| Pre-flight reset | Workflow step | Per signal | `POST /api/lg/picture-settings/reset`; `POST /api/lg/sdr-calman-reset`, `/api/lg/hdr-calman-reset`, `/api/lg/dv-calman-reset` (clear the TV's calibration banks); `POST /api/lg/3d-lut/reset` | Done in TPGC | Wizard Reset step: picture reset and white balance clear (SDR), identity matrix, 3D LUT and 1D baseline per signal |
| 3D LUT AutoCal / Select series | Buttons + modal | lattice / skeleton / hybrid / matrix (5-point); LUT grid size from the TV platform | `/api/lg/3d-lut/probe`, `/api/lg/3d-lut/upload` (helper side); retry-upload modal | Done in TPGC | 3D LUT page AutoCal dialog and the Full Auto Cal 3D stage (reset, measure, solve, upload with verify) |
| DV Config (Measure & Upload) | Button | | Sets DV map mode to Relative; `POST /api/lg/dv-profile/start`; polls `GET /api/lg/dv-profile/status`; `POST /api/lg/dv-profile/upload`; `/stop`; `/kill` | Done in TPGC | Calibration page Auto Cal tab, DV Config choice |
| Tone Map (Measure & Upload, Shadow Fix) | Buttons | | Measures 100 % white peak, `POST /api/lg/hdr-tone-map/upload` | Done in TPGC | Measure & Upload and Shadow Fix on the Tone Map panel |
| Panel protection | Endpoint only | | `/api/lg/panel-protection` (no card control) | N/A | No WebUI control: only the excluded automation workspace calls it. Engine exists (LgTvClient.SetPanelProtectionAsync) |
| Remote keys | None | | The WebUI has no remote-key controls | N/A (Pi only) | Nothing to reproduce |

## 9. Connectivity

Wi-Fi, Access Point and Bluetooth belong to the Pi and have no meaning for a desktop app. The Resolve card is not carried over either: PGenerator already acts as a Resolve pattern generator for calibration software, and that software drives PGenerator and madTPG directly.

### WiFi Client

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Wi-Fi radio switch `wifiRadioToggle` | Toggle | Reflects the radio state | POST /api/wifi/radio (off also stops the AP) | N/A (Pi only) | |
| Status `wifiStatus` | Info grid | Network, Band (with MHz), Signal (dBm), or "Not connected" | GET /api/info (wifi), GET /api/wifi/status | N/A (Pi only) | |
| Scan Networks | Button | | GET /api/wifi/scan, fills the network list | N/A (Pi only) | |
| Network list `wifiList` | List | SSID, signal, security; click to connect | Opens the connect form | N/A (Pi only) | |
| Network `wifiSsid` / Password `wifiPsk` | Text (read-only) / password | | | N/A (Pi only) | |
| Connect / Cancel | Buttons | | POST /api/wifi/connect | N/A (Pi only) | |
| Disconnect / Forget | Buttons (shown when connected) | | POST /api/wifi/disconnect; POST /api/wifi/forget | N/A (Pi only) | |

### WiFi Access Point

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| AP switch `apEnableToggle` | Toggle | | POST /api/wifi/ap/(start or stop) | N/A (Pi only) | |
| Status `apStatus` | Info grid | State, SSID, clients | GET /api/wifi/ap/status | N/A (Pi only) | |
| SSID `apSsid` | Text | placeholder "PGenerator" | | N/A (Pi only) | |
| Password `apPass` | Text | placeholder "Min 8 characters" | | N/A (Pi only) | |
| Save AP Settings | Button | | POST /api/wifi/ap | N/A (Pi only) | |
| Address note | Text | The fixed AP address of the device | Info | N/A (Pi only) | |

### Bluetooth PAN

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Bluetooth power switch `btPowerToggle` | Toggle | | POST /api/bluetooth/power | N/A (Pi only) | |
| Status `btStatus` | Info grid | Power, discoverable, agent, PAN state | GET /api/bluetooth/status | N/A (Pi only) | |
| Discoverable / Pairing Agent | Buttons | | POST /api/bluetooth/discoverable; POST /api/bluetooth/agent | N/A (Pi only) | |
| Restart PAN / Refresh | Buttons | | POST /api/bluetooth/pan/restart; GET /api/bluetooth/status | N/A (Pi only) | |

### Resolve Protocol

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Status badge `resolveStatusBadge` | Badge | Disconnected / Connecting / Connected | GET /api/resolve/status | N/A | Resolve was removed from TPGC: PGenerator has its own Resolve server, and HCFR/DisplayCAL drive PGenerator and madTPG directly, so TPGC does not relay calibration software patches |
| Calibration PC address `resolveIp` | Text | placeholder: an address on the local network | Address of the PC running HCFR or DisplayCAL | N/A | Resolve was removed from TPGC: PGenerator has its own Resolve server, and HCFR/DisplayCAL drive PGenerator and madTPG directly, so TPGC does not relay calibration software patches |
| Port `resolvePort` | Number | default 20002; 1-65535 | | N/A | Resolve was removed from TPGC: PGenerator has its own Resolve server, and HCFR/DisplayCAL drive PGenerator and madTPG directly, so TPGC does not relay calibration software patches |
| Patch Size Override `resolvePatchSize` | Dropdown | ""=Auto (follow software) (default); 2=2% Window; 5=5% Window; 10=10% Window; 18=18% Window; 25=25% Window; 50=50% Window; 75=75% Window; 100=100% Full Field | Saved locally/config (`resolvePatchSizeChanged`) | N/A | Resolve was removed from TPGC: PGenerator has its own Resolve server, and HCFR/DisplayCAL drive PGenerator and madTPG directly, so TPGC does not relay calibration software patches |
| Force centered patch `resolveForceCenter` | Checkbox | default off | Ignores the window position sent by the software | N/A | Resolve was removed from TPGC: PGenerator has its own Resolve server, and HCFR/DisplayCAL drive PGenerator and madTPG directly, so TPGC does not relay calibration software patches |
| Connect / Disconnect | Buttons | | POST /api/resolve/connect; POST /api/resolve/disconnect (POST /api/resolve/cancel while connecting) | N/A | Resolve was removed from TPGC: PGenerator has its own Resolve server, and HCFR/DisplayCAL drive PGenerator and madTPG directly, so TPGC does not relay calibration software patches |

## 10. UI Settings

Browser-local preferences (localStorage), never sent to the device.

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Interface Layout | Two-button toggle | tablet=Tablet (default); desktop=Desktop (width at least 1024 px) | `pgSetLayoutPreference()` | N/A (Pi only) | Web layout only |
| Theme | Two-button toggle | dark=Dark (default); light=Light | `pgSetThemeMode()` | Done | Preferences > Interface > Theme: Dark (default) or Light; applies at once to every window and chart and is saved |
| Chart Focus | Two-button toggle | on=On (default); off=Off | Highlights the selected patch on greyscale charts and dims the others (not during a run) | Done | Preferences, Interface: Chart focus (on by default) |
| Desktop Zoom `pgDesktopZoom` | Dropdown | 0.75=75%; 0.8=80%; 0.9=90%; 1=100% (default); 1.1=110%; 1.25=125% | `pgSetDesktopZoom()` | Done | Preferences, Interface: Zoom 75-125 %, scales every window |

## 11. Session

### Session card

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| New Session | Button | | Saves the current session to history, then opens the New session dialog (`meterNewSession`) | Done | Sessions window 'New session' with a name box above the list, and the Calibration prompt's name box with 'Start new session'. An empty box uses the default name shown in it, "YYYY-MM-DD <mode> <display>" (today, the Calibration page's signal mode, the connected LG TV's model when known; max 80, cleaned like the reference). Empties the Calibration charts; every run is already saved to the list as it finishes, and each run of the new session carries its name. |
| Export | Button | | Exports measurements matching the active signal mode as an HCFR v17 CHC file (built in the browser by `hcfr_chc.js`; greyscale, saturation, ColorChecker and unmatched readings are mapped) | Done | Sessions window 'Export HCFR...': newest greyscale, saturation and colour runs of the selected run's session in its signal mode (only that session's run files are read) as an HCFR v17 .chc (HcfrChc/HcfrSessionMap port: ladder-aligned greyscale, six sweeps, Classic slots with SDR neutral chips as free measurements, primaries/secondaries with saturation fallback, on/off and prime white, preferences, generator range). Tested round trip. |
| Import | Button + file picker (.chc) | | Parses an HCFR CHC (supported historical versions) into preserved chart series and maps analysis preferences; never changes output | Done | Sessions window 'Import HCFR...': parses CHC file v1-3 / measurements v1-17 into saved runs (greyscale, near black/white, saturations, ColorChecker with HCFR GCD patches and targets, free measurements); signal from the gamma type; output untouched. |
| Format note `meterHcfrSessionStatus` | Text | Result of the last import/export | Local | Done | Result line under the HCFR buttons (counts, versions, signal, generator range, warnings). |

### Session History card

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Current session line | Text | "Current session: <name>" or "No session yet..." | GET /api/sessions | Done | 'Current: <run> (date), shown in the Calibration charts' / 'No run opened yet...' / new-session text. |
| History list | List rows | Name, "Current" badge, summary (series count, signal modes, display, date) | GET /api/sessions | Done | Saved runs grouped by calibration session (sessions ordered by their newest run, runs newest first). Each group starts with a header: session name, run count and 'current session' for the session new runs go to; runs from before sessions are grouped under 'Runs from before sessions'. Rows: run title with '(current)' badge, time, readings, meter and generator. The list comes from an index of run headers (runs.index in the sessions folder) checked against each run file's size and write time, so only new or changed run files are read; a missing, damaged or other-version index is rebuilt from the run files. Full runs load only when one is selected, opened or exported. |
| Open | Row button | Disabled for the open session | Saves the current one (POST /api/sessions/save), loads GET /api/sessions/data?id=, sets POST /api/sessions/current?id= | Done | Open (disabled for the current run) opens the run's whole session the way Continue does (CalibrationPageViewModel.OpenSavedSession): every run with the same session id is restored and goes to the report (earlier report series are dropped), the chosen run stays on the charts and tables, its session becomes the current session for new runs, and Calibration is shown. A run from before sessions opens alone. |
| Rename | Row button | Prompt, max 80 chars | POST /api/sessions/rename?id=&name= | Done | Two inline renames, max 80 characters: Rename (the run's title, saved to the run file) and Rename session in the run details (the session name, saved to every run of that session; the current session's next runs take it too). Renaming a run does not affect re-read merging: a run with a series key matches on it, and an older run without one matches on series type, signal and the series' point count (fewer points only when it was stopped early), never on its title. |
| Delete | Row button | Disabled for the current session; confirm | POST /api/sessions/delete?id= | Done | Inline confirm, no modal: the first click turns the button into "Confirm delete" with a Cancel button and a warning line naming the run; changing the selection cancels. Disabled for the run shown in Calibration and for the run Calibration merges re-reads into. TPGC deletes one run (one file), not a whole session; if Calibration's current run id ever names a deleted run it is cleared, so a later re-read saves as a new run. |
| Refresh | Behaviour | Auto-refresh after save | GET /api/sessions | Done in TPGC | TPGC Refresh button; the list also refreshes after each saved run, a new session, a rename and a delete. Listing reads the header index, not every reading. |
| Session autosave | Behaviour | Series cache saved to the device after changes | POST /api/sessions/save?id=&series=&modes=&display= with the series JSON (schema 1) | Done in TPGC | TPGC writes each run to the data folder as one JSON file (with its session id and session name) and updates the header index in the same step. |
| Calibration session dialog `pgSessionModal` | Modal on entering Calibration | Last session name + summary; Continue this session; New session name (default "YYYY-MM-DD <mode> <display>", max 80); Start new session; Decide later / Cancel | Continue: open current; Start new: save current then start empty | Done | Non-modal 'Calibration session' prompt at the top of the Calibration panel when saved runs exist: session name, run count and newest run of the saved current session (the newest run's session when the current one has no runs yet) + summary; a new-session name box showing the default "YYYY-MM-DD <mode> <display>" (max 80); Continue this session / Start new session / Decide later. Continue restores every run with that session id (not the newest runs in the list) and replaces the report series. |
| Storage note | Text | Sessions kept on the device and included in system exports | Info | N/A (Pi only) | TPGC keeps them in the user's data folder |

## 12. System

### Device Info

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| CPU Usage | Stat card + bar | % and detail line | GET /api/stats | N/A (Pi only) | |
| Memory Usage | Stat card + bar | % and used/total | GET /api/stats | N/A (Pi only) | |
| Info grid `infoGrid` | Key/value grid | Hostname, Resolution, Uptime, Temp, RAM, GPU Mem, one row per network interface | GET /api/info | N/A (Pi only) | Remote PGenerator: a short "connected device" panel (name, version, resolution) would be useful on the Generator page |

### GPU Memory

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Current `gpuMemInfo` | Info | Current allocation | GET /api/info / GET /api/boot/memory | N/A (Pi only) | |
| GPU Memory Allocation `gpu_mem` (Pi 4) | Dropdown | 64=64 MB; 128=128 MB; 192=192 MB; 256=256 MB | | N/A (Pi only) | |
| Graphics Memory (CMA pool) `cma_mb` (Pi 5) | Dropdown | default=64 MB (default); 128; 192; 256; 320; 384; 512 (MB) | | N/A (Pi only) | |
| Apply & Reboot | Button | | POST /api/boot/memory | N/A (Pi only) | |

### Fan

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Fan info `fanInfo` | Info | Present / rpm / speed n of m / Running / Stopped | GET /api/boot/fan | N/A (Pi only) | |
| Fan Starts At `fan_setting` | Dropdown (dynamic) | off=Off; one option per supported temperature "<n> °C", default marked "(default)" | | N/A (Pi only) | |
| Apply | Button | | POST /api/boot/fan; reboot offered only if needed | N/A (Pi only) | |

### Software Update

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Current / Latest / Published | Info | Versions and date; release-notes tip with link | GET /api/update/check | N/A (Pi only) | TPGC needs its own app updater (not parity) |
| Update Source Repo `otaRepo` + Save | Text + button | placeholder "owner/repo or a GitHub URL"; empty restores the default | POST /api/update/repo | N/A (Pi only) | |
| Check for Updates | Button | | GET /api/update/check | N/A (Pi only) | Remote PGenerator: could show "update available" for the connected device |
| Install Update | Button (shown when newer) | | POST /api/update/apply | N/A (Pi only) | |
| Update status | Text | Progress and result | Local | N/A (Pi only) | |

### Backup & Logs

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Submit Logs | Button | | POST /api/submit_logs, downloads a diagnostic bundle | Done in TPGC | File, Save Diagnostic Bundle...: a zip with system information, the settings files and any logs; no TV keys, sessions or profiles |
| Export System Settings | Button | | POST /api/system-backup/export, downloads a .pgbackup (config, custom series, meter and ICC profiles, calibration history, LUTs, DV configs, reports, user media) | Done in TPGC | File, Export Settings and Data...: the whole data folder (settings, sessions, custom series, meter and ICC profiles, LUTs, history) as a .tpgcbackup zip with a manifest; TV pairing keys are left out |
| Import System Settings | Button + file picker (.pgbackup) | | POST /api/system-backup/import | Done in TPGC | File, Import Settings and Data...: confirms, checks the manifest, keeps the replaced files in backups/before-import-*.zip, ignores paths outside the data folder and pairing keys |
| Backup to USB | Button | | POST /api/system-backup/usb-export | N/A (Pi only) | |
| Backup status | Text | | Local | Done in TPGC | Result dialog with the file count, size and notes, or the error |

## 13. Live Information drawer and secondary cards

The desktop layout has a right-hand "Live Information" drawer. The HDMI-CEC and HDMI Infoframes cards are tagged for workspaces that are not in the sidebar (integrations, diagnostics) and are reached through this drawer or the tablet dashboard.

### Live Information drawer

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Drawer toggle / close | Edge button | Collapsed by default | Local | Done | Right-hand Live Information panel in the main window, closed by default; View > Live Information (F9), the status bar button or its close button; the state is remembered |
| Display Output grid | Key/value grid | Resolution, signal mode, bit depth, format, colorimetry, range; Metadata subgrid (EOTF, primaries, luma, CLL, FALL or DV values) | From config and info polls | Done | Display Output: generator, resolution, signal mode (DV transport), bit depth, format, colorimetry, range and an HDR metadata block (EOTF, primaries, mastering peak/min, MaxCLL, MaxFALL) for a PGenerator; display, HDR, bit depth, swap chain and peak for the built-in window; madVR levels; plus the correction LUT, the patch on screen, the meter and display control, refreshed every second |
| HDMI Infoframes (AVI, DRM/HDR) | Text | Decoded infoframes or "No data" | GET /api/infoframes | N/A (Pi only) | Remote PGenerator could still show them |
| HDMI-CEC section | Status + buttons | Power On, Standby, Volume +, Volume -, Mute, Scan, device list | See HDMI-CEC | N/A (Pi only) | |
| Device Info grid | Key/value grid | As Device Info | GET /api/info | N/A (Pi only) | |

### HDMI-CEC

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Status `cecStatus` | Text | "Checking...", TV power state | GET /api/cec/status | N/A (Pi only) | TPGC: LG power via webOS is possible on the LG page |
| Power On / Standby / Switch Input | Buttons | | POST /api/cec/on, /api/cec/off, /api/cec/active | N/A (Pi only) | Remote PGenerator |
| Volume Up / Volume Down / Mute | Buttons | | POST /api/cec/volup, /api/cec/voldown, /api/cec/mute | N/A (Pi only) | |
| CEC Bus Devices: Scan CEC Bus + list | Disclosure + button + list | "Not scanned yet" | POST /api/cec/scan | N/A (Pi only) | |

### HDMI Infoframes

| Control | Type | Options / default / range | Action / endpoint / data shown | TPGC status | Notes |
|---|---|---|---|---|---|
| Refresh | Button | | GET /api/infoframes | N/A (Pi only) | Remote PGenerator |
| AVI InfoFrame | Hex + decoded fields | Colour format, colorimetry, range, VIC | GET /api/infoframes | N/A (Pi only) | Remote PGenerator |
| DRM InfoFrame | Hex + decoded fields | EOTF, primaries, white point, max/min DML, MaxCLL, MaxFALL | GET /api/infoframes | N/A (Pi only) | Remote PGenerator |

## 14. Prioritised missing items by TPGC page

Priority 1 items block a usable calibration workflow. Priority 2 items complete parity for the common workflows. Priority 3 items are refinements. "Engine exists" means a TPGC library already does the work.

### Overall top 15

1. **Calibration targets** (Calibration): target colourspace, target gamma/EOTF, white point and custom D65, target white and black luminance with Measure and Use measured, HDR BT.2390 roll-off and diffuse white. TPGC grades everything against a fixed gamma 2.2 or PQ today.
2. **Output settings for a remote PGenerator** (Generator): resolution, signal mode (SDR, HDR10, HLG, Dolby Vision), bit depth, colour format, colorimetry, range, Defaults, Apply & Restart with the restart wait. Engine exists.
3. **HDR metadata and Dolby Vision output** (Generator): EOTF, mastering primaries, Max/Min Luma, MaxCLL, MaxFALL; DV transport, map mode and luma, EDID DV block with "Use display peak & black". Engine exists for the PGenerator path.
4. **LG greyscale Auto Cal wizard** (Calibration): use case, gamma target, panel type and CCSS, picture mode reset, panel-light setup with live white, target ΔE, Dark Detail, progress, results, Stop. Engine exists (`LgCalibrationSession`).
5. **LG picture mode and Display Control** (LG Display): picture mode select per signal and TV generation, calibration mode, the capability-driven picture settings grid (about 32 settings), Reset Picture Mode, Apply to All Inputs, Verify this TV. Engine exists (`LgCapabilityLibrary`, `LgPictureModes`).
6. **3D LUT measure, solve and upload** (3D LUT and Calibration): profiling series choice (matrix, skeleton, hybrid 3³/5³/9³, lattice), Build 3D LUT, solve progress, solved-LUT library with .cube, .3dl and madVR .3dlut downloads, LG 3D LUT AutoCal with probe-gated upload and Retry upload.
7. **Full Auto Cal** (Calibration): picture mode to calibrate into, greyscale then colour 3D LUT then cleanup, Dark Detail, Tone Mapping Shadow Fix, 3D LUT profiling method, post-cal report.
8. **Series catalogue and custom series** (Calibration): the complete greyscale, colour and saturation series lists per signal mode, 2-point levels, custom greyscale values, custom series editor and manager, CSV/CCFX import. Engine exists for most built-in sets.
9. **Analysis charts** (Calibration): EOTF chart, CIE chromaticity chart with targets/gamut/locus/drop lines and 3D view, colour ΔE chart, series averages table, ΔE formula choice, grey reference mode, per-channel gamma, log scales, tooltips, Chart Focus and zoom.
10. **Interactive reading** (Calibration): Continuous read, patch thumbnail strip with Read Selection, Clear Chart Data, Calibrate Meter (dark calibration), live reading with Δx/Δy/ΔY/ΔE and RGB bars, simulated-meter toggle.
11. **Meter and pattern timing settings** (Calibration or Settings): meter delay, pattern delay, refresh-rate mode, low-light handler, pattern insertion (time and patch based), stabilization pattern, series-complete beep, observer, USB-unstable warning, spectro setup prompts. Engine partly exists (`SpotreadOptions`, `MeterAveraging`).
12. **Meter Profiler** (Meter Profiler): correction library list, upload/import (.ccss, .ccmx, .edr, .ti3, .csv), spectral viewer chart, export, delete; Create CCSS / CCMX from a reference meter or matrix. Engine exists (`CorrectionLibrary`).
13. **Reports and export** (Calibration): CSV export of readings, measurement report (series selection, HTML or PDF), before/after report from Auto Cal.
14. **Session handling** (Sessions): reopen a session into the charts, rename, current-session dialog on entering Calibration, HCFR CHC import and export.
15. **Diagnostic patterns** (Patterns): black/white clipping, colour bars, grey ramp, overscan tiles with a "Showing ... Stop" strip, then user images and videos and the AVS SDR clips.

### Generator page

- P1: Output settings for a remote PGenerator (Resolution, Signal Mode, Bit Depth, Color Format, Colorimetry, Range, Defaults, Apply & Restart).
- P1: HDR Metadata fields and Dolby Vision fields (PGenerator); HDR metadata for the built-in generator in HDR10.
- P2: Read-only output description for the built-in generator (mode, depth, range as the OS reports them).
- P2: Live output panel (resolution, signal, metadata) and, for a remote PGenerator, its decoded AVI/DRM infoframes.
- P3: madTPG Fullscreen/Window buttons and status; idle screen settings of a remote PGenerator; remote PGenerator update/reboot/shutdown.

### Patterns page

- P2: Built-in diagnostic patterns with per-pattern info and a global "Showing / Stop" strip.
- P3: User image and video library (add, show, delete); AVS HD 709 clips (needs video playback in the built-in generator).

### Calibration page

- P1: Target settings (colourspace, gamma/EOTF incl. BT.1886, 2.2, 2.4, sRGB, PQ, HLG, DV; white point, custom D65; target white/black; HDR roll-off).
- P1: LG Auto Cal wizard (greyscale) and Full Auto Cal; Stop and retry paths.
- P1: Complete series lists per signal mode; 2-point levels; custom greyscale values.
- P2: Continuous read, thumbnail strip with Read Selection, Clear Chart Data, Calibrate Meter, simulated meter toggle.
- P2: EOTF, CIE and colour ΔE charts; series averages; ΔE formula and grey-reference choices; tooltips, Chart Focus, zoom.
- P2: Meter timing and stabilization settings (delays, refresh mode, low light, pattern insertion, stabilization, beep).
- P2: LG white-balance live adjust widget (2-point and 20-point RGB gains from the chart).
- P2: DV Config (Measure & Upload), tone map Measure & Upload, Shadow Fix.
- P2: CSV export and measurement report.
- P2: Automation queues: queue builder, saved recipes, readiness check, live run with ETA, history (the WebUI Automation workspace, about 165 controls).
- P3: Custom series editor/manager and CSV/CCFX import; correction LUT; RGB cube view; meter-noise whiskers.

### 3D LUT page

- P1: Profiling series selection and Build 3D LUT (measure, solve, progress, result).
- P2: Solved LUT library (download .cube/.3dl/.3dlut, send to madVR, delete); lattice series generator.
- P3: .cube and madVR .3dlut import with preview; interactive 3D cube viewer.

### Display Profiler page

- P2: The five-step ICC builder: profile settings (type, curve, algorithm, cLUT size, ICC version, CICP), patch generator (local), test targets (presets and step counts, pre-read optimisation), meter, review and build with progress.
- P2: Profile history: download, install and apply, self-check, fine-tune, make a 3D LUT, delete.
- P3: Profile Check report (rating, fit distribution, largest errors, MHC2 check); fine-tune report.

### Meter Profiler page

- P2: Correction library: list, upload/import, view spectrum, export, delete.
- P3: Create CCSS (reference spectro) and CCMX (reference meter, matrix entry or JSON).

### LG Display page

- P1: Picture mode selection (per signal and model generation) and calibration mode.
- P1: Display Control grid of picture settings driven by the capability database.
- P2: Reset Picture Mode, Apply to All Inputs (with warning), Verify this TV and its report, panel-light write test.
- P2: Calibration history with reupload and download.
- P2: PIN pairing, Forget Pairing, "Not now" on the detected-TV prompt, command status banner.
- P3: Header "Display" status line on every page.

### Sessions page

- P2: Open a saved session into the Calibration charts; Rename; New session and current-session dialog.
- P2: HCFR CHC export and import.

### Settings page

- P2: Chart Focus on/off; diagnostic bundle (logs and settings); export and import of the TPGC data folder.
- P3: Light theme; interface zoom; Resolve/network pattern-target settings when `Tpgc.Server` exists (address, port 20002, patch size override, force centred patch).

### Not applicable to TPGC

Wi-Fi client, access point, Bluetooth PAN, HDMI-CEC, GPU memory, fan, Pi software update and update source, USB backup, Pi CPU/memory/temperature, wrong-HDMI-port warning, tablet/desktop web layout, Patch Companion pairing. A few of these can still be shown for a remote PGenerator (noted per row above).
