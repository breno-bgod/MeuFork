# XtMapper Windows (experimental)

Windows 11 desktop frontend for ADB device discovery, embedded scrcpy display-only mirroring, and an authenticated input bridge to the Android XtMapper mapping engine.

## Requirements

- .NET 8 SDK to build.
- XtMapper Android daemon/input mapping service running with an active profile.

The GitHub Actions Windows artifact bundles Android Platform Tools and the verified scrcpy v5.1 Windows x64 distribution under runtime/. When building locally, place adb.exe and its companion files under runtime/platform-tools/, and the complete scrcpy distribution under runtime/scrcpy/. Use the same adb.exe and companion DLLs in both folders so scrcpy and the Windows bridge share one ADB server version.

## Build

    dotnet publish desktop/windows/XtMapper.Windows.csproj -c Release -r win-x64 --self-contained true

## Current workflow

1. Connect an Android phone by USB, enable USB debugging and authorize the PC.
2. Start XtMapper's Android mapping service and activate a profile on the phone.
3. In the Windows client, refresh devices and start the scrcpy display-only mirror.
4. Click "Conectar teclado/mouse". The client creates an ADB forward to the daemon's abstract local socket and authenticates using a short-lived token in /data/local/tmp.
5. Click the embedded game surface and use the keyboard/mouse. Low-level Windows hooks forward mapped key and mouse events to the XtMapper engine only while the pointer is over that surface and the XtMapper window is foreground; switching focus releases held inputs.

The video path uses scrcpy with --no-control and its native window is hosted inside the WPF client. Gameplay input is sent separately to XtMapper; the scrcpy control channel is not used. The Windows low-level keyboard/mouse hooks forward events only while the pointer is over the mirror surface and the XtMapper window is foreground.

## Input bridge protocol

The Android daemon accepts a single authenticated connection at abstract local socket xtmapper-input. The desktop client reaches it through adb forward tcp:0 localabstract:xtmapper-input (ADB assigns a free local port).

Commands are line-delimited UTF-8:

- AUTH <token>
- KEY <linux-evdev-code> DOWN|UP
- MOUSE <linux-evdev-code> <integer-value>
- RELEASE

The bridge validates key labels and permits only relative mouse movement, wheel and supported mouse buttons. Held keys/buttons are released when the client disconnects or the Android input session stops. The token is generated per active daemon session and removed on shutdown.

## Current limitations

- USB/ADB only; Wi-Fi pairing is not implemented.
- The embedded scrcpy window integration is implemented but still needs validation across Windows display scaling, rotation and different scrcpy releases.
- The visual mapping editor overlay and coordinate calibration are future work.
- The desktop bridge has not yet been validated on a physical Android device or in Free Fire. Android CI and Windows compilation do not replace hardware/gameplay testing.
- The mapping profile must already be active in XtMapper on Android.
