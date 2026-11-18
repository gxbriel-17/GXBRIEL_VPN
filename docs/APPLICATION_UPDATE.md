# GXBRIEL_VPN — Application Self-Updater Engine

## 1. Architecture
Application updates in GXBRIEL_VPN are managed by `IApplicationUpdateService` in conjunction with the standalone helper executable `GXBRIEL.VPN.Updater.exe`.

```mermaid
flowchart TD
    A[CheckForUpdateAsync] -->|Download Manifest| B{Newer Version?}
    B -->|No| C[Current Version Valid]
    B -->|Yes| D[DownloadAndStageUpdateAsync]
    D -->|Verify SHA-256| E{Hash Match?}
    E -->|No| F[Fail & Delete Temp Zip]
    E -->|Yes| G[Zip-Slip Protected Staging]
    G --> H[ApplyUpdateAndRestartAsync]
    H -->|Checkpoint SQLite WAL| I[Create DB Backup]
    I -->|Disarm Proxy| J[Launch GXBRIEL.VPN.Updater.exe]
    J --> K[Close Current Process]
    K --> L[Atomic File Replacement]
    L --> M[Restart App with New Version]
    M --> N[CheckAndCommitPostUpdateAsync]
```

## 2. Distinction Between Core and Application Updates
- **CorePackageManager (`ICorePackageManager`)**: Manages external network proxy binaries (`xray.exe`, `sing-box.exe`) located in `%LocalAppData%\GXBRIEL_VPN\runtime\cores\`.
- **ApplicationUpdateService (`IApplicationUpdateService`)**: Manages the desktop client (`GXBRIEL.VPN.App.exe`), assemblies, and `GXBRIEL.VPN.Updater.exe`.

## 3. Channels
- `Stable`: Default production channel. Only receives officially released builds.
- `Beta`: Preview releases with latest feature enhancements and protocol additions.
- `Dev`: Nightly/development builds.

## 4. Safety Guarantees
1. **Pre-Update SQLite Snapshot**: Before any files are replaced, `PRAGMA wal_checkpoint(TRUNCATE)` is executed and the entire database is archived with its schema version in `%LocalAppData%\GXBRIEL_VPN\backups\`.
2. **Atomic Helper Staging**: Replacement is handled out-of-process with file-lock retries.
3. **KnownGood Backup**: Working application assemblies are copied into `KnownGoodApp/` prior to overwriting.
