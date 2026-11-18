---
activation: on_demand
---
# VPN Engineering Rules

## Architecture Constraints
- Clean architecture: no upward dependencies (Domain has no infra references)
- CoreAdapters must handle process lifecycle (start/stop/crash) of Xray and sing-box
- AutoNodeSelector operates on Domain abstractions — no direct Xray knowledge
- Smart Routing configuration must be serializable and persisted in data/

## Testing Requirements
- Run AcceptanceRunner scenarios for networking changes
- WPF UI changes: use windows-desktop-qa skill
- Node selection changes: verify latency measurement logic

## Security
- Subscription URLs are user secrets — never log, never commit
- Traffic must not leak outside tunnel when VPN is active (kill-switch concern)
- Update notifications must verify signature before applying

## Known Constraints
- sing-box process must run as local system for WFP filter installation
- Xray config reload requires config file write + SIGHUP equivalent (process restart on Windows)
- AutoNodeSelector latency tests use ICMP — may require elevated permissions
