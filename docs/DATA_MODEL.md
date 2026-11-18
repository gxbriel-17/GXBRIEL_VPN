# GXBRIEL_VPN — Data Model Specification

## 1. Relational Database Schema (SQLite)

The data layer uses SQLite with WAL (`Write-Ahead Logging`) mode, synchronous = NORMAL, and strict foreign keys enabled. Current Migration Version: **2**.

```sql
-- Subscriptions table
CREATE TABLE IF NOT EXISTS Subscription (
    Id                    TEXT PRIMARY KEY,
    Name                  TEXT NOT NULL,
    Url                   TEXT NOT NULL,
    Enabled               INTEGER NOT NULL DEFAULT 1,
    UpdateIntervalMinutes INTEGER NOT NULL DEFAULT 1440,
    FetchMode             TEXT NOT NULL DEFAULT 'Auto', -- Direct, ThroughCurrentProxy, Auto
    LastAttemptAt         TEXT,
    LastSuccessAt         TEXT,
    NextUpdateAt          TEXT,
    LastHttpStatus        INTEGER,
    LastErrorType         TEXT DEFAULT 'None',
    LastErrorMessage      TEXT,
    ETag                  TEXT,
    LastModified          TEXT,
    LastContentHash       TEXT,
    LastImportedNodeCount INTEGER NOT NULL DEFAULT 0,
    LastHealthySnapshotNodeCount INTEGER NOT NULL DEFAULT 0,
    SortOrder             INTEGER NOT NULL DEFAULT 0,
    CreatedAt             TEXT NOT NULL,
    UpdatedAt             TEXT NOT NULL
);

-- Normalized Proxy Nodes (Canonical unique connectivity identities)
CREATE TABLE IF NOT EXISTS ProxyNode (
    Id               TEXT PRIMARY KEY,
    SubscriptionId   TEXT,
    Protocol         TEXT NOT NULL,           -- Vless, Vmess, Trojan, Shadowsocks, Hysteria2, Tuic, etc.
    Address          TEXT NOT NULL,
    Port             INTEGER NOT NULL,
    UserId           TEXT,                      -- UUID or User string
    Password         TEXT,                      -- Auth token / password
    Security         TEXT NOT NULL DEFAULT 'None', -- None, Tls, Reality
    Flow             TEXT,                      -- xtls-rprx-vision
    SsMethod         TEXT,                      -- aes-128-gcm, aes-256-gcm, 2022-blake3-aes-128-gcm
    Transport        TEXT NOT NULL DEFAULT 'Tcp', -- Tcp, Ws, Grpc, HttpUpgrade, Xhttp, Kcp, Quic
    Host             TEXT,
    Path             TEXT,
    ServiceName      TEXT,                      -- gRPC service name
    Sni              TEXT,
    Alpn             TEXT,
    Fingerprint      TEXT,                      -- TLS client fingerprint (e.g. chrome, safari)
    PublicKey        TEXT,                      -- REALITY public key
    ShortId          TEXT,                      -- REALITY short ID
    Remark           TEXT NOT NULL DEFAULT '',
    CustomRemark     TEXT,                      -- User override rename
    Country          TEXT DEFAULT 'XX',
    FingerprintHash  TEXT NOT NULL UNIQUE,     -- Canonical SHA-256 Fingerprint V3
    Plugin           TEXT,                      -- Shadowsocks plugin (e.g. v2ray-plugin)
    PluginOpts       TEXT,
    ObfsType         TEXT,                      -- Hysteria 2 obfs (e.g. salamander)
    ObfsPassword     TEXT,                      -- Hysteria 2 obfs password
    CongestionControl TEXT,                     -- TUIC congestion control (e.g. bbr, cubic)
    UdpRelayMode     TEXT,                      -- TUIC UDP relay mode (e.g. native, quic)
    Insecure         INTEGER NOT NULL DEFAULT 0,
    Ports            TEXT,                      -- Port hopping range (e.g. 20000-40000)
    UpMbps           INTEGER,                   -- Upload bandwidth limit
    DownMbps         INTEGER,                   -- Download bandwidth limit
    ParsedSuccessfully INTEGER NOT NULL DEFAULT 1,
    IsRunnableByInstalledCore INTEGER NOT NULL DEFAULT 1,
    IsManual         INTEGER NOT NULL DEFAULT 0,
    IsFavorite       INTEGER NOT NULL DEFAULT 0,
    IsExcluded       INTEGER NOT NULL DEFAULT 0,
    IsLegacyActive   INTEGER NOT NULL DEFAULT 0, -- Active node removed from source but preserved
    SourceUri        TEXT,
    CreatedAt        TEXT NOT NULL,
    UpdatedAt        TEXT NOT NULL,
    LastSeenInSubAt  TEXT,
    FOREIGN KEY (SubscriptionId) REFERENCES Subscription(Id) ON DELETE SET NULL
);

-- Multi-Source Node Ownership Mapping (Many-to-Many)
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
CREATE INDEX IF NOT EXISTS idx_proxynode_fingerprint_norm ON ProxyNode(FingerprintHash);
CREATE INDEX IF NOT EXISTS idx_proxynode_protocol ON ProxyNode(Protocol);
CREATE INDEX IF NOT EXISTS idx_proxynode_legacy ON ProxyNode(IsLegacyActive);

-- Health and telemetry metrics
CREATE TABLE IF NOT EXISTS NodeHealth (
    NodeId              TEXT PRIMARY KEY,
    Status              TEXT NOT NULL DEFAULT 'Unknown', -- Healthy, Degraded, Dead, Unknown
    LastSuccessAt       TEXT,
    LastFailureAt       TEXT,
    LastFailureReason   TEXT,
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

-- Historical RTT Samples
CREATE TABLE IF NOT EXISTS NodeHealthSample (
    Id        INTEGER PRIMARY KEY AUTOINCREMENT,
    NodeId    TEXT NOT NULL,
    TestedAt  TEXT NOT NULL,
    RttMs     REAL,
    Success   INTEGER NOT NULL,
    Reason    TEXT,
    Layer     INTEGER NOT NULL,
    FOREIGN KEY (NodeId) REFERENCES ProxyNode(Id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS idx_healthsample_nodeid_time ON NodeHealthSample(NodeId, TestedAt DESC);

-- Application State & Desired State
CREATE TABLE IF NOT EXISTS AppState (
    Key   TEXT PRIMARY KEY,
    Value TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS DesiredState (
    Id           TEXT PRIMARY KEY DEFAULT 'singleton',
    VpnOn        INTEGER NOT NULL DEFAULT 0,
    Mode         TEXT NOT NULL DEFAULT 'SystemProxy',
    AutoSelectOn INTEGER NOT NULL DEFAULT 1,
    ActiveNodeId TEXT,
    SavedAt      TEXT NOT NULL
);

-- Event Logging
CREATE TABLE IF NOT EXISTS AppEvent (
    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
    OccurredAt  TEXT NOT NULL,
    Category    TEXT NOT NULL,
    Level       TEXT NOT NULL,
    Message     TEXT NOT NULL,
    Detail      TEXT
);

CREATE INDEX IF NOT EXISTS idx_appevent_time ON AppEvent(OccurredAt DESC);
```

