# Resource Package Manager (Routing Assets)

## 1. Overview
The **Resource Package Manager** (`IResourcePackageManager` / `ResourcePackageManager`) manages auxiliary routing data assets independently from executable core binaries:
- `geoip.dat` (MaxMind / Loyalsoldier GeoIP database)
- `geosite.dat` (Domain lists for censorship/bypass rules)
- `Country.mmdb` (MaxMind MMDB binary IP database)
- `russia-inside.srs` / `russia-outside.srs` (sing-box binary rule sets)

## 2. Directory Layout & Pipeline
```
runtime/
└── resources/
    ├── geoip.dat                 <- Active production files
    ├── geosite.dat
    ├── Country.mmdb
    ├── staging/                  <- Download & verification sandbox
    │   └── geoip.dat
    └── backup/                   <- Previous known-good copies for rollback
        └── geoip.dat
```

## 3. Staged Resource Activation
1. **Stage**: Downloads candidate resource into `runtime/resources/staging/`.
2. **Validate**: Checks file size (> 0), computes SHA256 hash, and verifies file integrity.
3. **Activate**: Copies existing active file to `backup/`, moves staged file to `runtime/resources/`, updates metadata and SQLite.
4. **Rollback**: If a routing file causes issues, `RollbackAsync` restores from `backup/`.
