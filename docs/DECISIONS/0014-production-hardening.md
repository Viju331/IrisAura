# 0014 — Production hardening: crash restart, rollback, local crash reports, support files

- **Status:** accepted (development-signed; production signing pending)
- **Date:** 2026-11-29
- **Phase:** 9
- **Blueprint sections:** §8.9, §9.2, §10 Phase 9, §12.1, §12.4, §12.5

## Context

Phase 9 packages only components approved for release. That is **IrisAura Island** alone: Face Lab is research
(ADR 0012, 0013) and the sign-in track is stopped (ADR 0011). Release 1 (ADR 0010) already provides the signed
per-machine MSI, SBOM, licence notices and offline update verification. Missing: crash handling, rollback,
privacy-safe diagnostics, recovery and release procedures, and a vulnerability process. CLAUDE.md forbids crash
uploads and any silent network call.

## Decision

1. **Restart on failure without a scheduled task.** `RegisterApplicationRestart` now allows restarts after a crash or
   hang (only `RESTART_NO_REBOOT` stays). Windows restarts an app only once it has run for 60 s, so a crash at start
   cannot loop. This gives §12.1's "restart on failure" while keeping the Run key of ADR 0010 (no custom action).
2. **Local crash reports.** Unhandled UI and background exceptions write a redacted text report (version, OS,
   exception chain with stack traces) to `%LocalAppData%\IrisAura\crash\`, newest 10 kept, and log the type only.
   Unobserved task exceptions are logged and observed instead of ending the process. Nothing is uploaded.
3. **Support files on request only.** *Settings → Create a support file…* or `--support-bundle FILE` writes a zip:
   README, system facts (version, Windows build, architecture, culture, monitor count), settings, the last 7 logs
   (≤ 2 MB each) and crash reports. A `Redactor` replaces the profile path, user name, machine name, SIDs and email
   addresses. Left out on purpose: the file tray list, timers, activity content, Face data. The user decides where it
   goes.
4. **Rollback = the previous MSI.** `MajorUpgrade AllowDowngrades="yes"`: an older MSI replaces a newer one, keeping
   per-user settings (JSON ignores unknown fields, so an older Island reads a newer file). The updater still refuses
   downgrades; rollback is a deliberate user/admin action. Every release keeps its MSI in `artifacts/release/<v>/`.
5. **Install tests** (`scripts/test-install.ps1`): clean install, upgrade while running, rollback, repair
   (`msiexec /fa`), uninstall, update verification (valid, tampered MSI, edited manifest), settings preserved.
   Interrupted installs rely on Windows Installer's transactional rollback; there is no automated interruption test
   (it would need the WiX Util extension's test hook, a new package; KI-064).
6. **Procedures:** [RELEASE_CHECKLIST.md](../RELEASE_CHECKLIST.md), [RECOVERY.md](../RECOVERY.md) (Island and Face Lab),
   [SECURITY.md](../../SECURITY.md) (vulnerability response with timelines).

## Consequences

- A crash that repeats after 60 s of running restarts the Island repeatedly; the crash folder and log show it, and
  the user can quit or disable start at sign-in. Accepted for a non-critical desktop app.
- Support files can still contain things the redactor does not know about (for example an app name typed into an
  SDK activity's id would not appear, but a log line naming a provider error could include text from Windows). The
  README tells the user to look before sharing.
- Rollback across a settings format change needs care; the settings file has no breaking change so far.

## Alternatives considered

| Option | Why not |
|---|---|
| Logon scheduled task with restart on failure (§12.1) | Custom action and XML for the install path; WER restart gives the same result (ADR 0010 kept the Run key) |
| Upload crash reports | Forbidden without explicit consent (CLAUDE.md); no server |
| Minidumps | Can contain any memory, including media titles and notification text; text reports are enough so far |
| Block downgrades (Release 1) | Makes rollback an uninstall + install; the blueprint asks for a rollback MSI |
