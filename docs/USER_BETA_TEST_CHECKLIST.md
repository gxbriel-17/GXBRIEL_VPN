# GXBRIEL_VPN — User Beta Test Checklist (v0.16.0)

This checklist provides a structured guide for end-user manual verification of GXBRIEL_VPN release `0.16.0`.

---

## 1. Installation & First Launch
- [ ] **Installer Package**: Run `GXBRIEL_VPN-0.16.0-win-x64-setup.exe` on a clean Windows machine without Visual Studio or .NET SDK preinstalled.
- [ ] **Desktop & Start Menu Shortcuts**: Verify that GXBRIEL_VPN shortcut is created in Start Menu.
- [ ] **First Launch / Onboarding**: Verify that the onboarding wizard appears on the initial start, guiding the user through mode selection and subscription setup.
- [ ] **Portable Archive**: Extract `GXBRIEL_VPN-0.16.0-win-x64-portable.zip` to a separate folder, launch `GXBRIEL_VPN.exe`, and confirm it stores data locally in `data/`.

---

## 2. Subscription Management
- [ ] **Add Subscription**: Navigate to `Подписки` $\to$ click `Добавить подписку` $\to$ paste a valid V2Ray / Clash / sing-box subscription URL or base64 token.
- [ ] **Format Sniffing**: Verify that the format preview indicates the correct type (e.g. Clash YAML or Base64 URI list) with detected node count.
- [ ] **Sync Nodes**: Click `Сохранить и обновить`. Verify that nodes appear in the `Серверы` tab.
- [ ] **URL Redaction**: Verify that sensitive tokens/passwords in the subscription URL are masked (`***`) in the UI.

---

## 3. Server List & Health Probing
- [ ] **Node Grid**: Inspect the `Серверы` table; verify columns for Remark, Country, Protocol, Latency, Score, and Status.
- [ ] **Batch Probe**: Click `Проверить все узлы`. Verify the progress indicator and that latency/score update in real-time.
- [ ] **Favorites**: Click the star `★` on one or more servers; verify that filtering by `Избранные` displays only starred nodes.
- [ ] **Slide-Over Drawer**: Select a node and click `Подробнее`. Verify that TCP/HTTP latencies, security parameters, and score breakdown are shown.

---

## 4. Connection & Traffic Routing
- [ ] **Home One-Click Connect**: Navigate to `Главная (Home)` $\to$ click the large `ПОДКЛЮЧИТЬ` button.
- [ ] **System Proxy**: Verify that Windows Internet Options proxy is set to `127.0.0.1:10809`.
- [ ] **Smart Russia Routing Test**:
  - Open a browser and visit `https://2ip.ru` or `https://yandex.ru` $\to$ traffic routes directly (Russian IP preserved).
  - Visit blocked resources (e.g., `https://instagram.com` or `https://chatgpt.com`) $\to$ traffic routes through the proxy node.
- [ ] **Global Proxy Mode**: Switch mode to `Весь трафик (VPN)` $\to$ verify that all sites report the proxy node's foreign IP.
- [ ] **Route Explain**: Go to `Маршрутизация` $\to$ test domain lookup (`kinopoisk.ru` shows `НАПРЯМУЮ`, `youtube.com` shows `ЧЕРЕЗ VPN`).

---

## 5. Automation, Failover & Cores
- [ ] **Auto Selection**: Enable `Автовыбор лучшего сервера`. Confirm that the highest-scoring healthy node is chosen automatically.
- [ ] **Failover**: Disconnect the active node from the server side or choose an unreachable proxy $\to$ verify that the engine automatically fails over to the next best candidate within the configured threshold.
- [ ] **Core Packages**: Navigate to `Сетевые ядра`. Confirm `Xray Core (26.7.28)` and `sing-box (1.13.19)` are detected and verified.

---

## 6. Windows Integration & Clean Exit
- [ ] **Tray Minimization**: Close the main window $\to$ verify that the app minimizes to the system tray and the VPN remains active.
- [ ] **Tray Context Menu**: Right-click tray icon $\to$ test quick disconnect/reconnect and server switching.
- [ ] **Graceful Disconnect & Exit**: Click `Выход` in the tray context menu $\to$ verify that system proxy settings are restored to default (no leftover proxy locks) and child core processes terminate cleanly.
- [ ] **Uninstaller**: In Windows Settings $\to$ Apps, select GXBRIEL_VPN and click `Uninstall`. Verify that the application files and shortcuts are removed cleanly.
