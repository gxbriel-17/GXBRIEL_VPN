using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace GXBRIEL.VPN.Setup;

public class Program : System.Windows.Application
{
    private static bool _silent = false;
    private static bool _noLaunch = false;
    private static bool _noDesktopShortcut = false;
    private static string? _customTarget = null;
    private static string _version = typeof(Program).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.15.5";

    [STAThread]
    public static int Main(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i].ToLowerInvariant();
            if (arg is "--silent" or "/s" or "-s" or "/silent" or "-silent") _silent = true;
            else if (arg is "--no-launch" or "/nolaunch") _noLaunch = true;
            else if (arg is "--no-desktop-shortcut") _noDesktopShortcut = true;
            else if ((arg is "--target" or "-t") && i + 1 < args.Length) _customTarget = args[++i];
            else if (arg is "--version" && i + 1 < args.Length) _version = args[++i];
        }

        if (_silent)
        {
            var success = PerformInstallAsync(null, null).GetAwaiter().GetResult();
            return success ? 0 : 1;
        }

        var app = new Program();
        var window = new InstallerWindow();
        app.Run(window);
        return window.ExitCode;
    }

    public static async Task<bool> PerformInstallAsync(Action<int>? onProgress, Action<string>? onStatus)
    {
        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var targetDir = Path.GetFullPath(_customTarget ?? Path.Combine(localAppData, "Programs", "GXBRIEL_VPN"));
            var dataDir = Path.Combine(localAppData, "GXBRIEL_VPN", "data");

            onStatus?.Invoke("Closing running instances in the installation folder...");
            onProgress?.Invoke(10);
            KillRunningProcesses(targetDir);

            Directory.CreateDirectory(targetDir);
            Directory.CreateDirectory(dataDir);

            onStatus?.Invoke("Extracting application binaries...");
            onProgress?.Invoke(25);

            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var payloadFound = false;

            // 1. Check embedded resource
            var asm = Assembly.GetExecutingAssembly();
            var resourceName = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase));
            if (resourceName != null)
            {
                using var stream = asm.GetManifestResourceStream(resourceName);
                if (stream != null)
                {
                    using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                    ExtractZipWithRetry(zip, targetDir);
                    payloadFound = true;
                }
            }

            // 2. Check adjacent zip archive
            if (!payloadFound)
            {
                var zipFiles = Directory.GetFiles(baseDir, "*.zip", SearchOption.TopDirectoryOnly)
                    .Concat(Directory.GetFiles(Directory.GetCurrentDirectory(), "*.zip", SearchOption.TopDirectoryOnly))
                    .Distinct();

                foreach (var z in zipFiles)
                {
                    if (z.Contains("portable", StringComparison.OrdinalIgnoreCase) ||
                        z.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
                        z.Contains("payload", StringComparison.OrdinalIgnoreCase) ||
                        z.Contains("GXBRIEL", StringComparison.OrdinalIgnoreCase))
                    {
                        using var zip = ZipFile.OpenRead(z);
                        ExtractZipWithRetry(zip, targetDir);
                        payloadFound = true;
                        break;
                    }
                }
            }

            // 3. Check adjacent GXBRIEL_VPN folder
            if (!payloadFound)
            {
                var adjacentDir = Path.Combine(baseDir, "GXBRIEL_VPN");
                if (Directory.Exists(adjacentDir))
                {
                    CopyDirectory(adjacentDir, targetDir);
                    payloadFound = true;
                }
            }

            if (!payloadFound)
            {
                // Last fallback: copy from current baseDir itself if GXBRIEL.VPN.App.exe exists
                if (File.Exists(Path.Combine(baseDir, "GXBRIEL.VPN.App.exe")))
                {
                    CopyDirectory(baseDir, targetDir);
                    payloadFound = true;
                }
                else
                {
                    throw new FileNotFoundException("Setup payload archive or binary folder could not be located.");
                }
            }

            // Place installed.marker to lock Installed mode
            File.WriteAllText(Path.Combine(targetDir, "installed.marker"), "INSTALLED");

            // Delete portable.lock if present in target
            var portLock = Path.Combine(targetDir, "portable.lock");
            if (File.Exists(portLock)) File.Delete(portLock);

            onStatus?.Invoke("Verifying installed network components...");
            onProgress?.Invoke(58);
            ValidateInstalledPayload(targetDir);

            onStatus?.Invoke("Registering Windows shortcuts & uninstaller...");
            onProgress?.Invoke(70);

            // Register in HKCU Uninstall
            RegisterUninstaller(targetDir, _version);

            // Create Shortcuts
            CreateShortcuts(targetDir, !_noDesktopShortcut);

            onProgress?.Invoke(90);
            onStatus?.Invoke("Finishing installation...");

            // Launch application unless --no-launch
            if (!_noLaunch)
            {
                var mainExe = ResolveMainExe(targetDir);
                if (File.Exists(mainExe))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = mainExe,
                        WorkingDirectory = targetDir,
                        UseShellExecute = true
                    });
                }
            }

            onProgress?.Invoke(100);
            onStatus?.Invoke("Installation completed successfully!");
            await Task.Delay(400);
            return true;
        }
        catch (Exception ex)
        {
            try
            {
                var logPath = Path.Combine(Path.GetTempPath(), "gxbriel_setup_error.log");
                File.AppendAllText(logPath, $"[{DateTime.UtcNow:O}] Setup Exception: {ex}\n");
                Console.Error.WriteLine($"[Setup Error] {ex}");
            }
            catch { }
            onStatus?.Invoke($"Installation failed: {ex.Message}");
            return false;
        }
    }

    private static void KillRunningProcesses(string targetDir)
    {
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDir)) + Path.DirectorySeparatorChar;
        var procNames = new[] { "GXBRIEL_VPN", "GXBRIEL.VPN.App", "GXBRIEL.VPN.Updater", "xray", "sing-box", "mihomo" };
        foreach (var name in procNames)
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    using (p)
                    {
                        try
                        {
                            var isApplication = name is "GXBRIEL_VPN" or "GXBRIEL.VPN.App";
                            string? path = null;
                            try { path = p.MainModule?.FileName; } catch { }
                            var belongsToInstall = path != null &&
                                Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

                            // MainModule can be inaccessible for a same-user WPF process on Windows.
                            // During an install, close the product UI by its unique process name even
                            // when Windows does not disclose its executable path. Core processes remain
                            // path-scoped so an unrelated Xray/sing-box instance is never terminated.
                            if (!belongsToInstall && !(isApplication && path == null)) continue;

                            if (isApplication)
                            {
                                if (p.CloseMainWindow() && p.WaitForExit(5000)) continue;
                            }
                            p.Kill();
                            if (!p.WaitForExit(5000) && belongsToInstall)
                            {
                                throw new IOException($"Could not stop '{name}' from the install directory: {path}");
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }
    }

    private static void ValidateInstalledPayload(string targetDir)
    {
        var checks = new[]
        {
            CreateFileCheck("Application", ResolveMainExe(targetDir), required: true),
            CreateExecutableCheck("Xray core", Path.Combine(targetDir, "runtime", "cores", "xray", "versions", "26.7.28", "xray.exe"), "version", required: true),
            CreateExecutableCheck("sing-box core", Path.Combine(targetDir, "runtime", "cores", "sing-box", "versions", "1.13.19", "sing-box.exe"), "version", required: true),
            CreateFileCheck("geoip.dat", Path.Combine(targetDir, "runtime", "resources", "geoip.dat"), required: true),
            CreateFileCheck("geosite.dat", Path.Combine(targetDir, "runtime", "resources", "geosite.dat"), required: true),
            CreateFileCheck("Country.mmdb", Path.Combine(targetDir, "runtime", "resources", "Country.mmdb"), required: true),
            CreateFileCheck("Tor core", ResolveTorExe(targetDir), required: false),
        };

        var reportPath = Path.Combine(targetDir, "install-health.json");
        var report = new
        {
            checkedAtUtc = DateTime.UtcNow,
            installLocation = targetDir,
            checks
        };
        File.WriteAllText(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

        var failures = checks
            .Where(c => c.Required && (!c.Exists || c.LaunchOk == false))
            .Select(c => $"{c.Name}: {c.Message}")
            .ToArray();

        if (failures.Length > 0)
        {
            throw new InvalidOperationException(
                "Installed payload verification failed. " +
                "A security product or Windows policy may have blocked/quarantined a required component. " +
                $"Details: {string.Join("; ", failures)}. Report: {reportPath}");
        }
    }

    private static InstallCheckResult CreateFileCheck(string name, string path, bool required)
    {
        var exists = File.Exists(path);
        return new InstallCheckResult
        {
            Name = name,
            Path = path,
            Required = required,
            Exists = exists,
            LaunchOk = null,
            Message = exists ? "OK" : "File is missing"
        };
    }

    private static InstallCheckResult CreateExecutableCheck(string name, string path, string arguments, bool required)
    {
        var check = CreateFileCheck(name, path, required);
        if (!check.Exists)
        {
            check.LaunchOk = false;
            return check;
        }

        try
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = path,
                Arguments = arguments,
                WorkingDirectory = Path.GetDirectoryName(path) ?? AppDomain.CurrentDomain.BaseDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            process.Start();
            if (!process.WaitForExit(5000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                check.LaunchOk = false;
                check.Message = "Version check timed out";
                return check;
            }

            var output = (process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd()).Trim();
            check.LaunchOk = process.ExitCode == 0;
            check.Message = process.ExitCode == 0
                ? FirstLineOrOk(output)
                : $"Version check failed with exit code {process.ExitCode}: {FirstLineOrOk(output)}";
            return check;
        }
        catch (Exception ex)
        {
            check.LaunchOk = false;
            check.Message = $"Cannot start executable: {ex.Message}";
            return check;
        }
    }

    private static string FirstLineOrOk(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "OK";
        return text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "OK";
    }

    private static string ResolveTorExe(string targetDir)
    {
        var candidates = new[]
        {
            Path.Combine(targetDir, "runtime", "tor", "tor", "tor.exe"),
            Path.Combine(targetDir, "runtime", "cores", "tor", "versions", "0.4.9.13", "tor", "tor.exe"),
        };

        return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
    }

    private static void ExtractZipWithRetry(ZipArchive zip, string destinationDir)
    {
        var canonicalDest = Path.GetFullPath(destinationDir);
        if (!canonicalDest.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            canonicalDest += Path.DirectorySeparatorChar;

        foreach (var entry in zip.Entries)
        {
            var destPath = Path.GetFullPath(Path.Combine(destinationDir, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!destPath.StartsWith(canonicalDest, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Zip Slip entry detected: {entry.FullName}");
            }

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\') || string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }

            var parent = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            var attempts = 0;
            Exception? lastEx = null;
            while (attempts < 5)
            {
                try
                {
                    entry.ExtractToFile(destPath, overwrite: true);
                    lastEx = null;
                    break;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    attempts++;
                    Thread.Sleep(200);
                }
            }

            if (lastEx != null)
            {
                throw new IOException($"Failed to extract '{entry.FullName}' to '{destPath}': {lastEx.Message}", lastEx);
            }
        }
    }

    private static void CopyDirectory(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("GXBRIEL_VPN-Setup.exe", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("setup", StringComparison.OrdinalIgnoreCase))
            {
                continue; // Do not copy installer into installed folder
            }

            File.Copy(file, Path.Combine(targetDir, name), overwrite: true);
        }

        foreach (var dir in Directory.GetDirectories(sourceDir))
        {
            var dirName = Path.GetFileName(dir);
            CopyDirectory(dir, Path.Combine(targetDir, dirName));
        }
    }

    private static void RegisterUninstaller(string targetDir, string version)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\GXBRIEL_VPN");
            if (key != null)
            {
                var mainExe = ResolveMainExe(targetDir);
                var uninstallPs1 = Path.Combine(targetDir, "uninstall.ps1");
                var uninstallCmd = $"powershell.exe -ExecutionPolicy Bypass -File \"{uninstallPs1}\"";

                key.SetValue("DisplayName", "GXBRIEL_VPN");
                key.SetValue("DisplayVersion", version);
                key.SetValue("Publisher", "GXBRIEL");
                key.SetValue("DisplayIcon", mainExe);
                key.SetValue("InstallLocation", targetDir);
                key.SetValue("UninstallString", uninstallCmd);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("EstimatedSize", 160000, RegistryValueKind.DWord);
            }
        }
        catch { }
    }

    private static void CreateShortcuts(string targetDir, bool createDesktop)
    {
        try
        {
            var mainExe = ResolveMainExe(targetDir);
            if (!File.Exists(mainExe)) return;

            var startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs");
            Directory.CreateDirectory(startMenuDir);
            var startMenuLink = Path.Combine(startMenuDir, "GXBRIEL_VPN.lnk");
            CreateShortcutFile(startMenuLink, mainExe, targetDir, "GXBRIEL_VPN — Next-Generation Proxy & VPN Automation Client");

            if (createDesktop)
            {
                var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                var desktopLink = Path.Combine(desktopDir, "GXBRIEL_VPN.lnk");
                CreateShortcutFile(desktopLink, mainExe, targetDir, "GXBRIEL_VPN");
            }
        }
        catch { }
    }

    private static void CreateShortcutFile(string shortcutPath, string targetPath, string workingDir, string description)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = workingDir;
            shortcut.Description = description;
            shortcut.Save();
        }
        catch { }
    }

    private static string ResolveMainExe(string directory)
    {
        var primary = Path.Combine(directory, "GXBRIEL_VPN.exe");
        if (File.Exists(primary)) return primary;

        var legacy = Path.Combine(directory, "GXBRIEL.VPN.App.exe");
        if (File.Exists(legacy)) return legacy;

        return primary;
    }

    private sealed class InstallCheckResult
    {
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public bool Required { get; set; }
        public bool Exists { get; set; }
        public bool? LaunchOk { get; set; }
        public string Message { get; set; } = string.Empty;
    }
}

