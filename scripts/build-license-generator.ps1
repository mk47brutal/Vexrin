<#
.SYNOPSIS
  Builds the License Generator as one Vexrin.LicenseGenerator.exe (no .NET install needed) in artifacts\tools.
  This is the seller's tool: keep it, and above all the private key, off customer machines.
.EXAMPLE
  .\scripts\build-license-generator.ps1
#>
[CmdletBinding()]
param([string]$Output = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\tools'))

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$project = Join-Path (Split-Path -Parent $PSScriptRoot) 'tools\Vexrin.LicenseGenerator\Vexrin.LicenseGenerator.csproj'
& dotnet publish $project -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -p:DebugSymbols=false -o $Output
if ($LASTEXITCODE -ne 0) { throw 'License Generator publish failed.' }
Write-Host "Created: $(Join-Path $Output 'Vexrin.LicenseGenerator.exe')" -ForegroundColor Green
