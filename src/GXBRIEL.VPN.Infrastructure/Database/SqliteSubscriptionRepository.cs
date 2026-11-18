using System.Data.Common;
using System.Diagnostics;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Domain.Security;
using Microsoft.Data.Sqlite;

namespace GXBRIEL.VPN.Infrastructure.Database;

public sealed class SqliteSubscriptionRepository : ISubscriptionRepository
{
    private readonly DatabaseBootstrap _bootstrap;

    public SqliteSubscriptionRepository(DatabaseBootstrap bootstrap)
    {
        _bootstrap = bootstrap ?? throw new ArgumentNullException(nameof(bootstrap));
    }

    public async Task<IReadOnlyList<Subscription>> GetAllSubscriptionsAsync(CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT Id, Name, Url, Enabled, UpdateIntervalMinutes, FetchMode,
                   LastAttemptAt, LastSuccessAt, NextUpdateAt, LastHttpStatus,
                   LastErrorType, LastErrorMessage, ETag, LastModified, LastContentHash,
                   LastImportedNodeCount, LastHealthySnapshotNodeCount, SortOrder,
                   CreatedAt, UpdatedAt
            FROM Subscription
            ORDER BY SortOrder, CreatedAt;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var list = new List<Subscription>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadSubscription(reader));
        }

        return list;
    }

    public async Task<Subscription?> GetSubscriptionByIdAsync(string id, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT Id, Name, Url, Enabled, UpdateIntervalMinutes, FetchMode,
                   LastAttemptAt, LastSuccessAt, NextUpdateAt, LastHttpStatus,
                   LastErrorType, LastErrorMessage, ETag, LastModified, LastContentHash,
                   LastImportedNodeCount, LastHealthySnapshotNodeCount, SortOrder,
                   CreatedAt, UpdatedAt
            FROM Subscription
            WHERE Id = @Id;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        if (await reader.ReadAsync(ct))
        {
            return ReadSubscription(reader);
        }

        return null;
    }

    public async Task AddSubscriptionAsync(Subscription sub, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            INSERT INTO Subscription (
                Id, Name, Url, Enabled, UpdateIntervalMinutes, FetchMode,
                LastAttemptAt, LastSuccessAt, NextUpdateAt, LastHttpStatus,
                LastErrorType, LastErrorMessage, ETag, LastModified, LastContentHash,
                LastImportedNodeCount, LastHealthySnapshotNodeCount, SortOrder,
                CreatedAt, UpdatedAt
            ) VALUES (
                @Id, @Name, @Url, @Enabled, @UpdateIntervalMinutes, @FetchMode,
                @LastAttemptAt, @LastSuccessAt, @NextUpdateAt, @LastHttpStatus,
                @LastErrorType, @LastErrorMessage, @ETag, @LastModified, @LastContentHash,
                @LastImportedNodeCount, @LastHealthySnapshotNodeCount, @SortOrder,
                @CreatedAt, @UpdatedAt
            );
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        BindSubscriptionParameters(cmd, sub);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpdateSubscriptionAsync(Subscription sub, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            UPDATE Subscription SET
                Name = @Name,
                Url = @Url,
                Enabled = @Enabled,
                UpdateIntervalMinutes = @UpdateIntervalMinutes,
                FetchMode = @FetchMode,
                LastAttemptAt = @LastAttemptAt,
                LastSuccessAt = @LastSuccessAt,
                NextUpdateAt = @NextUpdateAt,
                LastHttpStatus = @LastHttpStatus,
                LastErrorType = @LastErrorType,
                LastErrorMessage = @LastErrorMessage,
                ETag = @ETag,
                LastModified = @LastModified,
                LastContentHash = @LastContentHash,
                LastImportedNodeCount = @LastImportedNodeCount,
                LastHealthySnapshotNodeCount = @LastHealthySnapshotNodeCount,
                SortOrder = @SortOrder,
                UpdatedAt = @UpdatedAt
            WHERE Id = @Id;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        BindSubscriptionParameters(cmd, sub);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteSubscriptionAsync(string id, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        try
        {
            // 1. Delete SubscriptionNodeSource mappings for this subscription
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM SubscriptionNodeSource WHERE SubscriptionId = @SubId;";
                cmd.Parameters.AddWithValue("@SubId", id);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            // 2. Delete nodes that have no remaining sources and are not legacy active
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    DELETE FROM ProxyNode
                    WHERE Id NOT IN (SELECT NodeId FROM SubscriptionNodeSource)
                      AND IsLegacyActive = 0
                      AND IsManual = 0;
                    """;
                await cmd.ExecuteNonQueryAsync(ct);
            }

            // 3. Delete Subscription row
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM Subscription WHERE Id = @Id;";
                cmd.Parameters.AddWithValue("@Id", id);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<IReadOnlyList<ProxyNode>> GetAllNodesAsync(CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT Id, SubscriptionId, Protocol, Address, Port, UserId, Password,
                   Security, Flow, SsMethod, Transport, Host, Path, ServiceName,
                   Sni, Alpn, AlterId, Fingerprint, PublicKey, ShortId, HeaderType, Insecure, SpiderX, Remark, CustomRemark,
                   Country, FingerprintHash, IsManual, IsFavorite, IsExcluded,
                   IsLegacyActive, SourceUri, Plugin, PluginOpts,
                   ParsedSuccessfully, IsRunnableByInstalledCore,
                   CreatedAt, UpdatedAt, LastSeenInSubAt, OrphanedAt
            FROM ProxyNode
            ORDER BY CreatedAt DESC;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var list = new List<ProxyNode>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadProxyNode(reader));
        }

        return list;
    }

    public async Task<IReadOnlyList<ProxyNode>> GetNodesBySubscriptionAsync(string subscriptionId, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT n.Id, n.SubscriptionId, n.Protocol, n.Address, n.Port, n.UserId, n.Password,
                   n.Security, n.Flow, n.SsMethod, n.Transport, n.Host, n.Path, n.ServiceName,
                   n.Sni, n.Alpn, n.AlterId, n.Fingerprint, n.PublicKey, n.ShortId, n.HeaderType, n.Insecure, n.SpiderX, n.Remark, n.CustomRemark,
                   n.Country, n.FingerprintHash, n.IsManual, n.IsFavorite, n.IsExcluded,
                   n.IsLegacyActive, n.SourceUri, n.Plugin, n.PluginOpts,
                   n.ParsedSuccessfully, n.IsRunnableByInstalledCore,
                   n.CreatedAt, n.UpdatedAt, n.LastSeenInSubAt, n.OrphanedAt
            FROM ProxyNode n
            INNER JOIN SubscriptionNodeSource s ON n.Id = s.NodeId
            WHERE s.SubscriptionId = @SubId
            ORDER BY n.CreatedAt DESC;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@SubId", subscriptionId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var list = new List<ProxyNode>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadProxyNode(reader));
        }

        return list;
    }

    public async Task<ProxyNode?> GetNodeByIdAsync(string id, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT Id, SubscriptionId, Protocol, Address, Port, UserId, Password,
                   Security, Flow, SsMethod, Transport, Host, Path, ServiceName,
                   Sni, Alpn, AlterId, Fingerprint, PublicKey, ShortId, HeaderType, Insecure, SpiderX, Remark, CustomRemark,
                   Country, FingerprintHash, IsManual, IsFavorite, IsExcluded,
                   IsLegacyActive, SourceUri, Plugin, PluginOpts,
                   ParsedSuccessfully, IsRunnableByInstalledCore,
                   CreatedAt, UpdatedAt, LastSeenInSubAt, OrphanedAt
            FROM ProxyNode
            WHERE Id = @Id;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        if (await reader.ReadAsync(ct))
        {
            return ReadProxyNode(reader);
        }

        return null;
    }

    public async Task<ProxyNode?> GetNodeByFingerprintAsync(string fingerprint, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT Id, SubscriptionId, Protocol, Address, Port, UserId, Password,
                   Security, Flow, SsMethod, Transport, Host, Path, ServiceName,
                   Sni, Alpn, AlterId, Fingerprint, PublicKey, ShortId, HeaderType, Insecure, SpiderX, Remark, CustomRemark,
                   Country, FingerprintHash, IsManual, IsFavorite, IsExcluded,
                   IsLegacyActive, SourceUri, Plugin, PluginOpts,
                   ParsedSuccessfully, IsRunnableByInstalledCore,
                   CreatedAt, UpdatedAt, LastSeenInSubAt, OrphanedAt
            FROM ProxyNode
            WHERE FingerprintHash = @Fp OR Fingerprint = @Fp;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Fp", fingerprint);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        if (await reader.ReadAsync(ct))
        {
            return ReadProxyNode(reader);
        }

        return null;
    }

    public async Task<int> GetTotalNodeCountAsync(CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM ProxyNode;";
        var result = await cmd.ExecuteScalarAsync(ct);
        return Convert.ToInt32(result);
    }

    public async Task AddNodeAsync(ProxyNode node, string? subscriptionId = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(node.Fingerprint))
        {
            node.UpdateFingerprint();
        }

        var now = DateTime.UtcNow;
        if (!string.IsNullOrEmpty(subscriptionId))
        {
            node.SubscriptionId = subscriptionId;
        }

        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        try
        {
            await using (var insertCmd = conn.CreateCommand())
            {
                insertCmd.Transaction = tx;
                insertCmd.CommandText = """
                    INSERT INTO ProxyNode (
                        Id, SubscriptionId, Protocol, Address, Port, UserId, Password,
                        Security, Flow, SsMethod, Transport, Host, Path, ServiceName,
                        Sni, Alpn, AlterId, Fingerprint, PublicKey, ShortId, HeaderType, Insecure, SpiderX, Remark, CustomRemark,
                        Country, FingerprintHash, IsManual, IsFavorite, IsExcluded,
                        IsLegacyActive, SourceUri, Plugin, PluginOpts,
                        ParsedSuccessfully, IsRunnableByInstalledCore,
                        CreatedAt, UpdatedAt, LastSeenInSubAt, OrphanedAt
                    ) VALUES (
                        @Id, @SubscriptionId, @Protocol, @Address, @Port, @UserId, @Password,
                        @Security, @Flow, @SsMethod, @Transport, @Host, @Path, @ServiceName,
                        @Sni, @Alpn, @AlterId, @Fingerprint, @PublicKey, @ShortId, @HeaderType, @Insecure, @SpiderX, @Remark, @CustomRemark,
                        @Country, @FingerprintHash, @IsManual, @IsFavorite, @IsExcluded,
                        @IsLegacyActive, @SourceUri, @Plugin, @PluginOpts,
                        @ParsedSuccessfully, @IsRunnableByInstalledCore,
                        @CreatedAt, @UpdatedAt, @LastSeenInSubAt, NULL
                    )
                    ON CONFLICT(Id) DO UPDATE SET
                        Address = excluded.Address,
                        Port = excluded.Port,
                        UserId = excluded.UserId,
                        Password = excluded.Password,
                        Security = excluded.Security,
                        Flow = excluded.Flow,
                        SsMethod = excluded.SsMethod,
                        Transport = excluded.Transport,
                        Host = excluded.Host,
                        Path = excluded.Path,
                        ServiceName = excluded.ServiceName,
                        Sni = excluded.Sni,
                        Alpn = excluded.Alpn,
                        AlterId = excluded.AlterId,
                        Fingerprint = excluded.Fingerprint,
                        PublicKey = excluded.PublicKey,
                        ShortId = excluded.ShortId,
                        HeaderType = excluded.HeaderType,
                        Insecure = excluded.Insecure,
                        SpiderX = excluded.SpiderX,
                        Remark = excluded.Remark,
                        CustomRemark = excluded.CustomRemark,
                        Country = excluded.Country,
                        FingerprintHash = excluded.FingerprintHash,
                        SourceUri = excluded.SourceUri,
                        Plugin = excluded.Plugin,
                        PluginOpts = excluded.PluginOpts,
                        ParsedSuccessfully = excluded.ParsedSuccessfully,
                        IsRunnableByInstalledCore = excluded.IsRunnableByInstalledCore,
                        UpdatedAt = excluded.UpdatedAt;
                    """;
                BindProxyNodeParameters(insertCmd, node, now);
                await insertCmd.ExecuteNonQueryAsync(ct);
            }

            if (!string.IsNullOrEmpty(subscriptionId))
            {
                await using var sourceCmd = conn.CreateCommand();
                sourceCmd.Transaction = tx;
                sourceCmd.CommandText = """
                    INSERT INTO SubscriptionNodeSource (SubscriptionId, NodeId, SourceRemark, LastSeenAt)
                    VALUES (@SubId, @NodeId, @SourceRemark, @LastSeenAt)
                    ON CONFLICT(SubscriptionId, NodeId) DO UPDATE SET
                        SourceRemark = excluded.SourceRemark,
                        LastSeenAt = excluded.LastSeenAt;
                    """;
                sourceCmd.Parameters.AddWithValue("@SubId", subscriptionId);
                sourceCmd.Parameters.AddWithValue("@NodeId", node.Id);
                sourceCmd.Parameters.AddWithValue("@SourceRemark", (object?)node.Remark ?? DBNull.Value);
                sourceCmd.Parameters.AddWithValue("@LastSeenAt", now.ToString("O"));
                await sourceCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task DeleteNodeAsync(string id, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        try
        {
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM SubscriptionNodeSource WHERE NodeId = @Id;";
                cmd.Parameters.AddWithValue("@Id", id);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM NodeHealthSample WHERE NodeId = @Id;";
                cmd.Parameters.AddWithValue("@Id", id);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM NodeHealth WHERE NodeId = @Id;";
                cmd.Parameters.AddWithValue("@Id", id);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM ProxyNode WHERE Id = @Id;";
                cmd.Parameters.AddWithValue("@Id", id);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<SubscriptionSyncResult> SyncSubscriptionNodesAtomicAsync(
        string subscriptionId,
        IReadOnlyList<ProxyNode> stagedNodes,
        SubscriptionFetchResult fetchResult,
        string? currentActiveNodeId = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var now = DateTime.UtcNow;

        var sub = await GetSubscriptionByIdAsync(subscriptionId, ct);
        if (sub == null)
        {
            return new SubscriptionSyncResult
            {
                IsSuccess = false,
                SubscriptionId = subscriptionId,
                ErrorType = SubscriptionErrorType.Unknown,
                ErrorMessage = "Subscription not found in database.",
                Duration = sw.Elapsed
            };
        }

        var prevCount = sub.LastImportedNodeCount;

        // HTTP 304 Not Modified
        if (fetchResult.IsNotModified)
        {
            sub.LastAttemptAt = now;
            sub.LastSuccessAt = now;
            sub.LastHttpStatus = 304;
            sub.LastErrorType = SubscriptionErrorType.None;
            sub.NextUpdateAt = sub.UpdateIntervalMinutes > 0 ? now.AddMinutes(sub.UpdateIntervalMinutes) : null;
            sub.UpdatedAt = now;
            await UpdateSubscriptionAsync(sub, ct);

            return new SubscriptionSyncResult
            {
                IsSuccess = true,
                SubscriptionId = subscriptionId,
                PreviousNodeCount = prevCount,
                ImportedNodeCount = prevCount,
                Duration = sw.Elapsed
            };
        }

        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        try
        {
            // 1. Get currently linked nodes for this subscription
            var existingSubNodes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // NodeId -> Fingerprint
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT n.Id, n.FingerprintHash
                    FROM ProxyNode n
                    INNER JOIN SubscriptionNodeSource s ON n.Id = s.NodeId
                    WHERE s.SubscriptionId = @SubId;
                    """;
                cmd.Parameters.AddWithValue("@SubId", subscriptionId);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var id = reader.GetString(0);
                    var fp = reader.GetString(1);
                    existingSubNodes[id] = fp;
                }
            }

            var addedCount = 0;
            var updatedCount = 0;
            var preservedActiveCount = 0;
            var syncedNodeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 2. Process staged nodes (batch upsert into ProxyNode and SubscriptionNodeSource)
            foreach (var node in stagedNodes)
            {
                if (string.IsNullOrWhiteSpace(node.Fingerprint))
                {
                    node.UpdateFingerprint();
                }

                // Check if node exists by fingerprint
                string? existingNodeId = null;
                await using (var checkCmd = conn.CreateCommand())
                {
                    checkCmd.Transaction = tx;
                    checkCmd.CommandText = "SELECT Id FROM ProxyNode WHERE FingerprintHash = @Fp;";
                    checkCmd.Parameters.AddWithValue("@Fp", node.Fingerprint);
                    var found = await checkCmd.ExecuteScalarAsync(ct);
                    if (found is string sId)
                    {
                        existingNodeId = sId;
                    }
                }

                if (existingNodeId != null)
                {
                    node.Id = existingNodeId;
                    updatedCount++;

                    // Update existing node data
                    await using var updateCmd = conn.CreateCommand();
                    updateCmd.Transaction = tx;
                    updateCmd.CommandText = """
                        UPDATE ProxyNode SET
                            Protocol = @Protocol,
                            Address = @Address,
                            Port = @Port,
                            UserId = @UserId,
                            Password = @Password,
                            Security = @Security,
                            Flow = @Flow,
                            SsMethod = @SsMethod,
                            Transport = @Transport,
                            Host = @Host,
                            Path = @Path,
                            ServiceName = @ServiceName,
                            Sni = @Sni,
                            Alpn = @Alpn,
                            AlterId = @AlterId,
                            Fingerprint = @Fingerprint,
                            PublicKey = @PublicKey,
                            ShortId = @ShortId,
                            HeaderType = @HeaderType,
                            Insecure = @Insecure,
                            SpiderX = @SpiderX,
                            Remark = @Remark,
                            Plugin = @Plugin,
                            PluginOpts = @PluginOpts,
                            ParsedSuccessfully = @ParsedSuccessfully,
                            IsRunnableByInstalledCore = @IsRunnableByInstalledCore,
                            IsLegacyActive = 0,
                            OrphanedAt = NULL,
                            UpdatedAt = @UpdatedAt,
                            LastSeenInSubAt = @LastSeenInSubAt
                        WHERE Id = @Id;
                        """;
                    BindProxyNodeParameters(updateCmd, node, now);
                    await updateCmd.ExecuteNonQueryAsync(ct);
                }
                else
                {
                    // Insert new node
                    addedCount++;
                    await using var insertCmd = conn.CreateCommand();
                    insertCmd.Transaction = tx;
                    insertCmd.CommandText = """
                        INSERT INTO ProxyNode (
                            Id, SubscriptionId, Protocol, Address, Port, UserId, Password,
                            Security, Flow, SsMethod, Transport, Host, Path, ServiceName,
                            Sni, Alpn, AlterId, Fingerprint, PublicKey, ShortId, HeaderType, Insecure, SpiderX, Remark, CustomRemark,
                            Country, FingerprintHash, IsManual, IsFavorite, IsExcluded,
                            IsLegacyActive, SourceUri, Plugin, PluginOpts,
                            ParsedSuccessfully, IsRunnableByInstalledCore,
                            CreatedAt, UpdatedAt, LastSeenInSubAt, OrphanedAt
                        ) VALUES (
                            @Id, @SubscriptionId, @Protocol, @Address, @Port, @UserId, @Password,
                            @Security, @Flow, @SsMethod, @Transport, @Host, @Path, @ServiceName,
                            @Sni, @Alpn, @AlterId, @Fingerprint, @PublicKey, @ShortId, @HeaderType, @Insecure, @SpiderX, @Remark, @CustomRemark,
                            @Country, @FingerprintHash, @IsManual, @IsFavorite, @IsExcluded,
                            @IsLegacyActive, @SourceUri, @Plugin, @PluginOpts,
                            @ParsedSuccessfully, @IsRunnableByInstalledCore,
                            @CreatedAt, @UpdatedAt, @LastSeenInSubAt, NULL
                        );
                        """;
                    BindProxyNodeParameters(insertCmd, node, now);
                    await insertCmd.ExecuteNonQueryAsync(ct);
                }

                syncedNodeIds.Add(node.Id);

                // Insert or replace SubscriptionNodeSource relation
                await using var sourceCmd = conn.CreateCommand();
                sourceCmd.Transaction = tx;
                sourceCmd.CommandText = """
                    INSERT INTO SubscriptionNodeSource (SubscriptionId, NodeId, SourceRemark, LastSeenAt)
                    VALUES (@SubId, @NodeId, @SourceRemark, @LastSeenAt)
                    ON CONFLICT(SubscriptionId, NodeId) DO UPDATE SET
                        SourceRemark = excluded.SourceRemark,
                        LastSeenAt = excluded.LastSeenAt;
                    """;
                sourceCmd.Parameters.AddWithValue("@SubId", subscriptionId);
                sourceCmd.Parameters.AddWithValue("@NodeId", node.Id);
                sourceCmd.Parameters.AddWithValue("@SourceRemark", (object?)node.Remark ?? DBNull.Value);
                sourceCmd.Parameters.AddWithValue("@LastSeenAt", now.ToString("O"));
                await sourceCmd.ExecuteNonQueryAsync(ct);
            }

            // 3. Remove obsolete source links for this subscription
            var removedCount = 0;
            foreach (var existingId in existingSubNodes.Keys)
            {
                if (!syncedNodeIds.Contains(existingId))
                {
                    removedCount++;

                    // Remove relation from SubscriptionNodeSource
                    await using var delSourceCmd = conn.CreateCommand();
                    delSourceCmd.Transaction = tx;
                    delSourceCmd.CommandText = "DELETE FROM SubscriptionNodeSource WHERE SubscriptionId = @SubId AND NodeId = @NodeId;";
                    delSourceCmd.Parameters.AddWithValue("@SubId", subscriptionId);
                    delSourceCmd.Parameters.AddWithValue("@NodeId", existingId);
                    await delSourceCmd.ExecuteNonQueryAsync(ct);

                    // Check if node is referenced by other subscriptions
                    var isReferencedElsewhere = false;
                    await using (var refCmd = conn.CreateCommand())
                    {
                        refCmd.Transaction = tx;
                        refCmd.CommandText = "SELECT COUNT(*) FROM SubscriptionNodeSource WHERE NodeId = @NodeId;";
                        refCmd.Parameters.AddWithValue("@NodeId", existingId);
                        var count = Convert.ToInt32(await refCmd.ExecuteScalarAsync(ct));
                        isReferencedElsewhere = count > 0;
                    }

                    if (!isReferencedElsewhere)
                    {
                        // Active node protection
                        if (string.Equals(existingId, currentActiveNodeId, StringComparison.OrdinalIgnoreCase))
                        {
                            preservedActiveCount++;
                            await using var legacyCmd = conn.CreateCommand();
                            legacyCmd.Transaction = tx;
                            legacyCmd.CommandText = "UPDATE ProxyNode SET IsLegacyActive = 1, OrphanedAt = COALESCE(OrphanedAt, @Now), SubscriptionId = NULL WHERE Id = @NodeId;";
                            legacyCmd.Parameters.AddWithValue("@NodeId", existingId);
                            legacyCmd.Parameters.AddWithValue("@Now", now.ToString("O"));
                            await legacyCmd.ExecuteNonQueryAsync(ct);
                        }
                        else
                        {
                            // Mark OrphanedAt instead of deleting immediately — retention service handles deletion
                            await using var orphanCmd = conn.CreateCommand();
                            orphanCmd.Transaction = tx;
                            orphanCmd.CommandText = "UPDATE ProxyNode SET OrphanedAt = COALESCE(OrphanedAt, @Now), SubscriptionId = NULL WHERE Id = @NodeId;";
                            orphanCmd.Parameters.AddWithValue("@NodeId", existingId);
                            orphanCmd.Parameters.AddWithValue("@Now", now.ToString("O"));
                            await orphanCmd.ExecuteNonQueryAsync(ct);
                        }
                    }
                }
            }

            // 4. Update subscription metadata
            sub.LastAttemptAt = now;
            sub.LastSuccessAt = now;
            sub.NextUpdateAt = sub.UpdateIntervalMinutes > 0 ? now.AddMinutes(sub.UpdateIntervalMinutes) : null;
            sub.LastHttpStatus = fetchResult.StatusCode;
            sub.ETag = fetchResult.ETag;
            sub.LastModified = fetchResult.LastModified;
            sub.LastContentHash = fetchResult.ContentHash;
            sub.LastImportedNodeCount = stagedNodes.Count;
            if (stagedNodes.Count > 0)
            {
                sub.LastHealthySnapshotNodeCount = stagedNodes.Count;
            }
            sub.LastErrorType = SubscriptionErrorType.None;
            sub.LastErrorMessage = null;
            sub.UpdatedAt = now;

            await using (var updateSubCmd = conn.CreateCommand())
            {
                updateSubCmd.Transaction = tx;
                updateSubCmd.CommandText = """
                    UPDATE Subscription SET
                        LastAttemptAt = @LastAttemptAt,
                        LastSuccessAt = @LastSuccessAt,
                        NextUpdateAt = @NextUpdateAt,
                        LastHttpStatus = @LastHttpStatus,
                        LastErrorType = @LastErrorType,
                        LastErrorMessage = @LastErrorMessage,
                        ETag = @ETag,
                        LastModified = @LastModified,
                        LastContentHash = @LastContentHash,
                        LastImportedNodeCount = @LastImportedNodeCount,
                        LastHealthySnapshotNodeCount = @LastHealthySnapshotNodeCount,
                        UpdatedAt = @UpdatedAt
                    WHERE Id = @Id;
                    """;
                BindSubscriptionParameters(updateSubCmd, sub);
                await updateSubCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);

            return new SubscriptionSyncResult
            {
                IsSuccess = true,
                SubscriptionId = subscriptionId,
                PreviousNodeCount = prevCount,
                ImportedNodeCount = stagedNodes.Count,
                AddedNodeCount = addedCount,
                UpdatedNodeCount = updatedCount,
                RemovedNodeCount = removedCount,
                PreservedActiveNodeCount = preservedActiveCount,
                Duration = sw.Elapsed
            };
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync(ct);

            // Record error in subscription record safely outside the rolled-back transaction
            try
            {
                sub.LastAttemptAt = now;
                sub.LastErrorType = SubscriptionErrorType.Unknown;
                sub.LastErrorMessage = ex.Message;
                sub.UpdatedAt = now;
                await UpdateSubscriptionAsync(sub, CancellationToken.None);
            }
            catch { }

            return new SubscriptionSyncResult
            {
                IsSuccess = false,
                SubscriptionId = subscriptionId,
                PreviousNodeCount = prevCount,
                ErrorType = SubscriptionErrorType.Unknown,
                ErrorMessage = ex.Message,
                Duration = sw.Elapsed
            };
        }
    }

    // ── Helper Mapping Methods ────────────────────────────────────────────────

    private static Subscription ReadSubscription(DbDataReader r)
    {
        return new Subscription
        {
            Id = r.GetString(0),
            Name = r.GetString(1),
            Url = SecretProtector.Unprotect(r.GetString(2)),
            Enabled = r.GetInt32(3) == 1,
            UpdateIntervalMinutes = r.GetInt32(4),
            FetchMode = Enum.TryParse<SubscriptionFetchMode>(r.GetString(5), true, out var fm) ? fm : SubscriptionFetchMode.Auto,
            LastAttemptAt = r.IsDBNull(6) ? null : DateTime.Parse(r.GetString(6)),
            LastSuccessAt = r.IsDBNull(7) ? null : DateTime.Parse(r.GetString(7)),
            NextUpdateAt = r.IsDBNull(8) ? null : DateTime.Parse(r.GetString(8)),
            LastHttpStatus = r.IsDBNull(9) ? null : r.GetInt32(9),
            LastErrorType = r.IsDBNull(10) ? SubscriptionErrorType.None : (Enum.TryParse<SubscriptionErrorType>(r.GetString(10), true, out var et) ? et : SubscriptionErrorType.None),
            LastErrorMessage = r.IsDBNull(11) ? null : r.GetString(11),
            ETag = r.IsDBNull(12) ? null : r.GetString(12),
            LastModified = r.IsDBNull(13) ? null : r.GetString(13),
            LastContentHash = r.IsDBNull(14) ? null : r.GetString(14),
            LastImportedNodeCount = r.IsDBNull(15) ? 0 : r.GetInt32(15),
            LastHealthySnapshotNodeCount = r.IsDBNull(16) ? 0 : r.GetInt32(16),
            SortOrder = r.IsDBNull(17) ? 0 : r.GetInt32(17),
            CreatedAt = DateTime.Parse(r.GetString(18)),
            UpdatedAt = DateTime.Parse(r.GetString(19))
        };
    }

    private static ProxyNode ReadProxyNode(DbDataReader r)
    {
        return new ProxyNode
        {
            Id = r.GetString(0),
            SubscriptionId = r.IsDBNull(1) ? null : r.GetString(1),
            Protocol = Enum.TryParse<ProxyProtocol>(r.GetString(2), true, out var proto) ? proto : ProxyProtocol.Unknown,
            Address = r.GetString(3),
            Port = r.GetInt32(4),
            UserId = r.IsDBNull(5) ? null : SecretProtector.Unprotect(r.GetString(5)),
            Password = r.IsDBNull(6) ? null : SecretProtector.Unprotect(r.GetString(6)),
            Security = Enum.TryParse<SecurityType>(r.GetString(7), true, out var sec) ? sec : SecurityType.None,
            Flow = r.IsDBNull(8) ? null : r.GetString(8),
            SsMethod = r.IsDBNull(9) ? null : r.GetString(9),
            Transport = Enum.TryParse<TransportType>(r.GetString(10), true, out var tr) ? tr : TransportType.Tcp,
            Host = r.IsDBNull(11) ? null : r.GetString(11),
            Path = r.IsDBNull(12) ? null : r.GetString(12),
            ServiceName = r.IsDBNull(13) ? null : r.GetString(13),
            Sni = r.IsDBNull(14) ? null : r.GetString(14),
            Alpn = r.IsDBNull(15) ? null : r.GetString(15),
            AlterId = r.GetInt32(16),
            FingerprintTls = r.IsDBNull(17) ? null : r.GetString(17),
            PublicKey = r.IsDBNull(18) ? null : r.GetString(18),
            ShortId = r.IsDBNull(19) ? null : r.GetString(19),
            HeaderType = r.IsDBNull(20) ? null : r.GetString(20),
            Insecure = r.GetInt32(21) == 1,
            SpiderX = r.IsDBNull(22) ? null : r.GetString(22),
            Remark = r.IsDBNull(23) ? string.Empty : r.GetString(23),
            CustomRemark = r.IsDBNull(24) ? null : r.GetString(24),
            CountryCode = r.IsDBNull(25) ? "XX" : r.GetString(25),
            Fingerprint = r.IsDBNull(26) ? string.Empty : r.GetString(26),
            IsManual = r.GetInt32(27) == 1,
            IsFavorite = r.GetInt32(28) == 1,
            IsExcluded = r.GetInt32(29) == 1,
            IsLegacyActive = r.GetInt32(30) == 1,
            SourceUri = r.IsDBNull(31) ? null : r.GetString(31),
            Plugin = r.IsDBNull(32) ? null : r.GetString(32),
            PluginOpts = r.IsDBNull(33) ? null : r.GetString(33),
            ParsedSuccessfully = r.GetInt32(34) == 1,
            IsRunnableByInstalledCore = r.GetInt32(35) == 1,
            CreatedAt = DateTime.Parse(r.GetString(36)),
            UpdatedAt = DateTime.Parse(r.GetString(37)),
            LastSeenAt = r.IsDBNull(38) ? DateTime.UtcNow : DateTime.Parse(r.GetString(38)),
            OrphanedAt = r.FieldCount > 39 && !r.IsDBNull(39) ? DateTime.Parse(r.GetString(39)) : null
        };
    }

    private static void BindSubscriptionParameters(SqliteCommand cmd, Subscription s)
    {
        cmd.Parameters.AddWithValue("@Id", s.Id);
        cmd.Parameters.AddWithValue("@Name", s.Name);
        cmd.Parameters.AddWithValue("@Url", SecretProtector.Protect(s.Url));
        cmd.Parameters.AddWithValue("@Enabled", s.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("@UpdateIntervalMinutes", s.UpdateIntervalMinutes);
        cmd.Parameters.AddWithValue("@FetchMode", s.FetchMode.ToString());
        cmd.Parameters.AddWithValue("@LastAttemptAt", (object?)s.LastAttemptAt?.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@LastSuccessAt", (object?)s.LastSuccessAt?.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@NextUpdateAt", (object?)s.NextUpdateAt?.ToString("O") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@LastHttpStatus", (object?)s.LastHttpStatus ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@LastErrorType", s.LastErrorType.ToString());
        cmd.Parameters.AddWithValue("@LastErrorMessage", (object?)s.LastErrorMessage ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ETag", (object?)s.ETag ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@LastModified", (object?)s.LastModified ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@LastContentHash", (object?)s.LastContentHash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@LastImportedNodeCount", s.LastImportedNodeCount);
        cmd.Parameters.AddWithValue("@LastHealthySnapshotNodeCount", s.LastHealthySnapshotNodeCount);
        cmd.Parameters.AddWithValue("@SortOrder", s.SortOrder);
        cmd.Parameters.AddWithValue("@CreatedAt", s.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("@UpdatedAt", s.UpdatedAt.ToString("O"));
    }

    private static void BindProxyNodeParameters(SqliteCommand cmd, ProxyNode n, DateTime now)
    {
        cmd.Parameters.AddWithValue("@Id", n.Id);
        cmd.Parameters.AddWithValue("@SubscriptionId", (object?)n.SubscriptionId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Protocol", n.Protocol.ToString());
        cmd.Parameters.AddWithValue("@Address", n.Address);
        cmd.Parameters.AddWithValue("@Port", n.Port);
        cmd.Parameters.AddWithValue("@UserId", (object?)(string.IsNullOrWhiteSpace(n.UserId) ? null : SecretProtector.Protect(n.UserId)) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Password", (object?)(string.IsNullOrWhiteSpace(n.Password) ? null : SecretProtector.Protect(n.Password)) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Security", n.Security.ToString());
        cmd.Parameters.AddWithValue("@Flow", (object?)n.Flow ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@SsMethod", (object?)n.SsMethod ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Transport", n.Transport.ToString());
        cmd.Parameters.AddWithValue("@Host", (object?)n.Host ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Path", (object?)n.Path ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ServiceName", (object?)n.ServiceName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Sni", (object?)n.Sni ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Alpn", (object?)n.Alpn ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@AlterId", n.AlterId);
        cmd.Parameters.AddWithValue("@Fingerprint", (object?)n.FingerprintTls ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@PublicKey", (object?)n.PublicKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ShortId", (object?)n.ShortId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@HeaderType", (object?)n.HeaderType ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Insecure", n.Insecure ? 1 : 0);
        cmd.Parameters.AddWithValue("@SpiderX", (object?)n.SpiderX ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Remark", n.Remark);
        cmd.Parameters.AddWithValue("@CustomRemark", (object?)n.CustomRemark ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Country", n.CountryCode);
        cmd.Parameters.AddWithValue("@FingerprintHash", n.Fingerprint);
        cmd.Parameters.AddWithValue("@IsManual", n.IsManual ? 1 : 0);
        cmd.Parameters.AddWithValue("@IsFavorite", n.IsFavorite ? 1 : 0);
        cmd.Parameters.AddWithValue("@IsExcluded", n.IsExcluded ? 1 : 0);
        cmd.Parameters.AddWithValue("@IsLegacyActive", n.IsLegacyActive ? 1 : 0);
        cmd.Parameters.AddWithValue("@SourceUri", (object?)n.SourceUri ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Plugin", (object?)n.Plugin ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@PluginOpts", (object?)n.PluginOpts ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ParsedSuccessfully", n.ParsedSuccessfully ? 1 : 0);
        cmd.Parameters.AddWithValue("@IsRunnableByInstalledCore", n.IsRunnableByInstalledCore ? 1 : 0);
        cmd.Parameters.AddWithValue("@CreatedAt", n.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("@UpdatedAt", now.ToString("O"));
        cmd.Parameters.AddWithValue("@LastSeenInSubAt", now.ToString("O"));
    }
}
