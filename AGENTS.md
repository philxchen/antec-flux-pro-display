# AGENTS.md

## Scope

This repo is a minimal Windows-only C# background app for the Antec Flux Pro case display. Keep it focused on writing CPU and GPU temperatures to the HID display. No GUI, tray app, telemetry, installer framework, or broad hardware matrix.

## Current Design

- Target: Windows 11 x64, .NET 10, C#.
- Display transport: native HID APIs only, `VID_2022&PID_0522`.
- GPU temperature: NVIDIA NVML via the installed driver `nvml.dll`.
- CPU temperature: direct PawnIO driver calls with the vendored `AMDFamily17.bin` module.
- Startup: scheduled task at logon with highest privileges because PawnIO device access requires elevation.
- Dependencies: no NuGet packages. Any new dependency must be clearly justified and preferred only when native APIs are not reasonable.

## Commands

```powershell
dotnet build .\AntecFluxProDisplay\AntecFluxProDisplay.csproj -c Release
dotnet publish .\AntecFluxProDisplay\AntecFluxProDisplay.csproj -c Release -r win-x64
.\antec-flux-pro-display.exe --once --console
.\antec-flux-pro-display.exe --install-task --console
```

Run PawnIO-backed CPU temperature checks from an elevated terminal.

## Repo Hygiene

Do not commit `bin/`, `obj/`, logs, local paths, personal hardware model details, or generated publish output. Keep public docs generic unless exact hardware identifiers are required for functionality.
