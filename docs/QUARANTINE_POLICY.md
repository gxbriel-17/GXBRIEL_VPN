# NODE QUARANTINE & REHABILITATION SPECIFICATION

## 1. Principles
1. **Dead is Not Delete**: When a node fails health checks, it is never removed from the database. It enters temporary quarantine (`NodeQuarantine`) and is excluded from AUTO candidate pools until cooldown expires or a successful check occurs.
2. **Failure-Specific Exponential Cooldown**: Cooldown durations scale depending on the exact nature of the failure.
3. **No False Penalties**: If a probe fails due to local baseline network downtime (`BaselineUnavailable`, `LocalDnsUnavailable`) or user cancellation (`Cancelled`), zero quarantine is applied.
4. **Immediate Rehabilitation**: A single successful probe immediately rehabilitates a quarantined node, marking `IsActive = 0`.

---

## 2. Cooldown Scaling Matrix

| Failure Type | Count 1 | Count 2 | Count 3 | Count 4+ | Human-Readable Reason |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **HttpTimeout / EndpointTimeout / ProxyConnectTimeout** | 1 min | 5 min | 15 min | 1 hour | таймаут подключения / передачи данных |
| **EndpointRefused / EndpointUnreachable** | 2 min | 10 min | 1 hour | 1 hour | сервер отклонил соединение / недоступен в сети |
| **TlsFailure / RealityHandshakeFailure / ProtocolHandshake** | 5 min | 30 min | 2 hours | 2 hours | сбой TLS/Reality рукопожатия |
| **AuthenticationFailure** | 2 hours | 2 hours | 2 hours | 2 hours | ошибка авторизации (неверный ключ/пароль) |
| **CoreConfigRejected / UnsupportedProtocol / NoCompatibleCore** | 24 hours | 24 hours | 24 hours | 24 hours | конфигурация/протокол не поддерживается ядром |

---

## 3. Database Schema (`NodeQuarantine`)
```sql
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
```

---

## 4. Favorite & Manual Node Protection
Favorites and manual nodes are protected from deletion, but if dead or in active quarantine, `AutoNodeSelector` excludes them from automated connection to avoid broken connectivity. In manual selection mode, the user can still attempt to connect to any node.
