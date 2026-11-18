using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class PhysicalNetworkDiagnostic
{
    private readonly ITestOutputHelper _output;

    public PhysicalNetworkDiagnostic(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact(Skip = "Live host network diagnostic; run manually when investigating local DNS/proxy/network issues.")]
    public async Task Run_Complete_Eternity_Physical_Network_Audit()
    {
        const string url = "https://raw.githubusercontent.com/VpnforWindowsSub/configs/refs/heads/master/Eternity";
        var uri = new Uri(url);
        var host = uri.Host;
        var port = uri.Port > 0 ? uri.Port : 443;

        _output.WriteLine("=================================================================");
        _output.WriteLine("PHYSICAL SUBSCRIPTION FETCH A/B DIAGNOSTIC (LIVE HOST ENVIRONMENT)");
        _output.WriteLine("=================================================================");
        _output.WriteLine($"Target URL:  {url}");
        _output.WriteLine($"Host:        {host}");
        _output.WriteLine($"Port:        {port}");
        _output.WriteLine($"Local Time:  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        _output.WriteLine("");

        // 1. DNS Resolution
        _output.WriteLine("--- 1. DNS RESOLUTION (HOST RESOLVER) ---");
        IPAddress[] addresses = Array.Empty<IPAddress>();
        var swDns = Stopwatch.StartNew();
        try
        {
            addresses = await Dns.GetHostAddressesAsync(host);
            swDns.Stop();
            _output.WriteLine($"DNS Status: SUCCESS in {swDns.ElapsedMilliseconds} ms");
            foreach (var ip in addresses)
            {
                _output.WriteLine($" - IP ({ip.AddressFamily}): {ip}");
            }
        }
        catch (Exception ex)
        {
            swDns.Stop();
            _output.WriteLine($"DNS Status: FAILED in {swDns.ElapsedMilliseconds} ms - {ex.GetType().Name}: {ex.Message}");
        }
        _output.WriteLine("");

        // 2. TCP Connect (Direct)
        _output.WriteLine("--- 2. TCP DIRECT CONNECT TEST (EACH RESOLVED IP) ---");
        foreach (var ip in addresses)
        {
            using var tcp = new TcpClient();
            var swTcp = Stopwatch.StartNew();
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                await tcp.ConnectAsync(ip, port, cts.Token);
                swTcp.Stop();
                _output.WriteLine($"TCP to [{ip}]:{port} -> CONNECTED in {swTcp.ElapsedMilliseconds} ms (Local Port: {((IPEndPoint)tcp.Client.LocalEndPoint!).Port})");
            }
            catch (Exception ex)
            {
                swTcp.Stop();
                _output.WriteLine($"TCP to [{ip}]:{port} -> FAILED in {swTcp.ElapsedMilliseconds} ms: {ex.GetType().Name} - {ex.Message}");
            }
        }
        _output.WriteLine("");

        // 3. TLS Handshake & Certificate Verification (Direct)
        _output.WriteLine("--- 3. TLS 1.2/1.3 HANDSHAKE & CERTIFICATE VALIDATION (DIRECT) ---");
        if (addresses.Length > 0)
        {
            var targetIp = addresses[0];
            using var tcp = new TcpClient();
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await tcp.ConnectAsync(targetIp, port, cts.Token);
                using var sslStream = new SslStream(tcp.GetStream(), false, (sender, cert, chain, errors) =>
                {
                    _output.WriteLine($" Certificate Subject: {cert?.Subject}");
                    _output.WriteLine($" Certificate Issuer:  {cert?.Issuer}");
                    _output.WriteLine($" SslPolicyErrors:     {errors}");
                    return true;
                });

                var swTls = Stopwatch.StartNew();
                await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                }, cts.Token);
                swTls.Stop();
                _output.WriteLine($"TLS Handshake: SUCCESS in {swTls.ElapsedMilliseconds} ms (Protocol: {sslStream.SslProtocol}, Cipher: {sslStream.CipherAlgorithm})");
            }
            catch (Exception ex)
            {
                _output.WriteLine($"TLS Handshake: FAILED: {ex.GetType().Name} - {ex.Message}");
            }
        }
        _output.WriteLine("");

        // 4. HTTP Direct Request via SocketsHttpHandler (No proxy)
        _output.WriteLine("--- 4. HTTP DIRECT FETCH (SocketsHttpHandler - UseProxy=false) ---");
        try
        {
            var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                Proxy = null,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                AutomaticDecompression = DecompressionMethods.All,
                SslOptions = new SslClientAuthenticationOptions
                {
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                }
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "GXBRIEL_VPN/0.18.0-beta.1 (Windows NT 10.0; Win64; x64)");
            req.Headers.Accept.ParseAdd("*/*");

            var swHttp = Stopwatch.StartNew();
            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            swHttp.Stop();
            var content = await res.Content.ReadAsStringAsync();
            _output.WriteLine($"HTTP Status: {(int)res.StatusCode} {res.StatusCode}");
            _output.WriteLine($"Bytes Received: {content.Length}");
            _output.WriteLine($"Elapsed: {swHttp.ElapsedMilliseconds} ms");
            _output.WriteLine($"Content Head: {(content.Length > 100 ? content[..100] : content)}");
        }
        catch (Exception ex)
        {
            _output.WriteLine($"HTTP Direct Request: FAILED (HttpStatusCode: null)");
            _output.WriteLine($" Exception: {ex.GetType().FullName} - {ex.Message}");
            if (ex.InnerException != null)
            {
                _output.WriteLine($" Inner:     {ex.InnerException.GetType().FullName} - {ex.InnerException.Message}");
            }
        }

        // 5. System Default WebClient / HttpClient (Inheriting WinINet System Proxy if active)
        _output.WriteLine("");
        _output.WriteLine("--- 5. SYSTEM PROXY INHERITANCE TEST (HttpClient with Default Proxy) ---");
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "v2rayN/6.45");
            var swSys = Stopwatch.StartNew();
            var content = await client.GetStringAsync(url);
            swSys.Stop();
            _output.WriteLine($"System Proxy Path: SUCCESS in {swSys.ElapsedMilliseconds} ms ({content.Length} bytes)");
        }
        catch (Exception ex)
        {
            _output.WriteLine($"System Proxy Path: FAILED (HttpStatusCode: null) - {ex.GetType().Name}: {ex.Message}");
        }
        _output.WriteLine("=================================================================");
    }
}
