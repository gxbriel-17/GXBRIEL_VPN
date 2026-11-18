<#
.SYNOPSIS
    Builds the local GXBRIEL_VPN folder for personal/friends usage.
.DESCRIPTION
    This is the default developer-friendly package path: one runnable folder,
    no upload workflow, no installer, no portable zip unless you opt in.
#>

param(
    [string]$Version = "0.15.5",
    [string]$Architecture = "win-x64",
    [string]$OutputDir = "local-build",
    [switch]$WithInstaller,
    [switch]$WithZip
)

$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$packageScript = Join-Path $scriptRoot "build-release.ps1"

$argsList = @(
    "-ExecutionPolicy", "Bypass",
    "-File", $packageScript,
    "-Version", $Version,
    "-Channel", "Local",
    "-Architecture", $Architecture,
    "-OutputDir", $OutputDir
)

if (-not $WithInstaller) {
    $argsList += "-SkipInstaller"
}

if (-not $WithZip) {
    $argsList += "-SkipPortableZip"
}

& powershell @argsList
exit $LASTEXITCODE
