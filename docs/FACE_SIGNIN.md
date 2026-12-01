# IrisAura face sign-in — install, use, remove, emergency recovery

For the owner of DEV-01 (ADR 0019). **Read the emergency section before installing.**

## What it is

An extra **"IrisAura Face"** tile on the Windows sign-in and lock screen. When the screen appears, the tile asks the
IrisAura face service (a SYSTEM background task) to look for your face; if it is recognised, Windows signs you in with
your stored password. Your **password, PIN and every other option stay on the same screen**; if the face check fails,
nothing happens and you sign in as usual.

| | |
|---|---|
| Works with | Any camera Windows can use, including this laptop's normal HP TrueVision HD webcam |
| Security | **Not equivalent to Windows Hello Face.** With a normal webcam a photo or video of you may sign in. Accepted by the owner (ADR 0019) |
| Stored | Face templates (numbers, no pictures) and your Windows (Microsoft account) password, encrypted with this PC's TPM, readable only by SYSTEM, in `%ProgramData%\IrisAura\FaceSignIn` |
| Logged | Events only (service start, "match / no match", enrol, erase) — never the password, images, templates or scores |
| Limits | 5 failed checks in a row pause face sign-in for 30 s; a match signs in once |

## Before you install (recovery kit)

1. **Know your Microsoft account password** and turn off *Settings → Accounts → Sign-in options → "For improved
   security, only allow Windows Hello sign-in for Microsoft accounts on this device"*. Keep your PIN.
2. **A second administrator account** whose password you know (Settings → Accounts → Other users → Add account →
   make it an administrator).
3. **BitLocker / device encryption recovery key** saved outside this PC: https://account.microsoft.com/devices/recoverykey
   (needed to use Windows Recovery's Command Prompt on an encrypted drive).
4. **Restore point** (the installer makes one when System Protection is on).

## Install

**With the IrisAura MSI (ADR 0020):** double-click `IrisAura.Island-<version>-x64.msi`. After the install the **Set up
face sign-in** window opens (approve the administrator prompt): *Before you start* (second administrator - "Create
one...", BitLocker recovery key, tick the photo-risk box) -> face scan -> account password -> test -> done. The lock-screen
tile is added only at the end. Close the window to skip; open it later from **Start -> IrisAura Face Sign-in setup**.

**Developer install (script)** from an **administrator** PowerShell in `D:\IrisAura`:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\face-signin\install.ps1
```

It confirms the recovery kit, checks the sign-in DLL outside the sign-in screen and installs the service. Then the
**"Set up face sign-in"** window opens: *Welcome* → *Scan your face* (look at the camera until 25/25) → *Your Windows
account* (email and password, checked by Windows) → *Test* (a check appears when you are recognised) → *All set*.
Only after that does the installer register the tile and add **IrisAura Face Sign-in setup** to the Start menu (open it
again to rescan, change the stored password after a password change, or erase everything).

## Use

Press **Win+L**. On the lock screen choose **Sign-in options** if needed, then the **IrisAura Face** tile, and look
at the camera. A dark square appears at the top of the screen with IrisAura's face mark and a sweeping ring; when you
are recognised it shows a **check** and Windows unlocks; if not, it turns red and you can use **Try again** or your
PIN/password. "Try again" re-checks. Your PIN/password tile is always there.

Administrator commands (`%ProgramFiles%\IrisAura\FaceSignIn\IrisAura.Face.SignIn.exe`): `status`, `test`,
`setup` (enrol again / new password after changing it), `remove` (erase face and password).

## Turn off or remove

- **Off at once** (keeps it installed): `Set-ItemProperty HKLM:\SOFTWARE\IrisAura\FaceSignIn Disabled 1`
  (back on: `0`). The tile disappears the next time the sign-in screen opens.
- **Remove completely:** uninstall IrisAura Island in *Settings -> Apps* (MSI install), or
  `powershell -ExecutionPolicy Bypass -File .\scripts\face-signin\uninstall.ps1` (script install).

## Emergency: the sign-in screen does not work

The tile is built to fail closed, but if the sign-in screen ever shows an error, a black screen, or restarts in a loop:

1. **First try another account or option**: your PIN/password tile, or *Other user* → the second administrator.
   Then run `uninstall.ps1` (or set `Disabled` to 1).
2. **If no sign-in works**, open Windows Recovery: on the sign-in screen hold **Shift** and choose
   **Power → Restart** (or turn the PC off during boot three times). Then **Troubleshoot → Advanced options → Command
   Prompt**. Enter the BitLocker recovery key if asked.
3. In the Command Prompt find the Windows drive (often `C:` or `D:` there): `dir C:\Windows` (try `D:` if not found).
   Then, with that letter:

   ```cmd
   reg load HKLM\OFFLINE C:\Windows\System32\config\SOFTWARE
   reg delete "HKLM\OFFLINE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{34E8C82A-3C15-4890-83B3-A61819F96551}" /f
   reg unload HKLM\OFFLINE
   exit
   ```

4. Choose **Continue** to start Windows. The face tile is gone; sign in with your password or PIN, then run
   `uninstall.ps1` to remove the rest. A restore point made by the installer is another way back (**Troubleshoot →
   Advanced options → System Restore**).

## Other people in view

Since 2026-12-01 (KI-083) the unlock looks at every face the camera sees (up to the three largest) and unlocks when one of them is the enrolled face, so someone sitting beside you does not stop it. The other side of this choice: if you are in view, whoever is at the keyboard is signed in as you. Face setup (enrolment) still needs you alone in front of the camera.

## Three tries, then PIN or password

When the sign-in screen appears, the face scan starts by itself. While the lock picture is up the camera stays off; the key press (or click or touch) that opens the PIN / password screen starts the scan. The popup shows three dots, one for each try. A face that is seen but not recognised uses up one try; the popup shakes and a dot turns red. After three failed tries, or about 48 seconds with no face in view, face sign-in steps aside and Windows shows your PIN or password. To use face again, lock the PC again (Win+L). Choosing PIN or password yourself at any time stops the scan.
