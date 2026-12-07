<#
.SYNOPSIS
  Builds a release: Vexrin-Setup-<version>.exe (installer) and Vexrin-<version>-portable.zip in artifacts\installer.
.EXAMPLE
  .\scripts\build-installer.ps1
  .\scripts\build-installer.ps1 -SkipBuild     # reuse the existing artifacts folder
#>
[CmdletBinding()]
param(
    [switch]$SkipBuild,
    [switch]$RequireInstaller   # fail instead of warning when Inno Setup is missing (used by the release workflow)
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$outDir = Join-Path $artifacts 'installer'

$csproj = Join-Path $root 'src\DownloadManager.App\DownloadManager.App.csproj'
$version = ([xml](Get-Content $csproj -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> found in $csproj" }
Write-Host "Vexrin version $version" -ForegroundColor Cyan

if (-not $SkipBuild) { & (Join-Path $PSScriptRoot 'build-exe.ps1') }
foreach ($f in 'Vexrin.exe', 'Vexrin.NativeHost.exe', 'extension\manifest.json') {
    if (-not (Test-Path (Join-Path $artifacts $f))) { throw "Missing $f in $artifacts. Run without -SkipBuild." }
}
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# ---- portable zip ----
Write-Host 'Creating portable zip...' -ForegroundColor Cyan
$stage = Join-Path ([IO.Path]::GetTempPath()) "vexrin-portable-$version"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item (Join-Path $artifacts 'Vexrin.exe') $stage
Copy-Item (Join-Path $artifacts 'Vexrin.NativeHost.exe') $stage
Copy-Item (Join-Path $artifacts 'extension') (Join-Path $stage 'extension') -Recurse
Copy-Item (Join-Path $PSScriptRoot 'register-native-host.ps1') $stage
Copy-Item (Join-Path $PSScriptRoot 'setup-browser-extension.ps1') $stage
$zip = Join-Path $outDir "Vexrin-$version-portable.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
Remove-Item $stage -Recurse -Force

function Find-Iscc {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return $c } }
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

$iscc = Find-Iscc
if (-not $iscc -and (Get-Command winget -ErrorAction SilentlyContinue)) {
    Write-Host 'Installing Inno Setup with winget (one time)...' -ForegroundColor Yellow
    & winget install --id JRSoftware.InnoSetup -e --accept-package-agreements --accept-source-agreements
    $iscc = Find-Iscc
}

if ($iscc) {
    Write-Host 'Building installer...' -ForegroundColor Cyan
    & $iscc "/DAppVersion=$version" "/DSourceDir=$artifacts" (Join-Path $root 'installer\Fetchly.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed' }
    Write-Host "`nInstaller: $(Join-Path $outDir "Vexrin-Setup-$version.exe")" -ForegroundColor Green
}
else {
    if ($RequireInstaller) { throw 'Inno Setup was not found; the release must include the installer.' }
    Write-Warning 'Inno Setup was not found, so only the portable zip was built. Install it from https://jrsoftware.org/isdl.php and run this script again.'
}
Write-Host "Portable : $zip" -ForegroundColor Green
