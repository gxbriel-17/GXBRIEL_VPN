# ROUTING RULE MODEL & PRIORITY HIERARCHY

## 1. Domain Entities

- **`RoutingProfile`**: Represents a cohesive routing policy with name, description, preset type, fallback target, DNS settings, and lists of rules, applications, and service overrides.
- **`RoutingRule`**: Single matching statement containing priority, match type, target, optional port, protocol, service group linkage, and enablement flag.
- **`RoutingApplication`**: Per-process routing entry defining executable name/path, display name, target, and status.
- **`RoutingServiceOverride`**: Granular override flipping an entire curated service group (e.g. AI services $\to$ Direct).
- **`DnsRoutingSettings`**: DNS policy configuring Direct DNS, Proxy DNS, Bootstrap DNS, hijacking, and leak protection.

---

## 2. Priority Ladder (Deterministic Evaluation)

The routing engine evaluates traffic against rules in strictly descending priority order:

| Priority Band | Category | Description | Examples |
|---|---|---|---|
| **1000 - 1999** | User Explicit Overrides | Manual domain/IP overrides defined by the user | `youtube.com` $\to$ Direct |
| **900 - 999** | LAN & Loopback Safety | Private IP subnets and local domain names | `192.168.0.0/16`, `10.0.0.0/8`, `127.0.0.1` |
| **800 - 899** | Per-Process Routing | Application executable rules (TUN mode) | `Discord.exe` $\to$ Proxy |
| **600 - 799** | Curated Direct Sets | Russian banks, government, domestic platforms | `tbank.ru`, `gosuslugi.ru`, `yandex.ru` |
| **500 - 599** | Curated Proxy Sets | Blocked streaming, social networks, AI platforms | `googlevideo.com`, `chatgpt.com` |
| **300 - 399** | GeoSite Rules | Compiled GeoSite database lists | `geosite:google`, `geosite:cn` |
| **200 - 299** | Explicit CIDR Rules | Custom IP network ranges | `185.220.100.0/22` |
| **100 - 199** | GeoIP Rules | Country database tags | `geoip:ru`, `geoip:private` |
| **0** | Profile Fallback | Catch-all default when no preceding rule matches | `FallbackTarget` (Proxy / Direct) |

---

## 3. Suffix Matching & Anti-Spoofing Rules

Domain suffix matching enforces strict boundary checks:
- A rule `tbank.ru` matches:
  - Exact: `tbank.ru`
  - Subdomain: `auth.tbank.ru`, `api.sso.tbank.ru`
- A rule `tbank.ru` **never** matches spoofed lookalike domains:
  - `fake-tbank.ru`
  - `tbank.ru.attacker.com`
  - `not-tbank.ru`

---

## 4. SQLite Schema (Migration 006)

```sql
CREATE TABLE RoutingProfile (
    Id             TEXT PRIMARY KEY,
    Name           TEXT NOT NULL,
    PresetType     TEXT NOT NULL,
    Description    TEXT,
    FallbackTarget TEXT NOT NULL DEFAULT 'Proxy',
    IsDefault      INTEGER NOT NULL DEFAULT 0,
    IsBuiltIn      INTEGER NOT NULL DEFAULT 0,
    UpdatedAt      TEXT NOT NULL
);

CREATE TABLE RoutingRule (
    Id             TEXT PRIMARY KEY,
    ProfileId      TEXT NOT NULL,
    Priority       INTEGER NOT NULL DEFAULT 500,
    MatchType      TEXT NOT NULL,
    MatchValue     TEXT NOT NULL,
    Target         TEXT NOT NULL,
    Port           TEXT,
    Protocol       TEXT,
    ServiceGroupId TEXT,
    Description    TEXT,
    IsEnabled      INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (ProfileId) REFERENCES RoutingProfile(Id) ON DELETE CASCADE
);

CREATE INDEX idx_routingrule_profile_prio ON RoutingRule(ProfileId, Priority DESC);

CREATE TABLE RoutingApplication (
    Id             TEXT PRIMARY KEY,
    ProfileId      TEXT NOT NULL,
    DisplayName    TEXT NOT NULL,
    ExecutableName TEXT NOT NULL,
    ExecutablePath TEXT,
    Target         TEXT NOT NULL,
    IsEnabled      INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (ProfileId) REFERENCES RoutingProfile(Id) ON DELETE CASCADE
);

CREATE TABLE DnsRoutingSettings (
    ProfileId               TEXT PRIMARY KEY,
    DirectDnsServer         TEXT NOT NULL DEFAULT '77.88.8.8',
    ProxyDnsServer          TEXT NOT NULL DEFAULT 'https://1.1.1.1/dns-query',
    BootstrapDnsServer      TEXT NOT NULL DEFAULT '8.8.8.8',
    EnableDnsHijack         INTEGER NOT NULL DEFAULT 1,
    EnableDnsLeakProtection INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY (ProfileId) REFERENCES RoutingProfile(Id) ON DELETE CASCADE
);
```
