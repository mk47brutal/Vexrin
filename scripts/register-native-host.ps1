<# 
.SYNOPSIS
  Registers (or removes) the Vexrin native messaging host for Chrome, Edge and Brave.
.DESCRIPTION
  -Scope User    (default) HKCU, manifest in %LOCALAPPDATA%\Vexrin\NativeMessaging. For the portable zip and development.
  -Scope Machine HKLM, manifest next to the host exe. Used by the installer: works for every Windows account and is
                 removed by the uninstaller whichever administrator account runs it. Needs administrator rights.
#>
[CmdletBinding()]
param(
    [string]$HostPath,
    [string[]]$ExtensionId,   # one or more IDs; default: every line of extension-id.txt
    [ValidateSet('User', 'Machine')]
    [string]$Scope = 'User',
    [switch]$Uninstall
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$hostName = 'com.fetchly.nativehost'
$root = Split-Path -Parent $PSScriptRoot
if (-not $HostPath) {
    $HostPath = Join-Path $root 'artifacts\Vexrin.NativeHost.exe'
    if (-not (Test-Path $HostPath)) { $HostPath = Join-Path $PSScriptRoot 'Vexrin.NativeHost.exe' }
}

if ($Scope -eq 'Machine') {
    $manifestDir = Split-Path -Parent ([IO.Path]::GetFullPath($HostPath))
    $hive = 'HKLM:'
}
else {
    $manifestDir = Join-Path $env:LOCALAPPDATA 'Vexrin\NativeMessaging'
    $hive = 'HKCU:'
}
$manifestPath = Join-Path $manifestDir "$hostName.json"

$keys = [ordered]@{
    'Chrome' = "$hive\Software\Google\Chrome\NativeMessagingHosts\$hostName"
    'Edge'   = "$hive\Software\Microsoft\Edge\NativeMessagingHosts\$hostName"
    'Brave'  = "$hive\Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\$hostName"
}

if ($Uninstall) {
    foreach ($name in $keys.Keys) {
        if (Test-Path $keys[$name]) { Remove-Item $keys[$name] -Recurse -Force; Write-Host "Removed registration for $name" }
    }
    if (Test-Path $manifestPath) { Remove-Item $manifestPath -Force; Write-Host "Removed $manifestPath" }
    return
}

# Uninstalling needs no extension ID, so the ID file is only looked up when registering.
if (-not $ExtensionId) {
    $idFile = Join-Path $root 'src\DownloadManager.Extension\extension-id.txt'
    if (-not (Test-Path $idFile)) { $idFile = Join-Path $root 'artifacts\extension\extension-id.txt' }
    if (-not (Test-Path $idFile)) { $idFile = Join-Path $PSScriptRoot 'extension\extension-id.txt' }
    if (-not (Test-Path $idFile)) { throw 'extension-id.txt was not found; pass -ExtensionId.' }
    $ExtensionId = @(Get-Content $idFile | ForEach-Object { $_.Trim() } | Where-Object { $_ })
}
if (-not $ExtensionId) { throw 'No extension ID found.' }
foreach ($id in $ExtensionId) {
    if ($id -notmatch '^[a-p]{32}$') { throw "Invalid extension ID '$id'." }
}
if (-not (Test-Path $HostPath)) {
    throw "Native host not found at $HostPath. Run scripts\build-exe.ps1 first (or pass -HostPath)."
}

New-Item -ItemType Directory -Force -Path $manifestDir | Out-Null
$manifest = [ordered]@{
    name            = $hostName
    description     = 'Vexrin native messaging host'
    path            = (Resolve-Path $HostPath).Path
    type            = 'stdio'
    allowed_origins = @($ExtensionId | ForEach-Object { "chrome-extension://$_/" })
}
$manifest | ConvertTo-Json | Set-Content -Path $manifestPath -Encoding UTF8

foreach ($name in $keys.Keys) {
    New-Item -Path $keys[$name] -Force | Out-Null
    Set-ItemProperty -Path $keys[$name] -Name '(default)' -Value $manifestPath
    Write-Host "Registered for $name"
}
Write-Host "`nScope: $Scope"
Write-Host "Manifest: $manifestPath"
Write-Host "Allowed extension: $($ExtensionId -join ', ')"

# Read back what the browsers will read, so a bad registration fails here instead of silently later.
$check = Get-Content $manifestPath -Raw | ConvertFrom-Json
if ($check.name -ne $hostName -or -not (Test-Path $check.path) -or @($check.allowed_origins).Count -ne @($ExtensionId).Count) {
    throw "Native host manifest $manifestPath is not valid."
}
foreach ($name in $keys.Keys) {
    if ((Get-ItemProperty -Path $keys[$name] -Name '(default)').'(default)' -ne $manifestPath) { throw "Registry registration for $name was not written." }
}
