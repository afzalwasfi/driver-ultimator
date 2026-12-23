<#
.SYNOPSIS
    Builds the Windows release of Driver Ultimator: tests, publish, installer, portable zip and checksums.

.DESCRIPTION
    Runs in Windows PowerShell 5.1 and PowerShell 7+.
    Output goes to dist\:
      DriverUltimator-Setup-<version>-win-x64.exe
      DriverUltimator-<version>-win-x64-portable.zip
      SHA256SUMS-windows.txt

.PARAMETER Version
    Version to stamp on the build. Defaults to <Version> in Directory.Build.props.

.PARAMETER Configuration
    Build configuration. Defaults to Release.

.PARAMETER SkipTests
    Skip "dotnet test".

.EXAMPLE
    .\build.ps1
    .\build.ps1 -Version 1.2.0 -SkipTests
#>
[CmdletBinding()]
param(
    [string] $Version,
    [string] $Configuration = 'Release',
    [switch] $SkipTests
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$Root = $PSScriptRoot
$PropsFile = Join-Path $Root 'Directory.Build.props'
$AppProject = Join-Path $Root 'src\DriverUltimator.App\DriverUltimator.App.csproj'
$IssFile = Join-Path $Root 'installer\DriverUltimator.iss'
$PublishDir = Join-Path $Root 'publish\win-x64'
$DistDir = Join-Path $Root 'dist'
$Runtime = 'win-x64'
$ExeName = 'DriverUltimator.exe'

function Write-Step([string] $Message) {
    Write-Host ''
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Stop-Build([string] $Message) {
    Write-Host "ERROR: $Message" -ForegroundColor Red
    exit 1
}

function Invoke-Native([string] $FilePath, [string[]] $Arguments, [string] $What) {
    Write-Host "> $FilePath $($Arguments -join ' ')" -ForegroundColor DarkGray
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        Stop-Build "$What failed with exit code $LASTEXITCODE."
    }
}

function Get-PropsVersion {
    if (-not (Test-Path -LiteralPath $PropsFile)) {
        Stop-Build "Directory.Build.props not found at $PropsFile."
    }
    [xml] $props = Get-Content -LiteralPath $PropsFile -Raw
    $node = $props.SelectSingleNode('/Project/PropertyGroup/Version')
    if ($null -eq $node -or [string]::IsNullOrWhiteSpace($node.InnerText)) {
        Stop-Build 'No <Version> found in Directory.Build.props. Pass -Version.'
    }
    return $node.InnerText.Trim()
}

function Test-DotnetHasSdk([string] $Path) {
    # A runtime-only install answers "dotnet --list-sdks" with nothing.
    # No stderr redirect: in Windows PowerShell 5.1 that turns any stderr line into a terminating error.
    $sdks = & $Path --list-sdks
    return ($LASTEXITCODE -eq 0) -and (@($sdks | Where-Object { $_ -match '^\d' }).Count -gt 0)
}

function Find-Dotnet {
    $candidates = @()
    $cmd = Get-Command 'dotnet' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -ne $cmd) {
        $candidates += $cmd.Source
    }
    if ($env:LOCALAPPDATA) {
        $local = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
        if (Test-Path -LiteralPath $local) {
            $candidates += $local
        }
    }
    foreach ($candidate in $candidates) {
        if (Test-DotnetHasSdk $candidate) {
            # Test hosts and app hosts look for the runtime through DOTNET_ROOT,
            # so point it at the same install as the SDK.
            $env:DOTNET_ROOT = Split-Path -Parent $candidate
            return $candidate
        }
    }
    if ($candidates.Count -gt 0) {
        Stop-Build "dotnet was found ($($candidates -join ', ')) but no .NET SDK is installed there. Install the .NET 10 SDK: https://dotnet.microsoft.com/download"
    }
    Stop-Build 'dotnet was not found on PATH or at %LOCALAPPDATA%\Microsoft\dotnet. Install the .NET 10 SDK: https://dotnet.microsoft.com/download'
}

function Find-Iscc {
    $cmd = Get-Command 'ISCC.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -ne $cmd) {
        return $cmd.Source
    }
    $candidates = @()
    if ($env:LOCALAPPDATA) {
        $candidates += Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'
    }
    $pf86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    if ($pf86) {
        $candidates += Join-Path $pf86 'Inno Setup 6\ISCC.exe'
    }
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }
    Stop-Build 'Inno Setup 6 (ISCC.exe) was not found on PATH, in %LOCALAPPDATA%\Programs\Inno Setup 6 or in %ProgramFiles(x86)%\Inno Setup 6. Install it from https://jrsoftware.org/isdl.php'
}

