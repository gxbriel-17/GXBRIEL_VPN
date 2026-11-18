# Core Rollback, Version Pinning & Repair

## 1. Rollback Mechanism
When a new core version exhibits unexpected behavior, crashes, or fails self-testing:
1. `RollbackAsync(coreId)` locates the `KnownGoodVersion` and `KnownGoodExecutablePath`.
2. Validates that the known-good executable binary exists intact on disk.
3. Swaps pointers in `current.json` and SQLite database:
   - `CurrentVersion = KnownGoodVersion`
   - `CurrentExecutablePath = KnownGoodExecutablePath`
   - `State = CoreInstallState.Current`
4. Emits `CorePackageEventType.CoreRollback` event.

## 2. Version Pinning
To prevent automatic updates from altering a working environment:
- `PinVersionAsync(coreId, version)` sets `IsPinned = true`, `PinnedVersion = version`, and `ReleaseChannel = ReleaseChannel.Pinned`.
- `DownloadCandidateAsync` respects the pinned state and skips automatic upgrades.

## 3. Repair Workflow
If binary corruption or missing files are detected (`CoreInstallState.Broken`):
1. `RepairAsync(coreId)` verifies `CurrentExecutablePath`. If missing, attempts fallback to `KnownGoodExecutablePath`.
2. If both are missing or corrupted, re-triggers `InstallOrUpdateAsync` to fetch, validate, and restore a fresh copy.
