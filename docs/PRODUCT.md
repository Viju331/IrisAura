# IrisAura — Product Scope, Support Matrix and Limitations

Status on 2026-11-29 (BLUEPRINT §10 Phase 10). Written for the client and for whoever supports IrisAura after
handover.

## What is released

**IrisAura Island** — a desktop activity surface for Windows: a small pill at the top of the screen that shows what
is happening (media, volume and brightness, battery, Bluetooth devices, microphone/camera use, timers, downloads,
calls (beta), and activities from your own apps through the IrisAura Island SDK), with a hover panel (media card,
calendar strip, optional camera mirror, file tray). Installed per machine with a signed MSI; works offline; sends
nothing over the network.

| Part | Status |
|---|---|
| IrisAura Island app (`IrisAura.Island.exe`) | Release candidate 1.1.0, **development-signed**; production signing pending (KNOWN_ISSUES KI-039) |
| IrisAura Island SDK (.NET, netstandard2.0) and CLI (`irisaura-island`) | Included; see [ISLAND_SDK.md](ISLAND_SDK.md) |
| Offline update verification (`--verify-update`) | Included; no automatic download (KI-043) |

## What is not released

| Part | Why |
|---|---|
| **IrisAura Face Lab** | Research build: face detection, enrolment and a self-check on this PC, with presentation-attack research signals. Not an authentication factor; accuracy and spoof resistance are not measured (KI-055, KI-063). Not packaged (KI-059) |
| **Face sign-in to Windows** | Stopped at the Phase 0B gate: pre-logon camera access could not be proven on the available hardware (ADR 0011). Use **Windows Hello** to sign in |
| Notification banners, calendar events | Need package identity through a signed sparse package and user consent (KI-026, KI-035) |
| Client licensing (§12.6) | Not built: needs the owner's decision on the commercial model and a signature library (see HANDOVER.md) |

## Support matrix

| Item | Supported | Tested |
|---|---|---|
| Windows | Windows 10 version 2004 (build 19041) or later, Windows 11 | Windows 11 26H2 build 26300 (DEV-01) only |
| Architecture | x64; ARM64 MSI is built | x64 only; ARM64 not run on a device (KI-048) |
| .NET | None needed (self-contained) | — |
| Displays | One or more; primary or follow-the-pointer | One 1920×1080 display at 100 % by hand; multi-monitor/mixed DPI by unit tests only (KI-013) |
| Media apps | Any app that publishes Windows media controls | Media Player, Edge, Chrome, Brave; Spotify, Firefox, VLC not tested (KI-021) |
| Accounts | Standard and administrator users; per-user data | DEV-01 user account |
| Cameras (panel mirror) | Any camera Windows can share | Built-in HP TrueVision HD (KI-038) |

The full test record is [HARDWARE_MATRIX.md](HARDWARE_MATRIX.md). A wider device matrix (BLUEPRINT §11.2) needs
test hardware (KI-053).

## Limitations users will notice

- The Island cannot accept or decline calls, and detects calls only in desktop apps (not browser tabs).
- "Hide while its app is in front" treats a browser as one app (all tabs).
- Brightness works on laptop panels; external monitors are not supported (DDC/CI).
- The microphone dot can miss apps that use exclusive-mode capture (KI-028).
- Windows' own volume flyout still appears alongside the Island's volume display.
- Animations can drop 1–5 frames per transition on a busy machine; startup can exceed 0.8 s on first launch
  (KI-011, KI-012).
- New certificates have no SmartScreen reputation: early downloads show an "unrecognised app" warning (§12.4).

## Honest statements for marketing and sales

- Say "works offline" and "sends nothing over the network" — both true for the Island.
- Do not say "Face ID", "face unlock", "secure face sign-in", "spoof-proof" or give any accuracy figure.
- Do not use Apple product names, glyphs or trade dress in product or marketing material (CLAUDE.md,
  BLUEPRINT §0.7); describe IrisAura in its own terms.
