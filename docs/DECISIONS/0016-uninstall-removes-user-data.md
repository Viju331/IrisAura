# 0016 — A full uninstall removes the uninstalling user's Island data

- **Status:** accepted
- **Date:** 2026-12-01
- **Release:** IrisAura Island 1.2.0
- **Blueprint sections:** §9.2 (privacy, deletion), §12.1 (installer)
- **Owner request (2026-12-01):** "remove the whole cache and folders when I uninstall this app".

## Context

Until now uninstall removed only what the MSI wrote (program files, Start menu, Run key, PATH, HKLM key) and, since
ADR 0015, the uninstalling user's notification identity package. Each user's `%LocalAppData%\IrisAura` stayed, by
design for upgrades and rollbacks (ADR 0014). The Island keeps no disk cache besides these files: media, notification
and artwork content is in memory only. The same `IrisAura` folder also holds IrisAura Face Lab's data (`Face\`:
encrypted templates; `FaceLab\`: consent), which the Island installer does not own.

## Decision

1. On a **full uninstall** (`REMOVE="ALL"` and not part of an upgrade or rollback), a deferred custom action runs
   `IrisAura.Island.exe --uninstall-cleanup` **as the uninstalling user** (impersonated), before the program files are
   removed. It replaces the ADR 0015 action (`--unregister-identity`).
2. `--uninstall-cleanup` asks a running Island of that user to quit (waits up to 10 s), then deletes the Island's own
   files (`IslandUserData.Remove`): `island-*.json` and their temporary files (settings, quiet mode / hide-until,
   timer, file tray list), `logs\island-*.log`, `crash\crash-*.txt`; then the `logs`, `crash` and `IrisAura` folders
   if they are empty; then removes the notification identity package. It writes no log, so it creates nothing new.
3. **Never deleted:** anything else in the folder — in particular Face Lab's `Face` and `FaceLab` folders — and other
   users' profiles (a per-machine installer must not reach into other profiles; they use *Reset settings* or delete
   their folder, ADMIN_GUIDE.md).
4. Upgrades and rollbacks keep everything, as before.
5. A failure (file in use, no access) never blocks the uninstall (`Return="ignore"`).

## Consequences

- Uninstalling and reinstalling starts from default settings for that user.
- Other users on a shared PC keep their Island files and identity registration (KI-069).
- Uninstalling an older MSI (1.1.0 or earlier) still leaves the data: those MSIs do not have this action.
- Evidence: unit tests (Island files removed, Face Lab files and unrelated files kept, file in use, empty folder
  removed) and a run of the real switch on a temporary folder; the MSI step is in `scripts/test-install.ps1` step 6
  (needs UAC; the user's Island files are backed up and restored around it).

## Alternatives considered

| Option | Why not |
|---|---|
| Delete the whole `%LocalAppData%\IrisAura` | Would erase Face Lab's encrypted templates and consent, which this installer does not own |
| Ask in a dialog during uninstall | Silent uninstalls (`/qn`, Intune) have no UI; Settings → Apps uninstalls show only basic UI |
| Clean every profile on the PC (SYSTEM custom action) | Reaching into other users' profiles from a per-machine installer is intrusive and fragile (roaming, locked profiles) |
