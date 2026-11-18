# SMART ROUTING ARCHITECTURE FOR RUSSIA

## Overview

GXBRIEL_VPN features an intelligent, multi-layer smart routing engine specifically optimized for users in Russia and other restrictive network environments. The goal is to provide a seamless, high-speed Internet experience where:

1. **Domestic and Critical Russian Services Work at Full Speed Directly**:
   - Russian online banking & payments (T-Bank, Sberbank, Alfa-Bank, VTB, Mir, SBP, Tinkoff)
   - Russian state infrastructure (Gosuslugi, FNS, Mos.ru, Russian Post)
   - Russian media, e-commerce, and domestic portals (Yandex, VK, Mail.ru, Ozon, Wildberries, Kinopoisk, Rutube)
   - Local gaming servers with low direct ping
   - Private home / office LAN networks (192.168.0.0/16, 10.0.0.0/8, 172.16.0.0/12, 127.0.0.0/8)

2. **Censored, Blocked, and Restricted Services Flow Transparently Through VPN**:
   - Video streaming (YouTube, Googlevideo, Twitch, Vimeo)
   - Social networks & messaging (Instagram, Facebook/Meta, Twitter/X, Discord, Telegram)
   - AI & Developer Platforms (OpenAI / ChatGPT, Anthropic / Claude, Midjourney, Docker Hub, Medium, Notion)
   - Independent news, academic repositories, and blocked web services

3. **Human-Readable Presets**:
   Users are never forced to configure CIDRs, regexes, or routing tables manually. Four simple presets cover all use cases:
   - **Умный режим (Smart Russia)** — Default. Russian services & LAN $\to$ Direct, Blocked services & unknown $\to$ Proxy.
   - **Весь трафик через VPN (Full VPN)** — Global proxying for maximum anonymity while preserving LAN access.
   - **Только выбранные приложения (Selected Apps)** — VPN applies exclusively to selected software (Discord, Telegram, Chrome, etc.).
   - **Продвинутый (Advanced)** — Full custom rule builder with explicit priorities and protocol filters.

---

## Architecture Diagram

```
                              User Request
                                   │
                   ┌───────────────┴───────────────┐
                   │   IRoutingDecisionEngine      │
                   │  (Priority-based Evaluator)   │
                   └───────────────┬───────────────┘
                                   │
          ┌────────────────────────┼────────────────────────┐
          │ (Priority 1000+)       │ (Priority 990)         │ (Priority 850)
    User Overrides            LAN / Loopback           Per-Process Apps
   (Manual Rule Edit)     (192.168.*, 10.*, 127.*)   (Discord.exe, etc.)
          │                        │                        │
          └────────────────────────┼────────────────────────┘
                                   │
          ┌────────────────────────┼────────────────────────┐
          │ (Priority 700-500)     │ (Priority 300-100)     │ (Priority 0)
   Curated Service Groups    GeoSite / GeoIP Tags        Fallback Target
  (Banks, Gov, Media, AI)   (geosite:google, mmdb)    (Proxy or Direct)
                                   │
                   ┌───────────────┴───────────────┐
                   │    Target Outbound Route      │
                   │  [ Direct | Proxy | Block ]   │
                   └───────────────────────────────┘
```

---

## Core Compiler Interoperability

Routing profiles are completely decoupled from core-specific configuration formats. The engine compiles normalized `RoutingProfile` objects into:
- **Xray-core**: `routing.rules` array with hybrid domain matching and outbound tags (`proxy`, `direct`, `block`).
- **sing-box**: `route.rules` array (`domain_suffix`, `ip_cidr`, `process_name`, `rule_set`), `dns.servers`, and `route.final`.
