# Release Checklist — IrisAura Island

For every IrisAura Island release (BLUEPRINT §10 Phase 9 "reproducible release checklist"). Only IrisAura Island is
approved for release; IrisAura Face Lab and all Face components are research builds and are never packaged
(ADR 0011–0014). Tick each line in the release's tracking issue and attach the evidence files.

## 1. Before building

- [ ] `main` is green: `./scripts/build.ps1 -Locked` passes (model hashes, build, all tests, native x64).
- [ ] Latest .NET 10 servicing SDK installed; `global.json` resolves to it (KI-016, KI-044).
- [ ] `./scripts/generate-dependency-inventory.ps1` run; `docs/DEPENDENCIES.md` and `THIRD_PARTY_NOTICES.md` match.
- [ ] Every new package, model, font, icon or asset has a recorded licence review.
- [ ] `docs/KNOWN_ISSUES.md` reviewed: nothing open that the release notes would hide.
- [ ] Version chosen (`X.Y.Z`, higher than the last release).

## 2. Build and sign

- [ ] Production: `./scripts/build-release.ps1 -Version X.Y.Z -CertificateThumbprint <prod> -TimestampUrl <CA RFC 3161 URL> -UpdateKeyName "IrisAura Update Signing"`
      (certificate on a hardware token / cloud HSM, BLUEPRINT §12.4). Development builds use `-Development` and are
      never published.
- [ ] ARM64: same with `-Platform arm64`.
- [ ] Output in `artifacts/release/X.Y.Z[-arm64]/`: MSI, `SHA256SUMS`, `update-manifest.json` + `.sig`, `sbom.cdx.json`,
      `release.json`; the script's offline verification passed.
- [ ] `signtool verify /pa /v` on the MSI and on `IrisAura.Island.exe`: production signer, timestamp present.
- [ ] Keep the previous release's MSI: it is the rollback (ADR 0014).

## 3. Test (each supported Windows build; record in HARDWARE_MATRIX)

- [ ] `./scripts/test-install.ps1 -Old <previous> -New X.Y.Z -Report docs/evidence/release-X.Y.Z-install-test.json`
      — clean install, update verification (valid / tampered / edited manifest), upgrade while running, rollback,
      repair, uninstall, settings preserved. All checks pass.
- [ ] Double-click install (interactive): the Island appears at the top of the screen as soon as the install finishes,
      running as the user, not elevated (Task Manager → Details → Elevated: No).
- [ ] Offline install: install the MSI with the network disconnected (it downloads nothing).
- [ ] Interrupted install: start an interactive install and press *Cancel* during file copy → no ARP entry, no
      program folder left (Windows Installer rollback; KI-064).
- [ ] `IrisAura.Island.exe --selftest report.json` on the installed build: all functional checks pass; performance
      results recorded (budgets in BLUEPRINT §8.8).
- [ ] `IrisAura.Island.exe --system-probe probe.json` on a laptop: providers available as expected.
- [ ] Hand checks: tray menu and *Settings…*, hover panel, media from a real player, volume HUD, timer hotkey,
      support file created and opened, quit and restart from the Start menu.
- [ ] Island only: the install test confirms no Face files, services or credential provider.

## 4. Security and privacy

- [ ] SECURITY_REVIEW: release gate rows updated; no open finding marked critical or high.
- [ ] SBOM checked against known vulnerabilities (e.g. `dotnet list package --vulnerable --include-transitive`).
- [ ] No new network call, telemetry or upload (grep for `HttpClient`, `WebRequest`, `Socket`, `Uri(` in Island code).
- [ ] Logs and support file checked on a test account: no media titles, notification text, file names, user or
      PC names.

## 5. Publish

- [ ] Release notes: changes, known issues that affect users, supported Windows builds, SmartScreen note for new
      certificates (BLUEPRINT §12.4).
- [ ] Upload the MSI, `SHA256SUMS`, `update-manifest.json` + `.sig`, `sbom.cdx.json`.
- [ ] Update `SECURITY.md` → Supported versions.
- [ ] Tag the commit `island-vX.Y.Z`.

## 6. After release

- [ ] Watch GitHub private vulnerability reports and issues for a week.
- [ ] If a serious regression appears: tell users to run the previous MSI (rollback), then fix forward.
