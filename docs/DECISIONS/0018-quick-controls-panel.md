# 0018 — Quick controls above the notifications, opened from a screen-edge tab

- **Status:** accepted
- **Date:** 2026-12-01
- **Release:** IrisAura Island 1.2.0
- **Amends:** ADR 0015 (notification drawer), ADR 0017 §8 (screen edge)
- **Owner request (2026-12-01):** at the right screen edge show a button that opens a glass drawer with brightness and
  volume bars and the items of the Windows quick-settings flyout (Wi-Fi, Bluetooth, airplane mode, accessibility,
  energy saver, live captions, night light, mobile hotspot, nearby sharing, cast, project), with the notification list
  below; only the notification list scrolls. The owner shared screenshots of another vendor's control centre as the
  look they like.

## Decision

1. **Screen-edge tab.** Reaching the right edge (rightmost display, middle 60 % of its height, 150 ms, no mouse button
   down, not in full screen) shows a small glass tab (`EdgeHandle`, 18 × 96 DIP, chevron) at the pointer's height.
   Clicking it opens the panel with the focus (closes on Esc or a click elsewhere); hovering it for 0.6 s opens it
   without the focus (closes when the pointer leaves). The tab hides when the pointer moves away. Replaces ADR 0017's
   direct opening after 450 ms.
2. **Quick controls** at the top of the panel (`QuickControlsViewModel`, `WindowsQuickControls`), documented APIs only:

   | Control | How |
   |---|---|
   | Wi-Fi, Bluetooth | `Windows.Devices.Radios.Radio.SetStateAsync` (access *Allowed* on DEV-01 unpackaged; the identity package declares the `radios` device capability) |
   | Mobile hotspot | `NetworkOperatorTetheringManager.StartTetheringAsync` / `StopTetheringAsync` |
   | Energy saver | State from `PowerManager.EnergySaverStatus`; tap opens `ms-settings:batterysaver` (no API to switch it) |
   | Airplane mode, night light, accessibility, nearby sharing, cast | Open their `ms-settings` page (no API to switch them) |
   | Live captions, project | Start `LiveCaptions.exe` / `DisplaySwitch.exe` from System32 |
   | Brightness | WMI `WmiMonitorBrightness` / `WmiSetBrightness` (laptop panels; hidden on desktops) |
   | Volume, mute | CoreAudio endpoint volume (NAudio) |

   Nothing is done with simulated keystrokes (CLAUDE.md). The panel re-reads Windows every 2 s while open; a slider the
   user moved in the last second is not pulled back.
3. **Look.** IrisAura's own modules on the frosted panel: pills (icon disc, name, status, chevron to the Windows page),
   square and round buttons, wide brightness and sound cards with thick sliders, Aura-ring fill for "on" and for slider
   values, IrisAura's own glyphs. The owner's reference screenshots are of another vendor's product; its trade dress,
   symbols, names and colours are not copied (CLAUDE.md), and the items are Windows' own.
4. **Layout.** Controls on top (fixed), then the notifications header, then the notification list — the only part that
   scrolls. Panel 412 DIP wide.

## Consequences

- Energy saver, airplane mode and night light cannot be switched in place; the user lands on the Windows page.
- Brightness works only where Windows exposes WMI brightness (laptop panels), like the brightness HUD (KI-030).
- Changing the volume from the panel also shows the Island's volume HUD.
- The identity package's manifest changed (radios capability): users who turned notifications on before must turn them
  on again in Settings to re-register (only development installs so far).

## Alternatives considered

| Option | Why not |
|---|---|
| Send the Windows shortcut for a quick setting (e.g. the cast or captions key) | Keystroke simulation is forbidden |
| Read night light / airplane state from the registry or shell internals | Undocumented |
| Copy the reference control centre's design | Trade dress (CLAUDE.md) |
| Open the panel as soon as the pointer touches the edge | Too easy to trigger while scrolling; a tab the user clicks is deliberate |
