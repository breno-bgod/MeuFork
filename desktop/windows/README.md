# XtMapper Windows (experimental)

Windows 11 desktop frontend for ADB device discovery and scrcpy screen mirroring.

## Requirements

- .NET 8 SDK to build.
- Android Platform Tools (adb.exe).
- A current scrcpy Windows distribution (scrcpy.exe and its companion files).

Executables can be installed on PATH or placed under runtime/platform-tools/adb.exe and runtime/scrcpy/ (keep the complete official scrcpy distribution in that folder).

## Build

    dotnet publish desktop/windows/XtMapper.Windows.csproj -c Release -r win-x64 --self-contained true

The client starts scrcpy with --no-control: it does not send raw input to Android and cannot bypass XtMapper's mapping engine.

## Current scope

This first Windows milestone detects authorized USB ADB devices and starts/stops a separate scrcpy video window. It is not yet the final TC Games-like experience: the authenticated Windows-to-Android mapped-input bridge, in-window video hosting, mapping editor, Wi-Fi pairing and audio are not implemented yet.