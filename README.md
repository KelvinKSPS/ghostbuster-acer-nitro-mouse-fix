<p align="center"><img src="assets/icons/icon-active-256.png" width="120" alt="Ghostbuster icon"></p>

<h1 align="center">Ghostbuster</h1>

<p align="center">
  <b>Phantom touches? Not on my watch.</b><br>
  A user-mode cursor filter for Windows Precision Touchpads that teleport, freeze or fly to a screen corner.
</p>

<p align="center">
  <img alt="Platform: Windows 10/11" src="https://img.shields.io/badge/platform-Windows%2010%2F11-0078D6">
  <img alt="License: MIT" src="https://img.shields.io/badge/license-MIT-green">
  <img alt="Tests: 112 passing" src="https://img.shields.io/badge/tests-112%20passing-brightgreen">
  <img alt=".NET Framework 4.8" src="https://img.shields.io/badge/.NET%20Framework-4.8-512BD4">
</p>

<p align="center">
  <a href="https://github.com/KelvinKSPS/ghostbuster-acer-nitro-mouse-fix/releases/latest"><b>⬇ Download the latest release</b></a>
</p>

![Before/after: cursor trail without and with Ghostbuster](assets/demo.gif)

<p align="center"><i>Simulated from a real capture (replay.jsonl): left, the cursor the device produced; right, what Ghostbuster allowed.</i></p>

**Windows 10/11 only.** No kernel driver, no `testsigning`, nothing for anti-cheat to dislike.

I built it for an Acer Nitro 5 (AN515-46) whose ELAN touchpad saturates in bursts, but the
detection is generic: it works with any Windows Precision Touchpad (PTP).

## Features

- **No kernel driver** - a user-mode mouse hook plus HID decoding, nothing installed in the system.
- **Never touches an external mouse** - it only acts while the internal touchpad is active.
- **Resolution independent** - pixel thresholds scale with the screen diagonal, the screen
  rectangle is read at runtime, and the sensor range comes from the HID descriptor.
- **No injected input** - it only lets a move through or drops it; nothing is synthesized.
- **Bilingual UI** - English and Portuguese, chosen automatically or via config.
- **Tray icon with live counters**, global hotkey, CLI control and a hot-reloaded config file.
- **Tested** - 112 offline checks plus a replay of a real capture.

## The bug it was built for

Under stress the touchpad firmware reports the contact **exactly at the logical
limits** of the sensor matrix:

- `(3235, 2346)`, `(0, 2346)`, `(0, 0)` - the exact max/min values, not real positions;
- a single frame like that is a **300-3050 sensor-unit** jump (a real finger: ~150 worst case);
- the driver turns it into **1800-5915 px in 7 ms** (up to 515 px/ms), sometimes with
  targets outside the screen (`y = -1901`, `x = 2190`).

Bursts of 40-320 ms, dozens per minute under heavy use. It is an electrical/sensor
fault - the filter **masks the symptom**, it does not fix the hardware.

## How the filter decides

It only acts while there is recent PTP activity (an HID report in the last 40 ms),
so an **external mouse is never touched**. Even with the touchpad active, a move is
only blocked if:

| Rule | Default | Why |
|---|---|---|
| Target outside the monitor | 1920x1080 + 48 px margin | no finger asks for that; Windows applies it and the cursor flies |
| Velocity | > 60 px/ms | measured human p99 = 21 px/ms |
| Short jump | > 500 px within < 50 ms | teleport with "low" velocity |
| Sensor anomaly | rail entry + jump > 300 units (or > 1500 units anywhere) | the exact signature |
| Phantom click | up to 30 ms after an anomaly | avoids accidental clicks in the burst |

## Resolution and hardware independence

- The screen rectangle comes from the **virtual screen metrics at runtime**, with
  DPI awareness (coordinates are physical pixels, multi-monitor and negative
  origins included).
- Pixel thresholds are calibrated at **1920x1080** and scaled by the **screen
  diagonal** (4K = 2x, 7680x4320 capped at 4x). Time windows in ms are not scaled.
  Disable with `"scaleThresholdsToScreen": false`.
- The touchpad's logical maximum is **read from the HID descriptor** at startup
  (`sensorSrc=hid` in the log), not hardcoded. The device is found as *any* PTP
  digitizer collection (`UsagePage 0x0D / Usage 0x05`), not by a fixed device path.
  You can override with `sensorMaxX` / `sensorMaxY` in the config.

## Download

