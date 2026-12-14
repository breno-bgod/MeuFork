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

## What the current fork already provides

The inspected `dev` branch is still an Android-only Gradle project:

- `settings.gradle.kts` includes only `:app` and `:app:hidden-api`.
- `RemoteService` owns the active input service and routes physical evdev / Wayland events.
- `InputService` owns `KeyEventHandler`, `MouseEventHandler`, and privileged touch injection.
- `KeyEventHandler.handleEvent()` already handles keyboard mappings, D-pad, swipe/shift keys and macros.
- `MouseEventHandler` already handles relative/absolute pointer movement, Mouse Aim, wheel and buttons.
- `Input.kt` contains adapted pointer-state classes under `com.genymobile.scrcpy`; these are pointer bookkeeping helpers, not the scrcpy desktop streaming client.
- The existing shell/ADB startup path can run the privileged daemon. It is a useful bootstrap, but it does not provide a Windows UI or a desktop-to-mapper input protocol.

No Windows desktop module or scrcpy host client is currently present in the repository.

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

The first Windows client can be a .NET desktop application. Keep the Android app and desktop client independently buildable. Do not add Windows dependencies to the Android Gradle build.

## Implementation milestones

### Milestone 1 — prove the display pipeline

- Add a Windows client shell with device list / connect / disconnect.
- Detect ADB and connected devices.
- Launch a pinned scrcpy build in display-only mode.
- Verify USB connection, rotation, resizing, reconnect and graceful shutdown.
- Keep the scrcpy process isolated behind a `ScreenMirrorProvider` interface so it can later be embedded or replaced without changing the mapping engine.

Acceptance: the user can connect an Android phone and see its live screen from the Windows client; no raw scrcpy input is used.

### Milestone 2 — desktop-to-XtMapper input bridge

- Add a versioned binary protocol for key, mouse and release-all events.
- Add an authenticated local socket endpoint to the Android daemon.
- Forward events into the existing mapping handlers, preserving current profiles.
- Capture PC keyboard/mouse input in the Windows client, including relative mouse motion while Mouse Aim is active.
- Ensure focus loss and disconnect always send release-all.

Acceptance: WASD, mapped keys, Mouse Aim, mouse buttons and wheel operate through XtMapper profiles rather than scrcpy's own control injector.

### Milestone 3 — integrated game window

- Host the mirrored display inside the Windows client window.
- Add mapping-editor overlay and coordinate scaling based on the actual Android frame dimensions.
- Add fullscreen, aspect-ratio handling, resolution/FPS/bitrate options and reconnect feedback.

Acceptance: the user can play from one Windows application without managing a separate scrcpy window.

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
