# IrisAura.Face.CredentialProvider — face sign-in tile (ADR 0019)

**Status:** owner exception for DEV-01 (2026-12-01). One "IrisAura Face" tile for logon and unlock.

- Talks only to the LocalSystem IrisAura face service over the SYSTEM-only pipe `\.\pipe\IrisAura.Face.SignIn`;
  **no camera, ML, network or UI-framework code** in this DLL.
- No exception crosses a COM boundary; every failure path fails closed (status line, no credential).
- Never filters, hides or disables other credential providers. Kill switch:
  `HKLM\SOFTWARE\IrisAura\FaceSignIn\Disabled = 1`.
- No `DllRegisterServer`: only `scripts/face-signin/install.ps1` registers it; `uninstall.ps1` removes it.
- Check outside LogonUI before installing: `IrisAura.Tools face provider-check --dll <path>`.
- Static CRT (`/MT`); x64 built; ARM64 needs the MSVC ARM64 tools (KI-010).

Build: `./scripts/build.ps1` → `artifacts/native/x64/Release/IrisAura.Face.CredentialProvider.dll`.
