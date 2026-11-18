$releaseDir = 'bin/release'
if (-not (Test-Path $releaseDir)) {
    New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
}

# 1. Package Self-Contained Portable ZIP
$portableZip = Join-Path $releaseDir 'GXBRIEL_VPN-0.18.0-beta.1-win-x64-portable.zip'
if (Test-Path $portableZip) { Remove-Item $portableZip -Force }
Compress-Archive -Path 'bin/publish/win-x64-selfcontained/*' -DestinationPath $portableZip -CompressionLevel Optimal

# 2. Package Setup
$setupSrc = 'bin/publish/setup-selfcontained/GXBRIEL_VPN-Setup.exe'
$setupDest = Join-Path $releaseDir 'GXBRIEL_VPN-0.18.0-beta.1-win-x64-setup.exe'
if (Test-Path $setupSrc) {
    Copy-Item -Path $setupSrc -Destination $setupDest -Force
}

# 3. Calculate SHA256
$portableHash = (Get-FileHash $portableZip -Algorithm SHA256).Hash
$setupHash = if (Test-Path $setupDest) { (Get-FileHash $setupDest -Algorithm SHA256).Hash } else { 'N/A' }

# 4. Generate Manifest
$manifest = @{
    AppName = 'GXBRIEL_VPN'
    Version = '0.18.0-beta.1'
    Channel = 'Beta'
    TargetPlatform = 'win-x64'
    SelfContained = $true
    BuildDate = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    Artifacts = @(
        @{
            Type = 'PortableZip'
            FileName = 'GXBRIEL_VPN-0.18.0-beta.1-win-x64-portable.zip'
            Sha256 = $portableHash
            Size = (Get-Item $portableZip).Length
        },
        @{
            Type = 'Installer'
            FileName = 'GXBRIEL_VPN-0.18.0-beta.1-win-x64-setup.exe'
            Sha256 = $setupHash
            Size = if (Test-Path $setupDest) { (Get-Item $setupDest).Length } else { 0 }
        }
    )
}

$manifestJson = $manifest | ConvertTo-Json -Depth 5
Set-Content -Path (Join-Path $releaseDir 'RELEASE_MANIFEST.json') -Value $manifestJson
Get-ChildItem $releaseDir
