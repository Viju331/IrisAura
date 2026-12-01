# Privacy

How IrisAura handles personal data (BLUEPRINT §9.3). **This is an engineering document, not legal
advice.** The deploying organisation (usually the client, as data fiduciary / controller) must get
its own legal review.

## Principles

- **Local only.** No cloud processing and no network calls. (An update check over HTTPS is designed but not built;
  it would send no personal data and needs the owner's approval first, KI-043.)
- **No telemetry by default.** Any future telemetry is opt-in and never contains biometric data or
  notification content.
- **Minimum data, shortest time.**

## IrisAura Island

| Data | Source | Stored? | Notes |
|---|---|---|---|
| Media title/artist/artwork | Windows media sessions | In memory; artwork cache in memory | Not persisted |
| Notification title/text, app name and icon | Windows notification listener, **only after the user turns notifications on** (Settings) and Windows' consent prompt | **In memory only** while the notification is in Windows' notification centre; shown in banners and the drawer | Never logged, never written to disk or settings, never sent. *Hide content* shows only the app name. Dismissing in the drawer removes it from Windows' notification centre too (ADR 0015) |
| Network type and hotspot | Windows network APIs (connection type, internet yes/no, signal bars; hotspot on/off and number of connected devices) | Not stored | Shown as side-island icons only. No network names (SSID), addresses or hotspot client names are read (ADR 0017) |
| Connected Bluetooth / wired audio devices | Windows device and audio APIs (device name, kind, battery level) | In memory while connected | Icons in the side island and a "connected" banner; names never logged |
| Mic/camera in-use app names | Windows consent store (read-only) and CoreAudio capture sessions (process names) | In memory | Shown as dots and in the menu; never logged. Best-effort (KI-028) |
| Bluetooth device names and battery | Windows device APIs | In memory, only while the 3 s banner shows | Names are the user's own device names; never logged |
| Download file names and sizes | File-system events in the Downloads folder (names and sizes only; file contents never read) | In memory while the download shows | Never logged |
| Volume, brightness, battery level | Windows | Not stored | — |
| Timer | User | `%LocalAppData%\IrisAura\island-timer.json`: duration and end time only | Deleted when the timer ends or is cancelled |
| Settings | User | `%LocalAppData%\IrisAura\island-settings.json`: provider id → on/off, display and animation choices, hover delay, auto-hide, call app names and process names, camera mirror switch, blocked SDK apps (program path + app name) | *Settings → Reset settings to defaults* |
| Crash reports | Island, on an unhandled error | `%LocalAppData%\IrisAura\crash\`: version, Windows build, error types, messages and stack traces, redacted (profile path, user/PC names, SIDs, emails); newest 10 | Never uploaded |
| Support file | User, on request (*Settings → Create a support file…*) | Where the user saves it: redacted system facts, settings, last 7 logs, crash reports | Never sent by IrisAura; tray list, timers, content and Face data excluded |
| SDK activities (other apps' text, icons, links) | Apps of the same user, through the per-user pipe | In memory only, until their TTL / end | Never logged (logs carry program file names and error codes) |
| Notification identity package | User, *Settings → Notifications → Turn on* | Registered for this Windows account only (package `IrisAura.Island`); gives the Island permission to ask for notification access | *Turn off* or uninstall removes it; Windows Settings → Privacy & security → Notifications withdraws access (ADR 0015) |
| Blocked notification apps | User | `island-settings.json`: app id (AUMID) and display name | Never notification content |
| Quiet mode, hide-until | User | `%LocalAppData%\IrisAura\island-state.json` | — |
| File tray paths | User (files dropped on the Island) | `%LocalAppData%\IrisAura\island-shelf.json`: paths only, max 30 | Files are never copied, opened (except by the user's click) or read; paths never logged; "Clear tray" deletes the list |
| Camera mirror frames | Webcam, **only after the user switches the mirror on**, only while the panel shows | **Never stored**: drawn and dropped; the last frame is cleared when the camera stops | Shared read-only camera access; camera dot on while it runs; setting `CameraMirror` in island-settings.json |
| Calendar | — | — | Not read: the strip shows dates only (events need consent and package identity, KI-035) |
| Logs | Island | `%LocalAppData%\IrisAura\logs` | Provider ids, states, error types. Never notification content, media titles, device, app or file names |

Installing and uninstalling: the MSI writes only to `%ProgramFiles%\IrisAura`, the all-users Start menu, the HKLM
Run key and the system PATH. Uninstalling removes those and, for the user who uninstalls, deletes their Island
settings, state, timer, tray list, logs, crash reports and notification package (ADR 0016). Other users of the same
PC keep their own `%LocalAppData%\IrisAura` until they delete it. Upgrades and rollbacks keep all data.

Call detection (beta, off by default) uses only which known call app holds the microphone and whether it
plays audio; it never records or analyses audio. The `--system-probe --probe-mic` diagnostic opens the
microphone for a few seconds with a visible notice and discards the audio unread.

## Retention and deletion (Island)

| Data | Kept | Deleted by |
|---|---|---|
| Media, notification, device, download and SDK content | Only while shown (memory) | Automatically when the activity ends or the Island quits |
| Camera mirror frames | Not kept | — |
| Timer | Until it ends or is cancelled | Automatically |
| Settings, quiet mode, hide-until | Until changed | *Reset settings to defaults*; deleting `%LocalAppData%\IrisAura` |
| File tray list | Up to 30 paths, until removed | *Clear tray*; deleting `island-shelf.json` |
| Logs | 7 daily files, 5 MB each | Automatic rotation; deleting `%LocalAppData%\IrisAura\logs` |
| Crash reports | Newest 10 | Automatic pruning; deleting `%LocalAppData%\IrisAura\crash` |
| Support files | Wherever the user saved them | The user |
| Everything above | — | Uninstall removes the program and the uninstalling user's Island data (not Face Lab's); other users delete their own `%LocalAppData%\IrisAura` or run `IrisAura.Island.exe --uninstall-cleanup` first |

## IrisAura Face Lab (Phase 6+)

- Explicit, affirmative **consent screen** before any capture: purpose, data types, local processing,
  retention, deletion, limitations, and a no-biometric alternative (BLUEPRINT §7.6).
- **No raw face images stored** by default. Templates/embeddings are special-category biometric data:
  encrypted with a device-bound key, per-user access control, never logged.
- **Never collects or stores a Windows password.**
- One-action **"Erase all face data"**, covering primary storage, caches, temp files and diagnostics.
- **As built in Phase 6** (ADR 0012):

  | Data | Where | Kept until |
  |---|---|---|
  | Camera frames | Memory only; the newest frame is processed, older ones dropped | Discarded at once |
  | Five face templates (128 numbers each, plus time and model id) | `%LocalAppData%\IrisAura\Face\gallery.irisaura`, AES-256-GCM; key wrapped by the TPM (software key store if none) | "Erase all face data" |
  | Consent decision (agreed/declined, time, notice version) | `%LocalAppData%\IrisAura\FaceLab\consent.json` | "Erase all face data" |

  Check results are shown on screen and not saved. Face Lab has no logs. Changing the notice text bumps its version
  so the user is asked again.
- `IrisAura.Tools face bench` reads a consented dataset in memory and writes only aggregate score statistics; subject
  folders are not named in the report.
- Evaluation datasets (Phase 6–7) require separate written consent, are access-controlled and are
  never committed to the repository (`tests/datasets/` is git-ignored).

## Legal frameworks to review before deployment

- **India DPDP Act 2023** — Rules notified 13 Nov 2025; core obligations apply from **13 May 2027**.
  Client is likely the Data Fiduciary when deploying to employees.
- **GDPR** — face templates are Art. 9 special-category data: explicit consent and a DPIA for EU
  deployments.
- Employment-monitoring and biometric laws in every deployment country.

Templates to produce before any pilot: consent notice, retention policy, deletion procedure.
