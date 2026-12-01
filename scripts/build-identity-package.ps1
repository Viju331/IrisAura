<#
.SYNOPSIS
    Builds and signs the IrisAura Island sparse identity package (BLUEPRINT section 8.6.9; ADR 0015).

.DESCRIPTION
    1. Stamps packaging/IslandIdentity/AppxManifest.xml with -Version and -Publisher.
    2. Generates the package logos from assets/brand/irisaura-logo.png (square centre crop on its own black
       background, resized; the original PNG is never changed).
    3. Packs IrisAura.Island.Identity.msix with makeappx (/nv: a sparse package has no files of the app inside it).
    4. Signs it with signtool (SHA-256) using the certificate whose subject equals -Publisher.

    The signed package goes next to IrisAura.Island.exe; the Island registers it per user (Settings -> Notifications).
    A development-signed package installs only where the development certificate is trusted
    (scripts/new-dev-cert.ps1 -TrustOnThisMachine).

.EXAMPLE
    ./scripts/build-identity-package.ps1 -Version 1.2.0 -Out src/IrisAura.Island/bin/Debug/net10.0-windows10.0.19041.0
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+$')] [string] $Version,
    [Parameter(Mandatory)] [string] $Out,
    [string] $Publisher = 'CN=IrisAura Development',
    [string] $CertificateThumbprint,
    [string] $TimestampUrl
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$kit = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64\makeappx.exe' | Sort-Object FullName -Descending | Select-Object -First 1
if (-not $kit) { throw 'makeappx.exe (Windows SDK) not found.' }
$makeappx = $kit.FullName
$signtool = Join-Path $kit.DirectoryName 'signtool.exe'

if (-not $CertificateThumbprint) {
    $CertificateThumbprint = (Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq $Publisher -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date) } |
        Sort-Object NotAfter -Descending | Select-Object -First 1).Thumbprint
}
if (-not $CertificateThumbprint) { throw "No certificate with subject '$Publisher' in Cert:\CurrentUser\My (run scripts/new-dev-cert.ps1)." }

$stage = Join-Path ([IO.Path]::GetTempPath()) "irisaura-identity-$PID"
Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path (Join-Path $stage 'Assets') | Out-Null
try {
    $manifest = Get-Content (Join-Path $root 'packaging\IslandIdentity\AppxManifest.xml') -Raw
    $publisherXml = [Security.SecurityElement]::Escape($Publisher)
    $manifest = $manifest.Replace('$(Publisher)', $publisherXml).Replace('$(Version)', "$Version.0")
    Set-Content -Path (Join-Path $stage 'AppxManifest.xml') -Value $manifest -Encoding utf8

    Add-Type -AssemblyName System.Drawing
    $logo = [Drawing.Image]::FromFile((Join-Path $root 'assets\brand\irisaura-logo.png'))
    try {
        $side = [Math]::Min($logo.Width, $logo.Height)
        $crop = New-Object Drawing.Rectangle ([int](($logo.Width - $side) / 2)), ([int](($logo.Height - $side) / 2)), $side, $side
        foreach ($asset in @(@{ Name = 'Square44x44Logo.png'; Size = 44 }, @{ Name = 'Square150x150Logo.png'; Size = 150 }, @{ Name = 'StoreLogo.png'; Size = 50 })) {
            $bitmap = New-Object Drawing.Bitmap $asset.Size, $asset.Size
            $g = [Drawing.Graphics]::FromImage($bitmap)
            $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.Clear([Drawing.Color]::Black)
            $g.DrawImage($logo, (New-Object Drawing.Rectangle 0, 0, $asset.Size, $asset.Size), $crop, [Drawing.GraphicsUnit]::Pixel)
            $g.Dispose()
            $bitmap.Save((Join-Path $stage "Assets\$($asset.Name)"), [Drawing.Imaging.ImageFormat]::Png)
            $bitmap.Dispose()
        }
    }
    finally {
        $logo.Dispose()
    }

    New-Item -ItemType Directory -Force -Path $Out | Out-Null
    $msix = Join-Path (Resolve-Path $Out) 'IrisAura.Island.Identity.msix'
    Remove-Item $msix -ErrorAction SilentlyContinue
    $output = & $makeappx pack /d $stage /p $msix /nv /o 2>&1
    if ($LASTEXITCODE -ne 0) { $output | Write-Host; throw "makeappx failed (exit $LASTEXITCODE)" }

    $signArgs = @('sign', '/q', '/fd', 'SHA256', '/sha1', $CertificateThumbprint, '/s', 'My')
    if ($TimestampUrl) { $signArgs += @('/tr', $TimestampUrl, '/td', 'SHA256') }
    $output = & $signtool @signArgs $msix 2>&1
    if ($LASTEXITCODE -ne 0) { $output | Write-Host; throw "signtool failed (exit $LASTEXITCODE)" }
    Write-Host "Identity package: $msix"
}
finally {
    Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
}
