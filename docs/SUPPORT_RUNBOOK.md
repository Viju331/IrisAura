# IrisAura Island — Support Runbook

For whoever answers IrisAura Island support requests after handover (BLUEPRINT §10 Phase 10).

## 1. First response

1. Ask for: Windows version (Settings → System → About), IrisAura Island version (right-click the Island; the menu
   shows it), what happened, and when.
2. Ask the user to create a support file: right-click the Island → *Settings…* → *Create a support file…*. Ask them to
   open it first and remove anything they do not want to share. **Never ask for screenshots of notifications or the notification panel,
   media titles, passwords or face images.**
3. Never ask the user to disable antivirus, SmartScreen or Windows security features.

## 2. Reading a support file

| File | Look for |
|---|---|
| `system.txt` | Version, Windows build, architecture (ARM64 is untested), monitor count, whether installed from Program Files |
| `island-settings.json` | Sources switched off, blocked SDK apps, follow-pointer display mode, hover delay, call apps |
| `logs/island-YYYYMMDD.log` | `first frame N ms` (startup), `provider X failed and was disabled` / `unavailable on this device`, `shortcut ... is in use by another app`, `Unhandled` |
| `crash/crash-*.txt` | Exception type and stack trace; repeated reports a minute apart mean a restart loop after 60 s |

## 3. Common problems

| Symptom | Likely cause | Fix |
|---|---|---|
| Island not visible | Hidden for 1 hour; full-screen app in front; auto-hide lip on | Right-click the tray icon → *Show IrisAura Island*; *Settings…* → uncheck "Shrink to a thin line" |
| Island not starting at sign-in | Disabled in Task Manager → Startup apps; Run value removed by policy | Re-enable; or repair the MSI |
| Media not shown | App does not publish Windows media controls; "hide while its app is in front" | Try another player; bring another app to the front; *Settings…* → General |
| Volume or brightness HUD missing | External monitor (no brightness events); source switched off | Expected on desktops (KI-030); re-enable in *Settings… → Activities* |
| Mic/camera dot missing | Exclusive-mode capture; Windows consent store not updating (KI-028) | Known limitation |
| Calls not detected | Call detection off (beta); app not in the list; call in a browser tab | *Settings… → Activities* and *Calls* |
| A source shows "stopped after an error" | Provider crashed and was isolated | Tick it again in *Settings… → Activities*; if it repeats, escalate with the support file |
| No notifications on the Island | Not turned on for this user; Windows access off; app unticked; Island quiet mode; Windows Do not disturb without "keep showing" | *Settings → Notifications*: read the status line and follow it; Windows Settings → Privacy & security → Notifications |
| "Turn on notifications" fails: certificate not trusted | Development build on a PC without the development certificate | Use a production build; on a test PC trust the certificate (ADMIN_GUIDE.md) |
| Notifications show twice (Windows pop-up and Island) | Expected: Windows always shows its own pop-up | Windows Do not disturb + *Keep showing them while Windows Do not disturb is on*, or turn off banners per app |
| Notification panel looks solid, not frosted | Windows 10, Windows 11 before 22H2, or transparency effects off | Expected |
| Keyboard shortcut does nothing | Another app owns Ctrl+Alt+Shift+I, T or N | Log says "in use"; close the other app or live without it |
| SDK app's activities missing | App blocked; SDK switched off; CLI cannot verify the Island (development build) | *Settings… → External apps*; see ISLAND_SDK.md exit codes |
| Slow or janky animations | Machine busy; first start after install (antivirus scan) | Check CPU load; `--selftest` on a test machine |
| New version misbehaves | Regression | Roll back: run the previous MSI (ADMIN_GUIDE.md) and escalate |

## 4. Escalation

| Severity | Examples | Action |
|---|---|---|
| Security | Another user's data visible, untrusted app shows activities without being allowed, anything touching Windows sign-in | Follow [SECURITY.md](../SECURITY.md): private report, no public issue |
| Crash loop / data loss | Repeated crash reports; settings lost after upgrade | Roll back; open an issue with the support file |
| Functional bug | Wrong display, a source not working on one device | Issue with Windows build, device model, support file; add a row to HARDWARE_MATRIX.md when reproduced |
| Request | New source, setting, app support | Issue labelled `enhancement` |

## 5. Incident response contact

Security incidents and vulnerability reports go through GitHub private vulnerability reporting on the IrisAura
repository (SECURITY.md). **Owner action:** name a person and a monitored address for incident response before the
first public release, and add them here and to SECURITY.md (kept out of the repository until then on purpose).

## 6. Face Lab questions

IrisAura Face Lab is a research build and is not supported for end users. If someone uses it: *Erase all face data*
removes everything it stored (RECOVERY.md). It never signs anyone in to Windows.
