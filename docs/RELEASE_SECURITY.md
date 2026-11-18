# GXBRIEL_VPN — Release Security & Integrity Specification

## 1. Threat Model & Mitigation Controls

| Risk | Threat Description | GXBRIEL_VPN Mitigation |
| :--- | :--- | :--- |
| **Tampered Update Binary** | Attacker MITMs or modifies update package. | Strict SHA-256 hash validation against signed/trusted manifest before extraction. |
| **Zip Slip Attack** | Malicious zip archive with `../` path traversal entries designed to overwrite system files. | Canonical path traversal validation during extraction in `ApplicationUpdateService`. Any entry escaping target directory immediately aborts staging. |
| **Data Corruption on Update** | Power loss or crash during SQLite file write or database migration. | SQLite WAL checkpoint (`PRAGMA wal_checkpoint(TRUNCATE)`) executed before atomic pre-update backup snapshot. |
| **Multiple Conflicting Instances** | Multiple instances running concurrently corrupting ports and local database. | Global Named Mutex (`Local\GXBRIEL_VPN_{hash}`) + Named Pipe IPC to bring existing instance to focus. |
| **Stale Proxy Leakage** | Crash leaving Windows system proxy configured to an inactive port, cutting off user internet. | Crash recovery hooks, uninstaller proxy disarm, and heartbeat stale proxy detector. |

## 2. Release Provenance
Each build emits `RELEASE_MANIFEST.json` documenting:
- Semantic version and build channel (`Stable` / `Beta` / `Dev`).
- Target architecture (`win-x64` / `win-arm64`).
- Bundled core versions (`xray 26.1.1`, `sing-box 1.13.19`).
- Complete list of file SHA-256 checksums.
