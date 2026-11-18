using System.Diagnostics;
using System.Security.Cryptography;
using GXBRIEL.VPN.Application.PrivateRoute;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Infrastructure.PrivateRoute;

public sealed class TorRuntimeManager : ITorRuntimeManager
{
    private readonly ILogger<TorRuntimeManager>? _logger;
    private readonly string? _customExecutablePath;
    private readonly string? _customDataDirectory;

    public const string ExpectedSha256 = "90BBDCAFD586FEEA608A5E9B7D3959F4EE194F7770755CFDE8FAB240E9773AD1";
    public const string KnownVersion = "0.4.9.13";

    public TorRuntimeManager(
        string? customExecutablePath = null,
        string? customDataDirectory = null,
        ILogger<TorRuntimeManager>? logger = null)
    {
        _customExecutablePath = customExecutablePath;
        _customDataDirectory = customDataDirectory;
        _logger = logger;
    }

    public string? LocateExecutable()
    {
        if (!string.IsNullOrWhiteSpace(_customExecutablePath) && File.Exists(_customExecutablePath))
        {
            return Path.GetFullPath(_customExecutablePath);
        }

        var candidates = new List<string>();

        var baseDir = AppContext.BaseDirectory;
        candidates.Add(Path.Combine(baseDir, "runtime", "cores", "tor", "versions", KnownVersion, "tor", "tor.exe"));
        candidates.Add(Path.Combine(baseDir, "runtime", "tor", "tor", "tor.exe"));
        candidates.Add(Path.Combine(baseDir, "runtime", "tor", "tor.exe"));

        // Walk up directory tree to search for runtime (useful in bin/Debug/net9.0 tests)
        var currentDir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 5 && currentDir != null; i++)
        {
            candidates.Add(Path.Combine(currentDir.FullName, "runtime", "cores", "tor", "versions", KnownVersion, "tor", "tor.exe"));
            candidates.Add(Path.Combine(currentDir.FullName, "runtime", "tor", "tor", "tor.exe"));
            candidates.Add(Path.Combine(currentDir.FullName, "runtime", "tor", "tor.exe"));
            candidates.Add(Path.Combine(currentDir.FullName, "source and reference", "tor-expert-bundle-windows-x86_64-15.0.24.tar", "tor-expert-bundle-windows-x86_64-15.0.24", "tor", "tor.exe"));
            currentDir = currentDir.Parent;
        }

