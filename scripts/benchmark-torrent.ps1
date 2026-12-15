param(
    [string]$Configuration = "Release",
    [string]$OutputDirectory = ".artifacts/torrent-benchmark"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $repoRoot "Fetchly.slnx"
$output = Join-Path $repoRoot $OutputDirectory
New-Item -ItemType Directory -Force -Path $output | Out-Null

$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$report = Join-Path $output "baseline-$stamp.txt"
"VEXRIN Torrent Correctness Baseline" | Set-Content -Path $report
"Timestamp: $(Get-Date -Format o)" | Add-Content $report
"Computer: $env:COMPUTERNAME" | Add-Content $report
"OS: $([System.Runtime.InteropServices.RuntimeInformation]::OSDescription)" | Add-Content $report
"Architecture: $([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture)" | Add-Content $report
"Processor count: $([Environment]::ProcessorCount)" | Add-Content $report
"PowerShell: $($PSVersionTable.PSVersion)" | Add-Content $report
"dotnet:" | Add-Content $report
(dotnet --info 2>&1 | Out-String) | Add-Content $report
"`nRunning local torrent integration tests (correctness only; not a throughput benchmark)..." | Add-Content $report

Push-Location $repoRoot
try {
    dotnet test $solution -c $Configuration --filter "FullyQualifiedName~TorrentEngineTests" --logger "console;verbosity=normal" 2>&1 |
        Tee-Object -FilePath (Join-Path $output "test-$stamp.log") |
        Out-String | Add-Content $report
    if ($LASTEXITCODE -ne 0) {
        throw "Torrent integration tests failed. See $(Join-Path $output "test-$stamp.log")"
    }
}
finally { Pop-Location }

"Report: $report"
"Note: use a controlled, authorized swarm and the protocol in docs/TORRENT-TURBO-ROADMAP.md for throughput measurements."