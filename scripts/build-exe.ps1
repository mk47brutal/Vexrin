<#
.SYNOPSIS
  Publishes Vexrin as a single self-contained Vexrin.exe (no .NET install needed to run it).
.EXAMPLE
  .\scripts\build-exe.ps1
#>
[CmdletBinding()]
param(
    [string]$Runtime = 'win-x64',
    [string]$Output
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
if (-not $Output) { $Output = Join-Path $root 'artifacts' }
$project = Join-Path $root 'src\DownloadManager.App\DownloadManager.App.csproj'

# Closing the window only hides Vexrin in the tray, so a running copy would lock Vexrin.exe.
$targetExe = [IO.Path]::GetFullPath((Join-Path $Output 'Vexrin.exe'))
foreach ($proc in @(Get-Process -Name 'Vexrin' -ErrorAction SilentlyContinue)) {
    $procPath = $null
    try { $procPath = $proc.MainModule.FileName } catch { }
    if ($procPath -and ([IO.Path]::GetFullPath($procPath) -ieq $targetExe)) {
        Write-Host 'Closing the running Vexrin so it can be replaced...' -ForegroundColor Yellow
        Stop-Process -Id $proc.Id -Force
        [void]$proc.WaitForExit(8000)
    }
    else {
        Write-Host "Note: another Vexrin is running ($procPath). Exit it from its tray icon before testing the new one." -ForegroundColor Yellow
    }
}

Write-Host "Publishing $Runtime single-file exe..." -ForegroundColor Cyan
& dotnet publish $project -c Release -r $Runtime --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -p:DebugSymbols=false `
    -o $Output
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

Write-Host "Publishing native messaging host..." -ForegroundColor Cyan
$hostProject = Join-Path $root 'src\DownloadManager.NativeHost\DownloadManager.NativeHost.csproj'
& dotnet publish $hostProject -c Release -r $Runtime --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -p:DebugSymbols=false `
    -o $Output
if ($LASTEXITCODE -ne 0) { throw 'native host publish failed' }

Write-Host "Copying browser extension..." -ForegroundColor Cyan
$extSource = Join-Path $root 'src\DownloadManager.Extension'
$extTarget = Join-Path $Output 'extension'
if (Test-Path $extTarget) { Remove-Item $extTarget -Recurse -Force }
New-Item -ItemType Directory -Path $extTarget | Out-Null
Copy-Item -Path (Join-Path $extSource '*') -Destination $extTarget -Recurse -Exclude 'test', 'package.json', '*.bak'

$exe = Join-Path $Output 'Vexrin.exe'
if (-not (Test-Path $exe)) { throw "Publish finished but $exe was not created." }
Write-Host "Native host: $(Join-Path $Output 'Vexrin.NativeHost.exe')" -ForegroundColor Green
Write-Host "Extension : $extTarget" -ForegroundColor Green
Write-Host "`nCreated: $exe ($([math]::Round((Get-Item $exe).Length / 1MB, 1)) MB)" -ForegroundColor Green
