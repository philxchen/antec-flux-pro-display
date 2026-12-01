# antec-flux-pro-display

[![Windows 11 x64](https://img.shields.io/badge/platform-Windows%2011%20x64-0078D4?logo=windows11&logoColor=white)](#requirements)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](#quick-start)
[![No NuGet dependencies](https://img.shields.io/badge/NuGet%20dependencies-0-success)](#dependencies)
[![Native HID](https://img.shields.io/badge/display-native%20HID-informational)](#what-it-does)

Tiny Windows background app that writes live CPU and GPU temperatures to the
USB HID display built into the Antec Flux Pro case.

This project is intentionally small: no tray icon, no GUI, no telemetry, no
installer framework, and no broad hardware abstraction layer. It exists to do
one thing reliably: keep the case display updated with temperatures from native
Windows APIs, NVIDIA NVML, and PawnIO.

## What It Does

- Finds the Antec Flux Pro display controller at `VID_2022&PID_0522`.
- Writes the 12-byte HID temperature payload expected by the display.
- Reads Ryzen CPU package temperature through PawnIO and the vendored
  `AMDFamily17.bin` module.
- Reads NVIDIA GPU temperature through the installed driver's `nvml.dll`.
- Runs once for testing or continuously as a highest-privilege logon scheduled
  task.
- Degrades gracefully: unavailable CPU or GPU readings are shown as unknown
  digits instead of crashing the loop.

## Supported Setup

| Area | Support |
| --- | --- |
| OS | Windows 11 x64 |
| Runtime | .NET 10 |
| Case display | Antec Flux Pro HID display, `VID_2022&PID_0522` |
| CPU temperature | AMD Ryzen via PawnIO and `AMDFamily17.bin` |
| GPU temperature | First NVIDIA GPU reported by NVML |
| Startup | Windows Scheduled Task at logon with highest privileges |

This is not a generic hardware monitor. Other cases, LCDs, sensor chips, AMD
GPUs, Intel iGPUs, and multi-GPU selection are outside the current scope unless
the implementation can stay narrow and native.

## Requirements

- Windows 11 x64
- .NET 10 SDK to build, or .NET 10 runtime to run a framework-dependent publish
- NVIDIA display driver with NVML available as `nvml.dll`
- PawnIO installed and running for Ryzen CPU temperature
- An elevated terminal for CPU temperature checks and scheduled task install

Check PawnIO:

```powershell
sc.exe query PawnIO
```

Expected state:

```text
STATE              : 4  RUNNING
```

## Quick Start

Build and publish:

```powershell
dotnet publish .\AntecFluxProDisplay\AntecFluxProDisplay.csproj -c Release -r win-x64
```

Run one elevated test update from the publish directory:

```powershell
.\antec-flux-pro-display.exe --once --console
```

Install the logon task from the same elevated terminal:

```powershell
.\antec-flux-pro-display.exe --install-task --console
```

After logon, the app runs in the background and updates the display once per
second by default. It writes to the HID display when a temperature changes,
and sends a heartbeat write every 15 seconds while the displayed values stay
the same. The continuous loop runs at below-normal priority with Windows
execution-speed throttling enabled to reduce background resource use.

## Commands

```powershell
dotnet build .\AntecFluxProDisplay\AntecFluxProDisplay.csproj -c Release
dotnet publish .\AntecFluxProDisplay\AntecFluxProDisplay.csproj -c Release -r win-x64
.\antec-flux-pro-display.exe --once --console
.\antec-flux-pro-display.exe --install-task --console
.\antec-flux-pro-display.exe --uninstall-task --console
.\antec-flux-pro-display.exe --poll-ms 1000 --console
```

Options:

| Option | Description |
| --- | --- |
| `--once` | Write one display update and exit. |
| `--poll-ms <value>` | Poll interval in milliseconds. Minimum `250`, default `1000`. |
| `--install-task` | Create the `AntecFluxProDisplay` logon scheduled task. |
| `--uninstall-task` | Remove the scheduled task. |
| `--log <path>` | Use a custom log file path. |
| `--console` | Attach to the parent console for visible logs. |
| `--help` | Show command-line help. |

## Dependencies

Runtime dependencies are intentionally narrow:

- .NET 10 runtime, Windows x64
- NVIDIA display driver with NVML for GPU temperature
- PawnIO installed and running for Ryzen CPU temperature

There are no NuGet package dependencies. The app does not install or ship a
kernel driver. PawnIO owns the low-level signed driver path needed for Ryzen CPU
package temperature. The app opens the PawnIO kernel device directly and does
not require `PawnIOLib.dll`.

The embedded PawnIO module is vendored from `namazso/PawnIO.Modules` release
`0.2.12`:

```text
third_party\PawnIO.Modules\0.2.12\AMDFamily17.bin
```

The app verifies the embedded module SHA-256 at startup before loading it into
PawnIO.

## How It Works

1. Enumerate present HID devices through `hid.dll` and `setupapi.dll`.
2. Open the display controller matching `VID_2022&PID_0522`.
3. Read CPU temperature from the AMD Family 17h thermal SMN register through
   PawnIO.
4. Read GPU temperature from NVML using NVIDIA GPU index `0`.
5. Encode CPU and GPU values into the display's 12-byte payload and write it to
   the HID device.

The loop reads sensors at the configured polling interval, but avoids redundant
HID writes when the encoded payload has not changed. A 15-second heartbeat keeps
the display refreshed even when temperatures remain steady.

When the continuous loop is stopped with Ctrl+C, it writes `0.0` for both
temperatures before exiting.

## Startup Task

CPU temperature through PawnIO requires elevation, so the startup mode uses Task
Scheduler rather than a normal user startup shortcut.

Install from an elevated terminal in the publish directory:

```powershell
.\antec-flux-pro-display.exe --install-task --console
```

The task is created as:

```text
Name: AntecFluxProDisplay
Trigger: At logon
Privilege: Run with highest privileges
```

If Task Scheduler returns `Access is denied`, the terminal is not elevated.

Remove the task:

```powershell
.\antec-flux-pro-display.exe --uninstall-task --console
```

## Logs

Default log path:

```text
%LOCALAPPDATA%\AntecFluxProDisplay\antec-flux-pro-display.log
```

Common messages:

| Message | Meaning |
| --- | --- |
| `Antec Flux Pro HID display not found` | The case display was not detected at `VID_2022&PID_0522`. |
| `PawnIO driver device could not be opened` | PawnIO is not installed, not running, or the app is not elevated. |
| `NVML init failed` | NVIDIA driver or NVML is unavailable. |
| `One-shot update complete` | `--once` successfully completed one loop iteration. |

## Build Output

The framework-dependent executable is published under:

```text
AntecFluxProDisplay\bin\Release\net10.0-windows\win-x64\publish\
```

Generated `bin\`, `obj\`, logs, and local IDE files are intentionally ignored
and should not be committed.

## Project Philosophy

The goal is a focused, auditable utility for one case display path:

- Prefer native Windows APIs over large dependencies.
- Keep sensor support explicit instead of speculative.
- Keep startup simple and reversible.
- Keep public docs generic unless exact hardware IDs are required.
