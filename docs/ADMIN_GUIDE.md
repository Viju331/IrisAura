# IrisAura Island — Administrator Guide

For IT administrators deploying IrisAura Island to Windows PCs (BLUEPRINT §10 Phase 10). Only IrisAura Island is
deployable; IrisAura Face Lab is a research build and must not be deployed.

## Install

The MSI is per machine and self-contained (no .NET runtime needed). It needs administrator rights.

```powershell
msiexec /i IrisAura.Island-1.1.0-x64.msi /qn /norestart /l*v island-install.log     # silent
msiexec /i IrisAura.Island-1.1.0-arm64.msi /qn /norestart                          # ARM64 PCs (untested, KI-048)
```

Before deploying, check the files against the published `SHA256SUMS` and the signature:
`Get-AuthenticodeSignature .\IrisAura.Island-1.1.0-x64.msi` must show the production publisher (development builds
are signed "CN=IrisAura Development" and are not for deployment).

What the MSI writes:

| Location | Content |
|---|---|
| `%ProgramFiles%\IrisAura\Island\` | The app, `irisaura-island.exe` (SDK CLI), licence notices, `licenses\` |
| All-users Start menu | "IrisAura Island" shortcut |
| `HKLM\Software\Microsoft\Windows\CurrentVersion\Run` → `IrisAura Island` | Starts the Island at each user's sign-in |
| System `PATH` | The install folder, so scripts can call `irisaura-island` |
| `HKLM\Software\IrisAura\Island` | Install folder (for repair and uninstall) |

Nothing else: no service, no driver, no scheduled task, no firewall rule, no credential provider, no Face component.
Intune / Configuration Manager: deploy as a line-of-business MSI; detection rule = the Programs and Features entry
"IrisAura Island" with the expected version, or the file version of `IrisAura.Island.exe`.

## Upgrade, roll back, repair, uninstall

| Task | Command | Notes |
|---|---|---|
| Upgrade | `msiexec /i <newer>.msi /qn` | A running Island is closed by Restart Manager and started again; no reboot |
| Roll back | `msiexec /i <older>.msi /qn` | An older MSI replaces a newer one (ADR 0014); per-user settings stay |
| Repair | `msiexec /fa <same-version>.msi /qn` | "Repair" is hidden in Settings → Apps; use the command |
| Uninstall | `msiexec /x <msi> /qn`, or Settings → Apps | Removes everything the MSI wrote; each user's `%LocalAppData%\IrisAura` stays |

## Turning things off

| Goal | How |
|---|---|
| Do not start at sign-in, for everyone | Delete the `IrisAura Island` value under the HKLM Run key after install (repair restores it) or remove the app |
| Do not start at sign-in, for one user | The user: Task Manager → Startup apps → IrisAura Island → Disable |
| Switch off a source (e.g. camera mirror, call detection, SDK) | Per user: *Settings… → Activities*. Settings live in `%LocalAppData%\IrisAura\island-settings.json` (`"Providers": { "sdk": false }`); there is no machine-wide policy yet |
| Block one SDK app | Per user: *Settings… → External apps* |

## Data and privacy

Everything is per user under `%LocalAppData%\IrisAura\` (settings, quiet mode, timer, file tray list, logs, crash
reports). Nothing is sent over the network; there is no telemetry. Details and retention:
[PRIVACY.md](PRIVACY.md).

## Command line (`IrisAura.Island.exe`)

| Argument | Effect |
|---|---|
| *(none)* | Start, or show the running Island again |
| `--settings` | Open the settings window |
| `--quit` | Ask the running Island to exit |
| `--support-bundle FILE.zip` | Write a redacted support file and exit |
| `--verify-update MANIFEST MSI [--trust-thumbprint SHA1]` | Check an update offline (signature, hash, version, signer) |
| `--selftest report.json` | Integration self-test (shows the Island; for test machines) |
| `--system-probe report.json` | Checks volume, brightness, battery, Bluetooth and downloads detection on this PC |

Keyboard shortcuts (no Windows key): **Ctrl+Alt+Shift+I** moves focus to the Island, **Ctrl+Alt+Shift+T** starts or
pauses a timer. If another app already uses one, the Island leaves it unbound and logs it.

## Apps that show activities (SDK)

Apps of the same user talk to the Island through `\\.\pipe\IrisAura.Island.Activities.<UserSID>` (user-only access,
network denied). Scripts can use `irisaura-island push|update|end|list|watch`. Developer guide:
[ISLAND_SDK.md](ISLAND_SDK.md).

## Getting help

Ask the user for a support file (*Settings… → Create a support file…*); see [SUPPORT_RUNBOOK.md](SUPPORT_RUNBOOK.md).
Report security problems privately as described in [SECURITY.md](../SECURITY.md).
