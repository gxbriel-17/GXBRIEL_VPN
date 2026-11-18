using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;

namespace GXBRIEL.VPN.Infrastructure.Environment;

public sealed class AppEnvironment : IAppEnvironment
{
    private static readonly Lazy<AppEnvironment> _defaultInstance = new(() => new AppEnvironment());
    public static AppEnvironment Default => _defaultInstance.Value;
    public static AppEnvironment Detect(string? appDir = null) => new(null, appDir);

    public DistributionMode Mode { get; }
    public string AppDirectory { get; }
    public string DataDirectory { get; }
    public string RuntimeDirectory { get; }
    public string LogsDirectory { get; }
    public string TempDirectory { get; }
    public string BackupsDirectory { get; }
    public string StagingDirectory { get; }
    public string DatabasePath { get; }

    public bool IsPortable => Mode == DistributionMode.Portable;
    public bool IsInstalled => Mode == DistributionMode.Installed;
    public bool IsDevelopment => Mode == DistributionMode.Development;

    public AppEnvironment(DistributionMode? forceMode = null, string? customAppDir = null, string? customDataDir = null)
    {
        AppDirectory = customAppDir ?? AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Mode = forceMode ?? DetectDistributionMode(AppDirectory);

        if (customDataDir != null)
        {
            DataDirectory = customDataDir;
            RuntimeDirectory = Path.Combine(DataDirectory, "runtime");
            LogsDirectory = Path.Combine(DataDirectory, "logs");
            TempDirectory = Path.Combine(DataDirectory, "temp");
        }
        else
        {
            switch (Mode)
            {
                case DistributionMode.Installed:
                    var localAppData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
                    var gxRoot = Path.Combine(localAppData, "GXBRIEL_VPN");
                    DataDirectory = Path.Combine(gxRoot, "data");
                    RuntimeDirectory = Path.Combine(gxRoot, "runtime");
                    LogsDirectory = Path.Combine(gxRoot, "logs");
                    TempDirectory = Path.Combine(gxRoot, "temp");
                    break;

                case DistributionMode.Portable:
                    DataDirectory = Path.Combine(AppDirectory, "data");
                    RuntimeDirectory = Path.Combine(AppDirectory, "runtime");
                    LogsDirectory = Path.Combine(AppDirectory, "logs");
                    TempDirectory = Path.Combine(AppDirectory, "temp");
                    break;

                case DistributionMode.Development:
                default:
                    DataDirectory = Path.Combine(AppDirectory, "data");
                    RuntimeDirectory = Path.Combine(AppDirectory, "runtime");
                    LogsDirectory = Path.Combine(AppDirectory, "logs");
                    TempDirectory = Path.Combine(AppDirectory, "runtime", "temp");
                    break;
            }
        }

        BackupsDirectory = Path.Combine(DataDirectory, "backups");
        StagingDirectory = Path.Combine(DataDirectory, "staging");
        DatabasePath = Path.Combine(DataDirectory, "gxbriel_vpn.db");
    }

    public void EnsureDirectoriesCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(RuntimeDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(TempDirectory);
        Directory.CreateDirectory(BackupsDirectory);
        Directory.CreateDirectory(StagingDirectory);

        TryRestorePortableDataFromInstalledProfile();
    }

    private void TryRestorePortableDataFromInstalledProfile()
    {
        if (!IsPortable)
        {
            return;
        }

        try
        {
            var localAppData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
            var installedDb = Path.Combine(localAppData, "GXBRIEL_VPN", "data", "gxbriel_vpn.db");
            if (!File.Exists(installedDb) || string.Equals(installedDb, DatabasePath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var shouldCopy = !File.Exists(DatabasePath) || new FileInfo(DatabasePath).Length <= 4096;
            if (!shouldCopy)
            {
                return;
            }

            File.Copy(installedDb, DatabasePath, overwrite: true);

            var installedWal = installedDb + "-wal";
            if (File.Exists(installedWal))
            {
                File.Copy(installedWal, DatabasePath + "-wal", overwrite: true);
            }

            var installedShm = installedDb + "-shm";
            if (File.Exists(installedShm))
            {
                File.Copy(installedShm, DatabasePath + "-shm", overwrite: true);
            }
        }
        catch
        {
            // Best-effort data restore must never break startup.
        }
    }

    private static DistributionMode DetectDistributionMode(string appDir)
    {
        // 1. Explicit command line argument --portable or environment variable
        var cmdArgs = System.Environment.GetCommandLineArgs();
        if (cmdArgs.Any(a => string.Equals(a, "--portable", StringComparison.OrdinalIgnoreCase)))
        {
            return DistributionMode.Portable;
        }

        var envMode = System.Environment.GetEnvironmentVariable("GXBRIEL_MODE")?.ToLowerInvariant();
        if (envMode == "portable") return DistributionMode.Portable;
        if (envMode == "installed") return DistributionMode.Installed;
        if (envMode == "development" || envMode == "dev") return DistributionMode.Development;

        // 2. Portable marker files in app folder (portable.lock, .portable, portable.marker)
        if (File.Exists(Path.Combine(appDir, "portable.lock")) ||
            File.Exists(Path.Combine(appDir, ".portable")) ||
            File.Exists(Path.Combine(appDir, "portable.marker")))
        {
            return DistributionMode.Portable;
        }

        // 3. Installed marker or known installation directory (%LocalAppData%\Programs\GXBRIEL_VPN)
        var localProgramsDir = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Programs", "GXBRIEL_VPN");
        if (File.Exists(Path.Combine(appDir, "installed.marker")) || 
            appDir.StartsWith(localProgramsDir, StringComparison.OrdinalIgnoreCase))
        {
            return DistributionMode.Installed;
        }

        // 4. Check for Development environment (running from build outputs / source tree)
        if (appDir.Contains(@"bin\Debug", StringComparison.OrdinalIgnoreCase) ||
            appDir.Contains(@"bin/Debug", StringComparison.OrdinalIgnoreCase) ||
            appDir.Contains(@"bin\Release", StringComparison.OrdinalIgnoreCase) ||
            appDir.Contains(@"bin/Release", StringComparison.OrdinalIgnoreCase) ||
            Directory.GetFiles(appDir, "*.sln").Length > 0)
        {
            return DistributionMode.Development;
        }

        return DistributionMode.Installed;
    }
}
