# Island sparse identity package (ADR 0015)

A tiny signed MSIX containing only `AppxManifest.xml` and three logos (identity name `IrisAura.Island`,
`uap10:AllowExternalContent`, `userNotificationListener` capability, `AppListEntry="none"`) that gives
`IrisAura.Island.exe` package identity for the notification listener (BLUEPRINT §8.6.9, §12.1).

- Built and signed by `scripts/build-identity-package.ps1` (called by `build-release.ps1`); the logos are generated
  from `assets/brand/irisaura-logo.png` (centre crop on its black background; the original is not changed).
- `Publisher` must equal the signing certificate subject **and** the `msix` element in `src/IrisAura.Island/app.manifest`
  (development: `CN=IrisAura Development`; production: KI-067).
- Shipped next to the exe by the MSI. **Registered per user by the Island** when the user chooses
  *Settings → Notifications → Turn on notifications* (external location = the install folder; no admin rights).
  *Turn off*, and uninstall (for the uninstalling user), remove it.
- A development-signed package installs only where the development certificate is trusted
  (`scripts/new-dev-cert.ps1 -TrustOnThisMachine`, LocalMachine\TrustedPeople).
- Support: `IrisAura.Island.exe --register-identity`, `--unregister-identity`, `--notification-probe report.json`
  (counts only, never content).
