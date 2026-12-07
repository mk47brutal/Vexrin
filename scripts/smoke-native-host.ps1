<#
.SYNOPSIS
  CI smoke test for the published native messaging host and its registration (run on Windows, as administrator).
  1. Sends a real Native Messaging "ping" frame to Vexrin.NativeHost.exe and checks the reply.
  2. Registers the host for the current user and machine-wide, checks the registry and manifest, then removes both.
#>
[CmdletBinding()]
param([string]$Artifacts = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'))

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$hostExe = Join-Path $Artifacts 'Vexrin.NativeHost.exe'
if (-not (Test-Path $hostExe)) { throw "Missing $hostExe" }

# ---- 1. native messaging round trip: 4-byte little-endian length + UTF-8 JSON on stdin/stdout ----
$psi = [Diagnostics.ProcessStartInfo]::new($hostExe)
$psi.UseShellExecute = $false
$psi.RedirectStandardInput = $true
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$proc = [Diagnostics.Process]::Start($psi)

$request = [Text.Encoding]::UTF8.GetBytes('{"v":1,"id":"ci-1","command":"ping","payload":{}}')
$stdin = $proc.StandardInput.BaseStream
$stdin.Write([BitConverter]::GetBytes([uint32]$request.Length), 0, 4)
$stdin.Write($request, 0, $request.Length)
$stdin.Flush()

$stdout = $proc.StandardOutput.BaseStream
function Read-Exact([IO.Stream]$stream, [int]$count) {
    $buffer = New-Object byte[] $count
    $read = 0
    while ($read -lt $count) {
        $task = $stream.ReadAsync($buffer, $read, $count - $read)
        if (-not $task.Wait(15000)) { throw 'Native host did not answer within 15 s.' }
        if ($task.Result -eq 0) { throw 'Native host closed stdout early.' }
        $read += $task.Result
    }
    return $buffer
}
$length = [BitConverter]::ToUInt32((Read-Exact $stdout 4), 0)
$reply = [Text.Encoding]::UTF8.GetString((Read-Exact $stdout ([int]$length))) | ConvertFrom-Json
$stdin.Close()
if (-not $proc.WaitForExit(10000)) { $proc.Kill(); throw 'Native host did not exit after stdin closed.' }

if ($reply.id -ne 'ci-1' -or -not $reply.ok -or -not $reply.data.pong) { throw "Unexpected ping reply: $($reply | ConvertTo-Json -Compress)" }
if ($reply.data.appConnected) { throw 'appConnected should be false: the app is not running in CI.' }
Write-Host "Native host ping OK (host $($reply.data.hostVersion), protocol $($reply.data.protocol))" -ForegroundColor Green

# ---- 2. registration in both scopes ----
$register = Join-Path $PSScriptRoot 'register-native-host.ps1'
$hostName = 'com.fetchly.nativehost'
foreach ($scope in 'User', 'Machine') {
    & $register -Scope $scope -HostPath $hostExe
    $hive = if ($scope -eq 'Machine') { 'HKLM:' } else { 'HKCU:' }
    foreach ($browser in 'Software\Google\Chrome', 'Software\Microsoft\Edge', 'Software\BraveSoftware\Brave-Browser') {
        $key = "$hive\$browser\NativeMessagingHosts\$hostName"
        $manifestPath = (Get-ItemProperty -Path $key -Name '(default)').'(default)'
        $manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
        if ($manifest.path -ne (Resolve-Path $hostExe).Path) { throw "$scope/$browser manifest points to $($manifest.path)" }
        if (@($manifest.allowed_origins) -notcontains 'chrome-extension://cbafdifjimnbobpngmfljjlhnaklfkpe/') { throw "$scope/$browser allowed_origins is wrong" }
    }
    & $register -Scope $scope -HostPath $hostExe -Uninstall
    foreach ($browser in 'Software\Google\Chrome', 'Software\Microsoft\Edge', 'Software\BraveSoftware\Brave-Browser') {
        if (Test-Path "$hive\$browser\NativeMessagingHosts\$hostName") { throw "$scope/$browser registration was not removed" }
    }
    Write-Host "Registration ($scope) OK" -ForegroundColor Green
}
