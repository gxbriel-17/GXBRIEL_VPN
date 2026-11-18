# GXBRIEL_VPN — Application Screen Map & Navigation Structure (Stage 16.0)

**Project:** GXBRIEL_VPN  
**Version:** 1.0 (Stage 16)  
**Architecture:** Single-Window Shell with Left Navigation Host

---

## 1. Primary Shell & Navigation Architecture

```
┌────────────────────────────────────────────────────────────────────────────────────────┐
│ [GX] GXBRIEL_VPN                     ● Connected · Smart Russia             [_] [□] [X]│
├──────────────────────┬─────────────────────────────────────────────────────────────────┤
│                      │  Page Header: [ Page Title ]                   [ Primary CTA ]  │
│  [🏠 Home]           │  Subtitle: Contextual description                               │
│  [⚡ Servers]        ├─────────────────────────────────────────────────────────────────┤
│  [📋 Subscriptions]  │                                                                 │
│  [🔀 Routing]        │                                                                 │
│  [🤖 Automation]     │                    Active Page Content Host                     │
│  [📦 Cores]          │                                                                 │
│                      │                                                                 │
│                      │                                                                 │
│  ──────────────────  │                                                                 │
│  [⚙️ Settings]       │                                                                 │
└──────────────────────┴─────────────────────────────────────────────────────────────────┘
```

---

## 2. Navigation Destination Breakdown

| Screen ID | Navigation Label | Icon (Fluent/MDL2) | Primary Purpose & Features |
| :--- | :--- | :---: | :--- |
| **`PAGE_HOME`** | **Home** | `\uE80F` (Home) | Dashboard hero connection toggle, active mode card, active server card, real-time latency gauge, quick mode switch. |
| **`PAGE_SERVERS`** | **Servers** | `\uEC05` (Server) | Node selection list, health check launcher, server latency/score ranking, search & filter, favorite toggle. |
| **`PAGE_SUBSCRIPTIONS`** | **Subscriptions** | `\uE71D` (List) | Subscription ingestion, multi-format sync (V2Ray / Clash / sing-box), atomic update, manual URL entry. |
| **`PAGE_ROUTING`** | **Routing** | `\uE81E` (Route) | 4 presets selector (Smart Russia, Full VPN, Selected Apps, Advanced), custom rule management, DNS configuration. |
| **`PAGE_AUTOMATION`** | **Automation** | `\uE9F5` (Robot/Policy) | Auto-Select policy selector, background health probing configuration, quarantine status and rehabilitation inspector. |
| **`PAGE_CORES`** | **Cores** | `\uE8B7` (Package/Core) | Multi-core manager (Xray, sing-box), update checks, atomic version staging, KnownGood rollback. |
| **`PAGE_SETTINGS`** | **Settings** | `\uE713` (Settings) | Windows Startup & Desired State, System Proxy / TUN toggle, application self-update, backup & restore, about/licenses. |

---

## 3. Secondary Surfaces & Dialogs

- **Windows Notification Area (Tray Menu)**:
  - Connect / Disconnect
  - Mode Switch (Smart Russia / Full VPN / Direct)
  - Open GXBRIEL_VPN (Foreground focus)
  - Exit Application
- **Application Update Dialog / Banner**:
  - Notification banner in title bar or Settings page when update is available.
  - One-click trigger for `ApplicationUpdateService`.
- **First-Run Onboarding Modal (Stage 16.6)**:
  - Wizard for first subscription import, Smart Russia preset confirmation, and Windows Startup enablement.
