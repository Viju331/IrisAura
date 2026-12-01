<#
.SYNOPSIS
    Build validation for IrisAura: restore, build (warnings are errors) and test the C# projects,
    then build the native projects for x64 and ARM64 when Visual Studio C++ tools are installed.

.EXAMPLE
    ./scripts/build.ps1
    ./scripts/build.ps1 -Configuration Debug -SkipNative
    ./scripts/build.ps1 -Locked        # CI: fail if packages.lock.json files are out of date
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release',
    [switch] $SkipNative,
    [switch] $SkipTests,
    [switch] $Locked
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$results = [ordered]@{}

function Invoke-Step([string] $name, [scriptblock] $action) {
    Write-Host "`n==> $name" -ForegroundColor Cyan
    & $action
    if ($LASTEXITCODE -ne 0) {
        $results[$name] = 'FAILED'
        Write-Summary
        throw "$name failed with exit code $LASTEXITCODE."
    }
    $results[$name] = 'passed'
}

function Write-Summary {
    Write-Host "`nSummary ($Configuration)" -ForegroundColor Cyan
    foreach ($key in $results.Keys) { Write-Host ("  {0,-28} {1}" -f $key, $results[$key]) }
}

Push-Location $root
try {
    $ciArgs = @()
    if ($Locked) { $ciArgs = @('-p:ContinuousIntegrationBuild=true') }

    # Windows PowerShell 5.1 reads BOM-less files as ANSI: a non-ASCII character (an arrow or dash) can turn into a quote
    # and break a script (owner report 2026-12-01). Keep every script plain ASCII.
    Invoke-Step 'Scripts are ASCII' {
        $bad = Get-ChildItem (Join-Path $root 'scripts') -Recurse -Filter *.ps1 |
            Where-Object { [IO.File]::ReadAllBytes($_.FullName) | Where-Object { $_ -gt 127 } | Select-Object -First 1 }
        foreach ($file in $bad) { Write-Host "  non-ASCII characters in $($file.FullName)" }
        $global:LASTEXITCODE = if ($bad) { 1 } else { 0 }
    }

    # THREAT_MODEL T-12: every model must be listed in SHA256SUMS with a matching hash, and its hash must appear in a
    # reviewed licence record in models/LICENSES/. The app checks the hashes again when it loads a model.
    Invoke-Step 'Model hashes + licences' {
        $failed = $false
        $sums = @{}
        foreach ($line in Get-Content (Join-Path $root 'models\SHA256SUMS')) {
            if ($line -match '^([0-9a-f]{64}) \*(.+)$') { $sums[$Matches[2]] = $Matches[1] }
        }
        $licences = (Get-ChildItem (Join-Path $root 'models\LICENSES') -Filter *.txt | Get-Content -Raw) -join "`n"
        foreach ($model in Get-ChildItem (Join-Path $root 'models') -Filter *.onnx) {
            $actual = (Get-FileHash $model.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            if (-not $sums.ContainsKey($model.Name)) { Write-Host "  $($model.Name): not in SHA256SUMS" -ForegroundColor Red; $failed = $true }
            elseif ($sums[$model.Name] -ne $actual) { Write-Host "  $($model.Name): hash mismatch" -ForegroundColor Red; $failed = $true }
            elseif (-not $licences.Contains($actual)) { Write-Host "  $($model.Name): no licence record names this hash" -ForegroundColor Red; $failed = $true }
            else { Write-Host "  $($model.Name): ok" }
        }
        foreach ($name in $sums.Keys) {
            if (-not (Test-Path (Join-Path $root "models\$name"))) { Write-Host "  ${name}: listed but missing" -ForegroundColor Red; $failed = $true }
        }
        $global:LASTEXITCODE = [int]$failed
    }

    Invoke-Step 'C# build' { dotnet build IrisAura.Managed.slnf -c $Configuration -nologo @ciArgs }

    if ($SkipTests) {
        $results['C# tests'] = 'skipped'
    }
    else {
        Invoke-Step 'C# tests' { dotnet test --solution IrisAura.Managed.slnf -c $Configuration --no-build }
    }

    if ($SkipNative) {
        $results['Native build'] = 'skipped (-SkipNative)'
    }
    else {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
        $msbuild = $null
        if (Test-Path $vswhere) {
            $msbuild = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
                -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
        }

        if (-not $msbuild) {
            Write-Warning 'Visual Studio C++ tools not found; native projects were NOT built. Install the "Desktop development with C++" workload (MSVC x64 + ARM64, Windows 11 SDK).'
            $results['Native build'] = 'SKIPPED (MSVC not installed)'
        }
        else {
            $hasArm64 = [bool](& $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.ARM64 -property installationPath)
            $platforms = @('x64')
            if ($hasArm64) { $platforms += 'ARM64' }
            else { Write-Warning 'MSVC ARM64 tools not installed; ARM64 native build skipped.' }

            foreach ($platform in $platforms) {
                Invoke-Step "Native build ($platform)" {
                    & $msbuild 'native\IrisAura.Face.CredentialProvider\IrisAura.Face.CredentialProvider.vcxproj' `
                        "/p:Configuration=$Configuration" "/p:Platform=$platform" /m /nologo /v:minimal
                }
            }
            if (-not $hasArm64) { $results['Native build (ARM64)'] = 'SKIPPED (ARM64 tools not installed)' }
        }
    }

    Write-Summary
}
finally {
    Pop-Location
}
