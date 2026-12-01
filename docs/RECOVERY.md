# Recovery

How to recover when an IrisAura component misbehaves (BLUEPRINT §9.2, §10 Phase 9 "recovery tests", Phase 10
"recovery guide").

## Windows sign-in: nothing to recover

No IrisAura component is registered with Windows sign-in, and none will be: Phase 0B ended with outcome (B) on
2026-11-29 and the custom sign-in track stopped (ADR 0011). The native project is an inert DLL with no COM classes
and no registration exports; no installer registers it. IrisAura Island and IrisAura Face Lab never touch Windows
sign-in. You can always sign in with your password, PIN or Windows Hello.

## IrisAura Island

| Situation | What to do | Tested |
|---|---|---|
| The Island is in the way | Right-click it → *Hide for 1 hour*, or *Settings… → Shrink to a thin line…*; or *Quit IrisAura Island* | Self-test (hide/show); quit in the install test |
| The Island does not respond | Task Manager → end *IrisAura Island*; start it again from the Start menu. After a crash or hang that follows at least 60 s of running, Windows restarts it by itself (ADR 0014) | ⏳ crash restart not yet observed live |
| It should not start at sign-in | Task Manager → *Startup apps* → IrisAura Island → Disable | Run key removed on uninstall (install test) |
| Settings are broken | *Settings… → Reset settings to defaults*, or delete `%LocalAppData%\IrisAura\island-settings.json` (a corrupt file is ignored and defaults are used) | Unit tests (corrupt file → defaults) |
| A source (media, Bluetooth, …) misbehaves | *Settings… → Activities*: untick it. Ticking it again restarts it | Unit tests; self-test provider isolation |
| An app spams the Island through the SDK | *Settings… → External apps*: untick the app (blocked until you tick it again) | SDK tests |
| A new version is worse | **Roll back:** run the previous release's MSI (`IrisAura.Island-<old>-x64.msi`). It replaces the newer version and keeps your settings (ADR 0014) | ⏳ `scripts/test-install.ps1` step 3 written, not yet run with 1.1.0 |
| Files in Program Files damaged | *Settings → Apps → IrisAura Island → Modify* is off; run `msiexec /fa IrisAura.Island-<version>-x64.msi` (repair) or reinstall the same MSI | ⏳ install test step 4 |
| Remove it completely | *Settings → Apps → IrisAura Island → Uninstall*. From 1.2.0 this also deletes your Island settings, tray list, timer, logs, crash reports and notification package (not Face Lab data). Other users of the PC delete their own `%LocalAppData%\IrisAura`, or run `IrisAura.Island.exe --uninstall-cleanup` before the uninstall | Install test (29/29 on 1.0.0 → 1.0.1) |
| Something needs support | *Settings… → Create a support file…* — a redacted zip you choose to share; nothing is sent | Unit tests + run on DEV-01 (no user or PC name inside) |

Crash reports are written locally to `%LocalAppData%\IrisAura\crash\` (newest 10) and never uploaded.

## IrisAura Face Lab (research build)

| Situation | What to do |
|---|---|
| Remove your face data | Face Lab → *Erase all face data*: templates, their TPM key, temporary files and the consent decision in one step |
| Face Lab cannot open its data | Erase all; if Face Lab will not start, delete `%LocalAppData%\IrisAura\Face` and `%LocalAppData%\IrisAura\FaceLab`. The protection key is the per-user CNG key "IrisAura Face Template Key" (Microsoft Platform Crypto Provider, or the software key store without a TPM); without the vault file it protects nothing. `IrisAura.Tools face vault-check` shows whether keys can be created and deleted |
| The camera stays busy | Close Face Lab; it releases the camera on exit. Another app holding the camera exclusively makes Face Lab fall back to shared mode (KI-051) |

## If the sign-in track is ever reopened

Only with test devices, a disposable VM and a new ADR replacing ADR 0011. The ground rules from Phase 0A apply then:
the provider never filters other providers, experimental installers leave it disabled, experiments run in a VM with a
checkpoint or a spare device with a second administrator account, and recovery never depends on the provider. The
procedures (disable script, second admin, Safe Mode, WinRE offline registry with the BitLocker recovery key) must be
written and tested before the first registration.
