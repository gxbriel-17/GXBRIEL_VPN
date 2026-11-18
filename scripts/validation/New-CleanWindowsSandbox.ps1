param(
    [Parameter(Mandatory = $true)][string]$PackageDir,
    [Parameter(Mandatory = $true)][string]$ReportDir,
    [switch]$Launch
)
$ErrorActionPreference = 'Stop'
$package = (Resolve-Path -LiteralPath $PackageDir).Path
New-Item -ItemType Directory -Path $ReportDir -Force | Out-Null
$report = (Resolve-Path -LiteralPath $ReportDir).Path
$validation = $PSScriptRoot
function Xml([string]$Value) { [Security.SecurityElement]::Escape($Value) }
$xml = @"
<Configuration>
  <Networking>Disable</Networking>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <MappedFolders>
    <MappedFolder><HostFolder>$(Xml $package)</HostFolder><SandboxFolder>C:\Package</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
    <MappedFolder><HostFolder>$(Xml $validation)</HostFolder><SandboxFolder>C:\Validation</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
    <MappedFolder><HostFolder>$(Xml $report)</HostFolder><SandboxFolder>C:\Reports</SandboxFolder><ReadOnly>false</ReadOnly></MappedFolder>
  </MappedFolders>
  <LogonCommand><Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\Validation\Test-CleanWindows.ps1 -PackageDir C:\Package -ReportDir C:\Reports</Command></LogonCommand>
</Configuration>
"@
$path = Join-Path $report 'GXBRIEL-CleanWindows.wsb'
$xml | Set-Content -LiteralPath $path -Encoding UTF8
Write-Output $path
if ($Launch) {
    $sandbox = Join-Path $env:WINDIR 'System32\WindowsSandbox.exe'
    if (!(Test-Path -LiteralPath $sandbox)) { throw "Windows Sandbox executable not available. Prepared configuration: $path" }
    Start-Process -FilePath $sandbox -ArgumentList ('"' + $path + '"') -WindowStyle Hidden
}
