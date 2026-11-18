using System.Text;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Integration;

public sealed class SingBoxProtocolCompatibilityIntegrationTests
{
    private readonly SingBoxCoreAdapter _adapter = new();

    private string GetSingBoxBinaryPath()
    {
        var relative = Path.Combine("runtime", "cores", "sing-box", "versions", "1.13.19", "sing-box.exe");
        var full = Path.GetFullPath(relative);
        if (File.Exists(full)) return full;

        // Fallback search in runtime directory
        var runtimeDir = Path.GetFullPath("runtime");
        if (Directory.Exists(runtimeDir))
        {
            var found = Directory.GetFiles(runtimeDir, "sing-box.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (found != null) return found;
        }

        return full;
    }

    [Fact]
    public async Task SingBox_ValidateHysteria2Config_PassesCheckCli()
    {
        var binary = GetSingBoxBinaryPath();
        if (!File.Exists(binary))
        {
            // Skip if sing-box binary not present in CI
            return;
        }

        var hy2Node = new ProxyNode
        {
            Protocol = ProxyProtocol.Hysteria2,
            Address = "1.2.3.4",
            Port = 8443,
            Password = "sample-hy2-password",
            Sni = "hy2.example.com",
            Insecure = true,
            ObfsType = "salamander",
            ObfsPassword = "obfs-sample-pass",
            UpMbps = 100,
            DownMbps = 200,
            Remark = "Test-Hysteria2-Node"
        };
        hy2Node.UpdateFingerprint();

        var configJson = await _adapter.GenerateClientConfigJsonAsync(hy2Node, 10808, 10809);
        var tempFile = Path.Combine(Path.GetTempPath(), $"singbox_hy2_{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(tempFile, configJson, Encoding.UTF8);
            var (isValid, output) = await _adapter.ValidateConfigAsync(binary, tempFile);

            Assert.True(isValid, $"sing-box check failed for Hysteria2 config: {output}");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task SingBox_ValidateTuicConfig_PassesCheckCli()
    {
        var binary = GetSingBoxBinaryPath();
        if (!File.Exists(binary))
        {
            return;
        }

        var tuicNode = new ProxyNode
        {
            Protocol = ProxyProtocol.Tuic,
            Address = "1.2.3.4",
            Port = 8443,
            UserId = "a1b2c3d4-e5f6-7a8b-9c0d-1e2f3a4b5c6d",
            Password = "sample-tuic-password",
            Sni = "tuic.example.com",
            Alpn = "h3",
            CongestionControl = "bbr",
            UdpRelayMode = "native",
            Remark = "Test-TUIC-Node"
        };
        tuicNode.UpdateFingerprint();

        var configJson = await _adapter.GenerateClientConfigJsonAsync(tuicNode, 10808, 10809);
        var tempFile = Path.Combine(Path.GetTempPath(), $"singbox_tuic_{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(tempFile, configJson, Encoding.UTF8);
            var (isValid, output) = await _adapter.ValidateConfigAsync(binary, tempFile);

            Assert.True(isValid, $"sing-box check failed for TUIC config: {output}");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task SingBox_ValidateVlessRealityConfig_PassesCheckCli()
    {
        var binary = GetSingBoxBinaryPath();
        if (!File.Exists(binary))
        {
            return;
        }

        var vlessNode = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Address = "1.2.3.4",
            Port = 443,
            UserId = "a1b2c3d4-e5f6-7a8b-9c0d-1e2f3a4b5c6d",
            Flow = "xtls-rprx-vision",
            Security = SecurityType.Reality,
            Sni = "reality.example.com",
            PublicKey = "0123456789abcdef0123456789abcdef0123456789a",
            ShortId = "12345678",
            FingerprintTls = "chrome",
            Remark = "Test-VLESS-Reality-Node"
        };
        vlessNode.UpdateFingerprint();

        var configJson = await _adapter.GenerateClientConfigJsonAsync(vlessNode, 10808, 10809);
        var tempFile = Path.Combine(Path.GetTempPath(), $"singbox_vless_{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(tempFile, configJson, Encoding.UTF8);
            var (isValid, output) = await _adapter.ValidateConfigAsync(binary, tempFile);

            Assert.True(isValid, $"sing-box check failed for VLESS Reality config: {output}");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task SingBox_ValidateTunConfig_PassesCheckCli()
    {
        var binary = GetSingBoxBinaryPath();
        if (!File.Exists(binary))
        {
            return;
        }

        var hy2Node = new ProxyNode
        {
            Protocol = ProxyProtocol.Hysteria2,
            Address = "1.2.3.4",
            Port = 8443,
            Password = "sample-hy2-password",
            Sni = "hy2.example.com",
            Remark = "Test-Hysteria2-Tun"
        };

        var tunOptions = new TunOptions
        {
            InterfaceName = "wintun",
            Inet4Address = "172.19.0.1/30",
            AutoRoute = true,
            StrictRoute = false,
            Stack = "system",
            Mtu = 1500
        };

        var configJson = await _adapter.GenerateTunConfigJsonAsync(hy2Node, tunOptions);
        var tempFile = Path.Combine(Path.GetTempPath(), $"singbox_tun_{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(tempFile, configJson, Encoding.UTF8);
            var (isValid, output) = await _adapter.ValidateConfigAsync(binary, tempFile);

            Assert.True(isValid, $"sing-box check failed for TUN config: {output}");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}
