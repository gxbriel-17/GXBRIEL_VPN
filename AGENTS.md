# GXBRIEL_VPN Engineering Context

Windows/.NET VPN client. Architecture: Domain → Application → Infrastructure → CoreAdapters → App (WPF) + Windows service layer.

## Stack
- .NET 9, C#, WPF (GXBRIEL.VPN.App)
- Xray-core / sing-box as tunnel backends (managed via CoreAdapters)
- Subscription management (GXBRIEL.VPN.Infrastructure)
- AutoNodeSelector / Smart Routing (GXBRIEL.VPN.Domain + Application)
- Windows networking integration (GXBRIEL.VPN.Windows)
- Acceptance test runner (GXBRIEL.VPN.AcceptanceRunner)
- Installer (GXBRIEL.VPN.Setup), Updater (GXBRIEL.VPN.Updater)

## Before Any Change
1. Read .agents/rules/project-scope.md and vpn-engineering.md
2. Check Basic Memory for prior decisions: search_notes 'GXBRIEL_VPN'
3. Use Serena for symbol navigation — do not read entire .cs files blindly
4. Run `dotnet build GXBRIEL_VPN.sln` to establish baseline
5. Run `dotnet test` to confirm no regressions

## Critical Boundaries
- Xray/sing-box integration: changes to CoreAdapters affect all networking
- AutoNodeSelector: affects failover behavior — test with AcceptanceRunner scenarios
- Smart Routing: changes affect traffic routing rules — verify with acceptance tests
- Windows service/firewall rules: require admin, test in isolated environment
- Subscription parsing: validate against real subscription formats
- Never commit local certs, keys, or subscription URLs

## Build Commands
```powershell
dotnet build GXBRIEL_VPN.sln
dotnet test
```

## Key Files
- GXBRIEL_VPN.sln — solution root
- Directory.Build.props — shared build config
- src/GXBRIEL.VPN.Domain/ — core business logic
- src/GXBRIEL.VPN.Infrastructure/ — subscription, node management
- src/GXBRIEL.VPN.CoreAdapters/ — Xray/sing-box adapters
- src/GXBRIEL.VPN.Windows/ — WinAPI, networking, service
- src/GXBRIEL.VPN.App/ — WPF UI
- src/GXBRIEL.VPN.AcceptanceRunner/ — E2E acceptance tests

## Durable Memory
For confirmed architectural decisions, use global project-memory skill.
