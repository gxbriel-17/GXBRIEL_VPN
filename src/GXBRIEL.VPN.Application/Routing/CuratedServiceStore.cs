using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Routing;

public sealed class CuratedServiceStore : ICuratedServiceStore
{
    private static readonly List<CuratedServiceGroup> BuiltInGroups = new()
    {
        new CuratedServiceGroup
        {
            Id = "lan_safety",
            Name = "Локальная сеть и безопасность (LAN)",
            Category = "Safety",
            Description = "Локальные подсети, loopback и служебные адреса домашней сети.",
            DefaultTarget = RoutingTarget.Direct,
            Cidrs = new()
            {
                "127.0.0.0/8",
                "::1/128",
                "10.0.0.0/8",
                "172.16.0.0/12",
                "192.168.0.0/16",
                "169.254.0.0/16",
                "fe80::/10",
                "fc00::/7"
            },
            Domains = new() { "localhost", "local", "lan", "home.arpa", "router.asus.com", "tplinkwifi.net", "miwifi.com" }
        },
        new CuratedServiceGroup
        {
            Id = "russian_banks",
            Name = "Российские банки и платежные системы",
            Category = "Finance",
            Description = "СберБанк, ВТБ, Т-Банк (Тинькофф), Альфа-Банк, Райффайзен, Газпромбанк, ЦБ РФ, НСПК/МИР.",
            DefaultTarget = RoutingTarget.Direct,
            Domains = new()
            {
                "sberbank.ru", "sber.ru", "sberbank.com", "vtb.ru", "vtb.com",
                "tbank.ru", "tinkoff.ru", "alfabank.ru", "raiffeisen.ru",
                "gazprombank.ru", "cbr.ru", "mir-connect.ru", "nspk.ru",
                "open.ru", "psbank.ru", "rosbank.ru", "sovcombank.ru",
                "mkb.ru", "pochtabank.ru", "domrfbank.ru", "unicreditbank.ru"
            }
        },
        new CuratedServiceGroup
        {
            Id = "russian_gov",
            Name = "Государственные сервисы РФ",
            Category = "Government",
            Description = "Госуслуги, ФНС (Налог.ру), СФР/ПФР, Mos.ru, Госдума, Кремль, ГИБДД, ЕИС Закупки.",
            DefaultTarget = RoutingTarget.Direct,
            Domains = new()
            {
                "gosuslugi.ru", "esia.gosuslugi.ru", "gu-st.ru", "nalog.gov.ru", "nalog.ru",
                "pfr.gov.ru", "sfr.gov.ru", "mos.ru", "kremlin.ru", "duma.gov.ru",
                "customs.gov.ru", "gibdd.ru", "zakupki.gov.ru", "mvd.gov.ru",
                "genproc.gov.ru", "fssp.gov.ru", "gov.ru", "rosreestr.gov.ru",
                "cbr.ru", "eisz.ru", "fss.ru"
            }
        },
        new CuratedServiceGroup
        {
            Id = "russian_platforms",
            Name = "Российские экосистемы и сервисы",
            Category = "Ecosystem",
            Description = "Яндекс, VK, Mail.ru, Дзен, RuTube, Кинопоиск, Ozon, Wildberries, Авито, HH.ru, 2ГИС, Хабр.",
            DefaultTarget = RoutingTarget.Direct,
            Domains = new()
            {
                "yandex.ru", "ya.ru", "yandex.net", "yastatic.net", "yandex.com",
                "vk.com", "vk.ru", "vkvideo.ru", "vk-portal.net", "userapi.com", "mycdn.me",
                "mail.ru", "ok.ru", "dzen.ru", "rutube.ru", "kinopoisk.ru",
                "ozon.ru", "wildberries.ru", "wb.ru", "avito.ru", "hh.ru",
                "2gis.ru", "2gis.com", "pikabu.ru", "habr.com", "sbermarket.ru", "samokat.ru"
            }
        },
        new CuratedServiceGroup
        {
            Id = "video_streaming",
            Name = "Видеосервисы и стриминг (VPN)",
            Category = "Streaming",
            Description = "YouTube, Google Video CDN, Twitch, Netflix.",
            DefaultTarget = RoutingTarget.Proxy,
            Domains = new()
            {
                "youtube.com", "googlevideo.com", "ytimg.com", "youtu.be",
                "youtube-nocookie.com", "youtubekids.com", "yt3.ggpht.com",
                "twitch.tv", "ttvnw.net", "jtvnw.net", "netflix.com", "nflxext.com", "nflxvideo.net"
            }
        },
        new CuratedServiceGroup
        {
            Id = "social_messaging",
            Name = "Социальные сети и мессенджеры (VPN)",
            Category = "Social",
            Description = "Instagram, Facebook, Twitter/X, Discord, Telegram веб, Notion, Medium.",
            DefaultTarget = RoutingTarget.Proxy,
            Domains = new()
            {
                "instagram.com", "cdninstagram.com", "facebook.com", "fbcdn.net", "fb.com", "meta.com",
                "twitter.com", "x.com", "twimg.com", "t.co",
                "discord.com", "discord.gg", "discordapp.com", "discordapp.net",
                "t.me", "telegram.org", "telegra.ph", "notion.so", "notion.site", "medium.com"
            }
        },
        new CuratedServiceGroup
        {
            Id = "ai_services",
            Name = "Нейросети и AI платформы (VPN)",
            Category = "AI",
            Description = "OpenAI (ChatGPT), Anthropic (Claude), Google Gemini, Midjourney, Perplexity.",
            DefaultTarget = RoutingTarget.Proxy,
            Domains = new()
            {
                "openai.com", "chatgpt.com", "oaistatic.com", "oaiusercontent.com",
                "anthropic.com", "claude.ai", "gemini.google.com", "midjourney.com",
                "perplexity.ai", "poe.com", "huggingface.co"
            }
        },
        new CuratedServiceGroup
        {
            Id = "developer_tools",
            Name = "Инструменты разработчика (VPN)",
            Category = "Developer",
            Description = "GitHub, Docker Hub, NPM, Maven, PyPI, Go Packages.",
            DefaultTarget = RoutingTarget.Proxy,
            Domains = new()
            {
                "github.com", "githubusercontent.com", "github.io", "githubassets.com",
                "docker.com", "docker.io", "npmjs.org", "npmjs.com"
            }
        },
        new CuratedServiceGroup
        {
            Id = "gaming_direct",
            Name = "Игровые сервисы и лаунчеры (Direct)",
            Category = "Gaming",
            Description = "Steam, Epic Games, Riot, Battle.net, PlayStation, Xbox Live.",
            DefaultTarget = RoutingTarget.Direct,
            Domains = new()
            {
                "steampowered.com", "steamcommunity.com", "steamcontent.com", "steamstatic.com",
                "epicgames.com", "unrealengine.com", "riotgames.com", "leagueoflegends.com",
                "blizzard.com", "battle.net", "playstation.com", "playstation.net",
                "xboxlive.com", "xbox.com"
            }
        }
    };

    public IReadOnlyList<CuratedServiceGroup> GetAllServiceGroups() => BuiltInGroups;

    public CuratedServiceGroup? GetServiceGroup(string groupId)
    {
        return BuiltInGroups.FirstOrDefault(g => string.Equals(g.Id, groupId, StringComparison.OrdinalIgnoreCase));
    }
}
