# Windows client and scrcpy integration

## Goal

Add a Windows 11 desktop client that displays an Android device inside the client and routes PC keyboard/mouse input through XtMapper's existing keymap engine. The game continues running on Android.

The Android APK remains the mapping engine and permission/bootstrap component. The Windows client is the display, device-connection, and input-capture frontend.

## Findings from scrcpy

scrcpy is a host/device application, not just a screen-capture library:

- The Windows host client starts a matching Java server on Android using ADB and transfers the server payload.
- The Android server captures a display Surface and encodes frames with Android MediaCodec (H.264 by default; other codecs are supported).
- The host receives the encoded stream over an ADB tunnel, demuxes and decodes it with FFmpeg, then renders frames in an SDL window.
- Audio uses a separate stream and can be disabled independently.
- Control uses a separate bidirectional socket. The host serializes keyboard, mouse, clipboard and device-control messages; the Android server receives and injects them.
- The protocol is explicitly internal and version-coupled: the host client and Android server must use matching versions.

References:
- https://github.com/Genymobile/scrcpy
- https://github.com/Genymobile/scrcpy/blob/master/doc/develop.md

## Critical integration decision

Do **not** use scrcpy's normal keyboard/mouse injection for mapped gameplay. That would send raw input to Android and bypass XtMapper's profiles, D-pad behavior, Mouse Aim, swipe keys, macros and other mapping logic.

Instead, keep two independent paths:

1. **Video/audio path — scrcpy**
   - Start scrcpy in display-only mode (initially `--no-control`).
   - Use its matching bundled host/server version.
   - The Windows client owns the display window and connection lifecycle.
   - Audio can be enabled after the first video/input milestone.

2. **Mapped-input path — XtMapper**
   - Add a small authenticated desktop-input transport to the privileged XtMapper daemon.
   - The Windows client sends normalized key-down/key-up, relative mouse motion, mouse buttons and wheel events.
   - The Android bridge converts those messages into the same internal event path used by physical input, so `KeyEventHandler` and `MouseEventHandler` continue to own mapping behavior.
   - Never issue one ADB shell command per key or mouse event; that would add latency and create process churn.
   - On disconnect, focus loss, pause or shutdown, release every held key/button and cancel active synthetic pointers.

The bridge must be authenticated per session with a random token, bound to the active ADB session, size-limited, and closed when the XtMapper service stops. Do not expose an unauthenticated TCP listener on the phone's network interfaces. Prefer an Android abstract local socket reached through an ADB forward/reverse tunnel.

## Current implementation status (experimental)

The `dev` branch now contains a separate .NET 8 WPF Windows client and an initial authenticated Android input bridge. This is a working implementation foundation, not yet a hardware-validated TC Games replacement.

The Windows client currently:
- Detects authorized ADB devices over USB.
- Launches scrcpy with `--no-control` in a separate window.
- Creates an ADB forward to the Android daemon's abstract local socket.
- Reads a per-session token from `/data/local/tmp/xtmapper-input.token`.
- Captures keyboard/mouse input while the scrcpy process is foreground and forwards mapped events to XtMapper.
- Releases held inputs on focus loss and bridge disconnect.

The Android daemon currently:
- Starts the local input bridge with the active `InputService` session.
- Authenticates the desktop client with a random 256-bit token.
- Validates event types and mouse codes.
- Routes keyboard events into the same `KeyEventHandler` path used by physical evdev input, and mouse events into `MouseEventHandler`.
- Releases tracked keys/buttons when the desktop connection closes or the mapping session stops.

The existing Android engine still provides the following foundations:

- `settings.gradle.kts` includes only `:app` and `:app:hidden-api`.
- `RemoteService` owns the active input service and routes physical evdev / Wayland events.
- `InputService` owns `KeyEventHandler`, `MouseEventHandler`, and privileged touch injection.
- `KeyEventHandler.handleEvent()` already handles keyboard mappings, D-pad, swipe/shift keys and macros.
- `MouseEventHandler` already handles relative/absolute pointer movement, Mouse Aim, wheel and buttons.
- `Input.kt` contains adapted pointer-state classes under `com.genymobile.scrcpy`; these are pointer bookkeeping helpers, not the scrcpy desktop streaming client.
- The existing shell/ADB startup path can run the privileged daemon. It is a useful bootstrap, but it does not provide a Windows UI or a desktop-to-mapper input protocol.

