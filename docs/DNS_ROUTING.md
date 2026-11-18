# DNS ROUTING & LEAK PROTECTION ARCHITECTURE

## 1. The Challenge of DNS in Restrictive Networks

In regions with Internet censorship such as Russia:
- ISP DNS servers (`53/UDP`) inject fake `NXDOMAIN` or redirect to blocking pages.
- Sending all DNS requests to a remote VPN DNS creates high latency for domestic services (e.g. Yandex, VK, T-Bank) and causes CDN misrouting (assigning European or US CDN edge nodes instead of Moscow/St. Petersburg edges).
- Using plain DNS over HTTPS (DoH) creates a bootstrapping deadlock: the client must resolve the IP of `cloudflare-dns.com` before connecting to it.

---

## 2. Multi-Tier Split DNS Architecture

GXBRIEL_VPN resolves this using a tripartite DNS model configured in `DnsRoutingSettings`:

```
                                DNS Query
                                    │
                    ┌───────────────┴───────────────┐
                    │     Domain Route Matching     │
                    └───────┬───────────────┬───────┘
                            │               │
            Direct / Domestic Domain        Foreign / Blocked Domain
                            │               │
                            ▼               ▼
                  ┌──────────────────┐    ┌──────────────────┐
                  │ Direct DNS       │    │ Remote Proxy DNS │
                  │ (77.88.8.8 /     │    │ (DoH encrypted   │
                  │  Yandex DNS)     │    │  through proxy)  │
                  │ - Direct socket  │    │ - Proxy socket   │
                  │ - Local CDN ping │    │ - Zero ISP leaks │
                  └──────────────────┘    └──────────────────┘
```

1. **Direct DNS (`77.88.8.8` / Yandex DNS)**:
   - Resolves all domestic Russian services and unblocked sites.
   - Preserves low latency and optimal regional CDN routing.
2. **Proxy DNS (`https://1.1.1.1/dns-query` or `https://8.8.8.8/dns-query`)**:
   - Sent encrypted over the active proxy outbound tunnel.
   - Completely immune to ISP DPI inspection, poison, or manipulation.
3. **Bootstrap DNS (`8.8.8.8`)**:
   - Resolves the initial hostname of the DoH endpoint without circular dependencies.

---

## 3. DNS Hijack & Leak Protection

- **DNS Hijack (`EnableDnsHijack: true`)**: Intercepts standard port 53 UDP/TCP traffic inside TUN / System Proxy to prevent rogue applications from bypassing configured DNS settings.
- **DNS Leak Protection (`EnableDnsLeakProtection: true`)**: Forces all DNS traffic outside curated direct domains through the encrypted proxy tunnel.
