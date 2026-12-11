using System.Net;
using GXBRIEL.VPN.Infrastructure.Health;
using GXBRIEL.VPN.Application.Health;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Tests.Unit;

public class SpeedResponseReaderTests
{
    [Theory]
    [InlineData(403, "application/octet-stream", 100000)]
    [InlineData(200, "application/octet-stream", 512)]
    public async Task ErrorOrTinyResponseIsNotSpeed(int status, string type, int size)
    {
        using var response = new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new ByteArrayContent(new byte[size])
        };
        response.Content.Headers.ContentType = new(type);
        var result = await SpeedResponseReader.ReadAsync(response, TimeSpan.FromSeconds(1));
        Assert.Equal(0, result.CalculatedMbps);
    }

    [Fact]
    public async Task LargeHtmlErrorPageIsNotCountedAsSpeedPayload()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<!doctype html><html><body>" + new string('x', 8192) + "</body></html>")
        };
        var result = await SpeedResponseReader.ReadAsync(response, TimeSpan.FromSeconds(1));
        Assert.Equal(0, result.CalculatedMbps);
        Assert.Equal("UnexpectedPayload:HTML", result.RawSource);
    }

    [Fact]
    public async Task WindowExpiryPreservesRealTransferredBytes()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new PayloadThenStall())
        };
        var result = await SpeedResponseReader.ReadAsync(response, TimeSpan.FromMilliseconds(100));
        Assert.Equal(65536, result.BytesReadExact);
        Assert.True(result.ElapsedSecondsExact >= 0.08);
        Assert.True(result.CalculatedMbps > 0);
    }

    [Fact]
    public async Task UserCancellationDoesNotBecomeSpeedResult()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new PayloadThenStall())
        };
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SpeedResponseReader.ReadAsync(response, TimeSpan.FromSeconds(2), cts.Token));
    }

    [Fact]
    public void AggregateUsesHttpLatencyWithoutAddingTcpPrecheck()
    {
        var result = new HealthAggregator().AggregateSamples("node", [new NodeHealthSample
        {
            NodeId = "node", SampledAt = DateTime.UtcNow, IsSuccess = true,
            HttpLatencyMs = 100, EndpointLatencyMs = 250, TotalLatencyMs = 350
        }]);
        Assert.Equal(100, result.LastRttMs);
        Assert.Equal(100, result.MedianRttMs);
    }

    [Fact]
    public async Task BufferedTailDoesNotFabricateAnInstantaneousSpeedPeak()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new SlowIntervalThenBufferedTail())
        };
        var result = await SpeedResponseReader.ReadAsync(response, TimeSpan.FromSeconds(4));
        Assert.Equal(131072, result.BytesReadExact);
        Assert.InRange(result.CalculatedMbps, 0.1, 2.0);
        Assert.True(result.CalculatedMbps >= result.CalculatedBits / result.ElapsedSecondsExact / 1_000_000.0 - 0.000001);
    }

    [Fact]
    public async Task SocketClosureAfterBytesPreservesSpeedResult()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new PayloadThenDisconnect())
        };
        var result = await SpeedResponseReader.ReadAsync(response, TimeSpan.FromSeconds(2));
        Assert.Equal(65536, result.BytesReadExact);
        Assert.True(result.CalculatedMbps > 0);
    }

    private sealed class PayloadThenDisconnect : MemoryStream
    {
        private bool _sent;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sent)
            {
                _sent = true;
                buffer.Span.Clear();
                return ValueTask.FromResult(buffer.Length);
            }
            throw new IOException("Remote peer closed the connection");
        }
    }

    private sealed class SlowIntervalThenBufferedTail : MemoryStream
    {
        private int _reads;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (++_reads > 2) return 0;
            await Task.Delay(_reads == 1 ? 1100 : 1, cancellationToken);
            buffer.Span.Clear();
            return buffer.Length;
        }
    }

    private sealed class PayloadThenStall : MemoryStream
    {
        private bool _sent;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sent)
            {
                _sent = true;
                buffer.Span.Clear();
                return buffer.Length;
            }
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }
}
