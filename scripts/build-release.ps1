<#
.SYNOPSIS
    Builds a signed IrisAura Island release: self-contained app + CLI, Authenticode-signed binaries, per-machine MSI,
    SHA-256 sums, and a signed update manifest (BLUEPRINT section 12, Release 1; ADR 0010).

.DESCRIPTION
    1. Publishes IrisAura.Island (self-contained win-x64, ReadyToRun) and irisaura-island (single file) into
       artifacts\release\<version>\publish.
    2. Signs IrisAura-built EXEs/DLLs (not third-party or runtime files) with the given certificate (SHA-256).
       -TimestampUrl adds an RFC 3161 timestamp (required for production; it is a network call to the CA).
    3. Builds and signs the notification identity package (build-identity-package.ps1, ADR 0015), then the MSI
       (WiX, installer\IrisAura.Msi), and signs the MSI.
    4. Writes SHA256SUMS, the update manifest (IrisAura.Tools update-manifest write) and its ECDSA signature
       (update-manifest sign), then verifies the result offline with IrisAura.Island.exe --verify-update.

    Development releases (-Development): signed with the development certificate (scripts/new-dev-cert.ps1, never
    trusted machine-wide) and the development update key, and built so the app also trusts that key. Production
    releases need -CertificateThumbprint of the production certificate (hardware token / HSM) and -TimestampUrl.

.EXAMPLE
    ./scripts/build-release.ps1 -Version 1.0.0 -Development
    ./scripts/build-release.ps1 -Version 1.0.0 -CertificateThumbprint <sha1> -TimestampUrl http://timestamp.example -UpdateKeyName "IrisAura Update Signing"
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+$')] [string] $Version,
    [ValidateSet('x64', 'arm64')] [string] $Platform = 'x64',
    [switch] $Development,
    [string] $CertificateThumbprint,
    [string] $TimestampUrl,
    [string] $UpdateKeyName = 'IrisAura Update Signing (Development)'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$rid = "win-$Platform"
$out = Join-Path $root ("artifacts\release\$Version" + $(if ($Platform -ne 'x64') { "-$Platform" } else { '' }))
$publish = Join-Path $out 'publish'
$signtool = (Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe' | Sort-Object FullName -Descending | Select-Object -First 1).FullName
if (-not $signtool) { throw 'signtool.exe (Windows SDK) not found.' }

if ($Development) {
    & (Join-Path $PSScriptRoot 'new-dev-cert.ps1') | Out-Null
    $CertificateThumbprint = (Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq 'CN=IrisAura Development' -and $_.HasPrivateKey } |
        Sort-Object NotAfter -Descending | Select-Object -First 1).Thumbprint
}
if (-not $CertificateThumbprint) { throw 'Pass -Development or -CertificateThumbprint.' }
if (-not $Development -and -not $TimestampUrl) { throw 'Production releases need -TimestampUrl (RFC 3161).' }

function Invoke-Checked([string] $What, [scriptblock] $Command) {
    $ErrorActionPreference = 'Continue' # native tools write progress to stderr; the exit code decides
    $output = & $Command 2>&1 | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) {
        $output | Select-Object -Last 30 | Write-Host
        throw "$What failed (exit $LASTEXITCODE)"
    }
}

function Sign([string[]] $Files) {
    $signArgs = @('sign', '/q', '/fd', 'SHA256', '/sha1', $CertificateThumbprint, '/s', 'My')
    if ($TimestampUrl) { $signArgs += @('/tr', $TimestampUrl, '/td', 'SHA256') }
    Invoke-Checked 'signtool' { & $signtool @signArgs @Files }
}

