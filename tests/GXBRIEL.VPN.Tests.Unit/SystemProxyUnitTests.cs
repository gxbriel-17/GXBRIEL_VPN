using FluentAssertions;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Windows.Proxy;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

#pragma warning disable CA1416

public sealed class SystemProxyUnitTests
{
    [Fact]
    public void SystemProxySnapshot_CapturesAndRestores_CorrectProperties()
    {
        var snapshot = new SystemProxySnapshot
        {
            ProxyEnable = true,
            ProxyServer = "127.0.0.1:10809",
            ProxyOverride = "<local>;127.*",
            AutoConfigURL = "http://example.com/proxy.pac",
            CapturedAt = DateTime.UtcNow,
            IsManagedByGxbriel = false
        };

        snapshot.ProxyEnable.Should().BeTrue();
        snapshot.ProxyServer.Should().Be("127.0.0.1:10809");
        snapshot.ProxyOverride.Should().Be("<local>;127.*");
        snapshot.AutoConfigURL.Should().Be("http://example.com/proxy.pac");
    }

    [Fact]
    public async Task SystemProxyModeController_Mode_IsSystemProxy()
    {
        var fakeManager = new FakeSystemProxyManager();
        var controller = new SystemProxyModeController(fakeManager);

        controller.Mode.Should().Be(ConnectionMode.SystemProxy);

        await controller.ApplyRoutingAsync(10809, 10808);
        fakeManager.AppliedPort.Should().Be(10809);

        await controller.RestoreRoutingAsync();
        fakeManager.Restored.Should().BeTrue();
    }

    private sealed class FakeSystemProxyManager : ISystemProxyManager
    {
        public int AppliedPort { get; private set; }
        public bool Restored { get; private set; }

        public Task<SystemProxySnapshot> CaptureSnapshotAsync(CancellationToken ct = default)
        {
            return Task.FromResult(new SystemProxySnapshot { ProxyEnable = false });
        }

        public Task ApplyProxyAsync(int httpPort, int socksPort, string? bypassList = null, CancellationToken ct = default)
        {
            AppliedPort = httpPort;
            Restored = false;
            return Task.CompletedTask;
        }

        public Task RestoreSnapshotAsync(SystemProxySnapshot? snapshot = null, CancellationToken ct = default)
        {
            Restored = true;
            return Task.CompletedTask;
        }

        public Task<bool> DetectAndRecoverStaleProxyAsync(CancellationToken ct = default)
        {
            return Task.FromResult(false);
        }

        public Task NotifyWinINetAsync(CancellationToken ct = default)
        {
            return Task.CompletedTask;
        }
    }
}

#pragma warning restore CA1416
