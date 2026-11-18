using System.Diagnostics;
using System.Runtime.Versioning;
using GXBRIEL.VPN.Application.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace GXBRIEL.VPN.Windows.Startup;

[SupportedOSPlatform("windows")]
public sealed class WindowsStartupManager : IStartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "GXBRIEL_VPN";

    private readonly ILogger<WindowsStartupManager>? _logger;

    public WindowsStartupManager(ILogger<WindowsStartupManager>? logger = null)
    {
        _logger = logger;
    }

    public bool IsStartupEnabled()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            return key?.GetValue(AppName) != null;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to check Windows startup registry status: {Message}", ex.Message);
            return false;
        }
    }

    public void EnableStartup(bool silent = true)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            var exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrEmpty(exePath))
                return;

            var runValue = silent ? $"\"{exePath}\" --silent" : $"\"{exePath}\"";

            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.SetValue(AppName, runValue, RegistryValueKind.String);
            _logger?.LogInformation("Registered Windows startup: {Command}", runValue);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to enable Windows startup: {Message}", ex.Message);
        }
    }

    public void DisableStartup()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(AppName, false);
            _logger?.LogInformation("Removed Windows startup registration.");
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to disable Windows startup: {Message}", ex.Message);
        }
    }
}
