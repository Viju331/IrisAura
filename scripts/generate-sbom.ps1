<#
.SYNOPSIS
    Writes a CycloneDX 1.5 SBOM (JSON) for the IrisAura Island release (BLUEPRINT section 9 Phase 9 "SBOM"; Release 1 checklist).

.DESCRIPTION
    Components: every NuGet package resolved for the shipped projects (from their packages.lock.json, win-x64 target),
    the .NET and Windows Desktop runtime packs bundled by the self-contained publish, and IrisAura's own assemblies.
    Licences come from each package's .nuspec in the local NuGet cache. No network.

.EXAMPLE
    ./scripts/generate-sbom.ps1 -Version 1.0.0 -RuntimeVersion 10.0.10 -Out artifacts/release/1.0.0/sbom.cdx.json
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $RuntimeVersion,
    [ValidateSet('win-x64', 'win-arm64')] [string] $RuntimeIdentifier = 'win-x64',
    [Parameter(Mandatory)] [string] $Out
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$shipped = 'IrisAura.Island', 'IrisAura.Island.Providers', 'IrisAura.Island.Cli', 'IrisAura.Island.Sdk', 'IrisAura.Contracts', 'IrisAura.Theme'

function Get-Licence([string] $Id, [string] $PackageVersion) {
    $nuspec = Get-ChildItem (Join-Path $cache "$($Id.ToLowerInvariant())\$PackageVersion") -Filter *.nuspec -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $nuspec) { return $null }
    $meta = ([xml](Get-Content $nuspec.FullName -Raw)).package.metadata
    if ($meta.license -and $meta.license.type -eq 'expression') { return @{ expression = $meta.license.'#text' } }
    if ($meta.licenseUrl) { return @{ license = @{ url = $meta.licenseUrl } } }
    return $null
}

$packages = @{}
foreach ($project in $shipped) {
    $lock = Join-Path $root "src\$project\packages.lock.json"
    $json = Get-Content $lock -Raw | ConvertFrom-Json
    foreach ($target in $json.dependencies.PSObject.Properties) {
        foreach ($dep in $target.Value.PSObject.Properties) {
            if ($dep.Value.type -eq 'Project') { continue }
            $packages["$($dep.Name)|$($dep.Value.resolved)"] = $true
        }
    }
}

$components = [System.Collections.Generic.List[object]]::new()
foreach ($key in ($packages.Keys | Sort-Object)) {
    $id, $ver = $key.Split('|')
    $component = [ordered]@{
        type = 'library'
        'bom-ref' = "pkg:nuget/$id@$ver"
        name = $id
        version = $ver
        purl = "pkg:nuget/$id@$ver"
    }
    $licence = Get-Licence $id $ver
    if ($licence) { $component.licenses = @($licence) }
    $components.Add($component)
}

# Implicit Windows SDK projection (TargetFramework net10.0-windows10.0.19041.0): not in the lock files.
$components.Add([ordered]@{
    type = 'library'
    'bom-ref' = 'pkg:nuget/Microsoft.Windows.SDK.NET.Ref@10.0.19041.57'
    name = 'Microsoft.Windows.SDK.NET.Ref'
    version = '10.0.19041.57'
    purl = 'pkg:nuget/Microsoft.Windows.SDK.NET.Ref@10.0.19041.57'
    licenses = @(@{ license = @{ url = 'https://aka.ms/WinSDKLicenseURL' } })
})

foreach ($runtime in "Microsoft.NETCore.App.Runtime.$RuntimeIdentifier", "Microsoft.WindowsDesktop.App.Runtime.$RuntimeIdentifier") {
    $components.Add([ordered]@{
        type = 'framework'
        'bom-ref' = "pkg:nuget/$runtime@$RuntimeVersion"
        name = $runtime
        version = $RuntimeVersion
        purl = "pkg:nuget/$runtime@$RuntimeVersion"
        licenses = @(@{ expression = 'MIT' })
    })
}

foreach ($project in $shipped) {
    $components.Add([ordered]@{
        type = 'library'
        'bom-ref' = "irisaura/$project@$Version"
        name = $project
        version = $Version
        supplier = @{ name = 'IrisAura' }
        licenses = @(@{ license = @{ name = 'Proprietary' } })
    })
}

$sbom = [ordered]@{
    bomFormat = 'CycloneDX'
    specVersion = '1.5'
    serialNumber = "urn:uuid:$([guid]::NewGuid())"
    version = 1
    metadata = [ordered]@{
        timestamp = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
        tools = @(@{ vendor = 'IrisAura'; name = 'scripts/generate-sbom.ps1' })
        component = [ordered]@{ type = 'application'; 'bom-ref' = "irisaura/IrisAura.Island@$Version"; name = 'IrisAura Island'; version = $Version }
    }
    components = $components
}
$sbom | ConvertTo-Json -Depth 8 | Set-Content -Path $Out -Encoding utf8
Write-Host "Wrote $Out ($($components.Count) components)"
