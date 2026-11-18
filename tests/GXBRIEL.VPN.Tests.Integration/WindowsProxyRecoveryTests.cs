using System.Net;
using System.Net.Sockets;
using GXBRIEL.VPN.Windows.Proxy;
using Microsoft.Win32;

namespace GXBRIEL.VPN.Tests.Integration;

#pragma warning disable CA1416
public sealed class WindowsProxyRecoveryTests : IDisposable
{
    private readonly string _key = @"Software\GXBRIEL_VPN\Tests\" + Guid.NewGuid().ToString("N");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gx-proxy-test-" + Guid.NewGuid().ToString("N"));
    private string SnapshotPath => Path.Combine(_dir, "snapshot.json");

    public WindowsProxyRecoveryTests()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(_dir);
        SetProxy(false, null, "<local>");
    }

    [SkippableFact]
    public async Task ApplyRestorePreservesOriginalProxyAndPac()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        SetProxy(true, "corporate.example:3128", "<local>;*.example", "https://example.invalid/proxy.pac");
        var manager = CreateManager();
        await manager.ApplyProxyAsync(ClosedPort(), 10808);
        Assert.True(File.Exists(SnapshotPath));
        await manager.RestoreSnapshotAsync();
        var restored = await manager.CaptureSnapshotAsync();
        Assert.True(restored.ProxyEnable);
        Assert.Equal("corporate.example:3128", restored.ProxyServer);
        Assert.Equal("<local>;*.example", restored.ProxyOverride);
        Assert.Equal("https://example.invalid/proxy.pac", restored.AutoConfigURL);
        Assert.False(File.Exists(SnapshotPath));
    }

    [SkippableFact]
    public async Task DisconnectDoesNotOverwriteAnotherAppsProxy()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var manager = CreateManager();
        await manager.ApplyProxyAsync(ClosedPort(), 10808);
        SetProxy(true, "127.0.0.1:10809", "other-app");
        await manager.RestoreSnapshotAsync();
        var current = await manager.CaptureSnapshotAsync();
        Assert.True(current.ProxyEnable);
        Assert.Equal("127.0.0.1:10809", current.ProxyServer);
        Assert.Equal("other-app", current.ProxyOverride);
        Assert.False(File.Exists(SnapshotPath));
    }

    [SkippableFact]
    public async Task NewInstanceRecoversOurDeadProxyAfterCrash()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        await CreateManager().ApplyProxyAsync(ClosedPort(), 10808);
        var restarted = CreateManager();
        Assert.True(await restarted.DetectAndRecoverStaleProxyAsync());
        Assert.False((await restarted.CaptureSnapshotAsync()).ProxyEnable);
        Assert.False(File.Exists(SnapshotPath));
    }

    [SkippableFact]
    public async Task StaleProxyRecoveryIgnoresUnownedLocalProxy()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var port = ClosedPort();
        SetProxy(true, $"127.0.0.1:{port}", "other-app");
        var manager = CreateManager();
        Assert.False(await manager.DetectAndRecoverStaleProxyAsync());
        Assert.True((await manager.CaptureSnapshotAsync()).ProxyEnable);
    }

    [SkippableFact]
    public async Task SecondConnectionCapturesNewOriginalSettings()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var manager = CreateManager();
        await manager.ApplyProxyAsync(ClosedPort(), 10808);
        await manager.RestoreSnapshotAsync();
        SetProxy(true, "new.example:8080", "new-bypass");
        await manager.ApplyProxyAsync(ClosedPort(), 10808);
        await manager.RestoreSnapshotAsync();
        Assert.Equal("new.example:8080", (await manager.CaptureSnapshotAsync()).ProxyServer);
    }

    [SkippableFact]
    public async Task SnapshotWriteFailureLeavesRegistryUntouched()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var manager = new SystemProxyManager(settingsKey: _key, snapshotPath: _dir);
        var error = await Record.ExceptionAsync(() => manager.ApplyProxyAsync(ClosedPort(), 10808));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        Assert.False((await manager.CaptureSnapshotAsync()).ProxyEnable);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [SkippableFact]
    public async Task CancelledApplyDoesNotChangeSettings()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var manager = CreateManager();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => manager.ApplyProxyAsync(10809, 10808, ct: cts.Token));
        Assert.False((await manager.CaptureSnapshotAsync()).ProxyEnable);
        Assert.False(File.Exists(SnapshotPath));
    }

    private SystemProxyManager CreateManager() => new(settingsKey: _key, snapshotPath: SnapshotPath);

    private void SetProxy(bool enabled, string? server, string bypass, string? pac = null)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_key);
        key.SetValue("ProxyEnable", enabled ? 1 : 0);
        key.SetValue("ProxyOverride", bypass);
        if (server != null) key.SetValue("ProxyServer", server);
        if (pac != null) key.SetValue("AutoConfigURL", pac);
    }

    private static int ClosedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows()) return;
        Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }
}
#pragma warning restore CA1416
