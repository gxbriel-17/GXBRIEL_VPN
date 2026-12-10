<#
.SYNOPSIS
    GXBRIEL_VPN Stage 15.5B Deterministic Release Packaging Script
.DESCRIPTION
    Builds self-contained win-x64 release, bundles primary cores (Xray 26.7.28, sing-box 1.13.19),
    routing resources (geoip, geosite, Country.mmdb), licenses, builds standalone setup.exe installer,
    generates release manifest with SHA256 checksums, and produces portable ZIP and installer packages.
#>

param(
    [string]$Version = "0.15.5",
    [string]$Channel = "Stable",
    [string]$Architecture = "win-x64",
    [string]$OutputDir = "local-build",
    [switch]$SkipInstaller,
    [switch]$SkipPortableZip
)

$ErrorActionPreference = "Stop"

$packageMutex = New-Object System.Threading.Mutex($false, 'Local\GXBRIEL_VPN_Packaging')
$packageLockHeld = $false
try {
    try {
        $packageLockHeld = $packageMutex.WaitOne(0)
    }
    catch [System.Threading.AbandonedMutexException] {
        $packageLockHeld = $true
    }
    if (-not $packageLockHeld) {
        throw "Another GXBRIEL_VPN package build is running. Wait for it to finish."
    }

$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $scriptRoot
Set-Location $repoRoot
& (Join-Path $scriptRoot 'validation\Save-SourceCheckpoint.ps1') -Workspace $repoRoot

function Invoke-Checked {
    param(
        [Parameter(Mandatory = $true)]
        [ScriptBlock]$Command,
        [Parameter(Mandatory = $true)]
        [string]$Description
    )

    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "$Description failed with exit code $LASTEXITCODE"
    }
}

function Assert-SelfContainedStage {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    $exe = Join-Path $Path "GXBRIEL_VPN.exe"
    $runtimeConfig = Join-Path $Path "GXBRIEL_VPN.runtimeconfig.json"
    $requiredRuntimeFiles = @("hostfxr.dll", "hostpolicy.dll", "coreclr.dll", "PresentationFramework.dll", "WindowsBase.dll")

    if (-not (Test-Path $exe)) {
        throw "Self-contained validation failed: missing GXBRIEL_VPN.exe in $Path"
    }

    foreach ($file in $requiredRuntimeFiles) {
        if (-not (Test-Path (Join-Path $Path $file))) {
            throw "Self-contained validation failed: missing bundled runtime file '$file'. The app would ask users to install .NET."
        }
    }

    if (Test-Path $runtimeConfig) {
        $runtimeJson = Get-Content -Path $runtimeConfig -Raw
        if ($runtimeJson -match '"frameworks"\s*:') {
            throw "Self-contained validation failed: runtimeconfig still declares external frameworks. The app would ask users to install .NET."
        }
    }
}

Write-Host "========================================================" -ForegroundColor Cyan
Write-Host " GXBRIEL_VPN Local Packaging Engine · Version $Version " -ForegroundColor Cyan
Write-Host " Channel: $Channel | Target: $Architecture " -ForegroundColor Cyan
Write-Host "========================================================" -ForegroundColor Cyan

$releaseRoot = Join-Path $repoRoot $OutputDir
$stageDir = Join-Path $releaseRoot "GXBRIEL_VPN"
$artifactZip = Join-Path $releaseRoot "GXBRIEL_VPN-$Version-$Architecture-portable.zip"
$artifactSetup = Join-Path $releaseRoot "GXBRIEL_VPN-$Version-$Architecture-setup.exe"
$manifestPath = Join-Path $releaseRoot "RELEASE_MANIFEST.json"

