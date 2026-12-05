using System.Diagnostics;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Application.Routing;

public class ApplicationDiscoveryService : IApplicationDiscoveryService
{
    private readonly ILogger<ApplicationDiscoveryService> _logger;

    public ApplicationDiscoveryService(ILogger<ApplicationDiscoveryService> logger)
    {
        _logger = logger;
    }

    public Task<IReadOnlyList<DiscoveredApplication>> GetRunningApplicationsAsync(CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<DiscoveredApplication>>(() =>
        {
            var byExe = new Dictionary<string, DiscoveredApplication>(StringComparer.OrdinalIgnoreCase);

            Process[]? processes = null;
            try
            {
                processes = Process.GetProcesses();
                foreach (var proc in processes)
                {
                    if (ct.IsCancellationRequested) break;

                    try
                    {
                        var procName = proc.ProcessName;
                        if (string.IsNullOrWhiteSpace(procName) || IsSystemProcess(procName)) continue;

                        var exeName = $"{procName}.exe";
                        string displayName = proc.MainWindowTitle;
                        string? mainModulePath = null;
                        try { mainModulePath = proc.MainModule?.FileName; } catch { }

                        if (byExe.TryGetValue(exeName, out var existing))
                        {
                            // Upgrade generic process-name title if another process with same exe has an active window title
                            if (string.Equals(existing.DisplayName, procName, StringComparison.OrdinalIgnoreCase)
                                && !string.IsNullOrWhiteSpace(displayName))
                            {
                                existing.DisplayName = displayName;
                            }
                            if (string.IsNullOrWhiteSpace(existing.ExecutablePath) && !string.IsNullOrWhiteSpace(mainModulePath))
                            {
                                existing.ExecutablePath = mainModulePath;
                            }
                            continue;
                        }

                        if (string.IsNullOrWhiteSpace(displayName))
                        {
                            displayName = procName;
                        }

                        byExe[exeName] = new DiscoveredApplication
                        {
                            ExecutableName = exeName,
                            DisplayName = displayName,
                            ExecutablePath = mainModulePath,
                            Category = CategorizeProcess(procName),
                            IsRunning = true
                        };
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to enumerate all running processes for application discovery");
            }
            finally
            {
                if (processes != null)
                {
                    foreach (var p in processes)
                    {
                        try { p.Dispose(); } catch { }
                    }
                }
            }

            return byExe.Values.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        }, ct);
    }

    public Task<IReadOnlyList<DiscoveredApplication>> GetInstalledApplicationsAsync(CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<DiscoveredApplication>>(() =>
        {
            var wellKnownByTitle = GetWellKnownApplicationsAsync(ct).GetAwaiter().GetResult()
                .ToDictionary(w => w.DisplayName, StringComparer.OrdinalIgnoreCase);

            var result = new List<DiscoveredApplication>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var startMenuPaths = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs")
            };

            foreach (var dir in startMenuPaths.Where(Directory.Exists))
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var shortcuts = Directory.GetFiles(dir, "*.lnk", SearchOption.AllDirectories);
                    foreach (var shortcut in shortcuts)
                    {
                        var name = Path.GetFileNameWithoutExtension(shortcut);
                        if (seenNames.Contains(name) || IsSystemShortcut(name)) continue;

                        seenNames.Add(name);
                        var resolvedExe = TryResolveKnownExeName(name, wellKnownByTitle) ?? $"{name}.exe";
                        result.Add(new DiscoveredApplication
                        {
                            DisplayName = name,
                            ExecutableName = resolvedExe,
                            Category = CategorizeShortcut(name),
                            IsRunning = false
                        });
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Error scanning Start menu folder '{Dir}'", dir);
                }
            }

            return result.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        }, ct);
    }

