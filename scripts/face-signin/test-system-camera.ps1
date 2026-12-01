<#
.SYNOPSIS
    Face sign-in feasibility test (ADR 0019, stage 1): can a LocalSystem process - what the IrisAura face service would
    be - open the camera, both with the PC unlocked and while it is locked?

.DESCRIPTION
    Runs the existing Phase 0B probe (IrisAura.Tools cameras --probe; frames are never stored, only counts, size,
    timing and an average brightness) as SYSTEM through a one-shot scheduled task, then deletes the task. Needs one
    administrator approval (UAC). Writes JSON evidence to docs/evidence/face-signin/.

      -Mode unlocked   probe right away (PC unlocked)
      -Mode locked     probe after 20 s: press Win+L as soon as the script says so, unlock after ~40 s

    Nothing is installed: no service, no credential provider, no registry change other than the temporary task.

.EXAMPLE
    ./scripts/face-signin/test-system-camera.ps1 -Mode unlocked
    ./scripts/face-signin/test-system-camera.ps1 -Mode locked
#>
[CmdletBinding()]
param(
    [ValidateSet('unlocked', 'locked')] [string] $Mode = 'unlocked',
    [switch] $Elevated
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$tools = Join-Path $root 'src\IrisAura.Tools\bin\Release\net10.0-windows10.0.19041.0\IrisAura.Tools.exe'
if (-not (Test-Path $tools)) { throw "Build first: dotnet build src/IrisAura.Tools -c Release" }
$work = Join-Path $env:ProgramData 'IrisAura\face-signin-probe'
$evidence = Join-Path $root 'docs\evidence\face-signin'
$stamp = Get-Date -Format 'yyyy-MM-dd-HHmm'
$out = Join-Path $work "system-$Mode.json"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    # Re-run this script elevated (one UAC prompt), then collect the result as the normal user.
    $p = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-Mode', $Mode, '-Elevated')
    if ($p.ExitCode -ne 0) { throw "Elevated part failed (exit $($p.ExitCode))." }
    New-Item -ItemType Directory -Force -Path $evidence | Out-Null
    $dest = Join-Path $evidence "DEV-01-system-$Mode-$stamp.json"
    Copy-Item $out $dest -Force
    Write-Host "Evidence: $dest"
    Get-Content $dest -Raw
    return
}

New-Item -ItemType Directory -Force -Path $work | Out-Null
Remove-Item $out -ErrorAction SilentlyContinue
$delay = if ($Mode -eq 'locked') { 20 } else { 0 }
$taskName = 'IrisAura face sign-in camera probe'
$action = New-ScheduledTaskAction -Execute $tools -Argument "cameras --probe --delay $delay --label system-$Mode --out `"$out`""
$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
Register-ScheduledTask -TaskName $taskName -Action $action -Principal $principal -Force | Out-Null
try {
    Start-ScheduledTask -TaskName $taskName
    if ($Mode -eq 'locked') {
        Write-Host 'Press Win+L NOW (within 20 seconds). Unlock again after about 40 seconds.' -ForegroundColor Yellow
    }

    $deadline = (Get-Date).AddSeconds(90)
    while ((Get-Date) -lt $deadline -and (Get-ScheduledTask -TaskName $taskName).State -eq 'Running') { Start-Sleep -Seconds 1 }
    if (-not (Test-Path $out)) { throw 'The probe wrote no result (it may have been blocked).' }
}
finally {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
}