# Validate the resolved output before stopping processes or removing files.
$releaseRoot = [IO.Path]::GetFullPath($releaseRoot)
$workspacePrefix = [IO.Path]::GetFullPath($repoRoot).TrimEnd('\') + '\'
if (-not $releaseRoot.StartsWith($workspacePrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Output must stay inside the workspace: $releaseRoot"
}
$relativeOutput = $releaseRoot.Substring($workspacePrefix.Length)
if ($relativeOutput -notin @('local-build', 'release', 'artifacts\package')) {
    throw "Refusing to clean a non-packaging folder: $releaseRoot"
}

# Stop only processes executing binaries from this packaging output.
Get-Process -Name "GXBRIEL_VPN", "GXBRIEL.VPN.App", "xray", "sing-box" -ErrorAction SilentlyContinue | ForEach-Object {
    try {
        if ($_.Path -and $_.Path.StartsWith($releaseRoot + '\', [StringComparison]::OrdinalIgnoreCase)) {
            Write-Host "Stopping staged process before packaging: $($_.ProcessName)..." -ForegroundColor Yellow
            Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
        }
    }
    catch { }
}
Start-Sleep -Milliseconds 500

if (Test-Path $releaseRoot) {
    try {
        Remove-Item -LiteralPath $releaseRoot -Recurse -Force -ErrorAction Stop
    } catch {
        Start-Sleep -Milliseconds 800
        Remove-Item -LiteralPath $releaseRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

# 2. Publish App (Self-Contained win-x64)
Write-Host "[1/7] Publishing GXBRIEL.VPN.App (self-contained $Architecture)..." -ForegroundColor Yellow
$appProj = Join-Path $repoRoot "src\GXBRIEL.VPN.App\GXBRIEL.VPN.App.csproj"
Invoke-Checked -Description "Publishing GXBRIEL.VPN.App" -Command {
    dotnet publish $appProj -c Release -r $Architecture --self-contained true `
        -p:PublishSingleFile=false -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:Version=$Version `
        -o $stageDir
}
Assert-SelfContainedStage -Path $stageDir

# Create exe aliases for direct execution and legacy installer/shortcut compatibility.
$modernExe = Join-Path $stageDir "GXBRIEL_VPN.exe"
$legacyExe = Join-Path $stageDir "GXBRIEL.VPN.App.exe"
if ((Test-Path $modernExe) -and -not (Test-Path $legacyExe)) {
    Copy-Item $modernExe $legacyExe -Force
}
if ((Test-Path $legacyExe) -and -not (Test-Path $modernExe)) {
    Copy-Item $legacyExe $modernExe -Force
}

# Never ship a developer/user database inside release output.
$publishedDataDir = Join-Path $stageDir "data"
if (Test-Path $publishedDataDir) {
    Remove-Item $publishedDataDir -Recurse -Force
}

# 3. Publish Updater Helper
Write-Host "[2/7] Publishing GXBRIEL.VPN.Updater helper..." -ForegroundColor Yellow
$updaterProj = Join-Path $repoRoot "src\GXBRIEL.VPN.Updater\GXBRIEL.VPN.Updater.csproj"
Invoke-Checked -Description "Publishing GXBRIEL.VPN.Updater" -Command {
    dotnet publish $updaterProj -c Release -r $Architecture --self-contained true `
        -p:PublishSingleFile=false `
        -o $stageDir
}

# Remove PDB debug symbol files
Get-ChildItem -Path $stageDir -Filter "*.pdb" -Recurse | Remove-Item -Force

# 4. Bundle Primary Cores (Xray 26.7.28, sing-box 1.13.19) & Routing Resources
Write-Host "[3/7] Bundling primary cores and routing assets..." -ForegroundColor Yellow
$bundledCoresDir = Join-Path $stageDir "runtime\cores"
$bundledResDir = Join-Path $stageDir "runtime\resources"
New-Item -ItemType Directory -Path $bundledCoresDir -Force | Out-Null
New-Item -ItemType Directory -Path $bundledResDir -Force | Out-Null

# Copy xray (26.7.28)
$xrayVersions = Get-ChildItem (Join-Path $repoRoot "runtime\cores\xray\versions") -Directory
foreach ($vDir in $xrayVersions) {
    $xrayDestDir = Join-Path $bundledCoresDir "xray\versions\$($vDir.Name)"
    New-Item -ItemType Directory -Path $xrayDestDir -Force | Out-Null
    Copy-Item "$($vDir.FullName)\*" $xrayDestDir -Recurse -Force
}

# Copy sing-box (1.13.19)
$singBoxVersions = Get-ChildItem (Join-Path $repoRoot "runtime\cores\sing-box\versions") -Directory
foreach ($vDir in $singBoxVersions) {
    $singBoxDestDir = Join-Path $bundledCoresDir "sing-box\versions\$($vDir.Name)"
    New-Item -ItemType Directory -Path $singBoxDestDir -Force | Out-Null
    Copy-Item "$($vDir.FullName)\*" $singBoxDestDir -Recurse -Force
}

# Copy tor (0.4.9.13 / 15.0.24)
$torVersions = Get-ChildItem (Join-Path $repoRoot "runtime\cores\tor\versions") -Directory -ErrorAction SilentlyContinue
if ($torVersions) {
    foreach ($vDir in $torVersions) {
        $torDestDir = Join-Path $bundledCoresDir "tor\versions\$($vDir.Name)"
        New-Item -ItemType Directory -Path $torDestDir -Force | Out-Null
        Copy-Item "$($vDir.FullName)\*" $torDestDir -Recurse -Force
    }
}
$torDirect = Join-Path $repoRoot "runtime\tor"
if (Test-Path $torDirect) {
    $torDest = Join-Path $stageDir "runtime\tor"
    New-Item -ItemType Directory -Path $torDest -Force | Out-Null
    Copy-Item "$torDirect\*" $torDest -Recurse -Force
}

# Copy routing resources — primary location is runtime\resources\, 
# fallback is the xray version folder (where they actually ship with xray binary)
$resFiles = @("geoip.dat", "geosite.dat", "Country.mmdb")
$xraySrcDir = Join-Path $repoRoot "runtime\cores\xray\versions\26.7.28"
foreach ($rf in $resFiles) {
    $src = Join-Path $repoRoot "runtime\resources\$rf"
    if (-not (Test-Path $src)) {
        # Fallback: copy from xray version folder (canonical upstream location in this repo)
        $src = Join-Path $xraySrcDir $rf
    }
    if (Test-Path $src) {
        Copy-Item $src $bundledResDir -Force
        Write-Host "  Copied routing asset: $rf -> runtime\resources\" -ForegroundColor Gray
    } else {
        Write-Warning "  ROUTING ASSET NOT FOUND: $rf -- release may have degraded routing"
    }
}

# Copy setup & uninstaller maintenance scripts
Copy-Item (Join-Path $repoRoot "scripts\installer\setup.ps1") $stageDir -Force
Copy-Item (Join-Path $repoRoot "scripts\installer\uninstall.ps1") $stageDir -Force

# Clean ephemeral runtime temp directories if any exist
$stageTemp = Join-Path $stageDir "runtime\temp"
if (Test-Path $stageTemp) {
    Remove-Item $stageTemp -Recurse -Force -ErrorAction SilentlyContinue
}

# 5. Generate Licenses & SBOM-Lite
Write-Host "[4/7] Generating third-party licenses and inventory..." -ForegroundColor Yellow
$licenseText = @"
# GXBRIEL_VPN — Third Party Software Licenses & Component Inventory

## Application
- **GXBRIEL_VPN**: Proprietary / All Rights Reserved
- **Target Runtime**: Microsoft .NET 9.0 (MIT License)

## Bundled External Network Cores
1. **Xray-core** (v26.7.28)
   - License: Mozilla Public License 2.0 (MPL-2.0)
   - Project: https://github.com/XTLS/Xray-core
   - Purpose: Primary universal proxy engine for VLESS Reality, VMess, Trojan, Shadowsocks in System Proxy mode.

2. **sing-box** (v1.13.19)
   - License: GNU General Public License v3.0 or later (GPL-3.0-or-later)
   - Project: https://github.com/SagerNet/sing-box
   - Purpose: Universal proxy & TUN platform engine for Hysteria 2, TUIC, WireGuard, and SRS rule-sets.

3. **Tor Expert Bundle** (v0.4.9.13 / v15.0.24)
   - License: 3-Clause BSD License
   - Project: https://www.torproject.org
   - Purpose: Onion routing privacy engine for Private Route (Tor over VPN).

## Routing Resources
- **geoip.dat / geosite.dat / Country.mmdb**: V2Fly / Loyalsoldier community rule datasets (CC-BY-SA-4.0).

## Third-Party Libraries
- **Microsoft.Data.Sqlite / Dapper**: MIT License
- **CommunityToolkit.Mvvm**: MIT License
- **YamlDotNet**: MIT License
"@

$licenseDir = Join-Path $stageDir "licenses"
New-Item -ItemType Directory -Path $licenseDir -Force | Out-Null
Set-Content -Path (Join-Path $licenseDir "THIRD_PARTY_LICENSES.md") -Value $licenseText -Encoding UTF8

# 6. Compute Stage Checksums & Generate Preliminary Manifest
Write-Host "[5/7] Computing SHA-256 checksums and generating preliminary manifest..." -ForegroundColor Yellow
$fileHashes = @{}
Get-ChildItem -Path $stageDir -Recurse -File | ForEach-Object {
    if (Test-Path $_.FullName) {
        try {
            $relPath = $_.FullName.Substring($stageDir.Length).TrimStart('\', '/')
            $hash = (Get-FileHash -Path $_.FullName -Algorithm SHA256 -ErrorAction SilentlyContinue).Hash.ToLowerInvariant()
            if ($hash) {
                $fileHashes[$relPath] = $hash
            }
        } catch { }
    }
}

$manifest = @{
    AppName = "GXBRIEL_VPN"
    Version = $Version
    Channel = $Channel
    Architecture = $Architecture
    BuildTimestamp = (Get-Date).ToUniversalTime().ToString("o")
    DotNetVersion = "net9.0"
    SelfContained = $true
    BundledCores = @{
        "xray" = "26.7.28"
        "sing-box" = "1.13.19"
    }
    BundledResources = @{
        "geoip" = "v2fly"
        "geosite" = "v2fly"
        "Country.mmdb" = "loyalsoldier"
    }
    Artifacts = @{}
    FileHashes = $fileHashes
}

$manifestJson = $manifest | ConvertTo-Json -Depth 5
Set-Content -Path (Join-Path $stageDir "RELEASE_MANIFEST.json") -Value $manifestJson -Encoding UTF8

Add-Type -AssemblyName System.IO.Compression.FileSystem

if (-not $SkipInstaller) {
    # 7. Package Embedded Payload & Publish Standalone GUI Installer Executable
    Write-Host "[6/7] Embedding payload and building standalone installer executable ($artifactSetup)..." -ForegroundColor Yellow
    $setupProjDir = Join-Path $repoRoot "src\GXBRIEL.VPN.Setup"
    $setupProj = Join-Path $setupProjDir "GXBRIEL.VPN.Setup.csproj"
    $payloadZip = Join-Path $setupProjDir "payload.zip"

    if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $payloadZip, [System.IO.Compression.CompressionLevel]::Fastest, $false)

    $setupTempDir = Join-Path $releaseRoot "setup_tmp"
    Invoke-Checked -Description "Publishing GXBRIEL.VPN.Setup" -Command {
        dotnet publish $setupProj -c Release -r $Architecture --self-contained true `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:Version=$Version `
            -o $setupTempDir
    }

    Copy-Item (Join-Path $setupTempDir "GXBRIEL_VPN-Setup.exe") $artifactSetup -Force
    Remove-Item $setupTempDir -Recurse -Force
    if (Test-Path $payloadZip) {
        $payloadRemoved = $false
        for ($attempt = 0; $attempt -lt 10 -and -not $payloadRemoved; $attempt++) {
            try {
                [System.IO.File]::Delete($payloadZip)
                $payloadRemoved = -not (Test-Path $payloadZip)
            }
            catch { }

            if (-not $payloadRemoved) { Start-Sleep -Milliseconds 500 }
        }
        if (-not $payloadRemoved) {
            Write-Warning "Installer was built, but temporary payload.zip is still locked and will be removed at the next package run."
        }
    }

    $setupHash = (Get-FileHash -Path $artifactSetup -Algorithm SHA256).Hash.ToLowerInvariant()
    $manifest.Artifacts["Installer"] = @{
        FileName = (Split-Path -Leaf $artifactSetup)
        Sha256 = $setupHash
        SizeBytes = (Get-Item $artifactSetup).Length
    }
} else {
    Write-Host "[6/7] Skipping installer: local folder build requested." -ForegroundColor Yellow
}

# 8. Package Portable ZIP Archive (with portable.lock included)
if (-not $SkipPortableZip) {
    Write-Host "[7/7] Packaging Portable ZIP: $artifactZip..." -ForegroundColor Yellow
    $portableLock = Join-Path $stageDir "portable.lock"
    Set-Content -Path $portableLock -Value "PORTABLE" -Encoding UTF8

    if (Test-Path $artifactZip) { Remove-Item $artifactZip -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $artifactZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    Remove-Item $portableLock -Force

    $zipHash = (Get-FileHash -Path $artifactZip -Algorithm SHA256).Hash.ToLowerInvariant()
    $manifest.Artifacts["Portable"] = @{
        FileName = (Split-Path -Leaf $artifactZip)
        Sha256 = $zipHash
        SizeBytes = (Get-Item $artifactZip).Length
    }
} else {
    Write-Host "[7/7] Skipping portable ZIP: local folder build requested." -ForegroundColor Yellow
}

$manifestJson = $manifest | ConvertTo-Json -Depth 5
Set-Content -Path $manifestPath -Value $manifestJson -Encoding UTF8

$setupSize = if (-not $SkipInstaller -and (Test-Path $artifactSetup)) { (Get-Item $artifactSetup).Length / 1MB } else { 0 }
$zipSize = if (-not $SkipPortableZip -and (Test-Path $artifactZip)) { (Get-Item $artifactZip).Length / 1MB } else { 0 }

Write-Host "========================================================" -ForegroundColor Green
Write-Host " LOCAL PACKAGE READY!" -ForegroundColor Green
Write-Host " App Folder:        $stageDir" -ForegroundColor Green
if (-not $SkipInstaller) {
    Write-Host " Setup Executable: $artifactSetup ($([Math]::Round($setupSize, 2)) MB)" -ForegroundColor Green
    Write-Host " Setup SHA-256:    $setupHash" -ForegroundColor Green
}
if (-not $SkipPortableZip) {
    Write-Host " Portable Archive: $artifactZip ($([Math]::Round($zipSize, 2)) MB)" -ForegroundColor Green
    Write-Host " Portable SHA-256: $zipHash" -ForegroundColor Green
}
Write-Host " Manifest:         $manifestPath" -ForegroundColor Green
Write-Host "========================================================" -ForegroundColor Green
}
finally {
    if ($packageLockHeld) { $packageMutex.ReleaseMutex() }
    $packageMutex.Dispose()
}