The WPF client now hosts the scrcpy native window inside its game surface. The embedded-window behavior, display scaling, rotation and focus handling still require validation on different Windows systems and scrcpy releases. The current text protocol is newline-delimited UTF-8 (not a binary protocol) and is intentionally small while the bridge is being validated.

## Proposed repository layout

Keep the existing Android application intact and add a separate Windows client:

```text
MeuFork/
  app/                         # Existing Android APK and mapping engine
  app/hidden-api/
  desktop/
    windows/                   # Windows 11 client (separate build)
      src/
      resources/
      runtime/
        scrcpy/                # Version-pinned scrcpy distribution
  docs/
    windows-client-integration.md
```

The Windows client is a .NET 8 WPF application. Keep the Android app and desktop client independently buildable. Do not add Windows dependencies to the Android Gradle build.

## Implementation milestones

### Milestone 1 — Windows client and display pipeline

- [x] Add a Windows client shell with device list / connect / disconnect.
- [x] Detect ADB and authorized connected devices.
- [x] Launch scrcpy in display-only mode (`--no-control`).
- [x] Pin scrcpy v5.1 and bundle its verified Windows x64 distribution plus Android Platform Tools in the Windows artifact.
- [ ] Verify USB connection, rotation, resizing, reconnect and graceful shutdown on physical devices.
- [x] Add a native WPF host that embeds the scrcpy window inside the Windows client.

Status: initial Windows x64 build succeeded in GitHub Actions. Physical-device validation remains outstanding.

### Milestone 2 — desktop-to-XtMapper input bridge

- [x] Add an authenticated abstract local socket endpoint to the Android daemon.
- [x] Use a random per-session token and an ADB forward tunnel.
- [x] Route keyboard events through the existing physical-evdev mapping path.
- [x] Route mouse movement/buttons/wheel through `MouseEventHandler`.
- [x] Track and release held keys/buttons on disconnect and focus loss.
- [x] Add authenticated profile list/read/save commands over the existing bridge.
- [x] Add a Windows profile list and text-rule editor that saves to Android SharedPreferences and requests a runtime reload.
- [x] Add Windows keyboard/mouse capture while the scrcpy window is foreground.
- [ ] Validate actual WASD/D-pad, Mouse Aim, macros, and touch behavior on a physical Android device and in Free Fire.
- [ ] Add protocol negotiation/version compatibility and stronger session lifecycle tests.

Status: input bridge and first profile-management editor are implemented in source. The editor currently edits profile rules as text; drag-and-drop visual placement, conflict revisions, CI compilation of these newest commits and physical gameplay validation remain open.

### Milestone 3 — integrated game window

- [x] Host the mirrored display inside the Windows client window through a native WPF child surface.
- [ ] Add mapping-editor overlay and coordinate scaling based on the actual Android frame dimensions.
- [ ] Add fullscreen, aspect-ratio handling, resolution/FPS/bitrate options and reconnect feedback.
- [ ] Validate resizing, rotation, DPI scaling and focus transitions on physical devices.

Status: the embedding path is implemented; hardware/display validation and the editor overlay remain open.

### Milestone 4 — wireless and polish

- Add ADB-over-Wi-Fi pairing/connection.
- Add optional audio forwarding.
- Add saved device settings, per-game profiles and diagnostics.

## Important technical constraints

- scrcpy's host/server protocol is internal and changes between versions. Bundle and launch a matched release; do not implement a second client against undocumented packets unless we deliberately pin and maintain that protocol.
- scrcpy is Apache-2.0 licensed. Preserve its license and notices when redistributing its binaries/source.
- ADB debugging must be enabled. Some OEM builds impose additional security toggles for raw input injection; XtMapper's privileged shell/Root/Shizuku backend remains the authority for mapped touch injection.
- Do not promise that every Android/OEM version behaves identically before testing on physical devices.
- The first milestone should prioritize the user's Windows 11 machine and USB. Wi-Fi, audio and advanced display settings follow after the core path works.

## Repository safety rules

- Preserve the existing Android app, profiles, input backends and tests.
- Add desktop files in a separate directory.
- Make focused commits per milestone.
- Do not replace the existing input injection engine with scrcpy's injector.
- Build and test the Android APK and Windows client independently.