---

## 2. Deterministic Node Fingerprint Calculation (Fingerprint V2)

To guarantee reliable deduplication across distinct subscription sources without false duplications caused by variable user remarks, query parameter ordering, or percent-encoding, `Fingerprint V2` normalizes all connectivity-significant components:

$$\text{Fingerprint} = \text{SHA-256}(\text{Protocol} : \text{Address} : \text{Port} : \text{Auth} : \text{Transport} : \text{Security} : \text{SNI} : \text{Flow} : \text{PublicKey} : \text{ShortId} : \text{Path} : \text{Host} : \text{ALPN} : \text{TlsFp} : \text{SsMethod} : \text{Plugin})$$

### Normalization Rules:
1. **Case Normalization**: `Protocol`, `Address` (IDN-normalized), `Transport`, `Security`, `SNI`, `Flow`, `ShortId`, `Host`, `ALPN`, `TlsFp`, `SsMethod`, `Plugin` are trimmed and lowercased.
2. **Path Normalization**: Trailing slashes stripped (except root `/`), leading slash normalized.
3. **ALPN Normalization**: Comma-separated protocols sorted alphabetically.
4. **Remark Exclusion**: User remarks, emojis, and source names are completely excluded from fingerprint identity.
5. **Parameter Order Invariance**: Order of query parameters in original URI has zero effect on the generated fingerprint.

---

## 3. Secret Protection & Logging Security

Sensitive credentials (`UserId`, `Password`, subscription URLs with authentication tokens) are redacted in logs using `SecretMasker`:
- Tokens, passwords, and UUID query parameters are replaced with `***`.
- Long authentication tokens in memory and summaries are displayed as prefix and suffix only (e.g. `b744...6f43`).

---

## 4. Release, Application Update & Backup Data Models

### 4.1 GXVersionInfo
- `Version` (e.g. `"0.15.5"`)
- `Channel` (`Stable`, `Beta`, `Dev`)
- `Architecture` (`win-x64`, `win-arm64`)
- `CommitSha` / `BuildDate`

### 4.2 ApplicationUpdateManifest
- `Version`: Target semantic release version.
- `Channel`: `Stable` / `Beta` / `Dev`.
- `PublishedAt`: UTC timestamp.
- `ReleaseNotes`: Human-readable markdown change summary.
- `AssetUrl`: Download URI for release ZIP package.
- `Sha256`: Expected SHA-256 hash of the release package.
- `Architecture`: `win-x64` or `win-arm64`.
- `MinimumSupportedVersion`: Upgrade compatibility lower bound.
- `CriticalUpdate`: Boolean flag for emergency security updates.

### 4.3 DatabaseBackupInfo
- `FileName`: Backup artifact file name (e.g. `gxbriel_backup_pre_update_0.16.0_20260924_205500.db`).
- `FilePath`: Absolute path in `%LocalAppData%\GXBRIEL_VPN\backups\`.
- `CreatedAt`: UTC timestamp of backup creation.
- `SizeBytes`: Size of database snapshot file.
- `SchemaVersion`: SQLite schema version integer.
- `Description`: Reason or tag (e.g. `"pre_update_0.16.0"`, `"manual"`).


