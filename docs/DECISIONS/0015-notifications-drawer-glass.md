# 0015 — Notifications on the Island, a notification drawer, and the glass look

- **Status:** accepted (development-signed identity package; production publisher pending)
- **Date:** 2026-11-30
- **Release:** IrisAura Island 1.2.0
- **Blueprint sections:** §0.4, §8.6.9, §8.7, §12.1, §12.4
- **Owner decisions (2026-11-30):** notifications approved with the development certificate trusted on DEV-01;
  "glass drawer + painted glass pill"; one 1.2.0 installer after the features.

## Context

The owner asked for three things: (1) every app's notifications on the Island, "overriding" the Windows
notification system; (2) a drawer at the right edge listing all notifications; (3) the Island taking each app's icon
colour, like glass. §8.6.9 already planned notification banners but they waited for the sparse-package spike
(KI-026). Constraints: documented APIs only, no undocumented hooks; notification content never logged or stored;
brand rule "the Island keeps its black pill" (§0.4); no copied trade dress.

## Decision

1. **Package identity through a sparse package.** `packaging/IslandIdentity/AppxManifest.xml` (identity
   `IrisAura.Island`, `uap10:AllowExternalContent`, `userNotificationListener`, `AppListEntry="none"`) is packed and
   signed by `scripts/build-identity-package.ps1` and shipped next to the exe; `app.manifest` carries the matching
   `msix` element. **The Island registers it per user** (`PackageManager.AddPackageByUriAsync` with the exe folder as
   external location) when the user chooses *Settings → Notifications → Turn on notifications*, then restarts once
   (identity applies to new processes) and asks Windows for access (`RequestAccessAsync`, Windows' own prompt). No
   admin rights; the MSI does not register it for everyone. Uninstall removes it for the uninstalling user
   (`--unregister-identity`, impersonated custom action, not on upgrades). *Turn off* removes it.
2. **Reading notifications.** `UserNotificationListener.GetNotificationsAsync(Toast)`, diffed by id. Measured on
   DEV-01 (build 26300): access *Allowed*, the `NotificationChanged` event **works** for this desktop app (1 event for
   1 test toast), a warm read costs ~11–14 ms CPU. So updates are event-driven with a 15 s safety poll (3 s when the
   event is unavailable), not the 1 s poll of §8.6.9. Each notification is parsed once and kept only while it is in
   the notification centre.
3. **Banners.** Only notifications that arrive while the Island runs drop from it (380 × 72, 4 s, priority 80; the
   newest of a burst). Click opens the app by its AUMID. Settings: show on the Island, *hide content* (app name and
   "New notification" only), per-app allow list, *keep showing during Windows Do not disturb*.
4. **"Override" Windows notifications — the supported way only.** No documented API lets one app hide another
   app's (or Windows') pop-ups; hooking the shell is forbidden. The Island instead offers: turn on Windows *Do not
   disturb* (or turn off "Show notification banners" per app) — notifications still reach the notification centre,
   where the Island reads them — and tick *keep showing during Do not disturb*. Settings links to
   `ms-settings:notifications`. Island quiet mode still hides banners.
5. **Notification drawer.** A separate, normal (not layered) top-most tool window at the right edge of the Island's
   display (`PlacementCalculator.Drawer`, 392 DIP wide, 12 DIP margins): notifications grouped by app, newest first,
   each group tinted with its icon colour; click opens the app; dismiss one, clear an app, *Clear all* (documented
   `RemoveNotification` / `ClearNotifications`; blocked apps' notifications are left in Windows). Opens with
   **Ctrl+Alt+Shift+N** (no Windows key), the Island/tray menu *Notifications…*, Settings, or `--notifications`;
   closes on Esc, the close button or a click elsewhere. Backdrop: the documented Windows 11 system backdrop
   (`DWMWA_SYSTEMBACKDROP_TYPE` = acrylic, build 22621+) under a dark veil; elsewhere a solid surface.
6. **Glass look (brand rule change).** §0.4 is amended: the pill may be **Aura Glass** — `Aura.Void` at 85 % opacity
   with a Frost edge and sheen — instead of solid black, and is tinted by the shown activity's own colour (album art,
   app icon: the dominant colour rule of §8.6.1 via `ImageTint`). It is painted, not a blur of the desktop: the Island
   is a layered window, which the documented backdrops do not support, and a blur would need undocumented APIs. On by
   default; *Settings → General → Glass look* switches back to the black pill. Original design: no Apple materials,
   names or trade dress.
7. **Privacy.** Content lives only in memory (provider list, banners, drawer); never logged (verified: 0 matches of the
   test toast's text in the log), never written to disk or settings, never sent. Settings store only blocked apps'
   AUMIDs and display names. Diagnostics (`--notification-probe`, `--notifications-snapshot`) record counts or use
   sample data only.

## Consequences

- Windows still shows its own pop-up unless the user turns on Do not disturb or switches off banners per app.
- Notifications that were already in the centre when the Island starts appear only in the drawer.
- The development identity package installs only where the development certificate is trusted (DEV-01: trusted in
  *LocalMachine\TrustedPeople* on 2026-11-30, owner approval). Production needs the OV certificate's subject in
  `app.manifest` and the package (KI-067).
- Each user turns notifications on for themselves; uninstall removes the registration only for the uninstalling
  user (KI-069).
- Windows closes running processes of a package while removing it: *Turn off* therefore starts the replacement Island
  first (it waits for the old one to exit), and the uninstall custom action is closed by Windows as it removes the
  package (its result is ignored; the package is removed — verified with `--unregister-identity` on DEV-01).
- The drawer reads the whole notification centre, so it shows everything Windows would; *hide content* and the
  per-app list limit what appears on screen.

## Alternatives considered

| Option | Why not |
|---|---|
| Register the sparse package for all users from the MSI | Per-machine provisioning of external-location packages is not documented for this case; per-user registration needs no admin and keeps consent with each user |
| 1 s polling (§8.6.9) | ~1.1–1.4 % CPU on DEV-01; the change event works, so it drives updates |
| Hide Windows' toasts (window hooks, shell patching) | Undocumented / forbidden (CLAUDE.md) |
| Real blur behind the pill | Needs a non-layered window (rewrite of ADR 0004) or the undocumented `SetWindowCompositionAttribute` |
| Persist a notification history | Would store notification content on disk (PRIVACY) |
