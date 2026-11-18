param(
    [Parameter(Mandatory = $true)][string]$PackageDir,
    [Parameter(Mandatory = $true)][string]$ReportDir,
    [switch]$AllowNonSandbox
)
$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount' -and !$AllowNonSandbox) {
    throw 'Run this in Windows Sandbox or a disposable clean VM with -AllowNonSandbox. It installs shortcuts and an HKCU uninstall entry.'
}
New-Item -ItemType Directory -Path $ReportDir -Force | Out-Null
$results = [Collections.Generic.List[object]]::new()
$manifest = Get-Content -LiteralPath (Join-Path $PackageDir 'RELEASE_MANIFEST.json') -Raw | ConvertFrom-Json
function Check([string]$Name, [scriptblock]$Body) {
    try {
        $detail = & $Body
        $results.Add([pscustomobject]@{ Name = $Name; Passed = $true; Detail = "$detail" })
    } catch {
        $results.Add([pscustomobject]@{ Name = $Name; Passed = $false; Detail = $_.Exception.Message })
        throw
    }
}
function Test-AppWindow([string]$Root) {
    $exe = Join-Path $Root 'GXBRIEL_VPN.exe'
    $app = Start-Process -FilePath $exe -WorkingDirectory $Root -PassThru
    try {
        $deadline = (Get-Date).AddSeconds(35)
        do {
            Start-Sleep -Milliseconds 250
            $app.Refresh()
            if ($app.HasExited) { throw "Application exited with $($app.ExitCode)" }
        } until ($app.MainWindowHandle -ne 0 -or (Get-Date) -gt $deadline)
        if ($app.MainWindowHandle -eq 0 -or !$app.Responding) { throw 'No responsive application window' }
        'Responsive window without an installed .NET dependency'
    } finally {
        if (!$app.HasExited) {
            $null = $app.CloseMainWindow()
            if (!$app.WaitForExit(10000)) { $app.Kill(); $app.WaitForExit() }
        }
        $app.Dispose()
    }
}
try {
    foreach ($kind in 'Installer', 'Portable') {
        $artifact = $manifest.Artifacts.$kind
        Check "$kind archive hash" {
            $hash = (Get-FileHash -LiteralPath (Join-Path $PackageDir $artifact.FileName) -Algorithm SHA256).Hash
            if ($hash -ne $artifact.Sha256) { throw 'SHA256 mismatch' }
            $hash
        }
    }
    $portable = Join-Path $env:TEMP ('GXBRIEL-portable-' + [guid]::NewGuid().ToString('N'))
    $portable = Check 'Portable extraction' {
        Expand-Archive -LiteralPath (Join-Path $PackageDir $manifest.Artifacts.Portable.FileName) -DestinationPath $portable
        if (!(Test-Path -LiteralPath (Join-Path $portable 'GXBRIEL_VPN.exe'))) {
            $portable = Join-Path $portable 'GXBRIEL_VPN'
        }
        if (!(Test-Path -LiteralPath (Join-Path $portable 'portable.lock'))) { throw 'Portable marker missing' }
        $portable
    }
    Check 'Portable startup' { Test-AppWindow $portable }
    $installed = Join-Path $env:LOCALAPPDATA 'Programs\GXBRIEL_CleanWindowsTest'
    Check 'Installer execution' {
        $setup = Start-Process -FilePath (Join-Path $PackageDir $manifest.Artifacts.Installer.FileName) -ArgumentList @(
            '--silent', '--no-launch', '--no-desktop-shortcut', '--target', ('"' + $installed + '"')
        ) -PassThru
        if (!$setup.WaitForExit(180000)) { $setup.Kill(); throw 'Setup timed out' }
        if ($setup.ExitCode -ne 0) { throw "Setup failed: $($setup.ExitCode)" }
        $setup.Dispose()
        $health = Get-Content -LiteralPath (Join-Path $installed 'install-health.json') -Raw | ConvertFrom-Json
        if (@($health.checks | Where-Object { $_.Required -and (!$_.Exists -or $_.LaunchOk -eq $false) }).Count -gt 0) { throw 'Network payload verification failed' }
        $health | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $ReportDir 'install-health.json') -Encoding UTF8
        'Setup completed and bundled network components executed'
    }
    Check 'Installed startup' { Test-AppWindow $installed }
} catch {
    Write-Warning $_.Exception.Message
} finally {
    [pscustomobject]@{
        GeneratedUtc = [DateTime]::UtcNow.ToString('O')
        Computer = $env:COMPUTERNAME
        Sandbox = $env:USERNAME -eq 'WDAGUtilityAccount'
        AllPassed = $results.Count -eq 6 -and @($results | Where-Object { !$_.Passed }).Count -eq 0
        Scope = 'Offline payload/startup only; no VPN server connectivity, reboot, TUN or antivirus guarantee.'
        Results = $results.ToArray()
    } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $ReportDir 'clean-windows.json') -Encoding UTF8
}
if ($results.Count -ne 6 -or @($results | Where-Object { !$_.Passed }).Count -gt 0) { exit 1 }