Grab `ghostbuster.exe` and `ghostbuster-status.exe` from the
[latest release](https://github.com/KelvinKSPS/ghostbuster-acer-nitro-mouse-fix/releases),
put them in a folder (e.g. `C:\Tools\Ghostbuster\bin\`) together with `config.json`,
and run `ghostbuster.exe --active`.

## Build

Requires Windows and the .NET Framework 4.8 compiler (part of Windows):

```powershell
.\build.ps1
```

Produces `bin\ghostbuster.exe` (daemon), `bin\ghostbuster-status.exe` (control
client) and `bin\ghostbuster-tests.exe`. Stop the daemon before rebuilding - the
running exe is locked.

## Usage

```powershell
cd C:\Tools\Ghostbuster

.\bin\ghostbuster.exe --active      # start already blocking
.\bin\ghostbuster.exe --observe    # start only measuring (blocks nothing)

.\bin\ghostbuster-status.exe status    # counters as JSON
.\bin\ghostbuster-status.exe active    # turn blocking on
.\bin\ghostbuster-status.exe observe   # turn blocking off (bypass)
.\bin\ghostbuster-status.exe reload    # reload config.json
.\bin\ghostbuster-status.exe quit      # stop
```

- **Global hotkey:** `Ctrl+Alt+Shift+F12` toggles ACTIVE <-> OBSERVE.
- **Tray icon:** ghost icon with a status badge (green = blocking, amber = observe);
  right click for *Enable BLOCKING / Switch to OBSERVE*, *Open log*, *Exit*.
- **Log:** `ghostbuster.log` (one line per decision, with `d=` px and `dt=` ms).
- **Config:** `config.json`, hot-reloaded when saved.
- **Language:** `"language": "auto" | "en" | "pt"` (auto follows the Windows UI language).

### config.json fields

| Field | Default | Effect |
|---|---|---|
| `enabled` | true | filter on (false = full bypass) |
| `maxVelocityPxPerMs` | 60 | max accepted velocity |
| `maxJumpPx` / `maxJumpWindowMs` | 500 / 50 | max short jump |
| `minDropPx` | 120 | during an anomaly, only drop peaks above this |
| `anomalyHoldMs` | 60 | suppression window after an anomaly |
| `sensorJumpUnits` | 300 | min jump for a rail entry to count |
| `sensorHardJumpUnits` | 1500 | impossible jump anywhere |
| `ptpActiveWindowMs` | 40 | window that defines "finger on the touchpad" |
| `blockClicksDuringAnomaly` / `clickBlockMs` | true / 30 | phantom click guard |
| `screenMarginPx` | 48 | edge-overshoot tolerance |
| `sensorMaxX` / `sensorMaxY` | 0 | 0 = auto from HID; override only if needed |
| `scaleThresholdsToScreen` | true | scale pixel thresholds by screen diagonal |
| `mode` | observe | initial mode when launched without `--active/--observe` |
| `language` | auto | `auto`, `en` or `pt` |

## Autostart at logon (optional)

```powershell
# no admin needed (Startup folder shortcut):
powershell -ExecutionPolicy Bypass -File .\install-startup.ps1

# maximum privileges (run as administrator, scheduled task):
powershell -ExecutionPolicy Bypass -File .\install-autostart.ps1

# remove either one:
powershell -ExecutionPolicy Bypass -File .\uninstall-autostart.ps1
```

## Known limits

- Only the **system cursor** is filtered (`WH_MOUSE_LL`). Programs that read
  **Raw Input** directly (some games) still see the raw reports.
- During a burst the cursor is frozen for 40-320 ms; when released it catches up
  with your finger at once. In very fast motion that shows as a residual
  100-400 px "jump". Fixing it would require predicting the finger position.
- It does not fix the hardware: if the saturation gets worse, the limits still
  hold, but the number of blocks grows with it.

## Tests

`ghostbuster-tests.exe` runs offline: filter rules and exact boundaries, two-finger
contact tracking, click windows, bypass, a 20k-move fuzz with invariants and
determinism, i18n, the icon builder, and a replay of a real capture
(`replay.jsonl`): the largest applied jump drops from **5915 px to 229 px** while
blocking **0.7%** of the events. Exit code 1 on any failure.

## Support

❤️ If Ghostbuster fixed your phantom touches, a star on the repository already
helps a lot - and sharing it with someone who has the same problem helps more.

This project is free and will stay free. If you want to chip in, you can
[sponsor the project on GitHub](https://github.com/sponsors/KelvinKSPS) - no
obligation, and nothing is ever behind a paywall.

## Files

| File | Role |
|---|---|
| `bin\ghostbuster.exe` | daemon (hook, HID, tray, hotkey, config, pipe) |
| `bin\ghostbuster-status.exe` | control/status client |
| `bin\ghostbuster-tests.exe` | offline test suite + real-capture replay |
| `src\FilterCore.cs` | pure filter core (no Win32) |
| `src\Ghostbuster.cs` | Win32 shell (hook, HID decode, tray, pipe) |
| `src\Lang.cs` | pt/en UI strings |
| `src\IconFactory.cs` | tray icon renderer + ICO builder |
| `src\Tests.cs` | tests and replay |
| `replay.jsonl` | real capture used by the replay (2909 HID reports) |
| `docs\device_info.json` | hardware/driver facts of the original machine |
| `tools\` | diagnostic tools from the investigation (sniffer, probe, decoder) |

## License

[MIT](LICENSE) - use it, fork it, ship it, just keep the notice.
