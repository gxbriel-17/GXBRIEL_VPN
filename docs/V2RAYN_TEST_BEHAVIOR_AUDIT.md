# v2rayN Test Behavior Audit & Inspection Report

## Overview
This document records the exact observable testing mechanics and behavior in the reference v2rayN codebase (`source and reference/v2rayN-master/v2rayN/`).

---

## 1. Test Actions & Pipelines

### A. RealPing Pipeline
- **Source File**: `ServiceLib/Services/SpeedtestService.cs`
- **Method**: `RunRealPingBatchAsync`, `RunRealPingAsync`, `DoRealPing`
- **Handler**: `ServiceLib/Handler/ConnectionHandler.cs` -> `GetRealPingTime`
- **Behavior**:
  1. Groups nodes by Core Type (Xray / sing-box) with batch size (`SpeedTestPageSize`, default 100).
  2. Launches temporary core process with config generated for the batch (`CoreManager.Instance.LoadCoreConfigSpeedtest`). Each node gets an assigned local SOCKS5 inbound port (`socks5://127.0.0.1:{port}`).
  3. Waits 1000ms for core initialization.
  4. Runs `DoRealPing` in parallel (`Parallel.ForEachAsync`):
     - Connects `HttpClient` via `SocketsHttpHandler` with `Proxy = new WebProxy("socks5://127.0.0.1:{port}")`.
     - Target URL is `SpeedPingTestUrl` (default `https://www.google.com/generate_204` or `https://cp.cloudflare.com/generate_204`).
     - Performs 2 sequential GET requests through the proxy, measures latency via `Stopwatch`, takes the lowest positive RTT (`oneTime.Where(x => x > 0).OrderBy(x => x).FirstOrDefault()`).
     - If response is positive, records latency in milliseconds.
     - If request throws exception or times out (`Global.LocalFetch`), returns `-1` (Failed / Unreachable).
  5. If batch contains failed nodes, optionally retries the failed part with reduced batch size (`pageSizeNext = pageSize / 2`).

### B. Speedtest Pipeline
- **Source File**: `ServiceLib/Services/SpeedtestService.cs`
- **Method**: `DoSpeedTest`, `RunMixedTestAsync`
- **Helper**: `ServiceLib/Helper/DownloaderHelper.cs` -> `DownloadDataAsync4Speed`
- **Behavior**:
  1. Speedtest is executed ONLY if RealPing succeeded (`if (delay > 0)`).
  2. Uses `Downloader.DownloadService` via `DownloaderHelper.Instance.DownloadDataAsync4Speed`.
  3. Downloads test payload from `SpeedTestUrl` (e.g. 25MB–50MB test file) through local SOCKS proxy.
  4. Measures throughput in bytes/second, converts to Mbps (`(maxSpeed / 1000 / 1000).ToString("#0.0")`).
  5. If error occurs or download fails, reports error string or `"0"`, but does NOT invalidate previously recorded RealPing latency.

### C. MixedTest Pipeline
- **Source File**: `ServiceLib/Services/SpeedtestService.cs`
- **Method**: `RunMixedTestAsync`
- **Behavior**:
  1. Runs per-node isolated test with configured concurrency (`MixedConcurrencyCount`).
  2. For each node, starts isolated core instance (`CoreManager.Instance.LoadCoreConfigSpeedtest(it)`).
  3. Executes `DoRealPing(it)`.
  4. If `delay > 0`, immediately executes `DoSpeedTest(...)`.
  5. Stops and disposes the temporary core process.

---

## 2. Core Launch & Local Inbound Semantics

### A. Core Launch
- **Source File**: `ServiceLib/Manager/CoreManager.cs`
- **Method**: `LoadCoreConfigSpeedtest`
- **Behavior**:
  - Writes ephemeral config file `guiConfigs/speedtest_{guid}.json`.
  - Inbound protocol is `socks` (SOCKS5), listening on `127.0.0.1`.
  - Uses `xray.exe run -c {configPath}`.
  - Verifies port availability with `SocksPortCheck` before traffic forwarding.

### B. Timeout & SOCKS Port Check
- **Source File**: `ServiceLib/Services/DownloadService.cs`
- **Method**: `SocksPortCheck`
- **Behavior**:
  - Sends SOCKS5 greeting `[0x05, 0x01, 0x00]`.
  - Expects response `[0x05, 0x00]` within timeout.
  - If refused, retries every 50ms up to `Global.LocalFetch` timeout.

---

## 3. Results & Eligibility Taxonomy

| Result State | v2rayN Representation | GX Semantic Equivalent |
|---|---|---|
| RealPing Success | Integer milliseconds > 0 | `ConnectivityStatus.Healthy`, `LatencyMs > 0` |
| RealPing Timeout / Refused | `-1` / empty | `ConnectivityStatus.Unavailable`, `Latency = null` |
| Speedtest Eligible | `delay > 0` | `probeResult.IsSuccess && HttpLatencyMs > 0` |
| Speedtest Success | Decimal string > 0 Mbps | `SpeedTestStatus.Success`, `SpeedMbps = X.X` |
| Speedtest Failure | Error message / `0` | `SpeedTestStatus.Failed`, `SpeedMbps = null` (Node remains Healthy) |
| Speedtest Skipped | `ResUI.SpeedtestingSkip` | `SpeedTestStatus.NotApplicable`, `SpeedMbps = null` |

---

## 4. Architectural Differences & GX Implementations

1. **Non-destructive Health**:
   - v2rayN never deletes a node from database due to ping or speed failure.
   - GX strictly conforms: `Dead is not Delete`.

2. **Decoupled Speed from Connectivity**:
   - In v2rayN, delay and speed are separate columns in `ProfileItem`.
   - In GX, `ConnectivityStatus`, `SpeedTestStatus`, and `SpeedMbps` are decoupled.

3. **Security Standards**:
   - v2rayN uses strict X.509 SSL validation with optional custom PEM certificate policy (`CertPemManager`).
   - GX strictly enforces platform X.509 validation by default, with optional per-subscription unverified TLS flags.
