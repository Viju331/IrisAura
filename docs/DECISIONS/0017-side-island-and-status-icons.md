# 0017 — Side island, connection status icons, device kinds, screen-edge notification panel

- **Status:** accepted
- **Date:** 2026-12-01
- **Release:** IrisAura Island 1.2.0
- **Blueprint sections:** §0.4, §8.2, §8.6.6, §8.6.7, §8.7, §8.13A
- **Owner requests (2026-12-01):** no calendar or camera on the panel; camera / microphone in use in a separate island
  to the right of the main one, pulsing; "every activity icon" there; resting the pointer at the right screen edge
  opens the notification panel; recognise earbuds / phone / headphones, wired or Bluetooth, with their icon; keep the
  connected Bluetooth devices' icons (AirPods too) with battery; Wi-Fi / Ethernet icon; hotspot icon with the number of
  connected devices.
- **Owner decisions:** brand colours (camera Aura.Cyan, microphone Aura.Violet) instead of green; every activity icon in
  the side island.

## Decision

1. **Side island.** `PillGeometry` gains `SideWidth`/`SideGap` (springs in `MorphController`); the pill and the side
   island are centred together. Up to 5 slots (24 DIP each), more show as "+N". Not interactive (click-through). Shown
   for idle, compact and split; hidden for banners and the panel. The split bubble is not used while it is on (its
   activity's icon is in the side island; the wheel still cycles). The compact pill hides its generic glyph (text only);
   media art and the timer ring stay (they are content).
2. **Order and colours** (`SideIconBuilder`): camera in use (Aura.Cyan), microphone in use (Aura.Violet) — both pulse
   continuously — then status icons (network, hotspot, Bluetooth devices), then each running activity (tone colours).
   Others pulse three times when they appear. Pulses run at 20 fps (`Timeline.DesiredFrameRate`) to limit layered-window
   redraws; reduced motion turns them off. Brand colours only: no green/orange privacy dots of other platforms.
3. **Status kind.** `ActivityKind.Status`: never in the pill, collected by the arbiter into `StatusIndicators`.
   `TrailingProgress` draws a ring (battery, red below 20 %), a short `TrailingText` a badge (hotspot clients).
4. **Network** (`NetworkProvider`): documented `NetworkInformation` (internet profile, adapter IANA type, connectivity
   level, signal bars, `NetworkStatusChanged`) and `NetworkOperatorTetheringManager` (hotspot state and client count,
   read only; verified to work unpackaged on DEV-01). Updated on the event and every 5 s. No network names or
   addresses are read. No internet → the icon uses the alert colour.
5. **Bluetooth devices**: every connected device (also those connected before the Island started) keeps a status icon
   until it disconnects (both classic and LE endpoints tracked per device container); battery from Windows' battery
   property, refreshed every minute. AirPods and other earbuds show IrisAura's own earbuds glyph — Apple product
   glyphs are not allowed (CLAUDE.md).
6. **Device kinds**: classic Class of Device minor classes (headset, hands-free, headphones, loudspeaker, wristwatch,
   gamepad) and LE GAP Appearance (earbud, headset, headphones, speaker, watch, gamepad); earbuds also by name hints
   among audio devices (in memory only). New original glyphs: earbuds, headset, speaker, gamepad, watch, Wi-Fi,
   Ethernet, hotspot. The connect banner says Bluetooth / Wired / USB.
7. **Wired headphones** (`WiredAudioProvider`): CoreAudio endpoint notifications (NAudio `MMDeviceNotificationClient`,
   approved package): an output endpoint becoming active with form factor headphones/headset on a non-Bluetooth bus
   shows "Headphones / Headset / Earphones connected · Wired" (jack) or "· USB".
8. **Screen edge → notification panel** (superseded by ADR 0018: the edge now shows a tab that opens the panel): the pointer resting on the last pixel column of the rightmost display, in the
   middle 60 % of its height, for 450 ms, with no mouse button down, not in full screen. Opened this way the panel
   closes when the pointer leaves it. Setting, default on.
9. **Panel**: calendar and camera-mirror cards off by default (Settings → General → Panel); without them the panel is
   460 DIP wide. Hiding the mirror switches it off. The self-test keeps the blueprint layout (both cards, no side island).

## Consequences

- The Island now always shows a small side island while online (network icon). Users who prefer the plain pill switch
  it off in Settings → General.
- CPU: a continuous pulse while the camera or microphone is on (20 fps redraws of the 480 × 250 layered window); other
  pulses are short. Not yet measured with a real call (KI-074).
- The screen-edge trigger can fire while reading near the right edge; it needs a 450 ms rest and is a setting.
- Battery levels appear only for devices whose driver publishes Windows' battery property (KI-029).

## Alternatives considered

| Option | Why not |
|---|---|
| Green camera / orange microphone | Brand rule §0.4 and the trade-dress rule; owner chose brand colours |
| Continuous pulse for every icon | Constant redraws of the layered window whenever anything runs (CPU budget §8.8) |
| AirPods glyph | Apple product artwork (CLAUDE.md) |
| Hotspot event | None documented for the client count; a 5 s read is cheap |
| Interactive side island | Would need hit-testing changes and more click-blocking area at the top of the screen |
