# ROUTING RESOURCE AUDIT

## Inventory of Bundled Geo Resources

| File Name | Location | Size | Type / Format | Compatible Cores | Status |
|---|---|---|---|---|---|
| `geoip.dat` | `runtime/cores/xray/versions/26.7.28/` | 17.18 MB | Xray/V2Ray GeoIP Protobuf | Xray-core | Verified |
| `geosite.dat` | `runtime/cores/xray/versions/26.7.28/` | 10.99 MB | Xray/V2Ray GeoSite Protobuf | Xray-core | Verified |
| `Country.mmdb` | `runtime/cores/xray/versions/26.7.28/` | 7.87 MB | MaxMind DB | Universal | Verified |
| `geoip-only-cn-private.dat` | `runtime/cores/xray/versions/26.7.28/` | 68.92 KB | Lightweight GeoIP | Xray-core | Verified |
| `geoip-*.srs` (8 files) | `runtime/assets/srss/` | ~30 KB | Sing-box Binary RuleSet | sing-box | Verified |
| `geosite-*.srs` (7 files) | `runtime/assets/srss/` | ~2.3 MB | Sing-box Binary RuleSet | sing-box | Verified |

---

## Detailed SRS File Breakdown (sing-box)

1. `geosite-category-ads-all.srs` (1.77 MB) — Comprehensive adblock and tracker blocklist.
2. `geosite-cn.srs` (527 KB) — Chinese mainland services.
3. `geosite-gfw.srs` (31.9 KB) — GFW blocklist.
4. `geosite-google.srs` (8.6 KB) — Google domains and APIs.
5. `geosite-private.srs` (754 B) — Local and intranet hostnames.
6. `geoip-google.srs` (7.8 KB) — Google ASN IP subnets.
7. `geoip-facebook.srs` (535 B) — Meta/Facebook ASN IP subnets.
8. `geoip-twitter.srs` (203 B) — Twitter/X IP subnets.
9. `geoip-telegram.srs` (127 B) — Telegram datacenter IP subnets.
10. `geoip-private.srs` (141 B) — RFC 1918 / IPv6 private ranges.

---

## Asset Resolution Strategy

The `RoutingResourceProvider` locates assets dynamically via:
1. `runtime/assets/`
2. Core-specific directories (`runtime/cores/xray/versions/...`, `runtime/cores/sing-box/versions/...`)
3. `AppDomain.CurrentDomain.BaseDirectory`

If a core is executed, the environment variable `XRAY_LOCATION_ASSET` is injected automatically so Xray can load `geoip.dat` and `geosite.dat` from the active binary directory without needing global path configuration.
