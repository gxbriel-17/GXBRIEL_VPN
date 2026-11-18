# GXBRIEL_VPN — Application Rollback & Recovery Guide

## 1. Overview
When a newly installed version of GXBRIEL_VPN experiences startup errors, fatal crashes, or fails self-checks, the system initiates an automated or user-triggered rollback.

## 2. Recovery Mechanics
1. **KnownGood Directory**:
   - Location: `%LocalAppData%\GXBRIEL_VPN\data\KnownGoodApp\`
   - Stores the last confirmed working application binary set.
2. **Database State Restoration**:
   - When a rollback is requested, `IDatabaseBackupService` scans the backups directory for the corresponding `pre_update_{version}_*.db` snapshot.
   - Restores the exact database schema and records present prior to the upgrade.
3. **Helper Execution**:
   - Launches `GXBRIEL.VPN.Updater.exe --backup "{KnownGoodDir}" --target "{AppDir}" --wait-pid {PID} --restart GXBRIEL.VPN.App.exe --rollback`.
   - Replaces faulty files with KnownGood binaries and restarts the application.