    private static string? TryResolveKnownExeName(string shortcutTitle, IReadOnlyDictionary<string, DiscoveredApplication> wellKnown)
    {
        if (wellKnown.TryGetValue(shortcutTitle, out var exact)) return exact.ExecutableName;
        foreach (var pair in wellKnown)
        {
            if (shortcutTitle.Contains(pair.Key, StringComparison.OrdinalIgnoreCase)
                || pair.Key.Contains(shortcutTitle, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value.ExecutableName;
            }
        }
        return null;
    }

    public Task<IReadOnlyList<DiscoveredApplication>> GetWellKnownApplicationsAsync(CancellationToken ct = default)
    {
        var wellKnown = new List<DiscoveredApplication>
        {
            new() { DisplayName = "Discord", ExecutableName = "Discord.exe", Category = "Social & Messaging" },
            new() { DisplayName = "Telegram Desktop", ExecutableName = "Telegram.exe", Category = "Social & Messaging" },
            new() { DisplayName = "Google Chrome", ExecutableName = "chrome.exe", Category = "Browsers" },
            new() { DisplayName = "Mozilla Firefox", ExecutableName = "firefox.exe", Category = "Browsers" },
            new() { DisplayName = "Microsoft Edge", ExecutableName = "msedge.exe", Category = "Browsers" },
            new() { DisplayName = "Brave Browser", ExecutableName = "brave.exe", Category = "Browsers" },
            new() { DisplayName = "Yandex Browser", ExecutableName = "browser.exe", Category = "Browsers" },
            new() { DisplayName = "Opera Browser", ExecutableName = "opera.exe", Category = "Browsers" },
            new() { DisplayName = "Steam", ExecutableName = "steam.exe", Category = "Gaming" },
            new() { DisplayName = "Epic Games Launcher", ExecutableName = "EpicGamesLauncher.exe", Category = "Gaming" },
            new() { DisplayName = "Spotify", ExecutableName = "Spotify.exe", Category = "Media" },
            new() { DisplayName = "OBS Studio", ExecutableName = "obs64.exe", Category = "Media" },
            new() { DisplayName = "Visual Studio Code", ExecutableName = "Code.exe", Category = "Development" },
            new() { DisplayName = "Git", ExecutableName = "git.exe", Category = "Development" },
            new() { DisplayName = "Docker Desktop", ExecutableName = "Docker Desktop.exe", Category = "Development" },
            new() { DisplayName = "qBittorrent", ExecutableName = "qbittorrent.exe", Category = "Downloads" }
        };

        return Task.FromResult<IReadOnlyList<DiscoveredApplication>>(wellKnown);
    }

    private static bool IsSystemProcess(string name)
    {
        var sys = new[]
        {
            "system", "idle", "registry", "smss", "csrss", "wininit", "services", "lsass",
            "svchost", "fontdrvhost", "dwm", "memory compression", "conhost", "taskhostw",
            "runtimebroker", "sihost", "ctfmon", "searchhost", "shellexperiencehost"
        };
        return sys.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsSystemShortcut(string name)
    {
        var sys = new[] { "uninstall", "documentation", "manual", "help", "website", "readme" };
        return sys.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase));
    }

    private static string CategorizeProcess(string name)
    {
        name = name.ToLowerInvariant();
        if (name.Contains("chrome") || name.Contains("firefox") || name.Contains("edge") || name.Contains("browser"))
            return "Browsers";
        if (name.Contains("discord") || name.Contains("telegram") || name.Contains("slack") || name.Contains("whatsapp"))
            return "Social & Messaging";
        if (name.Contains("steam") || name.Contains("epic") || name.Contains("riot") || name.Contains("game"))
            return "Gaming";
        if (name.Contains("spotify") || name.Contains("vlc") || name.Contains("media"))
            return "Media";
        if (name.Contains("code") || name.Contains("devenv") || name.Contains("rider") || name.Contains("idea") || name.Contains("git"))
            return "Development";

        return "General";
    }

    private static string CategorizeShortcut(string name) => CategorizeProcess(name);
}
