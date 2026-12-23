<#
.SYNOPSIS
    Writes the winget manifests for one Driver Ultimator release.

.DESCRIPTION
    Downloads the x64 Setup installer of the given GitHub release, computes its
    SHA256, checks it against the release's SHA256SUMS.txt and writes the
    version, defaultLocale and installer manifests to
    manifests\a\afzalwasfi\DriverUltimator\<version>\ next to this script.
    The installer is only downloaded and hashed, never run.

    Works in Windows PowerShell 5.1 and PowerShell 7.

.PARAMETER Version
    Release version, with or without the leading "v" (1.2.0 or v1.2.0).

.PARAMETER ReleaseDate
    Release date as yyyy-MM-dd. By default it is read from the GitHub release.

.PARAMETER Force
    Overwrite the version folder if it already exists.

.EXAMPLE
    .\update-manifest.ps1 -Version 1.2.0
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$Version,

    [string]$ReleaseDate,

    [string]$Repository = 'afzalwasfi/driver-ultimator',

    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# Invoke-WebRequest in PowerShell 5.1 is very slow while it draws a progress bar.
$ProgressPreference = 'SilentlyContinue'
# PowerShell 5.1 does not offer TLS 1.2 by default, and GitHub requires it.
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$PackageIdentifier = 'afzalwasfi.DriverUltimator'
$ManifestVersion = '1.28.0'
# Inno Setup registers the uninstall key as "<AppId>_is1"; AppId is fixed in installer/DriverUltimator.iss.
$ProductCode = '{295D4BC3-6EEE-4486-BE6B-AD0FD5342A2B}_is1'

$Version = $Version.Trim()
if ($Version.StartsWith('v')) { $Version = $Version.Substring(1) }
if ($Version -notmatch '^\d+\.\d+\.\d+([-.][0-9A-Za-z.-]+)?$') {
    throw "Version '$Version' doesn't look like 1.2.3."
}

$tag = "v$Version"
$releaseBase = "https://github.com/$Repository/releases/download/$tag"
$installerName = "DriverUltimator-Setup-$Version-win-x64.exe"
$installerUrl = "$releaseBase/$installerName"
$sumsUrl = "$releaseBase/SHA256SUMS.txt"
$releaseNotesUrl = "https://github.com/$Repository/releases/tag/$tag"

$outDir = Join-Path $PSScriptRoot "manifests\a\afzalwasfi\DriverUltimator\$Version"
if ((Test-Path -LiteralPath $outDir) -and -not $Force) {
    throw "$outDir already exists. Use -Force to overwrite it."
}

if (-not $ReleaseDate) {
    Write-Host "Reading the release date of $tag..."
    $release = Invoke-RestMethod -UseBasicParsing -Headers @{ 'User-Agent' = 'update-manifest.ps1' } `
        -Uri "https://api.github.com/repos/$Repository/releases/tags/$tag"
    if ($release.draft -or $release.prerelease) {
        throw "$tag is a draft or prerelease. winget manifests are for published releases only."
    }
    $published = $release.published_at
    if ($published -isnot [datetime]) {
        $published = [datetime]::Parse($published, [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::AdjustToUniversal)
    }
    $ReleaseDate = $published.ToUniversalTime().ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
}
if ($ReleaseDate -notmatch '^\d{4}-\d{2}-\d{2}$') {
    throw "ReleaseDate '$ReleaseDate' must look like 2026-12-31."
}

$tempDir = Join-Path ([IO.Path]::GetTempPath()) ('du-winget-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempDir | Out-Null
try {
    $installerPath = Join-Path $tempDir $installerName
    $sumsPath = Join-Path $tempDir 'SHA256SUMS.txt'

    Write-Host "Downloading $installerUrl"
    Invoke-WebRequest -UseBasicParsing -Uri $installerUrl -OutFile $installerPath
    Write-Host "Downloading $sumsUrl"
    Invoke-WebRequest -UseBasicParsing -Uri $sumsUrl -OutFile $sumsPath

    $sha256 = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash.ToUpperInvariant()

    $expected = $null
    foreach ($line in [IO.File]::ReadAllLines($sumsPath)) {
        $parts = $line.Trim() -split '\s+', 2
        if ($parts.Count -eq 2 -and $parts[1].TrimStart('*') -eq $installerName) {
            $expected = $parts[0].ToUpperInvariant()
        }
    }
    if (-not $expected) {
        throw "SHA256SUMS.txt of $tag has no line for $installerName."
    }
    if ($expected -ne $sha256) {
        throw "SHA256 mismatch for ${installerName}: downloaded $sha256, SHA256SUMS.txt says $expected."
    }
    Write-Host "SHA256 $sha256 matches SHA256SUMS.txt"
}
finally {
    Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
}

$schemaBase = 'https://aka.ms/winget-manifest'

$versionYaml = @(
    "# yaml-language-server: `$schema=$schemaBase.version.$ManifestVersion.schema.json"
    ''
    "PackageIdentifier: $PackageIdentifier"
    "PackageVersion: $Version"
    'DefaultLocale: en-US'
    'ManifestType: version'
    "ManifestVersion: $ManifestVersion"
)