function Get-Sha256([string] $Path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $stream = [System.IO.File]::OpenRead($Path)
    try {
        $bytes = $sha.ComputeHash($stream)
    }
    finally {
        $stream.Dispose()
        $sha.Dispose()
    }
    return -join ($bytes | ForEach-Object { $_.ToString('x2') })
}

# --- Inputs -----------------------------------------------------------------

if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = Get-PropsVersion
}
$Version = $Version.Trim()
if ($Version.StartsWith('v')) {
    $Version = $Version.Substring(1)
}
if ($Version -notmatch '^\d+\.\d+\.\d+(\.\d+)?([-+][0-9A-Za-z.-]+)?$') {
    Stop-Build "Version '$Version' is not a valid version such as 1.2.3 or 1.2.3-beta.1."
}
# Windows file version resources only accept numbers.
$NumericVersion = ($Version -split '[-+]')[0]

if (-not (Test-Path -LiteralPath $AppProject)) {
    Stop-Build "App project not found at $AppProject."
}
if (-not (Test-Path -LiteralPath $IssFile)) {
    Stop-Build "Installer script not found at $IssFile."
}

$dotnet = Find-Dotnet
$iscc = Find-Iscc

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

Write-Host "Driver Ultimator $Version ($Configuration, $Runtime)"
Write-Host "dotnet: $dotnet"
Write-Host "ISCC:   $iscc"

Push-Location $Root
try {
    # --- 1. Tests -------------------------------------------------------------
    if ($SkipTests) {
        Write-Step 'Skipping tests (-SkipTests)'
    }
    else {
        Write-Step 'Running tests'
        Invoke-Native $dotnet @('test', '-c', $Configuration) 'dotnet test'
    }

    # --- 2. Publish -----------------------------------------------------------
    Write-Step "Publishing $Runtime self-contained single file"
    if (Test-Path -LiteralPath $PublishDir) {
        Remove-Item -LiteralPath $PublishDir -Recurse -Force
    }
    Invoke-Native $dotnet @(
        'publish', $AppProject,
        '-c', $Configuration,
        '-r', $Runtime,
        '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:DebugType=none',
        "-p:Version=$Version",
        '-o', $PublishDir
    ) 'dotnet publish'

    $exePath = Join-Path $PublishDir $ExeName
    if (-not (Test-Path -LiteralPath $exePath)) {
        Stop-Build "Publish did not produce $exePath. Check the App project's AssemblyName."
    }

    New-Item -ItemType Directory -Force -Path $DistDir | Out-Null
    $setupBase = "DriverUltimator-Setup-$Version-$Runtime"
    $setupPath = Join-Path $DistDir "$setupBase.exe"
    $zipPath = Join-Path $DistDir "DriverUltimator-$Version-$Runtime-portable.zip"
    $sumsPath = Join-Path $DistDir 'SHA256SUMS-windows.txt'
    foreach ($old in @($setupPath, $zipPath, $sumsPath)) {
        if (Test-Path -LiteralPath $old) {
            Remove-Item -LiteralPath $old -Force
        }
    }

    # --- 3. Installer ---------------------------------------------------------
    Write-Step 'Compiling installer with Inno Setup'
    Invoke-Native $iscc @(
        '/Qp',
        "/DAppVersion=$Version",
        "/DAppVersionNumeric=$NumericVersion",
        "/DPublishDir=$PublishDir",
        "/O$DistDir",
        "/F$setupBase",
        $IssFile
    ) 'ISCC'
    if (-not (Test-Path -LiteralPath $setupPath)) {
        Stop-Build "ISCC did not produce $setupPath."
    }

    # --- 4. Portable zip ------------------------------------------------------
    Write-Step 'Creating portable zip'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $PublishDir,
        $zipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false)

    # --- 5. Checksums ---------------------------------------------------------
    Write-Step 'Writing SHA256SUMS-windows.txt'
    $lines = foreach ($file in @($setupPath, $zipPath)) {
        '{0}  {1}' -f (Get-Sha256 $file), (Split-Path -Leaf $file)
    }
    # sha256sum format: lower-case hex, two spaces, file name, LF line endings, no BOM.
    $text = ($lines -join "`n") + "`n"
    [System.IO.File]::WriteAllText($sumsPath, $text, (New-Object System.Text.UTF8Encoding($false)))

    Write-Step 'Done'
    Get-ChildItem -LiteralPath $DistDir -File | ForEach-Object {
        Write-Host ('  {0,-60} {1,12:N0} bytes' -f $_.Name, $_.Length)
    }
}
finally {
    Pop-Location
}