public class InstallerWindow : Window
{
    public int ExitCode { get; private set; } = 0;
    private readonly ProgressBar _progressBar;
    private readonly TextBlock _statusText;

    public InstallerWindow()
    {
        Title = "GXBRIEL_VPN Setup";
        Width = 480;
        Height = 240;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x14));
        Foreground = new SolidColorBrush(Color.FromRgb(0xEC, 0xEC, 0xF1));
        FontFamily = new FontFamily("Segoe UI");

        var root = new Grid { Margin = new Thickness(24) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new TextBlock
        {
            Text = "Installing GXBRIEL_VPN",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA)),
            Margin = new Thickness(0, 0, 0, 6)
        };
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var subHeader = new TextBlock
        {
            Text = "Deploying Windows application, network cores and smart routing...",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)),
            Margin = new Thickness(0, 0, 0, 16)
        };
        Grid.SetRow(subHeader, 1);
        root.Children.Add(subHeader);

        _progressBar = new ProgressBar
        {
            Height = 8,
            Foreground = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)),
            Background = new SolidColorBrush(Color.FromRgb(0x27, 0x27, 0x2A)),
            BorderThickness = new Thickness(0),
            Minimum = 0,
            Maximum = 100,
            Value = 5,
            Margin = new Thickness(0, 0, 0, 12)
        };
        Grid.SetRow(_progressBar, 2);
        root.Children.Add(_progressBar);

        _statusText = new TextBlock
        {
            Text = "Initializing...",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8))
        };
        Grid.SetRow(_statusText, 3);
        root.Children.Add(_statusText);

        Content = root;
        Loaded += OnWindowLoaded;
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        var success = await Program.PerformInstallAsync(
            progress => Dispatcher.Invoke(() => _progressBar.Value = progress),
            status => Dispatcher.Invoke(() => _statusText.Text = status)
        );

        ExitCode = success ? 0 : 1;
        await Task.Delay(600);
        Close();
    }
}
