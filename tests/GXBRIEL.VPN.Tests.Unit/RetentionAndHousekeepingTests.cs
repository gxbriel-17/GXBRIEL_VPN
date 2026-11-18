using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Housekeeping;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class RetentionAndHousekeepingTests
{
    private sealed class FakeHousekeepingDatabase : IHousekeepingDatabase
    {
        public List<(string Id, string Name, string OrphanedAt)> StoredOrphans { get; } = new();
        public int ExpiredSamplesCount { get; set; } = 5;
        public int ExpiredEventsCount { get; set; } = 3;

        public List<string> DeletedNodeIds { get; } = new();

        public Task<HousekeepingDbPreview> GetPreviewCountsAsync(DateTime? orphanCutoff, DateTime sampleCutoff, DateTime eventCutoff, CancellationToken ct = default)
        {
            var preview = new HousekeepingDbPreview
            {
                ExpiredHealthSamplesCount = ExpiredSamplesCount,
                ExpiredEventsCount = ExpiredEventsCount
            };

            if (orphanCutoff.HasValue)
            {
                foreach (var o in StoredOrphans)
                {
                    if (DateTime.TryParse(o.OrphanedAt, out var dt) && dt <= orphanCutoff.Value)
                    {
                        preview.OrphanNodes.Add(o);
                    }
                }
            }

            return Task.FromResult(preview);
        }

        public Task ExecuteDatabaseCleanupAsync(IReadOnlyList<string> orphanNodeIds, DateTime sampleCutoff, DateTime eventCutoff, DateTime quarantineCutoff, HousekeepingExecutionResult result, CancellationToken ct = default)
        {
            foreach (var id in orphanNodeIds)
            {
                DeletedNodeIds.Add(id);
                StoredOrphans.RemoveAll(x => x.Id == id);
                result.DeletedNodesCount++;
            }

            result.DeletedSamplesCount = ExpiredSamplesCount;
            result.DeletedEventsCount = ExpiredEventsCount;
            ExpiredSamplesCount = 0;
            ExpiredEventsCount = 0;

            return Task.CompletedTask;
        }
    }

    private sealed class FakeSettingsRepo : IAutomationSettingsRepository
    {
        public AutomationSettings Settings { get; set; } = new()
        {
            CleanupEnabled = true,
            DeadNodeRetentionDays = 7
        };

        public Task<AutomationSettings> GetSettingsAsync(CancellationToken ct = default) => Task.FromResult(Settings);
        public Task SaveSettingsAsync(AutomationSettings settings, CancellationToken ct = default)
        {
            Settings = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDesiredStateService : IDesiredStateService
    {
        public DesiredState State { get; set; } = new();
        public Task<DesiredState> GetDesiredStateAsync(CancellationToken ct = default) => Task.FromResult(State);
        public Task SaveDesiredStateAsync(DesiredState state, CancellationToken ct = default)
        {
            State = state;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeQuarantineRepo : INodeQuarantineRepository
    {
        public Task<NodeQuarantine?> GetActiveQuarantineAsync(string nodeId, CancellationToken ct = default) => Task.FromResult<NodeQuarantine?>(null);
        public Task<IReadOnlyList<NodeQuarantine>> GetActiveQuarantinesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<NodeQuarantine>>(new List<NodeQuarantine>());
        public Task SaveQuarantineAsync(NodeQuarantine quarantine, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeactivateQuarantineAsync(string nodeId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<int> PruneExpiredQuarantinesAsync(DateTime cutoff, CancellationToken ct = default) => Task.FromResult(0);
    }

    [Fact]
    public async Task OrphanRetention_YoungOrphansPreserved_OldOrphansPruned()
    {
        var db = new FakeHousekeepingDatabase();
        var now = DateTime.UtcNow;

        // Young orphan (unlinked 2 days ago)
        db.StoredOrphans.Add(("node-young", "Young Orphan", now.AddDays(-2).ToString("O")));
        // Old orphan (unlinked 10 days ago)
        db.StoredOrphans.Add(("node-old", "Old Orphan", now.AddDays(-10).ToString("O")));

        var settingsRepo = new FakeSettingsRepo();
        var desiredState = new FakeDesiredStateService();
        var quarRepo = new FakeQuarantineRepo();

        var service = new HousekeepingService(db, settingsRepo, desiredState, quarRepo, NullLogger<HousekeepingService>.Instance);

        var preview = await service.PreviewHousekeepingAsync();
        Assert.Single(preview.OrphanNodeIds);
        Assert.Contains("node-old", preview.OrphanNodeIds);
        Assert.DoesNotContain("node-young", preview.OrphanNodeIds);

        var exec = await service.ExecuteHousekeepingAsync();
        Assert.True(exec.IsSuccess);
        Assert.Equal(1, exec.DeletedNodesCount);
        Assert.Contains("node-old", db.DeletedNodeIds);
        Assert.DoesNotContain("node-young", db.DeletedNodeIds);
    }

    [Fact]
    public async Task ProtectedNodes_ActiveAndLastKnownWorking_NeverDeleted()
    {
        var db = new FakeHousekeepingDatabase();
        var now = DateTime.UtcNow;

        db.StoredOrphans.Add(("active-node", "Active Node", now.AddDays(-20).ToString("O")));
        db.StoredOrphans.Add(("last-working-node", "Last Known Working", now.AddDays(-20).ToString("O")));
        db.StoredOrphans.Add(("regular-old", "Regular Old", now.AddDays(-20).ToString("O")));

        var settingsRepo = new FakeSettingsRepo();
        var desiredState = new FakeDesiredStateService
        {
            State = new DesiredState
            {
                ActiveNodeId = "active-node",
                LastKnownWorkingNodeId = "last-working-node"
            }
        };
        var quarRepo = new FakeQuarantineRepo();

        var service = new HousekeepingService(db, settingsRepo, desiredState, quarRepo, NullLogger<HousekeepingService>.Instance);

        var preview = await service.PreviewHousekeepingAsync();
        Assert.Single(preview.OrphanNodeIds);
        Assert.Equal("regular-old", preview.OrphanNodeIds[0]);

        var exec = await service.ExecuteHousekeepingAsync();
        Assert.Equal(1, exec.DeletedNodesCount);
        Assert.Contains("regular-old", db.DeletedNodeIds);
        Assert.DoesNotContain("active-node", db.DeletedNodeIds);
        Assert.DoesNotContain("last-working-node", db.DeletedNodeIds);
    }

    [Fact]
    public void PathSafety_StrictValidation_RejectsPathTraversal()
    {
        var root = @"C:\GxbrielVPN\runtime";

        Assert.True(HousekeepingService.IsSafeChildPath(root, @"C:\GxbrielVPN\runtime\temp\session1.tmp"));
        Assert.True(HousekeepingService.IsSafeChildPath(root, @"C:\GxbrielVPN\runtime\logs\app.log"));

        // Path traversal attempts outside root
        Assert.False(HousekeepingService.IsSafeChildPath(root, @"C:\GxbrielVPN\runtime\..\..\Windows\System32\cmd.exe"));
        Assert.False(HousekeepingService.IsSafeChildPath(root, @"C:\Windows\System32"));
        Assert.False(HousekeepingService.IsSafeChildPath(root, @"D:\OtherApp\file.txt"));
        Assert.False(HousekeepingService.IsSafeChildPath(root, @""));
    }
}
