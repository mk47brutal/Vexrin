<#
.SYNOPSIS
  Installs prerequisites (.NET 10 SDK), then restores, builds and tests Vexrin.
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\scripts\setup.ps1
  .\scripts\setup.ps1 -SkipTests
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$SkipTests,
    [switch]$NoExe,
    [switch]$NoLaunch,
    [switch]$NoRegister,
    [string]$RepoRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Step($text) { Write-Host "`n==> $text" -ForegroundColor Cyan }

# --- Locate the project, extracting Vexrin-stage1*.zip next to this script if needed ---
if ($PSScriptRoot) { $scriptDir = $PSScriptRoot }
elseif ($MyInvocation.MyCommand.Path) { $scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path }
else { $scriptDir = (Get-Location).Path }

function Find-UpwardSolution([string]$start) {
    $dir = $start
    while ($dir) {
        if (Test-Path (Join-Path $dir 'Fetchly.slnx')) { return $dir }
        $dir = Split-Path -Parent $dir
    }
    return $null
}

function Expand-VexrinZip {
    $searchDirs = @($scriptDir, (Get-Location).Path) | Select-Object -Unique
    $zip = $searchDirs |
        ForEach-Object { Get-ChildItem -Path $_ -Filter 'Vexrin-stage1*.zip' -ErrorAction SilentlyContinue } |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $zip) { return $null }

    $target  = $zip.DirectoryName
    $root    = Join-Path $target 'Vexrin'
    $stamp   = Join-Path $root '.extracted-from'
    $current = "$($zip.Name)|$($zip.LastWriteTimeUtc.Ticks)"

    if ((Test-Path (Join-Path $root 'Fetchly.slnx')) -and (Test-Path $stamp) -and
        ((Get-Content $stamp -Raw).Trim() -eq $current)) {
        Write-Host "Already extracted: $root"
        return $root
    }

    Step "Extracting $($zip.Name)"
    Expand-Archive -Path $zip.FullName -DestinationPath $target -Force
    if (-not (Test-Path (Join-Path $root 'Fetchly.slnx'))) {
        throw "Extracted $($zip.Name) but Fetchly.slnx was not found in $root."
    }
    Set-Content -Path $stamp -Value $current
    return $root
}

$projectRoot = $null
if ($RepoRoot) { $projectRoot = Find-UpwardSolution $RepoRoot }
if (-not $projectRoot) { $projectRoot = Find-UpwardSolution $scriptDir }
if (-not $projectRoot) { $projectRoot = Expand-VexrinZip }
if (-not $projectRoot) { $projectRoot = Find-UpwardSolution (Get-Location).Path }
if (-not $projectRoot) {
    throw "Could not find Fetchly.slnx or a Vexrin-stage1*.zip. Put this script next to the zip, or pass -RepoRoot C:\path\to\Vexrin."
}
$solution = Join-Path $projectRoot 'Fetchly.slnx'
Write-Host "Project: $projectRoot"


function Test-Dotnet10 {
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $dotnet) { return $false }
    $sdks = & dotnet --list-sdks 2>$null
    return [bool]($sdks | Where-Object { $_ -match '^10\.' })
}

function Refresh-Path {
    $machine = [Environment]::GetEnvironmentVariable('Path', 'Machine')
    $user    = [Environment]::GetEnvironmentVariable('Path', 'User')
    $env:Path = "$machine;$user"
}

Step 'Checking for .NET 10 SDK'
if (-not (Test-Dotnet10)) {
    $installed = $false

    if (Get-Command winget -ErrorAction SilentlyContinue) {
        Step 'Installing .NET 10 SDK with winget'
        winget install --id Microsoft.DotNet.SDK.10 -e --accept-package-agreements --accept-source-agreements
        Refresh-Path
        $installed = Test-Dotnet10
    }

    if (-not $installed) {
        Step 'Installing .NET 10 SDK with the official dotnet-install script (per-user)'
        $installDir = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
        $script = Join-Path ([IO.Path]::GetTempPath()) 'dotnet-install.ps1'
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $script -UseBasicParsing
        & $script -Channel 10.0 -InstallDir $installDir
        $env:Path = "$installDir;$env:Path"
        $env:DOTNET_ROOT = $installDir
    }

    if (-not (Test-Dotnet10)) {
        throw '.NET 10 SDK could not be installed. Install it from https://dotnet.microsoft.com/download and re-run.'
    }
}
Write-Host (& dotnet --version) -ForegroundColor Green

Push-Location $projectRoot
try {
    Step 'Restoring packages'
    & dotnet restore $solution
    if ($LASTEXITCODE -ne 0) { throw 'restore failed' }

    Step "Building ($Configuration)"
    & dotnet build $solution -c $Configuration --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }

    $exePath = Join-Path $projectRoot 'artifacts\Vexrin.exe'
    if (-not $NoExe) {
        Step 'Publishing Vexrin.exe (self-contained, single file)'
        & (Join-Path $projectRoot 'scripts\build-exe.ps1')
    }

    if (-not $NoExe -and -not $NoRegister) {
        Step 'Registering the native messaging host for Chrome, Edge and Brave (current user only)'
        & (Join-Path $projectRoot 'scripts\register-native-host.ps1')
    }

    if (-not $SkipTests) {
        Step 'Running tests'
        & dotnet test $solution -c $Configuration --no-build
        if ($LASTEXITCODE -ne 0) { throw 'tests failed' }
    }

    Write-Host "`nDone." -ForegroundColor Green
    if (Test-Path $exePath) {
        Write-Host "Your app: $exePath" -ForegroundColor Green
        Write-Host "`nBrowser extension: open chrome://extensions (or edge:// / brave://extensions), turn on Developer mode," -ForegroundColor Yellow
        Write-Host "click 'Load unpacked' and choose: $(Join-Path $projectRoot 'artifacts\extension')" -ForegroundColor Yellow
        if (-not $NoLaunch) { Start-Process $exePath }
    }
}
finally { Pop-Location }
