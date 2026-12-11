using System.Diagnostics;
using GXBRIEL.VPN.Application.Contracts;

namespace GXBRIEL.VPN.Infrastructure.Health;

public static class SpeedResponseReader
{
    public static async Task<SpeedMeasurementDetails> ReadAsync(HttpResponseMessage response,
        TimeSpan duration, CancellationToken ct = default)
    {
        var timestamp = DateTime.UtcNow;
        SpeedMeasurementDetails Invalid(string reason) => new(0, 0, 0, 0, 0, timestamp, reason);
        if (!response.IsSuccessStatusCode)
            return Invalid($"HTTP/{(int)response.StatusCode}");
        if (response.Content.Headers.ContentType?.MediaType?.Equals("text/html", StringComparison.OrdinalIgnoreCase) == true)
            return Invalid("UnexpectedContentType:text/html");

        using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var window = new CancellationTokenSource(duration);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, window.Token);
        var timer = Stopwatch.StartNew();
        var lastSampleAt = TimeSpan.Zero;
        long lastSampleBytes = 0;
        double maxBytesPerSecond = 0;
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        var prefix = new byte[512];
        long bytes = 0;
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, 65536), linked.Token);
                if (read == 0) break;
                if (bytes < prefix.Length)
                    buffer.AsSpan(0, (int)Math.Min(read, prefix.Length - bytes)).CopyTo(prefix.AsSpan((int)bytes));
                bytes += read;

                var elapsed = timer.Elapsed;
                var sampleSeconds = (elapsed - lastSampleAt).TotalSeconds;
                if (sampleSeconds >= 1.0)
                {
                    var sampleBytes = bytes - lastSampleBytes;
                    var bytesPerSecond = sampleBytes / sampleSeconds;
                    if (bytesPerSecond > maxBytesPerSecond)
                    {
                        maxBytesPerSecond = bytesPerSecond;
                    }

                    lastSampleAt = elapsed;
                    lastSampleBytes = bytes;
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Expiring the measurement window or connection timeout is normal; retain the downloaded bytes.
        }
        catch (IOException) when (!ct.IsCancellationRequested && bytes > 0)
        {
            // Connection closed after timeout window; retain the downloaded bytes.
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
        timer.Stop();
        ct.ThrowIfCancellationRequested();
        var prefixText = System.Text.Encoding.ASCII.GetString(prefix, 0, (int)Math.Min(bytes, prefix.Length)).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (prefixText.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) ||
            prefixText.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
            prefixText.StartsWith("<head", StringComparison.OrdinalIgnoreCase) ||
            prefixText.StartsWith("<body", StringComparison.OrdinalIgnoreCase))
            return Invalid("UnexpectedPayload:HTML");
        if (bytes < 4096) return Invalid("InsufficientPayload");

        // Only complete measurement intervals qualify as a peak. A buffered final
        // read lasting a few milliseconds must not dwarf a multi-second download.
        var seconds = Math.Max(0.001, timer.Elapsed.TotalSeconds);
        var measuredBits = Math.Max(maxBytesPerSecond, bytes / seconds) * 8.0;
        return new(bytes, timer.ElapsedTicks, seconds, bytes * 8.0,
            measuredBits / 1_000_000.0, timestamp, $"HTTP/{(int)response.StatusCode}");
    }
}