$localeYaml = @(
    "# yaml-language-server: `$schema=$schemaBase.defaultLocale.$ManifestVersion.schema.json"
    ''
    "PackageIdentifier: $PackageIdentifier"
    "PackageVersion: $Version"
    'PackageLocale: en-US'
    'Publisher: afzalwasfi'
    'PublisherUrl: https://github.com/afzalwasfi'
    "PublisherSupportUrl: https://github.com/$Repository/issues"
    'Author: afzalwasfi'
    'PackageName: Driver Ultimator'
    "PackageUrl: https://github.com/$Repository"
    'License: MIT'
    "LicenseUrl: https://github.com/$Repository/blob/main/LICENSE"
    'Copyright: Copyright (c) 2026 afzalwasfi'
    'ShortDescription: Find missing and outdated drivers and install the newest ones straight from the manufacturers.'
    'Description: |-'
    '  Driver Ultimator is a free, open-source driver updater for Windows 10 and Windows 11. It scans your hardware, finds missing drivers and drivers that have newer versions, downloads them from official sources only, verifies them and installs them for you.'
    '  It asks the HP, Dell and Lenovo catalogs and NVIDIA, with the Microsoft Update Catalog as a fallback, and never uses third-party driver-pack sites. Downloads must match the checksum the vendor publishes, and the Authenticode signer of every installer must match the vendor. A restore point is created before anything is installed, and firmware and BIOS updates are listed but never pre-selected.'
    '  Find drivers searches an HP, Dell or Lenovo ThinkPad, ThinkCentre or ThinkStation model, or any device by name or hardware ID, and saves the official packages to a folder.'
    '  No telemetry, no account, no ads.'
    'Moniker: driver-ultimator'
    'Tags:'
    '- bios'
    '- dell'
    '- driver'
    '- driver-updater'
    '- drivers'
    '- firmware'
    '- hardware'
    '- hp'
    '- lenovo'
    '- nvidia'
    '- open-source'
    '- updater'
    "ReleaseNotesUrl: $releaseNotesUrl"
    'ManifestType: defaultLocale'
    "ManifestVersion: $ManifestVersion"
)

# The installer defaults to an all-users install that needs elevation; /CURRENTUSER makes it
# install for the current account only, which is what Scope: user promises.
$installerYaml = @(
    "# yaml-language-server: `$schema=$schemaBase.installer.$ManifestVersion.schema.json"
    ''
    "PackageIdentifier: $PackageIdentifier"
    "PackageVersion: $Version"
    'MinimumOSVersion: 10.0.0.0'
    'InstallerType: inno'
    'Scope: user'
    'InstallModes:'
    '- interactive'
    '- silent'
    '- silentWithProgress'
    'InstallerSwitches:'
    '  Custom: /CURRENTUSER'
    'UpgradeBehavior: install'
    "ProductCode: '$ProductCode'"
    "ReleaseDate: $ReleaseDate"
    'Installers:'
    '- Architecture: x64'
    "  InstallerUrl: $installerUrl"
    "  InstallerSha256: $sha256"
    'ManifestType: installer'
    "ManifestVersion: $ManifestVersion"
)

New-Item -ItemType Directory -Path $outDir -Force | Out-Null
$utf8NoBom = New-Object Text.UTF8Encoding $false
$files = [ordered]@{
    "$PackageIdentifier.yaml"                 = $versionYaml
    "$PackageIdentifier.locale.en-US.yaml"    = $localeYaml
    "$PackageIdentifier.installer.yaml"       = $installerYaml
}
foreach ($name in $files.Keys) {
    $path = Join-Path $outDir $name
    [IO.File]::WriteAllText($path, (($files[$name]) -join "`n") + "`n", $utf8NoBom)
    Write-Host "Wrote $path"
}

Write-Host ''
Write-Host "Done. Validate with: winget validate --manifest `"$outDir`""
