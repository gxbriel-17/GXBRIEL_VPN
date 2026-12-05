using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Windows.IPC;

public sealed class SingleInstanceManager : ISingleInstanceManager
{
    private readonly string _mutexName;
    private readonly string _pipeName;
    private readonly ILogger<SingleInstanceManager>? _logger;

    private Mutex? _mutex;
    private bool _hasHandle;
    private CancellationTokenSource? _serverCts;
    private Task? _serverTask;

    public event Func<IpcMessage, Task<IpcResponse>>? CommandReceived;

    public SingleInstanceManager(string? appIdentifier = null, ILogger<SingleInstanceManager>? logger = null)
    {
        _logger = logger;

        var identity = OperatingSystem.IsWindows()
            ? WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName
            : Environment.UserName;
        var id = appIdentifier ?? "GXBRIEL_VPN";
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{id}_{identity}")))[..12];

        _mutexName = $"Local\\GXBRIEL_VPN_{hash}";
        _pipeName = $"GXBRIEL_VPN_IPC_{hash}";
    }

    public Task<bool> TryAcquireSingleInstanceAsync(CancellationToken ct = default)
    {
        try
        {
            bool createdNew;
            if (OperatingSystem.IsWindows())
            {
                var userSid = WindowsIdentity.GetCurrent().User;
                if (userSid != null)
                {
                    var mutexSecurity = new MutexSecurity();
                    mutexSecurity.AddAccessRule(new MutexAccessRule(
                        userSid,
                        MutexRights.FullControl,
                        AccessControlType.Allow));
                    _mutex = MutexAcl.Create(true, _mutexName, out createdNew, mutexSecurity);
                }
                else
                {
                    _mutex = new Mutex(true, _mutexName, out createdNew);
                }
            }
            else
            {
                _mutex = new Mutex(true, _mutexName, out createdNew);
            }

            if (createdNew)
            {
                _hasHandle = true;
                StartPipeServer();
                return Task.FromResult(true);
            }

            _hasHandle = false;
            return Task.FromResult(false);
        }
        catch (AbandonedMutexException)
        {
            _hasHandle = true;
            StartPipeServer();
            return Task.FromResult(true);
        }
        catch (UnauthorizedAccessException ex)
        {
            // Another instance (likely elevated) holds the mutex with restricted ACL.
            _logger?.LogWarning(ex, "Single-instance mutex owned by another privilege level.");
            _hasHandle = false;
            return Task.FromResult(false);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to check single-instance mutex: {Message}", ex.Message);
            return Task.FromResult(true); // Fallback only on unexpected OS errors
        }
    }

    private void StartPipeServer()
    {
        _serverCts = new CancellationTokenSource();
        _serverTask = Task.Run(() => RunPipeServerAsync(_serverCts.Token), _serverCts.Token);
    }

    public async Task<IpcResponse> SendCommandToExistingInstanceAsync(IpcCommandType command, string? payload = null, CancellationToken ct = default)
    {
        var message = new IpcMessage
        {
            Command = command,
            Payload = payload,
            Timestamp = DateTime.UtcNow,
            SenderPid = Process.GetCurrentProcess().Id
        };

        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMilliseconds(2500));

            await client.ConnectAsync(cts.Token).ConfigureAwait(false);

            var json = JsonSerializer.Serialize(message);
            var bytes = Encoding.UTF8.GetBytes(json);

            var lenBytes = BitConverter.GetBytes(bytes.Length);
            await client.WriteAsync(lenBytes, cts.Token).ConfigureAwait(false);
            await client.WriteAsync(bytes, cts.Token).ConfigureAwait(false);
            await client.FlushAsync(cts.Token).ConfigureAwait(false);

            var respLenBytes = new byte[4];
            await client.ReadExactlyAsync(respLenBytes, cts.Token).ConfigureAwait(false);

