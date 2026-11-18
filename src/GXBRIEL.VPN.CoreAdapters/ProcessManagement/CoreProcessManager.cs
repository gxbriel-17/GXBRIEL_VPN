using System.Diagnostics;
using System.Text;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Windows.JobObjects;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.CoreAdapters.ProcessManagement;

public sealed class CoreProcessManager : ICoreProcessManager
{
    private readonly ILogger<CoreProcessManager>? _logger;
    private readonly WindowsJobObject? _jobObject;
    private Process? _process;
    private readonly object _lock = new();
    private bool _disposed;

    public bool IsRunning => _process is { HasExited: false };
    public int? ProcessId => _process is { HasExited: false } ? _process.Id : null;
    public string? CurrentCoreId { get; private set; }
    public string? CurrentConfigPath { get; private set; }

    public event EventHandler<int>? ProcessExited;
    public event Action<string>? LogReceived;

    public CoreProcessManager(ILogger<CoreProcessManager>? logger = null)
    {
        _logger = logger;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                _jobObject = new WindowsJobObject();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Could not initialize Windows Job Object. Continuing without job management.");
            }
        }
    }

    public Task<bool> StartAsync(string coreId, string binaryPath, string runArguments, string workingDirectory, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (IsRunning)
            {
                _logger?.LogWarning("Attempted to start core {CoreId}, but process is already running.", coreId);
                return Task.FromResult(false);
            }

            if (!File.Exists(binaryPath))
            {
                _logger?.LogError("Core executable not found at: {BinaryPath}", binaryPath);
                return Task.FromResult(false);
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = binaryPath,
                Arguments = runArguments,
                WorkingDirectory = string.IsNullOrEmpty(workingDirectory) ? Path.GetDirectoryName(binaryPath) ?? string.Empty : workingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            // Set core asset path environment variable
            var assetDir = Path.GetDirectoryName(binaryPath);
            if (!string.IsNullOrEmpty(assetDir))
            {
                startInfo.Environment["XRAY_LOCATION_ASSET"] = assetDir;
                startInfo.Environment["V2RAY_LOCATION_ASSET"] = assetDir;
            }

            var process = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };

            void OnDataReceived(object? sender, DataReceivedEventArgs e)
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    LogReceived?.Invoke(e.Data);
                }
            }

            process.OutputDataReceived += (s, e) => OnDataReceived(s, e);
            process.ErrorDataReceived += (s, e) => OnDataReceived(s, e);

            process.Exited += (s, e) =>
            {
                var exitCode = -1;
                try
                {
                    if (process.HasExited) exitCode = process.ExitCode;
                }
                catch { }

                _logger?.LogInformation("Core process {CoreId} exited with code {ExitCode}.", coreId, exitCode);
                ProcessExited?.Invoke(this, exitCode);
            };

            try
            {
                if (!process.Start())
                {
                    _logger?.LogError("Failed to start core process: {BinaryPath}", binaryPath);
                    return Task.FromResult(false);
                }

                if (OperatingSystem.IsWindows())
                {
                    _jobObject?.AssignProcess(process);
                }
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                _process = process;
                CurrentCoreId = coreId;
                _logger?.LogInformation("Core {CoreId} process started successfully with PID {ProcessId}.", coreId, process.Id);
                return Task.FromResult(true);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Exception starting core {CoreId} from {BinaryPath}", coreId, binaryPath);
                return Task.FromResult(false);
            }
        }
    }

    public async Task StopAsync(int timeoutMs = 3000, CancellationToken ct = default)
    {
        Process? procToStop = null;
        lock (_lock)
        {
            procToStop = _process;
            _process = null;
            CurrentCoreId = null;
            CurrentConfigPath = null;
        }

        if (procToStop == null) return;

        try
        {
            if (!procToStop.HasExited)
            {
                _logger?.LogInformation("Stopping core process PID {ProcessId}...", procToStop.Id);
                procToStop.Kill(entireProcessTree: true);

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeoutMs);

                try
                {
                    await procToStop.WaitForExitAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    _logger?.LogWarning("Core process PID {ProcessId} did not exit within timeout.", procToStop.Id);
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error while stopping core process.");
        }
        finally
        {
            procToStop.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(1000);
        Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            _process?.Kill(entireProcessTree: true);
            _process?.Dispose();
        }
        catch { }

        if (OperatingSystem.IsWindows())
        {
            _jobObject?.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}
