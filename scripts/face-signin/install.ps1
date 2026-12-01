<#
.SYNOPSIS
    Installs IrisAura face sign-in on this PC (ADR 0019; owner exception for DEV-01). Run from an ADMINISTRATOR PowerShell.

.DESCRIPTION
    Stops at the first problem; the sign-in tile is registered only at the very end, after your face is enrolled, the
    password is stored and a live face test has passed.
      1. Recovery kit: confirms a second administrator account, your BitLocker recovery key (if C: is encrypted) and a
         restore point. Read docs/FACE_SIGNIN.md first.
      2. Publishes the face service (self-contained) and checks the sign-in DLL outside the sign-in screen
         (IrisAura.Tools face provider-check).
      3. Copies both to %ProgramFiles%\IrisAura\FaceSignIn and starts the "IrisAura Face Sign-in" SYSTEM task.
      4. Opens the "Set up face sign-in" window: welcome, face scan, account password (TPM-encrypted), live test.
      5. Adds "IrisAura Face Sign-in setup" to the Start menu (run it again any time).
      6. Registers the "IrisAura Face" sign-in tile. Your password, PIN and every other option stay available.
    Undo everything with scripts/face-signin/uninstall.ps1.
#>
[CmdletBinding()]
param(
    [switch] $SkipRecoveryKit
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$clsid = '{34E8C82A-3C15-4890-83B3-A61819F96551}'
$target = Join-Path $env:ProgramFiles 'IrisAura\FaceSignIn'
$publish = Join-Path $root 'artifacts\face-signin\publish'
$dllSource = Join-Path $root 'artifacts\native\x64\Release\IrisAura.Face.CredentialProvider.dll'
$taskName = 'IrisAura Face Sign-in'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { throw 'Run this from an administrator PowerShell (right-click Terminal -> Run as administrator).' }

function Stop-Install([string] $message) {
    Write-Host ""
    Write-Host $message -ForegroundColor Yellow
    Write-Host 'Nothing was installed or registered. Run this script again when you are ready.'
    exit 1
}

function Confirm([string] $question, [string] $help = 'Stopped at your answer.') {
    $answer = Read-Host "$question [y/N]"
    if ($answer -notmatch '^(y|yes)$') { Stop-Install $help }
}

# Plain text of a SecureString, for comparing the two password entries only (cleared at once).
function Test-SamePassword([Security.SecureString] $a, [Security.SecureString] $b) {
    $pa = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($a)
    $pb = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($b)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pa) -ceq [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pb) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pa); [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pb) }
}

Write-Host "`n== 1. Recovery kit (docs/FACE_SIGNIN.md) ==" -ForegroundColor Cyan
if (-not $SkipRecoveryKit) {
    # A second administrator is the way back in if the sign-in screen ever misbehaves.
    $adminsSid = 'S-1-5-32-544'
    $me = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    $admins = Get-LocalGroupMember -SID $adminsSid | Where-Object { $_.ObjectClass -eq 'User' -and $_.Name -ne $me }
    $enabledOthers = @($admins | Where-Object { $_.PrincipalSource -ne 'Local' -or (Get-LocalUser -SID $_.SID -ErrorAction SilentlyContinue).Enabled })
    if ($enabledOthers.Count -gt 0) {
        Write-Host ("  Other administrator accounts: {0}" -f (($enabledOthers | ForEach-Object Name) -join ', '))
        Confirm 'Do you know the password of one of these administrator accounts?' `
            'Make sure you know the password of a second administrator account (or create a new one), then run this script again.'
    }
    else {
        Write-Host '  No second administrator account was found on this PC.'
        Write-Host '  It is your way back in if the sign-in screen ever has a problem. This script can create a local one now.'
        $create = Read-Host '  Create a second administrator account now? [y/N]'
        if ($create -notmatch '^(y|yes)$') {
            Stop-Install ('Create a second administrator first: Settings -> Accounts -> Other users -> Add account -> ' +
                "'I don't have this person's sign-in information' -> 'Add a user without a Microsoft account'; then click the " +
                "account -> Change account type -> Administrator. Or run this script again and answer y to create one.")
        }

        $name = (Read-Host '  Account name (letters and digits, e.g. IrisAuraRescue)').Trim()
        if ($name -notmatch '^[A-Za-z0-9_.-]{1,20}$') { Stop-Install 'That account name is not valid (letters, digits, _ . - only, up to 20 characters).' }
        if (Get-LocalUser -Name $name -ErrorAction SilentlyContinue) { Stop-Install "An account named '$name' already exists. Choose another name." }
        $password = Read-Host '  Password for it' -AsSecureString
        $again = Read-Host '  Same password again' -AsSecureString
        if ($password.Length -lt 6) { Stop-Install 'Use a password of at least 6 characters.' }
        if (-not (Test-SamePassword $password $again)) { Stop-Install 'The two passwords were not the same.' }
        New-LocalUser -Name $name -Password $password -FullName 'Recovery administrator' -Description 'Second administrator (IrisAura face sign-in recovery kit)' -PasswordNeverExpires | Out-Null
        Add-LocalGroupMember -SID $adminsSid -Member $name
        Write-Host "  Created administrator account '$name'. Write its name and password down and keep them safe." -ForegroundColor Green
        Write-Host "  On the sign-in screen it appears under 'Other user' / its own tile."
    }

    $volume = Get-BitLockerVolume -MountPoint 'C:' -ErrorAction SilentlyContinue
    if ($volume -and $volume.ProtectionStatus -eq 'On') {
        $ids = ($volume.KeyProtector | Where-Object KeyProtectorType -eq 'RecoveryPassword').KeyProtectorId -join ', '
        Write-Host "  C: is encrypted (BitLocker / device encryption). Recovery key ID(s): $ids"
        Write-Host '  Find the key at https://account.microsoft.com/devices/recoverykey and keep it on another device or on paper.'
        Confirm 'Have you saved the BitLocker recovery key OUTSIDE this PC?' `
            'Save the recovery key first (https://account.microsoft.com/devices/recoverykey, on your phone or on paper), then run this script again.'
    }
    else {
        Write-Host '  C: is not BitLocker-protected (no recovery key needed for Windows Recovery).'
    }

    try {
        Checkpoint-Computer -Description 'Before IrisAura face sign-in' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop
        Write-Host '  Restore point created.'
    }
    catch {
        Write-Host "  Restore point not created ($($_.Exception.Message.Trim())). System Protection may be off." -ForegroundColor Yellow
        Confirm 'Continue without a new restore point?' 'Turn on System Protection for C: (search "Create a restore point"), then run this script again.'
    }

    Confirm 'Have you read the emergency steps in docs/FACE_SIGNIN.md (Windows Recovery -> Command Prompt)?' `
        'Read the Emergency section of D:\IrisAura\docs\FACE_SIGNIN.md, then run this script again.'
}

Write-Host "`n== 2. Build and check ==" -ForegroundColor Cyan
dotnet publish (Join-Path $root 'src\IrisAura.Face.SignIn') -c Release -r win-x64 --self-contained -o $publish -v q --nologo
if ($LASTEXITCODE -ne 0) { throw 'Publishing the face service failed.' }
dotnet publish (Join-Path $root 'src\IrisAura.Face.SignIn.Setup') -c Release -r win-x64 --self-contained -o $publish -v q --nologo
if ($LASTEXITCODE -ne 0) { throw 'Publishing the setup window failed.' }
if (-not (Test-Path $dllSource)) { throw "Build the sign-in DLL first: ./scripts/build.ps1 (needs Visual Studio C++). Missing: $dllSource" }
dotnet build (Join-Path $root 'src\IrisAura.Tools') -c Release -v q --nologo | Out-Null
$tools = Join-Path $root 'src\IrisAura.Tools\bin\Release\net10.0-windows10.0.19041.0\IrisAura.Tools.exe'
& $tools face provider-check --dll $dllSource | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { throw 'The sign-in DLL failed its checks outside the sign-in screen. Nothing was registered.' }

Write-Host "`n== 3. Install the face service ==" -ForegroundColor Cyan
if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    Get-Process IrisAura.Face.SignIn -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 1
}

