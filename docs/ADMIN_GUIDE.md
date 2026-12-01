# IrisAura Island — Administrator Guide

For IT administrators deploying IrisAura Island to Windows PCs (BLUEPRINT §10 Phase 10). Only IrisAura Island is
deployable; IrisAura Face Lab is a research build and must not be deployed.

## Install

The MSI is per machine and self-contained (no .NET runtime needed). It needs administrator rights.

```powershell
msiexec /i IrisAura.Island-1.2.0-x64.msi /qn /norestart /l*v island-install.log     # silent
msiexec /i IrisAura.Island-1.2.0-arm64.msi /qn /norestart                          # ARM64 PCs (untested, KI-048)
```

Before deploying, check the files against the published `SHA256SUMS` and the signature:
`Get-AuthenticodeSignature .\IrisAura.Island-1.2.0-x64.msi` must show the production publisher (development builds
are signed "CN=IrisAura Development" and are not for deployment).

What the MSI writes:

| Location | Content |
|---|---|
| `%ProgramFiles%\IrisAura\Island\` | The app, `irisaura-island.exe` (SDK CLI), licence notices, `licenses\` |
| All-users Start menu | "IrisAura Island" shortcut |
| Public desktop | "IrisAura Island" shortcut (all users; delete it if not wanted — repair restores it) |
| `HKLM\Software\Microsoft\Windows\CurrentVersion\Run` → `IrisAura Island` | Starts the Island at each user's sign-in |
| System `PATH` | The install folder, so scripts can call `irisaura-island` |
| `HKLM\Software\IrisAura\Island` | Install folder (for repair and uninstall) |

Also (x64, ADR 0020): **IrisAura face sign-in** in `%ProgramFiles%\IrisAura\FaceSignIn` with the "IrisAura Face Sign-in" SYSTEM boot task and a Start-menu entry "IrisAura Face Sign-in setup". It does not change Windows sign-in: the lock-screen tile (a credential provider) is registered only after someone completes that setup window. Deploy only to PCs whose owners want it (development builds: never). No service, driver or firewall rule.

After an **interactive** install, upgrade or repair the Island starts at once for the user who installed it (through
their own Explorer, so not elevated). Silent installs (`/qn`) do not start it; it starts at each user's next sign-in.

**Notifications (1.2.0, ADR 0015).** The install folder also holds `IrisAura.Island.Identity.msix`, a signed package
that only gives the Island permission to ask for notification access. The MSI does **not** register it. Each user who
wants notifications on the Island chooses *Settings → Notifications → Turn on notifications*; the Island registers the
package for that user (no admin rights), restarts once, and Windows asks for permission. Requirements:

- The package's signing certificate must be trusted. Production builds are signed with the publisher's code-signing
  certificate. **Development builds** (`CN=IrisAura Development`) install only on test PCs where that certificate was
  imported into *Local Machine → Trusted People* (`scripts/new-dev-cert.ps1 -TrustOnThisMachine`); never deploy them.
- App installation from outside the Store must be allowed (the Windows 11 default; policy *Allow all trusted apps*).
- To keep notifications off for everyone, leave the package unregistered and tell users not to turn it on, or block
  the `IrisAura.Island` package with your app-control policy; users can also withdraw access in Windows Settings →
  Privacy & security → Notifications.
- Uninstall removes the registration only for the user running it (KI-069); others can run
  `IrisAura.Island.exe --uninstall-cleanup` (their Island data and package) before it is uninstalled.
Intune / Configuration Manager: deploy as a line-of-business MSI; detection rule = the Programs and Features entry
"IrisAura Island" with the expected version, or the file version of `IrisAura.Island.exe`.

## Upgrade, roll back, repair, uninstall

| Task | Command | Notes |
|---|---|---|
| Upgrade | `msiexec /i <newer>.msi /qn` | A running Island is closed by Restart Manager and started again; no reboot |
| Roll back | `msiexec /i <older>.msi /qn` | An older MSI replaces a newer one (ADR 0014); per-user settings stay |
| Repair | `msiexec /fa <same-version>.msi /qn` | "Repair" is hidden in Settings → Apps; use the command |
| Uninstall | `msiexec /x <msi> /qn`, or Settings → Apps | Removes everything the MSI wrote, and for the user who uninstalls: their Island settings, state, timer, file tray list, logs, crash reports and notification package (ADR 0016). Other users' data stays (see below) |

## Turning things off

| Goal | How |
|---|---|
| Do not start at sign-in, for everyone | Delete the `IrisAura Island` value under the HKLM Run key after install (repair restores it) or remove the app |
| Do not start at sign-in, for one user | The user: Task Manager → Startup apps → IrisAura Island → Disable |
| Plain pill without the side island, or no screen-edge panel | Per user: *Settings… → General* ("Show camera, microphone and activity icons in a small island on the right", "Show a tab at the right edge of the screen that opens controls and notifications") |
| Switch off a source (e.g. camera mirror, call detection, SDK) | Per user: *Settings… → Activities*. Settings live in `%LocalAppData%\IrisAura\island-settings.json` (`"Providers": { "sdk": false }`); there is no machine-wide policy yet |
| Block one SDK app | Per user: *Settings… → External apps* |

## Data and privacy

Uninstalling deletes the uninstalling user's Island files; Face Lab's folders (`Face`, `FaceLab`) are never touched.
Upgrades and rollbacks keep all data. On shared PCs, each other user removes their own data with
`IrisAura.Island.exe --uninstall-cleanup` before the uninstall, or by deleting their `%LocalAppData%\IrisAura` folder.

Everything is per user under `%LocalAppData%\IrisAura\` (settings, quiet mode, timer, file tray list, logs, crash
reports). Nothing is sent over the network; there is no telemetry. Details and retention:
[PRIVACY.md](PRIVACY.md).

## Command line (`IrisAura.Island.exe`)

| Argument | Effect |
|---|---|
| *(none)* | Start, or show the running Island again |
| `--settings` | Open the settings window |
| `--notifications` | Open the notification panel |
| `--register-identity` / `--unregister-identity` | Register or remove this user's notification identity package |
| `--uninstall-cleanup` | Delete this user's Island data and notification package (what uninstall runs; Face Lab data is kept) |
| `--notification-probe report.json` | Notification access check: identity, access, number of notifications (never their content) |
| `--quit` | Ask the running Island to exit |
| `--support-bundle FILE.zip` | Write a redacted support file and exit |
| `--verify-update MANIFEST MSI [--trust-thumbprint SHA1]` | Check an update offline (signature, hash, version, signer) |
| `--selftest report.json` | Integration self-test (shows the Island; for test machines) |
| `--system-probe report.json` | Checks volume, brightness, battery, Bluetooth and downloads detection on this PC |

Keyboard shortcuts (no Windows key): **Ctrl+Alt+Shift+I** moves focus to the Island, **Ctrl+Alt+Shift+T** starts or
pauses a timer, **Ctrl+Alt+Shift+N** opens or closes the notification panel. If another app already uses one, the Island leaves it unbound and logs it.

## Apps that show activities (SDK)

Apps of the same user talk to the Island through `\\.\pipe\IrisAura.Island.Activities.<UserSID>` (user-only access,
network denied). Scripts can use `irisaura-island push|update|end|list|watch`. Developer guide:
[ISLAND_SDK.md](ISLAND_SDK.md).

## Getting help

Ask the user for a support file (*Settings… → Create a support file…*); see [SUPPORT_RUNBOOK.md](SUPPORT_RUNBOOK.md).
Report security problems privately as described in [SECURITY.md](../SECURITY.md).
