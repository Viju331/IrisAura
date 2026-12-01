<#
.SYNOPSIS
    Removes IrisAura face sign-in completely (ADR 0019). Run from an ADMINISTRATOR PowerShell.

.DESCRIPTION
    In this order, so the sign-in screen is clean first:
      1. Unregisters the "IrisAura Face" sign-in tile (credential provider registry keys).
      2. Erases your face templates and stored password, and their TPM keys (IrisAura.Face.SignIn remove).
      3. Stops and deletes the "IrisAura Face Sign-in" SYSTEM task and the service process.
      4. Deletes %ProgramFiles%\IrisAura\FaceSignIn and %ProgramData%\IrisAura\FaceSignIn (a DLL still loaded by the
         sign-in screen is removed at the next restart).
    Windows' own sign-in (password, PIN, others) is never touched.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
$clsid = '{34E8C82A-3C15-4890-83B3-A61819F96551}'
$target = Join-Path $env:ProgramFiles 'IrisAura\FaceSignIn'
$data = Join-Path $env:ProgramData 'IrisAura\FaceSignIn'
$taskName = 'IrisAura Face Sign-in'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { throw 'Run this from an administrator PowerShell.' }

Write-Host '1. Sign-in tile'
Remove-Item "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\$clsid" -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item "HKLM:\SOFTWARE\Classes\CLSID\$clsid" -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item 'HKLM:\SOFTWARE\IrisAura\FaceSignIn' -Recurse -Force -ErrorAction SilentlyContinue
if (-not (Get-ChildItem 'HKLM:\SOFTWARE\IrisAura' -ErrorAction SilentlyContinue)) { Remove-Item 'HKLM:\SOFTWARE\IrisAura' -Force -ErrorAction SilentlyContinue }

Write-Host '2. Face templates and stored password'
$exe = Join-Path $target 'IrisAura.Face.SignIn.exe'
if (Test-Path $exe) { & $exe remove }

Write-Host '3. Face service'
Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
Get-Process IrisAura.Face.SignIn -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1

Write-Host '4. Start menu and files'
Remove-Item (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\IrisAura Face Sign-in setup.lnk') -Force -ErrorAction SilentlyContinue
Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $target -Recurse -Force -ErrorAction SilentlyContinue
if (Test-Path $target) {
    # The sign-in screen may still hold the DLL: delete it at the next restart.
    New-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce' -Name 'IrisAuraFaceSignInCleanup' `
        -Value "cmd.exe /c rd /s /q `"$target`"" -PropertyType String -Force | Out-Null
    Write-Host "   Some files are in use; they are removed after the next restart."
}

Write-Host 'IrisAura face sign-in removed. Windows sign-in is unchanged (password, PIN and other options).' -ForegroundColor Green