New-Item -ItemType Directory -Force -Path $target | Out-Null
Copy-Item (Join-Path $publish '*') $target -Recurse -Force
Copy-Item $dllSource $target -Force
$exe = Join-Path $target 'IrisAura.Face.SignIn.exe'
$action = New-ScheduledTaskAction -Execute $exe -Argument 'serve' -WorkingDirectory $target
$trigger = New-ScheduledTaskTrigger -AtStartup
$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) `
    -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew -StartWhenAvailable
Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
Start-ScheduledTask -TaskName $taskName
Start-Sleep -Seconds 3
& $exe status
if ($LASTEXITCODE -ne 0) { throw 'The face service did not start.' }

Write-Host "`n== 4. Set up your face (a window opens) ==" -ForegroundColor Cyan
$setupExe = Join-Path $target 'IrisAura.Face.SignIn.Setup.exe'
$setup = Start-Process $setupExe -Wait -PassThru
if ($setup.ExitCode -ne 0) { throw 'Setup was not finished (face, password and a successful test are all needed). The sign-in tile was NOT registered; run install.ps1 again, or uninstall.ps1.' }

Write-Host "`n== 5. Start menu ==" -ForegroundColor Cyan
$shortcutPath = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\IrisAura Face Sign-in setup.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $setupExe
$shortcut.WorkingDirectory = $target
$shortcut.Description = 'Set up, test or erase IrisAura face sign-in'
$shortcut.Save()
Write-Host "  $shortcutPath"

Write-Host "`n== 6. Register the sign-in tile ==" -ForegroundColor Cyan
New-Item -Path "HKLM:\SOFTWARE\Classes\CLSID\$clsid" -Force | Out-Null
Set-Item -Path "HKLM:\SOFTWARE\Classes\CLSID\$clsid" -Value 'IrisAura Face'
New-Item -Path "HKLM:\SOFTWARE\Classes\CLSID\$clsid\InprocServer32" -Force | Out-Null
Set-Item -Path "HKLM:\SOFTWARE\Classes\CLSID\$clsid\InprocServer32" -Value (Join-Path $target 'IrisAura.Face.CredentialProvider.dll')
New-ItemProperty -Path "HKLM:\SOFTWARE\Classes\CLSID\$clsid\InprocServer32" -Name ThreadingModel -Value 'Apartment' -Force | Out-Null
New-Item -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\$clsid" -Force | Out-Null
Set-Item -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\$clsid" -Value 'IrisAura Face'
New-Item -Path 'HKLM:\SOFTWARE\IrisAura\FaceSignIn' -Force | Out-Null
New-ItemProperty -Path 'HKLM:\SOFTWARE\IrisAura\FaceSignIn' -Name Disabled -Value 0 -PropertyType DWord -Force | Out-Null

Write-Host @"

Installed. Try it: press Win+L, choose "Sign-in options" if needed, then the IrisAura Face tile, and look at the camera.
Your password and PIN stay available on the same screen.

Turn it off at once (keeps everything installed):
  Set-ItemProperty HKLM:\SOFTWARE\IrisAura\FaceSignIn Disabled 1
Remove it completely:
  ./scripts/face-signin/uninstall.ps1
"@ -ForegroundColor Green
