# 0020 — One MSI for IrisAura Island and face sign-in

- **Status:** accepted (owner decision 2026-12-01)
- **Amends:** ADR 0010 / BLUEPRINT §12.1 ("Island-only installer"), ADR 0019 (face sign-in installed by script)
- **Owner request:** "do not create any separate msi, just add in the same one so I can install only 1 msi"; set up face
  sign-in while installing.

## Decision

1. `IrisAura.Island-<version>-x64.msi` gets a second feature, **IrisAura face sign-in**, in
   `%ProgramFiles%\IrisAura\FaceSignIn`: the face service and setup window (self-contained) and the sign-in tile DLL.
   `build-release.ps1` publishes them, runs `IrisAura.Tools face provider-check` on the DLL (the release fails if it
   fails) and signs them. ARM64 MSIs leave the feature out until an ARM64 DLL exists (KI-010).
2. Custom actions (all `Return="ignore"`: never block install or removal):
   - `StopFaceService` (SYSTEM) before files are replaced; `InstallFaceService` (SYSTEM): `msi-install` creates the
     "IrisAura Face Sign-in" boot task (LocalSystem, no time limit, restart every minute) and starts it.
   - `UninstallFaceSignIn` (SYSTEM, full uninstall only, not upgrades): removes the tile, the task, the face templates,
     the stored password and their TPM keys.
   - `LaunchFaceSetup` (interactive installs only, until setup has been finished once): opens "Set up face sign-in"
     through the user's Explorer; it asks for administrator rights.
3. **The MSI never registers the sign-in tile.** The setup window registers it only after the face scan, the password
   check and a successful live test; "Erase" removes it. Installing the MSI on any PC therefore leaves Windows sign-in
   unchanged until someone completes setup.
4. The recovery-kit checks move into the setup window's first step: another enabled administrator (with "Create one…"),
   BitLocker status (with a link to the recovery-key page), and an acknowledgement of the photo risk (required).
   `scripts/face-signin/install.ps1` remains for developer installs.

## Consequences

- The MSI is ~194 MB (two self-contained runtimes, the face models) instead of ~101 MB (KI-045).
- Anyone who installs this MSI gets the face service task (idle until enrolled; it opens the camera only for a sign-in
  check or setup). The development-signed MSI must not be shared; a production release needs a decision whether the
  feature ships to clients at all (KI-081).
- Upgrades keep the enrolment and the stored password; a full uninstall erases them.
