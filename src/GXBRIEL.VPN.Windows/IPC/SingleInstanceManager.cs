using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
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

        var user = System.Environment.UserName;
        var id = appIdentifier ?? "GXBRIEL_VPN";
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{id}_{user}")))[..12];

        _mutexName = $"Local\\GXBRIEL_VPN_{hash}";
        _pipeName = $"GXBRIEL_VPN_IPC_{hash}";
    }

    public Task<bool> TryAcquireSingleInstanceAsync(CancellationToken ct = default)
    {
        try
        {
            _mutex = new Mutex(true, _mutexName, out var createdNew);
            if (createdNew)
            {
                _hasHandle = true;
                _serverCts = new CancellationTokenSource();
                _serverTask = Task.Run(() => RunPipeServerAsync(_serverCts.Token), _serverCts.Token);
                return Task.FromResult(true);
            }

            _hasHandle = false;
            return Task.FromResult(false);
        }
        catch (AbandonedMutexException)
        {
            _hasHandle = true;
            _serverCts = new CancellationTokenSource();
            _serverTask = Task.Run(() => RunPipeServerAsync(_serverCts.Token), _serverCts.Token);
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to check single-instance mutex: {Message}", ex.Message);
            return Task.FromResult(true); // Fallback to allowing execution if mutex fails
        }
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
            cts.CancelAfter(TimeSpan.FromMilliseconds(1000));

            await client.ConnectAsync(cts.Token);

            var json = JsonSerializer.Serialize(message);
            var bytes = Encoding.UTF8.GetBytes(json);

            // Write length prefix + body
            var lenBytes = BitConverter.GetBytes(bytes.Length);
            await client.WriteAsync(lenBytes, cts.Token);
            await client.WriteAsync(bytes, cts.Token);
            await client.FlushAsync(cts.Token);

            // Read response
            var respLenBytes = new byte[4];
            var readLen = await client.ReadAsync(respLenBytes, cts.Token);
            if (readLen == 4)
            {
                var respLen = BitConverter.ToInt32(respLenBytes, 0);
                if (respLen > 0 && respLen < 1024 * 1024)
                {
                    var respBytes = new byte[respLen];
                    var totalRead = 0;
                    while (totalRead < respLen)
                    {
                        var r = await client.ReadAsync(respBytes.AsMemory(totalRead, respLen - totalRead), cts.Token);
                        if (r == 0) break;
                        totalRead += r;
                    }

                    var respJson = Encoding.UTF8.GetString(respBytes, 0, totalRead);
                    var resp = JsonSerializer.Deserialize<IpcResponse>(respJson);
                    if (resp != null) return resp;
                }
            }

            return new IpcResponse { Success = true, Message = "Command sent successfully." };
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("Failed to send IPC command to primary instance: {Message}", ex.Message);
            return new IpcResponse { Success = false, Message = ex.Message };
        }
    }

    private async Task RunPipeServerAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct);

                // Read request
                var lenBytes = new byte[4];
                var readLen = await server.ReadAsync(lenBytes, ct);
                if (readLen == 4)
                {
                    var reqLen = BitConverter.ToInt32(lenBytes, 0);
                    if (reqLen > 0 && reqLen < 1024 * 1024)
                    {
                        var reqBytes = new byte[reqLen];
                        var totalRead = 0;
                        while (totalRead < reqLen)
                        {
                            var r = await server.ReadAsync(reqBytes.AsMemory(totalRead, reqLen - totalRead), ct);
                            if (r == 0) break;
                            totalRead += r;
                        }

                        var reqJson = Encoding.UTF8.GetString(reqBytes, 0, totalRead);
                        var req = JsonSerializer.Deserialize<IpcMessage>(reqJson);

                        IpcResponse response;
                        if (req != null && CommandReceived != null)
                        {
                            response = await CommandReceived.Invoke(req);
                        }
                        else
                        {
                            response = new IpcResponse { Success = true, Message = "Acknowledged" };
                        }

                        var respJson = JsonSerializer.Serialize(response);
                        var respBytes = Encoding.UTF8.GetBytes(respJson);
                        var respLenBytes = BitConverter.GetBytes(respBytes.Length);

                        await server.WriteAsync(respLenBytes, ct);
                        await server.WriteAsync(respBytes, ct);
                        await server.FlushAsync(ct);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger?.LogDebug("IPC Pipe server encountered transient exception: {Message}", ex.Message);
                await Task.Delay(100, ct);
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
