using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Routing;

public static class RoutingProfileFactory
{
    public static RoutingProfile CreateSmartRussiaProfile(ICuratedServiceStore serviceStore)
    {
        var profile = new RoutingProfile
        {
            Id = "smart_russia",
            Name = "Умный режим (Россия)",
            PresetType = RoutingPresetType.SmartRussia,
            Description = "Рекомендуемый режим для РФ. Российские сайты, банки, Госуслуги и игры работают напрямую. Заблокированные сервисы (YouTube, Instagram, Discord, ChatGPT) идут через VPN.",
            FallbackTarget = RoutingTarget.Proxy,
            IsDefault = true,
            IsBuiltIn = true,
            UpdatedAt = DateTime.UtcNow,
            DnsSettings = new DnsRoutingSettings
            {
                ProfileId = "smart_russia",
                DirectDnsServer = "77.88.8.8",
                ProxyDnsServer = "https://1.1.1.1/dns-query",
                BootstrapDnsServer = "8.8.8.8",
                EnableDnsHijack = true,
                EnableDnsLeakProtection = true
            }
        };

        // 1. Safety rules (Priority 990)
        var lanGroup = serviceStore.GetServiceGroup("lan_safety");
        if (lanGroup != null)
        {
            foreach (var cidr in lanGroup.Cidrs)
            {
                profile.Rules.Add(new RoutingRule
                {
                    ProfileId = profile.Id,
                    Priority = 990,
                    MatchType = RoutingMatchType.CIDR,
                    MatchValue = cidr,
                    Target = RoutingTarget.Direct,
                    Description = "Локальная сеть (LAN)",
                    ServiceGroupId = lanGroup.Id,
                    IsEnabled = true
                });
            }
            foreach (var domain in lanGroup.Domains)
            {
                profile.Rules.Add(new RoutingRule
                {
                    ProfileId = profile.Id,
                    Priority = 990,
                    MatchType = RoutingMatchType.DomainSuffix,
                    MatchValue = domain,
                    Target = RoutingTarget.Direct,
                    Description = "Локальные домены роутера и домашней сети",
                    ServiceGroupId = lanGroup.Id,
                    IsEnabled = true
                });
            }
        }

        // 2. Direct Russian Service Sets
        AddGroupRules(profile, serviceStore.GetServiceGroup("russian_banks"), 700);
        AddGroupRules(profile, serviceStore.GetServiceGroup("russian_gov"), 690);
        AddGroupRules(profile, serviceStore.GetServiceGroup("russian_platforms"), 680);
        AddGroupRules(profile, serviceStore.GetServiceGroup("gaming_direct"), 650);

        // 3. Proxy Service Sets
        AddGroupRules(profile, serviceStore.GetServiceGroup("video_streaming"), 600);
        AddGroupRules(profile, serviceStore.GetServiceGroup("social_messaging"), 590);
        AddGroupRules(profile, serviceStore.GetServiceGroup("ai_services"), 580);
        AddGroupRules(profile, serviceStore.GetServiceGroup("developer_tools"), 570);

        return profile;
    }

    public static RoutingProfile CreateFullVpnProfile(ICuratedServiceStore serviceStore)
    {
        var profile = new RoutingProfile
        {
            Id = "full_vpn",
            Name = "Весь трафик через VPN",
            PresetType = RoutingPresetType.FullVpn,
            Description = "Полная маршрутизация всего интернет-трафика через VPN. Локальная домашняя сеть (LAN) остается доступна напрямую.",
            FallbackTarget = RoutingTarget.Proxy,
            IsDefault = false,
            IsBuiltIn = true,
            UpdatedAt = DateTime.UtcNow,
            DnsSettings = new DnsRoutingSettings
            {
                ProfileId = "full_vpn",
                DirectDnsServer = "local",
                ProxyDnsServer = "https://1.1.1.1/dns-query",
                BootstrapDnsServer = "8.8.8.8",
                EnableDnsHijack = true,
                EnableDnsLeakProtection = true
            }
        };

        // Safety rules (Priority 990)
        var lanGroup = serviceStore.GetServiceGroup("lan_safety");
        if (lanGroup != null)
        {
            foreach (var cidr in lanGroup.Cidrs)
            {
                profile.Rules.Add(new RoutingRule
                {
                    ProfileId = profile.Id,
                    Priority = 990,
                    MatchType = RoutingMatchType.CIDR,
                    MatchValue = cidr,
                    Target = RoutingTarget.Direct,
                    Description = "Локальная сеть (LAN)",
                    ServiceGroupId = lanGroup.Id,
                    IsEnabled = true
                });
            }
            foreach (var domain in lanGroup.Domains)
            {
                profile.Rules.Add(new RoutingRule
                {
                    ProfileId = profile.Id,
                    Priority = 990,
                    MatchType = RoutingMatchType.DomainSuffix,
                    MatchValue = domain,
                    Target = RoutingTarget.Direct,
                    Description = "Локальные домены роутера и домашней сети",
                    ServiceGroupId = lanGroup.Id,
                    IsEnabled = true
                });
            }
        }

        return profile;
    }

