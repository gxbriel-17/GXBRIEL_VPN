# HOUSEKEEPING & TRANSACTIONAL DATABASE MAINTENANCE

## 1. Overview
`HousekeepingService` in `GXBRIEL.VPN.Application.Housekeeping` provides safe, previewable, transactional cleanup of SQLite database records and stale runtime files.

---

## 2. Main Capabilities

### A. Non-Destructive Preview (`PreviewHousekeepingAsync`)
Returns `HousekeepingPreview` with:
- List and count of expired orphan nodes eligible for removal.
- Expired health samples count (> 30 days).
- Expired connection events count (> 14 days).
- Expired log files count (> 7 days).
- Temp files count (> 24 hours).
- Estimated bytes reclaimable.

### B. Transactional Execution (`ExecuteHousekeepingAsync`)
1. All database deletions (orphan nodes, health samples, events, expired quarantines) are performed inside an atomic `SqliteTransaction`.
2. Updates `HousekeepingState` singleton record with execution timestamp, status, and summary JSON.
3. If any database operation fails, the transaction is rolled back completely.
4. Filesystem deletions (temporary files, old log files) are executed only after successful database commit.

### C. Strict Path Safety Validation
All filesystem cleanup strictly verifies that candidate paths reside under the canonical `runtime/` root directory using `HousekeepingService.IsSafeChildPath`:
- Path traversal sequences (`..`) and symlink escapes are rejected.
- Paths outside `runtime/` throw safety validation failures.

---

## 3. Database Retention Windows

| Table | Retention Rule |
| :--- | :--- |
| `ProxyNode` (Orphaned) | `OrphanedAt + DeadNodeRetentionDays <= Now` (Default: 7 days) |
| `NodeHealthSample` | Older than 30 days (`SampledAt < Now - 30d`) |
| `ActiveConnectionEvent` | Older than 14 days (`Timestamp < Now - 14d`) |
| `NodeQuarantine` | Inactive and expired > 7 days |
| `HousekeepingState` | Singleton record tracking last run |
