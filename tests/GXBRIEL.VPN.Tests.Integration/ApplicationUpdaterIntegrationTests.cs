using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Updates;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Infrastructure.Database;
using GXBRIEL.VPN.Infrastructure.Environment;
using GXBRIEL.VPN.Windows.IPC;
using Xunit;

namespace GXBRIEL.VPN.Tests.Integration;

public sealed class ApplicationUpdaterIntegrationTests
{
    [Fact]
    public async Task ApplicationUpdatePipeline_EndToEndStagingAndVerification_Succeeds()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"gx_integ_update_{Guid.NewGuid():N}");
        var appDir = Path.Combine(tempRoot, "App");
        var releaseDir = Path.Combine(tempRoot, "Release");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(releaseDir);

        try
        {
            // 1. Setup App v1 files
            File.WriteAllText(Path.Combine(appDir, "GXBRIEL.VPN.App.exe"), "v0.15.5-binary-content");
            File.WriteAllText(Path.Combine(appDir, "GXBRIEL.VPN.Updater.exe"), "updater-binary-content");
            File.WriteAllText(Path.Combine(appDir, "config.json"), "{ \"version\": \"0.15.5\" }");

            // 2. Prepare v2 Release zip
            var v2SourceDir = Path.Combine(tempRoot, "v2_source");
            Directory.CreateDirectory(v2SourceDir);
            File.WriteAllText(Path.Combine(v2SourceDir, "GXBRIEL.VPN.App.exe"), "v0.16.0-NEW-binary-content");
            File.WriteAllText(Path.Combine(v2SourceDir, "GXBRIEL.VPN.Updater.exe"), "updater-binary-content");
            File.WriteAllText(Path.Combine(v2SourceDir, "config.json"), "{ \"version\": \"0.16.0\" }");
            File.WriteAllText(Path.Combine(v2SourceDir, "new_feature.dll"), "new feature content");

            var v2ZipPath = Path.Combine(releaseDir, "gx-0.16.0.zip");
            ZipFile.CreateFromDirectory(v2SourceDir, v2ZipPath);

            var v2Sha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(v2ZipPath)));

            var env = new AppEnvironment(DistributionMode.Portable, customAppDir: appDir);
            env.EnsureDirectoriesCreated();

            var backupService = new DatabaseBackupService(env);
            var updateService = new ApplicationUpdateService(env, backupService);

            var manifest = new ApplicationUpdateManifest
            {
                Version = "0.16.0",
                Channel = BuildChannel.Stable,
                AssetUrl = new Uri(v2ZipPath).AbsoluteUri,
                Sha256 = v2Sha,
                Architecture = "win-x64",
                SizeBytes = new FileInfo(v2ZipPath).Length
            };

            // 3. Stage update
            var stageSuccess = await updateService.DownloadAndStageUpdateAsync(manifest);
            Assert.True(stageSuccess);
            Assert.Equal(ApplicationUpdateStatus.ReadyToInstall, updateService.CurrentState.Status);
            Assert.NotNull(updateService.CurrentState.StagedPath);
            Assert.True(Directory.Exists(updateService.CurrentState.StagedPath));

            // Verify staged directory contents
            var stagedAppExe = Path.Combine(updateService.CurrentState.StagedPath, "GXBRIEL.VPN.App.exe");
            Assert.True(File.Exists(stagedAppExe));
            Assert.Equal("v0.16.0-NEW-binary-content", File.ReadAllText(stagedAppExe));

            // 4. Post-update verification commit
            var commitSuccess = await updateService.CheckAndCommitPostUpdateAsync();
            Assert.True(commitSuccess);
            Assert.Equal(ApplicationUpdateStatus.Succeeded, updateService.CurrentState.Status);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public async Task RollbackToKnownGood_TransitionsToRolledBackState()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"gx_integ_rollback_{Guid.NewGuid():N}");
        var appDir = Path.Combine(tempRoot, "App");
        Directory.CreateDirectory(appDir);

        try
        {
            var env = new AppEnvironment(DistributionMode.Portable, customAppDir: appDir);
            env.EnsureDirectoriesCreated();

            // Populate KnownGood directory
            var knownGoodDir = Path.Combine(env.DataDirectory, "KnownGoodApp");
            Directory.CreateDirectory(knownGoodDir);
            File.WriteAllText(Path.Combine(knownGoodDir, "GXBRIEL.VPN.App.exe"), "known-good-binary");

            var backupService = new DatabaseBackupService(env);
            var updateService = new ApplicationUpdateService(env, backupService);

            var rollbackSuccess = await updateService.RollbackToKnownGoodAsync("Automated smoke test failed");

            Assert.True(rollbackSuccess);
            Assert.Equal(ApplicationUpdateStatus.RolledBack, updateService.CurrentState.Status);
            Assert.Equal("Automated smoke test failed", updateService.CurrentState.RollbackReason);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public async Task SingleInstanceManager_MutexAndIpcSignaling_WorksCorrectly()
    {
        var uniqueAppId = $"GXBRIEL_TEST_{Guid.NewGuid():N}";

        // Instance 1: Primary instance acquires mutex
        var instance1 = new SingleInstanceManager(uniqueAppId);
        var acquired1 = await instance1.TryAcquireSingleInstanceAsync();
        Assert.True(acquired1);

        var commandReceivedTcs = new TaskCompletionSource<IpcMessage>();
        instance1.CommandReceived += (msg) =>
        {
            commandReceivedTcs.TrySetResult(msg);
            return Task.FromResult(new IpcResponse { Success = true, Message = "Handled in primary instance" });
        };

        // Instance 2: Secondary instance tries to acquire on separate thread/process and fails, then sends IPC command to primary
        var instance2 = new SingleInstanceManager(uniqueAppId);
        var acquired2 = await Task.Run(() => instance2.TryAcquireSingleInstanceAsync());
        Assert.False(acquired2);

        var response = await instance2.SendCommandToExistingInstanceAsync(IpcCommandType.ShowWindow, "focus_window");

        Assert.NotNull(response);
        Assert.True(response.Success);
        Assert.Equal("Handled in primary instance", response.Message);

        // Verify primary received the message
        var receivedMsg = await Task.WhenAny(commandReceivedTcs.Task, Task.Delay(3000));
        Assert.Same(commandReceivedTcs.Task, receivedMsg);

        var msgContent = await commandReceivedTcs.Task;
        Assert.Equal(IpcCommandType.ShowWindow, msgContent.Command);
        Assert.Equal("focus_window", msgContent.Payload);

        // Cleanup
        await instance2.DisposeAsync();
        await instance1.DisposeAsync();
    }
}
