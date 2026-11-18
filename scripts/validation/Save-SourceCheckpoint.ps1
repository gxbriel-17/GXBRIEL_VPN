param([string]$Workspace = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)))
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Workspace).Path
$files = @()
foreach ($folder in 'src','scripts','tests') {
    $files += Get-ChildItem -LiteralPath (Join-Path $root $folder) -Recurse -File | Where-Object {
        $_.FullName -notmatch '[\\/](bin|obj)[\\/]' -and $_.Extension -in '.cs','.xaml','.csproj','.ps1','.props'
    }
}
$files += Get-Item -LiteralPath (Join-Path $root 'Directory.Build.props'),(Join-Path $root 'GXBRIEL_VPN.sln')
function HashBytes([byte[]]$Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-','') }
    finally { $sha.Dispose() }
}
$rows = foreach ($file in $files | Sort-Object FullName) {
    $bytes = [IO.File]::ReadAllBytes($file.FullName)
    if ($bytes.Length -eq 0 -or [Array]::IndexOf($bytes, [byte]0) -ge 0) { throw "Source integrity failure: empty or NUL-containing file $($file.FullName)" }
    $relative = $file.FullName.Substring($root.Length + 1)
    [pscustomobject]@{ Path=$relative; Hash=(HashBytes $bytes) }
}
$algorithm = [Security.Cryptography.SHA256]::Create()
try { $id = [BitConverter]::ToString($algorithm.ComputeHash([Text.Encoding]::UTF8.GetBytes(($rows | ConvertTo-Json -Compress)))).Replace('-','').ToLowerInvariant() }
finally { $algorithm.Dispose() }
$checkpointDir = Join-Path $root 'artifacts\source-checkpoints'
New-Item -ItemType Directory -Path $checkpointDir -Force | Out-Null
$archivePath = Join-Path $checkpointDir ($id + '.zip')
if (!(Test-Path -LiteralPath $archivePath)) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    Add-Type -AssemblyName System.IO.Compression
    $temp = $archivePath + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    try {
        $zip = [IO.Compression.ZipFile]::Open($temp, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($row in $rows) { [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $root $row.Path), $row.Path.Replace('\','/')) | Out-Null }
        } finally { $zip.Dispose() }
        Move-Item -LiteralPath $temp -Destination $archivePath
    } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force } }
}
Write-Output "Source integrity passed: $($rows.Count) files. Checkpoint: $archivePath"
