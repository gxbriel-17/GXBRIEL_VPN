using Microsoft.Data.Sqlite;

namespace GXBRIEL.VPN.Infrastructure.Database;

/// <summary>
/// Bootstraps the SQLite database: ensures it exists, enables WAL mode,
/// runs schema migrations in order, and provides a connection factory.
/// </summary>
public sealed class DatabaseBootstrap : IAsyncDisposable
{
    private readonly string _databasePath;

    /// <summary>Current schema version implemented in this build.</summary>
    public const int CurrentSchemaVersion = 13;

    public DatabaseBootstrap(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = databasePath;
    }

    /// <summary>
    /// Opens the database, enables WAL, and runs any pending migrations.
    /// Must be called once during application startup before any repository is used.
    /// </summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(_databasePath);
        if (dir is { Length: > 0 })
            Directory.CreateDirectory(dir);

        await using var connection = CreateConnection();
        await connection.OpenAsync(ct);

        // Enable WAL for concurrent read/write, tune cache/flush for speed and low RAM footprint
        await ExecuteNonQueryAsync(connection, "PRAGMA journal_mode=WAL;", ct);
        await ExecuteNonQueryAsync(connection, "PRAGMA synchronous=NORMAL;", ct);
        await ExecuteNonQueryAsync(connection, "PRAGMA cache_size=-2000;", ct);
        await ExecuteNonQueryAsync(connection, "PRAGMA temp_store=MEMORY;", ct);
        await ExecuteNonQueryAsync(connection, "PRAGMA foreign_keys=ON;", ct);
        await ExecuteNonQueryAsync(connection, "PRAGMA busy_timeout=15000;", ct);

