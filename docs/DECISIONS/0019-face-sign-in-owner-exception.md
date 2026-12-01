# 0019 — Custom face sign-in on DEV-01 (owner exception)

- **Status:** accepted by the owner; built; **not yet installed on DEV-01** (the owner runs the installer)
- **Date:** 2026-12-01
- **Reopens:** ADR 0011 (Phase 0B outcome B stopped the custom sign-in track)
- **Owner decisions (2026-12-01):** build face sign-in for this laptop and every camera kind; reopen the track; store
  the Windows password TPM-encrypted; install directly on DEV-01 without a VM, with a recovery kit; use the Microsoft
  account password (the account is a Microsoft account with passwordless sign-in on, which the owner will turn off);
  password, PIN and other options must always stay available. The owner accepted that with an RGB camera a photo or
  video can sign in.

## Feasibility evidence (DEV-01, `docs/evidence/face-signin/`)

| Test | Result |
|---|---|
| Camera from LocalSystem, session 0, unlocked | ✅ exclusive 88 frames (first 294 ms), shared 89 (first 227 ms) |
| Camera from LocalSystem while the workstation is locked (Winlogon lock 13:09:58 → unlock 13:10:58; probe 13:10:11–17) | ✅ exclusive 89 (first 256 ms), shared 89 (first 225 ms) |
| Pre-logon after a cold boot (nobody signed in) | ⏳ not tested; the service starts at boot, the tile retries for ~10 s |

## Decision

1. **Face service** (`src/IrisAura.Face.SignIn`, `serve`): a LocalSystem process started at boot by the scheduled task
   "IrisAura Face Sign-in" (restart on failure). It reuses Face Lab's camera and models (YuNet, quality gates, SFace)
   with a stricter rule: cosine ≥ 0.42 in 3 of 5 good single-face frames within 6 s. 5 failed checks in a row pause it
   for 30 s. Logs events only.
2. **Storage** in `%ProgramData%\IrisAura\FaceSignIn` (ACL: SYSTEM only): face templates (`TemplateVault` with a TPM
   **machine** key) and the credential (`CredentialVault`: AES-256-GCM, key wrapped by a separate TPM machine key).
   `remove` deletes files and keys. The password is checked with `LogonUserW` before it is stored.
3. **Pipes**: `IrisAura.Face.SignIn` (SYSTEM only; LogonUI's provider asks `VERIFY`, gets `OK b64 b64 b64` or
   `NO reason`) and `IrisAura.Face.SignIn.Admin` (SYSTEM + Administrators: status, enrol, password, test, remove).
4. **Credential provider** (since 2026-12-01 a V2 provider: `ICredentialProviderSetUserArray` +
   `ICredentialProviderCredential2.GetUserSid`, so "IrisAura Face" is a sign-in option of the enrolled user's own
   tile, offered as the default; the scan starts when the sign-in screen shows; the SID is stored in
   `HKLM\SOFTWARE\IrisAura\FaceSignIn\UserSid`) (`native/IrisAura.Face.CredentialProvider`, CLSID `{34E8C82A-3C15-4890-83B3-A61819F96551}`):
   one "IrisAura Face" tile for logon and unlock (IrisAura's own bracket-face picture). It starts the check when the tile
   is shown, asks the service on a worker thread, and on a match asks LogonUI to auto-submit a
   `KERB_INTERACTIVE_UNLOCK_LOGON` (Negotiate) — signing in once. No camera/ML/network code; every method catches
   everything; any failure leaves a status line and no credential; Windows' providers are never filtered. Kill switch
   `HKLM\SOFTWARE\IrisAura\FaceSignIn\Disabled = 1`. No `DllRegisterServer`.
5. **Face-scan popup** (owner request 2026-12-01, `ScanPopup.cpp`): when a check starts, a dark glass square appears
   at the top centre of the sign-in screen with IrisAura's bracket-person mark (BLUEPRINT §0.5); an Aura-ring arc
   (cyan → violet) sweeps and the brackets pulse while scanning; a match draws a check (the sign-in follows 0.65 s
   later); a failure turns it Aura.Error with a short shake. The owner's reference was another vendor's face-unlock
   popup; its glyph and trade dress are not copied. Click-through, non-activating, owned by LogonUI's window
   (`OnCreatingWindow`), animated by `WM_TIMER` on LogonUI's UI thread, GDI+ only; it reads a shared phase and never
   calls the provider; each popup keeps the DLL loaded until it closes; it fades out by itself (at most 20 s).
6. **Pre-flight outside LogonUI**: `IrisAura.Tools face provider-check` loads the DLL in a normal process and calls the
   COM surface for both scenarios. It caught a fail-fast (recursive `std::mutex` lock → `std::terminate` in a `noexcept`
   method) that would have crashed the sign-in screen; fixed, and every lock is now inside a handler.
7. **Setup window** (owner request 2026-12-01, `src/IrisAura.Face.SignIn.Setup`): "Set up face sign-in" in IrisAura's
   look — welcome (what it does, the photo risk, what is stored), face scan with progress, Windows account (email
   pre-filled, password checked by Windows), live test with the face mark turning into a check, done. Runs as
   administrator (the admin pipe), stores nothing itself. install.ps1 opens it after installing the service and registers
   the tile only when it exits with success; a Start-menu entry "IrisAura Face Sign-in setup" reopens it.
8. **Install / remove**: `scripts/face-signin/install.ps1` (recovery kit confirmations, restore point, provider check,
   service, setup, live face test, then — last — the tile registration); `uninstall.ps1` (tile first, then data, task,
   files). Emergency steps from Windows Recovery are in `docs/FACE_SIGNIN.md`.

## Consequences

- Security is lower than Windows Hello: RGB-only, no validated liveness (KI-058), uncalibrated threshold (KI-055); the
  Microsoft account password is on the device (TPM-sealed). Accepted by the owner.
- A bug in the provider could break the sign-in screen; mitigations: fail-closed design, out-of-LogonUI checks, kill
  switch, uninstall script, offline registry removal from Windows Recovery, restore point.
- Status text updates on the tile rely on `CredentialsChanged`; the face result signs in even if the status line does
  not refresh (KI-079).
- After a password change, `setup` must be run again (the tile then reports that Windows rejected the stored password).

## Alternatives considered

| Option | Why not |
|---|---|
| Windows Hello Face | Needs an IR camera; this laptop has none (the owner may still add one) |
| Test in a VM first | Owner declined; a VM also rarely gets the real camera |
| Camera/ML inside the provider DLL | Forbidden (CLAUDE.md); a crash there takes LogonUI down |
| Hide or replace Windows' own sign-in tiles | Forbidden; would risk lock-out |