    public static RoutingProfile CreateSelectedAppsProfile(ICuratedServiceStore serviceStore)
    {
        var profile = new RoutingProfile
        {
            Id = "selected_apps",
            Name = "Только выбранные приложения",
            PresetType = RoutingPresetType.SelectedApps,
            Description = "VPN включается только для указанных приложений (например, Discord, Telegram, Chrome). Весь остальной трафик системы идет напрямую.",
            FallbackTarget = RoutingTarget.Direct,
            IsDefault = false,
            IsBuiltIn = true,
            UpdatedAt = DateTime.UtcNow,
            DnsSettings = new DnsRoutingSettings
            {
                ProfileId = "selected_apps",
                DirectDnsServer = "77.88.8.8",
                ProxyDnsServer = "https://1.1.1.1/dns-query",
                BootstrapDnsServer = "8.8.8.8",
                EnableDnsHijack = false,
                EnableDnsLeakProtection = true
            }
        };

        // LAN Safety
        var lanGroup = serviceStore.GetServiceGroup("lan_safety");
        if (lanGroup != null)
        {
            foreach (var cidr in lanGroup.Cidrs)
            {
                profile.Rules.Add(new RoutingRule
                {
                    ProfileId = profile.Id,
                    Priority = 990,
                    MatchType = RoutingMatchType.CIDR,
                    MatchValue = cidr,
                    Target = RoutingTarget.Direct,
                    Description = "Локальная сеть (LAN)",
                    ServiceGroupId = lanGroup.Id,
                    IsEnabled = true
                });
            }
            foreach (var domain in lanGroup.Domains)
            {
                profile.Rules.Add(new RoutingRule
                {
                    ProfileId = profile.Id,
                    Priority = 990,
                    MatchType = RoutingMatchType.DomainSuffix,
                    MatchValue = domain,
                    Target = RoutingTarget.Direct,
                    Description = "Локальные домены роутера и домашней сети",
                    ServiceGroupId = lanGroup.Id,
                    IsEnabled = true
                });
            }
        }

        // Default popular proxy applications
        profile.Applications.Add(new RoutingApplication
        {
            ProfileId = profile.Id,
            DisplayName = "Discord",
            ExecutableName = "Discord.exe",
            Target = RoutingTarget.Proxy,
            IsEnabled = true
        });

        profile.Applications.Add(new RoutingApplication
        {
            ProfileId = profile.Id,
            DisplayName = "Telegram",
            ExecutableName = "Telegram.exe",
            Target = RoutingTarget.Proxy,
            IsEnabled = true
        });

        profile.Applications.Add(new RoutingApplication
        {
            ProfileId = profile.Id,
            DisplayName = "Google Chrome",
            ExecutableName = "chrome.exe",
            Target = RoutingTarget.Proxy,
            IsEnabled = true
        });

        return profile;
    }

    public static RoutingProfile CreateAdvancedProfile(ICuratedServiceStore serviceStore)
    {
        var profile = new RoutingProfile
        {
            Id = "advanced",
            Name = "Продвинутый режим",
            PresetType = RoutingPresetType.Advanced,
            Description = "Полный ручной контроль над правилами маршрутизации, GeoIP, GeoSite, портами и приоритетами.",
            FallbackTarget = RoutingTarget.Proxy,
            IsDefault = false,
            IsBuiltIn = true,
            UpdatedAt = DateTime.UtcNow,
            DnsSettings = new DnsRoutingSettings
            {
                ProfileId = "advanced",
                DirectDnsServer = "77.88.8.8",
                ProxyDnsServer = "https://1.1.1.1/dns-query",
                BootstrapDnsServer = "8.8.8.8",
                EnableDnsHijack = true,
                EnableDnsLeakProtection = true
            }
        };

        // LAN Safety
        var lanGroup = serviceStore.GetServiceGroup("lan_safety");
        if (lanGroup != null)
        {
            foreach (var cidr in lanGroup.Cidrs)
            {
                profile.Rules.Add(new RoutingRule
                {
                    ProfileId = profile.Id,
                    Priority = 990,
                    MatchType = RoutingMatchType.CIDR,
                    MatchValue = cidr,
                    Target = RoutingTarget.Direct,
                    Description = "Локальная сеть (LAN)",
                    ServiceGroupId = lanGroup.Id,
                    IsEnabled = true
                });
            }
            foreach (var domain in lanGroup.Domains)
            {
                profile.Rules.Add(new RoutingRule
                {
                    ProfileId = profile.Id,
                    Priority = 990,
                    MatchType = RoutingMatchType.DomainSuffix,
                    MatchValue = domain,
                    Target = RoutingTarget.Direct,
                    Description = "Локальные домены роутера и домашней сети",
                    ServiceGroupId = lanGroup.Id,
                    IsEnabled = true
                });
            }
        }

        return profile;
    }

    private static void AddGroupRules(RoutingProfile profile, CuratedServiceGroup? group, int priority)
    {
        if (group == null) return;

        foreach (var domain in group.Domains)
        {
            profile.Rules.Add(new RoutingRule
            {
                ProfileId = profile.Id,
                Priority = priority,
                MatchType = RoutingMatchType.DomainSuffix,
                MatchValue = domain,
                Target = group.DefaultTarget,
                Description = $"{group.Name}: {domain}",
                ServiceGroupId = group.Id,
                IsEnabled = true
            });
        }
    }
}