        var currentVersion = await GetSchemaVersionAsync(connection, ct);
        await RunMigrationsAsync(connection, currentVersion, ct);
    }

    /// <summary>Creates a new open SQLite connection. Caller is responsible for disposal.</summary>
    public SqliteConnection CreateConnection()
    {
        return new SqliteConnection($"Data Source={_databasePath};Mode=ReadWriteCreate;Default Timeout=30;");
    }

    /// <summary>Compacts the SQLite database file and truncates the WAL journal.</summary>
    public async Task VacuumAsync(CancellationToken ct = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(ct);
        await ExecuteNonQueryAsync(connection, "PRAGMA wal_checkpoint(TRUNCATE);", ct);
        await ExecuteNonQueryAsync(connection, "VACUUM;", ct);
    }

    // ── Private ───────────────────────────────────────────────────────────────

    private static async Task<int> GetSchemaVersionAsync(SqliteConnection conn, CancellationToken ct)
    {
        // Ensure AppState table exists first
        await ExecuteNonQueryAsync(conn, """
            CREATE TABLE IF NOT EXISTS AppState (
                Key   TEXT PRIMARY KEY,
                Value TEXT NOT NULL
            );
            """, ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Value FROM AppState WHERE Key = 'SchemaVersion'";
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is string s && int.TryParse(s, out var v) ? v : 0;
    }

    private static async Task SetSchemaVersionAsync(SqliteConnection conn, int version, CancellationToken ct)
    {
        await ExecuteNonQueryAsync(conn, $"""
            INSERT INTO AppState (Key, Value) VALUES ('SchemaVersion', '{version}')
            ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;
            """, ct);
    }

    private static async Task RunMigrationsAsync(SqliteConnection conn, int fromVersion, CancellationToken ct)
    {
        if (fromVersion >= CurrentSchemaVersion)
            return;

        // Run each migration in order
        for (var v = fromVersion + 1; v <= CurrentSchemaVersion; v++)
        {
            ct.ThrowIfCancellationRequested();
            await RunMigrationAsync(conn, v, ct);
            await SetSchemaVersionAsync(conn, v, ct);
        }
    }

    private static Task RunMigrationAsync(SqliteConnection conn, int version, CancellationToken ct) =>
        version switch
        {
            1 => Migration_001_InitialSchema(conn, ct),
            2 => Migration_002_SubscriptionNodeSourcesAndMetadata(conn, ct),
            3 => Migration_003_HealthAndScoringEngine(conn, ct),
            4 => Migration_004_ActiveConnectionEvents(conn, ct),
            5 => Migration_005_DesiredState(conn, ct),
            6 => Migration_006_RoutingEngine(conn, ct),
            7 => Migration_007_AutomationQuarantineRetention(conn, ct),
            8 => Migration_008_CoreAndResourcePackageManager(conn, ct),
            9 => Migration_009_SpeedMbps(conn, ct),
            10 => Migration_010_RuntimeSignificantProxyFields(conn, ct),
            11 => Migration_011_EnsureAlterId(conn, ct),
            12 => Migration_012_NodeHealthLastFailureType(conn, ct),
            13 => Migration_013_RoutingRuleIsUserCustom(conn, ct),
            _ => throw new InvalidOperationException($"Unknown migration version {version}")
        };

    private static async Task Migration_012_NodeHealthLastFailureType(SqliteConnection conn, CancellationToken ct)
    {
        await AddColumnIfNotExistsAsync(conn, "NodeHealth", "LastFailureType", "TEXT NOT NULL DEFAULT 'None'", ct);
    }

    private static async Task Migration_013_RoutingRuleIsUserCustom(SqliteConnection conn, CancellationToken ct)
    {
        await AddColumnIfNotExistsAsync(conn, "RoutingRule", "IsUserCustom", "INTEGER NOT NULL DEFAULT 0", ct);
        await ExecuteNonQueryAsync(conn, "UPDATE RoutingRule SET IsUserCustom = 1 WHERE Description LIKE 'Custom %';", ct);
    }

    private static async Task Migration_010_RuntimeSignificantProxyFields(SqliteConnection conn, CancellationToken ct)
    {
        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "HeaderType", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "Insecure", "INTEGER NOT NULL DEFAULT 0", ct);
        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "SpiderX", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "AlterId", "INTEGER NOT NULL DEFAULT 0", ct);
    }

    private static async Task Migration_011_EnsureAlterId(SqliteConnection conn, CancellationToken ct)
    {
        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "AlterId", "INTEGER NOT NULL DEFAULT 0", ct);
    }

    private static async Task Migration_009_SpeedMbps(SqliteConnection conn, CancellationToken ct)
    {
        await AddColumnIfNotExistsAsync(conn, "NodeHealth", "SpeedMbps", "REAL NOT NULL DEFAULT 0", ct);
    }

    private static async Task Migration_008_CoreAndResourcePackageManager(SqliteConnection conn, CancellationToken ct)
    {
        await ExecuteNonQueryAsync(conn, """
            CREATE TABLE IF NOT EXISTS CorePackage (
                CoreId                 TEXT PRIMARY KEY,
                DisplayName            TEXT NOT NULL,
                Category               TEXT NOT NULL,
                ReleaseChannel         TEXT NOT NULL DEFAULT 'Stable',
                IsPinned               INTEGER NOT NULL DEFAULT 0,
                PinnedVersion          TEXT,
                CurrentVersion         TEXT,
                KnownGoodVersion       TEXT,
                CandidateVersion       TEXT,
                InstallStatus          TEXT NOT NULL DEFAULT 'NotInstalled',
                LastUpdateCheckAt      TEXT,
                LastCheckedReleaseJson TEXT,
                UpdatedAt              TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS CoreInstalledVersion (
                CoreId         TEXT NOT NULL,
                Version        TEXT NOT NULL,
                ExecutablePath TEXT NOT NULL,
                InstalledAt    TEXT NOT NULL,
                SelfTestPassed INTEGER NOT NULL DEFAULT 0,
                SelfTestOutput TEXT,
                IsKnownGood    INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (CoreId, Version),
                FOREIGN KEY (CoreId) REFERENCES CorePackage(CoreId) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS CoreCompatibilityRecord (
                Id                     INTEGER PRIMARY KEY AUTOINCREMENT,
                CoreId                 TEXT NOT NULL,
                Version                TEXT NOT NULL,
                Protocol               TEXT NOT NULL,
                Transport              TEXT NOT NULL,
                Security               TEXT NOT NULL,
                Mode                   TEXT NOT NULL,
                ConfigValidationPassed INTEGER NOT NULL DEFAULT 1,
                RealConnectivityPassed INTEGER NOT NULL DEFAULT 0,
                TunPassed              INTEGER NOT NULL DEFAULT 0,
                VerifiedAt             TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS CoreUpdateEvent (
                Id          INTEGER PRIMARY KEY AUTOINCREMENT,
                Timestamp   TEXT NOT NULL,
                CoreId      TEXT NOT NULL,
                EventType   TEXT NOT NULL,
                FromVersion TEXT,
                ToVersion   TEXT,
                Status      TEXT NOT NULL,
                Message     TEXT NOT NULL,
                Detail      TEXT
            );

            CREATE INDEX IF NOT EXISTS idx_coreupdateevent_time ON CoreUpdateEvent(Timestamp DESC);

            CREATE TABLE IF NOT EXISTS ResourcePackage (
                ResourceId       TEXT PRIMARY KEY,
                DisplayName      TEXT NOT NULL,
                Type             TEXT NOT NULL,
                CurrentVersion   TEXT,
                KnownGoodVersion TEXT,
                CandidateVersion TEXT,
                FilePath         TEXT NOT NULL,
                Hash             TEXT,
                Provenance       TEXT,
                UpdatedAt        TEXT NOT NULL
            );
            """, ct);
    }

    private static async Task Migration_007_AutomationQuarantineRetention(SqliteConnection conn, CancellationToken ct)
    {
        await ExecuteNonQueryAsync(conn, """
            CREATE TABLE IF NOT EXISTS AutomationSettings (
                Id           TEXT PRIMARY KEY DEFAULT 'singleton',
                SettingsJson TEXT NOT NULL,
                UpdatedAt    TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS NodeQuarantine (
                Id           TEXT PRIMARY KEY,
                NodeId       TEXT NOT NULL,
                FailureType  TEXT NOT NULL,
                Reason       TEXT NOT NULL,
                StartedAt    TEXT NOT NULL,
                ExpiresAt    TEXT NOT NULL,
                FailureCount INTEGER NOT NULL DEFAULT 1,
                IsActive     INTEGER NOT NULL DEFAULT 1,
                FOREIGN KEY (NodeId) REFERENCES ProxyNode(Id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS idx_quarantine_node_active ON NodeQuarantine(NodeId, IsActive);
            CREATE INDEX IF NOT EXISTS idx_quarantine_expires ON NodeQuarantine(ExpiresAt);

            CREATE TABLE IF NOT EXISTS HousekeepingState (
                Id                 TEXT PRIMARY KEY DEFAULT 'singleton',
                LastRunAt          TEXT,
                LastRunStatus      TEXT,
                LastRunSummaryJson TEXT
            );

            CREATE TABLE IF NOT EXISTS AutomationEvent (
                Id          INTEGER PRIMARY KEY AUTOINCREMENT,
                Timestamp   TEXT NOT NULL,
                EventType   TEXT NOT NULL,
                NodeId      TEXT,
                Message     TEXT NOT NULL,
                Detail      TEXT
            );

            CREATE INDEX IF NOT EXISTS idx_autoevent_time ON AutomationEvent(Timestamp DESC);
            """, ct);

        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "OrphanedAt", "TEXT", ct);
    }

    private static async Task Migration_006_RoutingEngine(SqliteConnection conn, CancellationToken ct)
    {
        await ExecuteNonQueryAsync(conn, """
            CREATE TABLE IF NOT EXISTS RoutingProfile (
                Id             TEXT PRIMARY KEY,
                Name           TEXT NOT NULL,
                PresetType     TEXT NOT NULL,
                Description    TEXT,
                FallbackTarget TEXT NOT NULL DEFAULT 'Proxy',
                IsDefault      INTEGER NOT NULL DEFAULT 0,
                IsBuiltIn      INTEGER NOT NULL DEFAULT 0,
                UpdatedAt      TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS RoutingRule (
                Id             TEXT PRIMARY KEY,
                ProfileId      TEXT NOT NULL,
                Priority       INTEGER NOT NULL DEFAULT 500,
                MatchType      TEXT NOT NULL,
                MatchValue     TEXT NOT NULL,
                Target         TEXT NOT NULL,
                Port           TEXT,
                Protocol       TEXT,
                ServiceGroupId TEXT,
                Description    TEXT,
                IsEnabled      INTEGER NOT NULL DEFAULT 1,
                FOREIGN KEY (ProfileId) REFERENCES RoutingProfile(Id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS idx_routingrule_profile_prio ON RoutingRule(ProfileId, Priority DESC);

            CREATE TABLE IF NOT EXISTS RoutingApplication (
                Id             TEXT PRIMARY KEY,
                ProfileId      TEXT NOT NULL,
                DisplayName    TEXT NOT NULL,
                ExecutableName TEXT NOT NULL,
                ExecutablePath TEXT,
                Target         TEXT NOT NULL,
                IsEnabled      INTEGER NOT NULL DEFAULT 1,
                FOREIGN KEY (ProfileId) REFERENCES RoutingProfile(Id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS idx_routingapp_profile ON RoutingApplication(ProfileId);

            CREATE TABLE IF NOT EXISTS RoutingServiceOverride (
                Id             TEXT PRIMARY KEY,
                ProfileId      TEXT NOT NULL,
                ServiceGroupId TEXT NOT NULL,
                Target         TEXT NOT NULL,
                IsEnabled      INTEGER NOT NULL DEFAULT 1,
                FOREIGN KEY (ProfileId) REFERENCES RoutingProfile(Id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS DnsRoutingSettings (
                ProfileId               TEXT PRIMARY KEY,
                DirectDnsServer         TEXT NOT NULL DEFAULT '77.88.8.8',
                ProxyDnsServer          TEXT NOT NULL DEFAULT 'https://1.1.1.1/dns-query',
                BootstrapDnsServer      TEXT NOT NULL DEFAULT '8.8.8.8',
                EnableDnsHijack         INTEGER NOT NULL DEFAULT 1,
                EnableDnsLeakProtection INTEGER NOT NULL DEFAULT 1,
                FOREIGN KEY (ProfileId) REFERENCES RoutingProfile(Id) ON DELETE CASCADE
            );
            """, ct);
    }

    private static async Task Migration_005_DesiredState(SqliteConnection conn, CancellationToken ct)
    {
        await AddColumnIfNotExistsAsync(conn, "DesiredState", "DesiredVpnState", "TEXT DEFAULT 'Disconnected'", ct);
        await AddColumnIfNotExistsAsync(conn, "DesiredState", "DesiredConnectionMode", "TEXT DEFAULT 'SystemProxy'", ct);
        await AddColumnIfNotExistsAsync(conn, "DesiredState", "AutoEnabled", "INTEGER NOT NULL DEFAULT 1", ct);
        await AddColumnIfNotExistsAsync(conn, "DesiredState", "SelectedRoutingPreset", "TEXT DEFAULT 'BypassLanAndChina'", ct);
        await AddColumnIfNotExistsAsync(conn, "DesiredState", "LastKnownWorkingNodeId", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "DesiredState", "StartWithWindows", "INTEGER NOT NULL DEFAULT 0", ct);
        await AddColumnIfNotExistsAsync(conn, "DesiredState", "StartMinimizedToTray", "INTEGER NOT NULL DEFAULT 1", ct);
        await AddColumnIfNotExistsAsync(conn, "DesiredState", "UpdatedAt", "TEXT", ct);
    }

    private static async Task Migration_004_ActiveConnectionEvents(SqliteConnection conn, CancellationToken ct)
    {
        await ExecuteNonQueryAsync(conn, """
            CREATE TABLE IF NOT EXISTS ActiveConnectionEvent (
                Id          INTEGER PRIMARY KEY AUTOINCREMENT,
                Timestamp   TEXT NOT NULL,
                EventType   TEXT NOT NULL,
                FromNodeId  TEXT,
                ToNodeId    TEXT,
                CoreId      TEXT,
                Reason      TEXT,
                FailureType TEXT NOT NULL DEFAULT 'None',
                DurationMs  INTEGER NOT NULL DEFAULT 0
            );

            CREATE INDEX IF NOT EXISTS idx_connevent_time ON ActiveConnectionEvent(Timestamp DESC);
            """, ct);
    }

    private static async Task Migration_003_HealthAndScoringEngine(SqliteConnection conn, CancellationToken ct)
    {
        await AddColumnIfNotExistsAsync(conn, "NodeHealth", "Status", "TEXT DEFAULT 'Unknown'", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealth", "Confidence", "INTEGER NOT NULL DEFAULT 0", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealth", "SampleCount", "INTEGER NOT NULL DEFAULT 0", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealth", "P95RttMs", "INTEGER NOT NULL DEFAULT -1", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealth", "EndpointLatencyMs", "INTEGER NOT NULL DEFAULT -1", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealth", "ProxyLatencyMs", "INTEGER NOT NULL DEFAULT -1", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealth", "HttpLatencyMs", "INTEGER NOT NULL DEFAULT -1", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealth", "PublicEgressIp", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealth", "LastScoreBreakdownJson", "TEXT", ct);

        // Ensure all NodeHealthSample columns exist before adding indexes
        await AddColumnIfNotExistsAsync(conn, "NodeHealthSample", "SampledAt", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealthSample", "LevelReached", "INTEGER NOT NULL DEFAULT 0", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealthSample", "IsSuccess", "INTEGER NOT NULL DEFAULT 0", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealthSample", "FailureType", "TEXT NOT NULL DEFAULT 'None'", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealthSample", "ErrorMessage", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealthSample", "EndpointLatencyMs", "INTEGER NOT NULL DEFAULT -1", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealthSample", "ProxyLatencyMs", "INTEGER NOT NULL DEFAULT -1", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealthSample", "HttpLatencyMs", "INTEGER NOT NULL DEFAULT -1", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealthSample", "TotalLatencyMs", "INTEGER NOT NULL DEFAULT -1", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealthSample", "CoreId", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealthSample", "CoreVersion", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealthSample", "HealthTargetId", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "NodeHealthSample", "SessionId", "TEXT", ct);

        await ExecuteNonQueryAsync(conn, """
            CREATE INDEX IF NOT EXISTS idx_healthsample_node_sampled ON NodeHealthSample(NodeId, SampledAt DESC);
            CREATE INDEX IF NOT EXISTS idx_healthsample_session ON NodeHealthSample(SessionId);
            """, ct);
    }

    private static async Task Migration_002_SubscriptionNodeSourcesAndMetadata(SqliteConnection conn, CancellationToken ct)
    {
        // Check and add columns safely if missing
        await ExecuteNonQueryAsync(conn, """
            CREATE TABLE IF NOT EXISTS SubscriptionNodeSource (
                SubscriptionId TEXT NOT NULL,
                NodeId         TEXT NOT NULL,
                SourceRemark   TEXT,
                LastSeenAt     TEXT NOT NULL,
                PRIMARY KEY (SubscriptionId, NodeId),
                FOREIGN KEY (SubscriptionId) REFERENCES Subscription(Id) ON DELETE CASCADE,
                FOREIGN KEY (NodeId) REFERENCES ProxyNode(Id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS idx_subnodesource_subid ON SubscriptionNodeSource(SubscriptionId);
            CREATE INDEX IF NOT EXISTS idx_subnodesource_nodeid ON SubscriptionNodeSource(NodeId);
            CREATE INDEX IF NOT EXISTS idx_proxynode_fingerprint_norm ON ProxyNode(Fingerprint);
            CREATE INDEX IF NOT EXISTS idx_proxynode_protocol ON ProxyNode(Protocol);
            CREATE INDEX IF NOT EXISTS idx_proxynode_legacy ON ProxyNode(IsLegacyActive);
            """, ct);

        await AddColumnIfNotExistsAsync(conn, "Subscription", "LastErrorType", "TEXT DEFAULT 'None'", ct);
        await AddColumnIfNotExistsAsync(conn, "Subscription", "LastErrorMessage", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "Subscription", "LastContentHash", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "Subscription", "LastImportedNodeCount", "INTEGER NOT NULL DEFAULT 0", ct);
        await AddColumnIfNotExistsAsync(conn, "Subscription", "LastHealthySnapshotNodeCount", "INTEGER NOT NULL DEFAULT 0", ct);
        await AddColumnIfNotExistsAsync(conn, "Subscription", "NextUpdateAt", "TEXT", ct);

        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "CustomRemark", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "Plugin", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "PluginOpts", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "ParsedSuccessfully", "INTEGER NOT NULL DEFAULT 1", ct);
        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "IsRunnableByInstalledCore", "INTEGER NOT NULL DEFAULT 1", ct);
        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "HeaderType", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "Insecure", "INTEGER NOT NULL DEFAULT 0", ct);
        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "SpiderX", "TEXT", ct);
        await AddColumnIfNotExistsAsync(conn, "ProxyNode", "AlterId", "INTEGER NOT NULL DEFAULT 0", ct);
    }

    private static async Task AddColumnIfNotExistsAsync(SqliteConnection conn, string tableName, string columnName, string columnDefinition, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({tableName});";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var exists = false;
        while (await reader.ReadAsync(ct))
        {
            var name = reader.GetString(1);
            if (string.Equals(name, columnName, StringComparison.OrdinalIgnoreCase))
            {
                exists = true;
                break;
            }
        }

        if (!exists)
        {
            await ExecuteNonQueryAsync(conn, $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition};", ct);
        }
    }

    private static async Task Migration_001_InitialSchema(SqliteConnection conn, CancellationToken ct)
    {
        const string sql = """
            CREATE TABLE IF NOT EXISTS Subscription (
                Id                    TEXT PRIMARY KEY,
                Name                  TEXT NOT NULL,
                Url                   TEXT NOT NULL,
                Enabled               INTEGER NOT NULL DEFAULT 1,
                UpdateIntervalMinutes INTEGER NOT NULL DEFAULT 60,
                FetchMode             TEXT NOT NULL DEFAULT 'Auto',
                LastAttemptAt         TEXT,
                LastSuccessAt         TEXT,
                LastHttpStatus        INTEGER,
                ETag                  TEXT,
                LastModified          TEXT,
                NodeCount             INTEGER NOT NULL DEFAULT 0,
                HealthyNodeCount      INTEGER NOT NULL DEFAULT 0,
                SortOrder             INTEGER NOT NULL DEFAULT 0,
                CreatedAt             TEXT NOT NULL,
                UpdatedAt             TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS ProxyNode (
                Id               TEXT PRIMARY KEY,
                SubscriptionId   TEXT,
                Protocol         TEXT NOT NULL,
                Address          TEXT NOT NULL,
                Port             INTEGER NOT NULL,
                UserId           TEXT,
                Password         TEXT,
                Security         TEXT NOT NULL DEFAULT 'None',
                Flow             TEXT,
                SsMethod         TEXT,
                Transport        TEXT NOT NULL DEFAULT 'Raw',
                Host             TEXT,
                Path             TEXT,
                ServiceName      TEXT,
                Sni              TEXT,
                Alpn             TEXT,
                AlterId          INTEGER NOT NULL DEFAULT 0,
                Fingerprint      TEXT,
                PublicKey        TEXT,
                ShortId          TEXT,
                HeaderType       TEXT,
                Insecure         INTEGER NOT NULL DEFAULT 0,
                SpiderX          TEXT,
                Remark           TEXT NOT NULL DEFAULT '',
                Country          TEXT,
                FingerprintHash  TEXT NOT NULL,
                IsManual         INTEGER NOT NULL DEFAULT 0,
                IsFavorite       INTEGER NOT NULL DEFAULT 0,
                IsExcluded       INTEGER NOT NULL DEFAULT 0,
                IsLegacyActive   INTEGER NOT NULL DEFAULT 0,
                SourceUri        TEXT,
                CreatedAt        TEXT NOT NULL,
                UpdatedAt        TEXT NOT NULL,
                LastSeenInSubAt  TEXT,
                FOREIGN KEY (SubscriptionId) REFERENCES Subscription(Id)
            );

            CREATE UNIQUE INDEX IF NOT EXISTS idx_proxynode_fingerprint
                ON ProxyNode(FingerprintHash);
            CREATE INDEX IF NOT EXISTS idx_proxynode_subscription
                ON ProxyNode(SubscriptionId);

            CREATE TABLE IF NOT EXISTS NodeHealth (
                NodeId              TEXT PRIMARY KEY,
                LastSuccessAt       TEXT,
                LastFailureAt       TEXT,
                LastFailureReason   TEXT,
                LastFailureType     TEXT NOT NULL DEFAULT 'None',
                SuccessCount        INTEGER NOT NULL DEFAULT 0,
                FailureCount        INTEGER NOT NULL DEFAULT 0,
                ConsecutiveFailures INTEGER NOT NULL DEFAULT 0,
                ConsecutiveSuccesses INTEGER NOT NULL DEFAULT 0,
                MedianRttMs         REAL,
                LastRttMs           REAL,
                JitterMs            REAL,
                Availability1h      REAL,
                Availability24h     REAL,
                Availability7d      REAL,
                Score               REAL NOT NULL DEFAULT 0,
                LastTestedAt        TEXT,
                LastLayerReached    INTEGER NOT NULL DEFAULT 0,
                FOREIGN KEY (NodeId) REFERENCES ProxyNode(Id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS NodeHealthSample (
                Id                INTEGER PRIMARY KEY AUTOINCREMENT,
                NodeId            TEXT NOT NULL,
                SampledAt         TEXT NOT NULL,
                LevelReached      INTEGER NOT NULL DEFAULT 0,
                IsSuccess         INTEGER NOT NULL DEFAULT 0,
                FailureType       TEXT NOT NULL DEFAULT 'None',
                ErrorMessage      TEXT,
                EndpointLatencyMs INTEGER NOT NULL DEFAULT -1,
                ProxyLatencyMs    INTEGER NOT NULL DEFAULT -1,
                HttpLatencyMs     INTEGER NOT NULL DEFAULT -1,
                TotalLatencyMs    INTEGER NOT NULL DEFAULT -1,
                CoreId            TEXT,
                CoreVersion       TEXT,
                HealthTargetId    TEXT,
                SessionId         TEXT,
                FOREIGN KEY (NodeId) REFERENCES ProxyNode(Id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS idx_healthsample_node_sampled
                ON NodeHealthSample(NodeId, SampledAt DESC);

            CREATE TABLE IF NOT EXISTS DesiredState (
                Id           TEXT PRIMARY KEY DEFAULT 'singleton',
                VpnOn        INTEGER NOT NULL DEFAULT 0,
                Mode         TEXT NOT NULL DEFAULT 'SystemProxy',
                AutoSelectOn INTEGER NOT NULL DEFAULT 1,
                ActiveNodeId TEXT,
                SavedAt      TEXT NOT NULL
            );

            INSERT OR IGNORE INTO DesiredState (Id, VpnOn, Mode, AutoSelectOn, SavedAt)
            VALUES ('singleton', 0, 'SystemProxy', 1, datetime('now'));

            CREATE TABLE IF NOT EXISTS AppEvent (
                Id          INTEGER PRIMARY KEY AUTOINCREMENT,
                OccurredAt  TEXT NOT NULL,
                Category    TEXT NOT NULL,
                Level       TEXT NOT NULL,
                Message     TEXT NOT NULL,
                Detail      TEXT
            );

            CREATE INDEX IF NOT EXISTS idx_appevent_time ON AppEvent(OccurredAt DESC);

            CREATE TABLE IF NOT EXISTS CoreVersion (
                CoreName       TEXT NOT NULL,
                Slot           TEXT NOT NULL,
                Version        TEXT NOT NULL,
                ExecutablePath TEXT NOT NULL,
                InstalledAt    TEXT NOT NULL,
                SmokeTested    INTEGER NOT NULL DEFAULT 0,
                SmokeTestedAt  TEXT,
                PRIMARY KEY (CoreName, Slot)
            );
            """;

        await ExecuteNonQueryAsync(conn, sql, ct);
    }

    private static async Task ExecuteNonQueryAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
