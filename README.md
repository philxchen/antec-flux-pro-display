# antec-flux-pro-display

Small Windows background app for the Antec Flux Pro case display.

It writes CPU and GPU temperatures to the case's USB HID display controller:

- Display device: `VID_2022&PID_0522`, `HidUsb`
- CPU temperature: PawnIO driver plus the pinned `AMDFamily17.bin` module from `namazso/PawnIO.Modules`
- GPU temperature: NVIDIA NVML through the installed NVIDIA driver's `nvml.dll`
- Startup: Windows Scheduled Task at logon
- UI: none

## Dependencies

Runtime dependencies are intentionally narrow:

- .NET 10 runtime, Windows x64
- NVIDIA display driver with NVML, for NVIDIA GPU temperature
- PawnIO installed and running, for Ryzen CPU temperature

There are no NuGet package dependencies. The app does not install or ship a kernel driver. PawnIO owns the low-level signed driver path needed for Ryzen CPU package temperature.

The embedded PawnIO module is vendored from `namazso/PawnIO.Modules` release `0.2.8`:

```text
third_party\PawnIO.Modules\0.2.8\AMDFamily17.bin
```

The app verifies the embedded module SHA-256 at startup before loading it into PawnIO.

## PawnIO Setup

Install PawnIO and confirm the driver is running:

```powershell
sc.exe query PawnIO
```

Expected state:

```text
STATE              : 4  RUNNING
```

The app opens the PawnIO kernel device directly and does not require `PawnIOLib.dll`.

## Build

Install the .NET 10 SDK, then:

```powershell
dotnet publish .\AntecFluxProDisplay\AntecFluxProDisplay.csproj -c Release -r win-x64
```

The framework-dependent executable is published under:

```text
AntecFluxProDisplay\bin\Release\net10.0-windows\win-x64\publish\
```

## Run Once

CPU temperature through PawnIO requires elevation. Run from an elevated terminal:

```powershell
.\antec-flux-pro-display.exe --once --console
```

## Install Startup Task

Run from an elevated terminal in the publish directory. The task is created with `Run with highest privileges` so it can open the PawnIO device:

```powershell
.\antec-flux-pro-display.exe --install-task --console
```

If Task Scheduler returns `Access is denied`, the terminal is not elevated.

Remove it with:

```powershell
.\antec-flux-pro-display.exe --uninstall-task --console
```

Logs are written to:

```text
%LOCALAPPDATA%\AntecFluxProDisplay\antec-flux-pro-display.log
```
