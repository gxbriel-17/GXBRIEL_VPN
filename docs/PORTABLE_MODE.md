# GXBRIEL_VPN — Portable Mode Specification

## 1. Concept
Portable Mode enables GXBRIEL_VPN to run entirely from any folder or removable storage device without modifying the host Windows registry, AppData, or creating persistent global system state.

## 2. Activation
Portable mode is automatically enabled when:
- The file `portable.lock` exists in the application root directory; OR
- The application executable directory is named `*portable*`.

## 3. Directory Layout in Portable Mode
```
GXBRIEL_VPN/
├── GXBRIEL.VPN.App.exe
├── GXBRIEL.VPN.Updater.exe
├── portable.lock
├── data/
│   ├── gxbriel_vpn.db
│   ├── gxbriel_vpn.db-wal
│   ├── gxbriel_vpn.db-shm
│   └── backups/
├── runtime/
│   ├── cores/
│   │   ├── xray/
│   │   └── sing-box/
│   └── routing/
│       ├── geoip.dat
│       ├── geosite.dat
│       └── Country.mmdb
└── logs/
```

## 4. Path & State Isolation
- SQLite database is created inside `./data/gxbriel_vpn.db`.
- Process logs and crash traces are saved to `./logs/`.
- Temporary downloads and update extractions use `./temp/` and `./staging/`.
- No Windows Start Menu or Uninstall registry keys are created.