            var respLen = BitConverter.ToInt32(respLenBytes, 0);
            if (respLen > 0 && respLen < 1024 * 1024)
            {
                var respBytes = new byte[respLen];
                await client.ReadExactlyAsync(respBytes, cts.Token).ConfigureAwait(false);

                var respJson = Encoding.UTF8.GetString(respBytes);
                var resp = JsonSerializer.Deserialize<IpcResponse>(respJson);
                if (resp != null) return resp;
            }

            return new IpcResponse { Success = true, Message = "Command sent successfully." };
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("Failed to send IPC command to primary instance: {Message}", ex.Message);
            return new IpcResponse { Success = false, Message = ex.Message };
        }
    }

    private NamedPipeServerStream CreatePipeServerStream()
    {
        if (OperatingSystem.IsWindows())
        {
            var userSid = WindowsIdentity.GetCurrent().User;
            if (userSid != null)
            {
                var pipeSecurity = new PipeSecurity();
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    userSid,
                    PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
                    AccessControlType.Allow));
                return NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    0,
                    0,
                    pipeSecurity);
            }
        }

        return new NamedPipeServerStream(
            _pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
    }

    private async Task RunPipeServerAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = CreatePipeServerStream();
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                var accepted = server;
                server = null; // Ownership transferred to client handler task
                _ = Task.Run(() => HandlePipeClientAsync(accepted, ct), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                server?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                server?.Dispose();
                _logger?.LogDebug("IPC Pipe server encountered transient exception: {Message}", ex.Message);
                try { await Task.Delay(100, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task HandlePipeClientAsync(NamedPipeServerStream server, CancellationToken shutdownCt)
    {
        using (server)
        {
            try
            {
                using var clientCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCt);
                clientCts.CancelAfter(TimeSpan.FromSeconds(5));
                var ct = clientCts.Token;

                var lenBytes = new byte[4];
                await server.ReadExactlyAsync(lenBytes, ct).ConfigureAwait(false);

                var reqLen = BitConverter.ToInt32(lenBytes, 0);
                if (reqLen <= 0 || reqLen >= 1024 * 1024)
                    return;

                var reqBytes = new byte[reqLen];
                await server.ReadExactlyAsync(reqBytes, ct).ConfigureAwait(false);

                var reqJson = Encoding.UTF8.GetString(reqBytes);
                var req = JsonSerializer.Deserialize<IpcMessage>(reqJson);

                IpcResponse response;
                try
                {
                    if (req != null && CommandReceived != null)
                        response = await CommandReceived.Invoke(req).ConfigureAwait(false);
                    else
                        response = new IpcResponse { Success = true, Message = "Acknowledged" };
                }
                catch (Exception handlerEx)
                {
                    response = new IpcResponse { Success = false, Message = handlerEx.Message };
                }

                var respJson = JsonSerializer.Serialize(response);
                var respBytes = Encoding.UTF8.GetBytes(respJson);
                var respLenBytes = BitConverter.GetBytes(respBytes.Length);

                await server.WriteAsync(respLenBytes, ct).ConfigureAwait(false);
                await server.WriteAsync(respBytes, ct).ConfigureAwait(false);
                await server.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogDebug("IPC client session ended: {Message}", ex.Message);
            }
        }
    }

    public void Release()
    {
        try
        {
            _serverCts?.Cancel();
            if (_serverTask != null && !_serverTask.IsCompleted)
            {
                try { _serverTask.Wait(500); } catch { }
            }

            _serverCts?.Dispose();
            _serverCts = null;

            if (_hasHandle && _mutex != null)
            {
                _mutex.ReleaseMutex();
                _hasHandle = false;
            }

            _mutex?.Dispose();
            _mutex = null;
        }
        catch
        {
            // Ignore release errors on shutdown
        }
    }

    public void Dispose()
    {
        Release();
    }

    public async ValueTask DisposeAsync()
    {
        _serverCts?.Cancel();
        if (_serverTask != null)
        {
            try
            {
                await _serverTask;
            }
            catch
            {
                // Ignore task cancellation
            }
        }
        Release();
    }
}
