using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Telemetry;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class TrafficTelemetryProviderTests
{
    [Fact]
    public async Task MihomoWebSocketTrafficUpdatesSessionAndLiveRates()
    {
        var controllerPort = GetAvailablePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{controllerPort}/");
        listener.Start();
        using var provider = new TrafficTelemetryProvider();
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            using var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
            var payload = Encoding.UTF8.GetBytes("{\"up\":1024,\"down\":4096,\"upTotal\":2048,\"downTotal\":8192}");
            await socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, true, CancellationToken.None);
            sent.TrySetResult();
            await Task.Delay(250);
        });

        try
        {
            var initial = await provider.GetLiveTrafficSnapshotAsync("mihomo", controllerPort - 2, 10808);
            Assert.True(initial.IsSupported);
            await sent.Task.WaitAsync(TimeSpan.FromSeconds(5));
            TrafficSnapshot? snapshot = null;
            for (var attempt = 0; attempt < 20; attempt++)
            {
                snapshot = await provider.GetLiveTrafficSnapshotAsync("mihomo", controllerPort - 2, 10808);
                if (snapshot.SessionBytesDownloaded == 8192) break;
                await Task.Delay(50);
            }

            Assert.NotNull(snapshot);
            Assert.Equal(8192, snapshot.SessionBytesDownloaded);
            Assert.Equal(2048, snapshot.SessionBytesUploaded);
            Assert.Equal(4096, snapshot.DownlinkBytesPerSec);
            Assert.Equal(1024, snapshot.UplinkBytesPerSec);
        }
        finally
        {
            provider.ResetSession();
            listener.Stop();
        }

        await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static int GetAvailablePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
