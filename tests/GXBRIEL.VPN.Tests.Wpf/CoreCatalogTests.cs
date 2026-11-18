using System.Reflection;
using System.IO;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.App.ViewModels;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class CoreCatalogTests
{
    [Fact]
    public Task BatchUpdateContinuesAfterFailureAndShowsEachReason() => WpfHost.RunAsync(async () =>
    {
        var file = Path.GetTempFileName();
        try
        {
            var model = PresentationFixture.CreateModel();
            var manager = DispatchProxy.Create<ICorePackageManager, ProbeStub>();
            var calls = new List<string>();
            var metadata = new[] {
                new CorePackageMetadata { CoreId = "xray", DisplayName = "Xray", CurrentExecutablePath = file },
                new CorePackageMetadata { CoreId = "sing-box", DisplayName = "sing-box", CurrentExecutablePath = file }
            };
            ((ProbeStub)(object)manager).Handler = (method, args) => method.Name switch
            {
                "GetAllPackageMetadataAsync" => Task.FromResult<IReadOnlyList<CorePackageMetadata>>(metadata),
                "GetPackageMetadataAsync" => Task.FromResult<CorePackageMetadata?>(metadata[1]),
                "InstallOrUpdateAsync" => Install((string)args![0]!),
                _ => throw new InvalidOperationException(method.Name)
            };
            Task<bool> Install(string id)
            {
                calls.Add(id);
                return id == "xray" ? Task.FromException<bool>(new InvalidOperationException("Invalid JSON response")) : Task.FromResult(true);
            }
            PresentationFixture.Set(model, "_packageManager", manager);
            // The visible catalog is empty: filtering must not hide installed packages from updates.
            await model.UpdateInstalledCoresAsync();
            Assert.Equal(new[] { "xray", "sing-box" }, calls);
            Assert.Contains("Invalid JSON response", model.CoreMaintenanceStatusText);
            Assert.Contains("sing-box: установлено", model.CoreMaintenanceStatusText);
            Assert.False(model.IsCoreMaintenanceRunning);
        }
        finally { File.Delete(file); }
    });

    [Fact]
    public void V2FlyHasLaunchActionsButExperimentalCoresAreNotUsable()
    {
        Assert.True(new CorePackageItemViewModel(new() { CoreId = "v2fly" }).HasAdapter);
        var experimental = new CorePackageItemViewModel(new() { CoreId = "mihomo", State = CoreInstallState.Staged });
        Assert.False(experimental.HasAdapter);
        Assert.False(experimental.IsUsable);
        Assert.Contains("без адаптера", experimental.StatusText);
    }

    [Fact]
    public Task DownloadWithoutAdapterNeverValidatesExecutesOrPromotesTheBinary() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        var manager = DispatchProxy.Create<ICorePackageManager, ProbeStub>();
        var calls = new List<string>();
        ((ProbeStub)(object)manager).Handler = (method, _) =>
        {
            calls.Add(method.Name);
            return method.Name switch
            {
                "DownloadCandidateAsync" => Task.FromResult<CorePackageMetadata?>(new() { CoreId = "mihomo", State = CoreInstallState.CandidateInvalid }),
                "GetAllPackageMetadataAsync" => Task.FromResult<IReadOnlyList<CorePackageMetadata>>(Array.Empty<CorePackageMetadata>()),
                _ => throw new InvalidOperationException("Unexpected operation: " + method.Name)
            };
        };
        PresentationFixture.Set(model, "_packageManager", manager);
        await model.DownloadCorePackageAsync(new(new() { CoreId = "mihomo", DisplayName = "Mihomo" }));
        Assert.Equal(new[] { "DownloadCandidateAsync", "GetAllPackageMetadataAsync" }, calls);
        Assert.False(model.IsCoreMaintenanceRunning);
    });
}
