# CURATED ROUTING LIST PROVENANCE & DOMAIN TAXONOMY

## 1. Principles of Curated Lists

Curated lists in GXBRIEL_VPN are built with the following design principles:
- **No Simplistic `*.ru = Direct`**: Many critical tools hosted on `.ru` or `.com` may be throttled or blocked, while many foreign websites must not be accidentally routed through VPN if they have Russian geoblocking or regional CDNs.
- **Safety by Default**: RFC 1918 private subnets and local loopback domains are always direct at highest priority.
- **Domain Specificity**: Domain entries are carefully chosen apex/subdomain definitions rather than arbitrary regular expressions to prevent performance degradation and accidental false positives.

---

## 2. Built-in Service Groups

### A. Direct Groups

1. **`lan_safety`** (Priority 990):
   - CIDRs: `127.0.0.0/8`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `169.254.0.0/16`, `::1/128`, `fc00::/7`, `fe80::/10`
   - Domains: `localhost`, `*.local`, `*.lan`, `*.home`, `*.internal`

2. **`russian_banks`** (Priority 700):
   - T-Bank (`tbank.ru`, `tinkoff.ru`, `t-bank.ru`, `t-static.ru`)
   - Sberbank (`sberbank.ru`, `sber.ru`, `sberbank.biz`, `sberdevices.ru`)
   - Alfa-Bank (`alfabank.ru`, `alfa-bank.ru`)
   - VTB (`vtb.ru`, `vtb24.ru`)
   - Rosbank, Raiffeisen RU, Gazprombank, Sovcombank, Ozon Bank, Yandex Pay
   - Payment systems: `mir-online.ru`, `nspk.ru`, `sbp.ru`

3. **`russian_gov`** (Priority 690):
   - `gosuslugi.ru`, `esia.gosuslugi.ru`, `nalog.ru`, `nalog.gov.ru`
   - `mos.ru`, `kremlin.ru`, `gov.ru`, `cbr.ru`, `pochta.ru`, `pfr.gov.ru`

4. **`russian_platforms`** (Priority 680):
   - Search & Portals: `yandex.ru`, `ya.ru`, `yandex.net`, `dzen.ru`, `mail.ru`, `vk.com`, `vk.ru`, `ok.ru`
   - Marketplaces: `ozon.ru`, `wildberries.ru`, `avito.ru`, `market.yandex.ru`, `megamarket.ru`
   - Video & Media: `rutube.ru`, `kinopoisk.ru`, `ivi.ru`, `okko.ru`, `kion.ru`, `premier.one`
   - Delivery & Transport: `eda.yandex.ru`, `delivery-club.ru`, `sbermarket.ru`, `samokat.ru`, `rzd.ru`

5. **`gaming_direct`** (Priority 650):
   - `wargaming.net`, `lesta.ru`, `tanki.su`, `vkplay.ru`

---

### B. Proxy Groups

1. **`video_streaming`** (Priority 600):
   - YouTube: `youtube.com`, `youtu.be`, `googlevideo.com`, `ytimg.com`, `youtubei.googleapis.com`
   - Streaming: `twitch.tv`, `ttvnw.net`, `vimeo.com`, `dailymotion.com`, `hdrezka.ag`

2. **`social_messaging`** (Priority 590):
   - Meta: `instagram.com`, `cdninstagram.com`, `facebook.com`, `fbcdn.net`
   - Twitter: `twitter.com`, `x.com`, `twimg.com`, `t.co`
   - Discord: `discord.com`, `discord.gg`, `discordapp.com`, `discordapp.net`, `discord.media`
   - Telegram: `t.me`, `telegram.org`, `telegram.me`, `telesco.pe`
   - Reddit, LinkedIn, Bluesky

3. **`ai_services`** (Priority 580):
   - OpenAI: `openai.com`, `chatgpt.com`, `oaistatic.com`, `oaiusercontent.com`
   - Anthropic: `claude.ai`, `anthropic.com`
   - Other AI: `midjourney.com`, `huggingface.co`, `perplex.ai`, `cohere.com`

4. **`developer_tools`** (Priority 570):
   - `hub.docker.com`, `docker.io`, `registry-1.docker.io`
   - `medium.com`, `notion.so`, `canva.com`, `figma.com`