        // LocalAppData path
        var localAppData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        candidates.Add(Path.Combine(localAppData, "GXBRIEL_VPN", "runtime", "tor", "tor", "tor.exe"));
        candidates.Add(Path.Combine(localAppData, "GXBRIEL_VPN", "runtime", "tor", "tor.exe"));
        candidates.Add(Path.Combine(localAppData, "GXBRIEL_VPN", "runtime", "cores", "tor", "versions", KnownVersion, "tor", "tor.exe"));

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    public string GetDataDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_customDataDirectory))
        {
            Directory.CreateDirectory(_customDataDirectory);
            return Path.GetFullPath(_customDataDirectory);
        }

        // Check portable mode: if ./data exists next to executable
        var baseDir = AppContext.BaseDirectory;
        var portableData = Path.Combine(baseDir, "data", "tor");
        if (Directory.Exists(Path.Combine(baseDir, "data")))
        {
            Directory.CreateDirectory(portableData);
            return Path.GetFullPath(portableData);
        }

        // Standard installer mode: %LocalAppData%\GXBRIEL_VPN\tor
        var localAppData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        var appDataTor = Path.Combine(localAppData, "GXBRIEL_VPN", "tor");
        Directory.CreateDirectory(appDataTor);
        return Path.GetFullPath(appDataTor);
    }

    public (string? GeoIpPath, string? GeoIpv6Path) LocateGeoIpFiles()
    {
        var exePath = LocateExecutable();
        if (string.IsNullOrEmpty(exePath))
            return (null, null);

        var torDir = Path.GetDirectoryName(exePath);
        var baseBundleDir = Directory.GetParent(torDir ?? "")?.FullName;

        if (string.IsNullOrEmpty(baseBundleDir))
            return (null, null);

        var geoip = Path.Combine(baseBundleDir, "data", "geoip");
        var geoip6 = Path.Combine(baseBundleDir, "data", "geoip6");

        return (File.Exists(geoip) ? geoip : null, File.Exists(geoip6) ? geoip6 : null);
    }

    public void CleanStaleState()
    {
        try
        {
            var ourTorExe = LocateExecutable();
            foreach (var proc in Process.GetProcessesByName("tor"))
            {
                using (proc)
                {
                    try
                    {
                        string? exePath = null;
                        try { exePath = proc.MainModule?.FileName; } catch { }

                        if (exePath != null && exePath.Contains("Tor Browser", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (exePath != null && ourTorExe != null &&
                            !exePath.Equals(ourTorExe, StringComparison.OrdinalIgnoreCase) &&
                            !exePath.Contains("GXBRIEL", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(1000);
                    }
                    catch { }
                }
            }

            foreach (var proc in Process.GetProcessesByName("sing-box"))
            {
                using (proc)
                {
                    try
                    {
                        string? exePath = null;
                        try { exePath = proc.MainModule?.FileName; } catch { }

                        if (exePath != null &&
                            !exePath.Contains("GXBRIEL", StringComparison.OrdinalIgnoreCase) &&
                            !exePath.Contains(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(1000);
                    }
                    catch { }
                }
            }
        }
        catch { }

        try
        {
            var dataDir = GetDataDirectory();
            var lockFile = Path.Combine(dataDir, "lock");
            if (File.Exists(lockFile))
            {
                File.Delete(lockFile);
            }
            foreach (var f in Directory.GetFiles(dataDir, "control-port*"))
            {
                try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    public async Task<bool> IsRuntimeAvailableAsync(CancellationToken ct = default)
    {
        var exePath = LocateExecutable();
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            return false;

        try
        {
            var fileInfo = new FileInfo(exePath);
            if (fileInfo.Length < 1024 * 1024) // < 1MB is invalid
                return false;

            var version = await GetVersionAsync(ct);
            return !string.IsNullOrWhiteSpace(version);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to verify Tor runtime availability.");
            return false;
        }
    }

    public async Task<string?> GetVersionAsync(CancellationToken ct = default)
    {
        var exePath = LocateExecutable();
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            return null;

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--version",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            proc.Start();
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = proc.StandardError.ReadToEndAsync(ct);

            await proc.WaitForExitAsync(ct);
            var stdout = await stdoutTask;

            if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(stdout))
            {
                // Example output: "Tor version 0.4.9.13 (git-3c575400909efe65)."
                var line = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (line != null && line.StartsWith("Tor version ", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 3)
                        return parts[2];
                }
                return line?.Trim();
            }

            return KnownVersion;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Error getting Tor version.");
            return null;
        }
    }

    public TorRuntimeInfo GetRuntimeInfo()
    {
        var exePath = LocateExecutable();
        var dataDir = GetDataDirectory();

        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
        {
            return new TorRuntimeInfo
            {
                IsAvailable = false,
                ExecutablePath = null,
                DataDirectory = dataDir,
                Version = null,
                UnavailableReason = "Tor executable (tor.exe) not found in runtime directory or AppData."
            };
        }

        string? hash = null;
        try
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(exePath);
            var hashBytes = sha.ComputeHash(stream);
            hash = Convert.ToHexString(hashBytes);
        }
        catch { }

        return new TorRuntimeInfo
        {
            IsAvailable = true,
            ExecutablePath = exePath,
            DataDirectory = dataDir,
            Version = KnownVersion,
            UnavailableReason = null
        };
    }
}