Push-Location $root
try {
    Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $publish | Out-Null
    $common = @('-c', 'Release', '-r', $rid, '--self-contained', "-p:Version=$Version", '-v', 'm', '--nologo')
    $devTrust = @(if ($Development) { '-p:TrustDevelopmentKeys=true' })   # @(...) keeps it an array for splatting

    Write-Host "==> Publishing IrisAura Island $Version"
    Invoke-Checked 'publish Island' { dotnet publish src/IrisAura.Island @common @devTrust -p:PublishReadyToRun=true -o $publish }
    Invoke-Checked 'publish CLI' { dotnet publish src/IrisAura.Island.Cli @common -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o (Join-Path $out 'cli') }
    Copy-Item (Join-Path $out 'cli\irisaura-island.exe') $publish
    Get-ChildItem $publish -Include *.pdb, *.xml -Recurse | Remove-Item -Force   # no symbols or doc XML in the installer

    Write-Host '==> Signing IrisAura binaries'
    $ours = Get-ChildItem $publish -File | Where-Object { $_.Name -like 'IrisAura.*' -or $_.Name -eq 'irisaura-island.exe' } |
        Where-Object { $_.Extension -in '.exe', '.dll' }
    Sign ($ours.FullName)

    # Face sign-in (owner decision 2026-12-01, ADR 0019/0020): published into its own folder and installed by the same
    # MSI. The sign-in tile DLL is checked outside the sign-in screen first; x64 only until the ARM64 DLL exists (KI-010).
    $faceDir = Join-Path $out 'facesignin'
    $includeFace = $Platform -eq 'x64'
    if ($includeFace) {
        Write-Host '==> Face sign-in'
        New-Item -ItemType Directory -Force -Path $faceDir | Out-Null
        Invoke-Checked 'publish face service' { dotnet publish src/IrisAura.Face.SignIn @common -o $faceDir }
        Invoke-Checked 'publish face setup' { dotnet publish src/IrisAura.Face.SignIn.Setup @common -o $faceDir }
        $providerDll = Join-Path $root 'artifacts\native\x64\Release\IrisAura.Face.CredentialProvider.dll'
        if (-not (Test-Path $providerDll)) { throw 'Build the sign-in tile DLL first: ./scripts/build.ps1 (needs Visual Studio C++).' }
        Copy-Item $providerDll $faceDir
        Invoke-Checked 'Tools build (provider check)' { dotnet build src/IrisAura.Tools -c Release -v q --nologo }
        $checker = Join-Path $root 'src\IrisAura.Tools\bin\Release\net10.0-windows10.0.19041.0\IrisAura.Tools.exe'
        Invoke-Checked 'sign-in tile check outside the sign-in screen' { & $checker face provider-check --dll (Join-Path $faceDir 'IrisAura.Face.CredentialProvider.dll') }
        Get-ChildItem $faceDir -Include *.pdb, *.xml -Recurse | Remove-Item -Force
        $faceOurs = Get-ChildItem $faceDir -File | Where-Object { $_.Name -like 'IrisAura.*' -and $_.Extension -in '.exe', '.dll' }
        Sign ($faceOurs.FullName)
    }

    Write-Host '==> Notification identity package'
    $identityArgs = @{ Version = $Version; Out = $publish; CertificateThumbprint = $CertificateThumbprint }
    if (-not $Development) { $identityArgs.Publisher = (Get-ChildItem Cert:\CurrentUser\My | Where-Object Thumbprint -eq $CertificateThumbprint).Subject }
    if ($TimestampUrl) { $identityArgs.TimestampUrl = $TimestampUrl }
    & (Join-Path $PSScriptRoot 'build-identity-package.ps1') @identityArgs | Out-Null

    Write-Host '==> Building the MSI'
    $faceArgs = @(if ($includeFace) { "-p:FaceSignInDir=$faceDir\" })
    Invoke-Checked 'MSI build' { dotnet build installer/IrisAura.Msi -c Release --no-incremental "-p:ProductVersion=$Version" "-p:TargetArch=$Platform" "-p:PublishDir=$publish\" @faceArgs -v q --nologo }
    $msiName = "IrisAura.Island-$Version-$Platform.msi"
    $msi = Join-Path $out $msiName
    Copy-Item (Join-Path $root "installer\IrisAura.Msi\bin\Release\$msiName") $msi
    Sign @($msi)

    Write-Host '==> Checksums and update manifest'
    $hash = (Get-FileHash $msi -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path (Join-Path $out 'SHA256SUMS') -Value "$hash  $msiName" -Encoding ascii
    Invoke-Checked 'Tools build' { dotnet build src/IrisAura.Tools -c Release -v q --nologo }
    $tools = Join-Path $root 'src\IrisAura.Tools\bin\Release\net10.0-windows10.0.19041.0\IrisAura.Tools.exe'
    $manifest = Join-Path $out 'update-manifest.json'
    Invoke-Checked 'manifest' { & $tools update-manifest write --msi $msi --version $Version --out $manifest | Out-Null }
    Invoke-Checked 'manifest signature' { & $tools update-manifest sign --manifest $manifest --name $UpdateKeyName | Out-Null }

    Write-Host '==> SBOM'
    $runtime = (Get-Content (Join-Path $publish 'IrisAura.Island.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks.version | Select-Object -First 1
    & (Join-Path $PSScriptRoot 'generate-sbom.ps1') -Version $Version -RuntimeVersion $runtime -RuntimeIdentifier $rid -Out (Join-Path $out 'sbom.cdx.json') | Out-Null

    Write-Host '==> Verifying offline'
    $verifyArgs = @('--verify-update', $manifest, $msi)
    if ($Development) { $verifyArgs += @('--trust-thumbprint', $CertificateThumbprint) }
    if ($Platform -eq 'arm64' -and "$([Runtime.InteropServices.RuntimeInformation]::OSArchitecture)" -ne 'Arm64') {
        $verdict = 'Skipped: an ARM64 build cannot run on this machine; verify its manifest on an ARM64 device.'
        $p = [pscustomobject]@{ ExitCode = 0 }
    }
    else {
        $p = Start-Process (Join-Path $publish 'IrisAura.Island.exe') -ArgumentList $verifyArgs -Wait -PassThru
        $verdict = Get-Content "$manifest.verify.txt" -Raw
        Remove-Item "$manifest.verify.txt"
    }
    # A fresh build of version V reports "not newer" against itself (V is not newer than V): signature, hash and signer passed first.
    if ($p.ExitCode -ne 0 -and $verdict -notmatch '^NotNewer') { throw "Update verification failed: $verdict" }

    $signature = Get-AuthenticodeSignature $msi
    [ordered]@{
        version = $Version
        platform = $Platform
        development = [bool]$Development
        msi = $msiName
        msiBytes = (Get-Item $msi).Length
        sha256 = $hash
        signer = $signature.SignerCertificate.Subject
        signerThumbprint = $signature.SignerCertificate.Thumbprint
        signatureStatus = "$($signature.Status)"
        timestamped = [bool]$TimestampUrl
        signedBinaries = $ours.Count
        installedFiles = (Get-ChildItem $publish -File -Recurse).Count
        runtime = $runtime
        sbom = 'sbom.cdx.json'
        updateVerification = $verdict.Trim()
    } | ConvertTo-Json | Set-Content (Join-Path $out 'release.json') -Encoding utf8
    Write-Host "Release $Version ready in $out"
}
finally {
    Pop-Location
}
