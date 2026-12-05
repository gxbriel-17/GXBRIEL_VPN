# GXBRIEL VPN

<div align="center">

![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-blue.svg)
![Framework](https://img.shields.io/badge/.NET-9.0%20WPF-512BD4.svg)
![License](https://img.shields.io/badge/License-not%20specified-lightgrey.svg)
![Architecture](https://img.shields.io/badge/Architecture-Clean%20%2F%20Hexagonal-orange.svg)

**Next-generation, high-performance Windows VPN client powered by sing-box and Xray-core.**  
*Современный высокопроизводительный VPN-клиент для Windows на базе ядер sing-box и Xray-core.*

[English](#english) • [Русский](#русский)

</div>

---

<a name="english"></a>
## English

### Overview
**GXBRIEL VPN** is an enterprise-grade, privacy-first desktop client engineered specifically for Windows (.NET 9 / WPF). It combines multiple state-of-the-art tunneling backends (Xray-core, sing-box) with intelligent routing, resilient process supervision, and seamless user experience.

### Key Features

* **Multi-Backend Core Architecture**:
  * Native integration with **sing-box** and **Xray-core**.
  * Supported protocols: **VLESS** (XTLS Reality, Vision, XHTTP, gRPC, WebSocket), **VMess**, **Trojan**, **Shadowsocks**, **Hysteria 2**, **TUIC**, and **WireGuard**.
* **Flexible Connection Modes**:
  * **TUN Mode**: System-wide L3 network tunneling using high-speed Wintun driver with strict routing and IPv6/DNS leak prevention.
  * **System Proxy Mode**: Lightweight WinINet HTTP/SOCKS proxy integration for browsers and standard apps.
  * **Private Route (Tor over VPN)**: Multi-hop onion routing via Tor Expert Bundle through an authenticated VPN tunnel with automated fail-closed privacy lock.
* **Seamless Server Probing & Speed Tests**:
  * Test server latency (TCP / HTTP ping) and download speed **without turning off the active VPN**.
  * Direct network interface binding ensures probe packets leave via the physical interface directly to the target node, guaranteeing clean, accurate latency and throughput metrics.
* **Real-Time Visual Speed Monitoring**:
  * Real-time smoothed downlink/uplink speed graphs and session metrics (downloaded, uploaded, peak speed, duration).
  * Resilient telemetry engine supporting Clash API streaming, Xray stats queries, and direct Wintun interface counter fallbacks.
* **Smart Routing Engine**:
  * Rule-based traffic dispatch: Smart (bypass domestic/LAN, tunnel blocked/foreign), Full Tunnel, or Direct.
  * GeoIP / GeoSite database integration and custom user domain lists.
* **Automated Node Failover & Scoring**:
  * Multi-metric candidate evaluation based on real latency, stability history, protocol tier, and speed.
  * Instant automatic reconnect on connection drops or degraded route quality.
* **Security & Reliability**:
  * Windows Filtering Platform (WFP) based Kill Switch preventing IP leaks.
  * Windows Job Objects ensuring zero orphaned background core processes.
  * Graceful recovery of proxy and network settings on crash or reboot.
  * System tray integration with quick connection controls and minimize-to-tray support.

### System Architecture
The solution follows Clean Architecture principles:
* **GXBRIEL.VPN.Domain**: Core business entities, subscription models, protocol definitions, and routing primitives (zero external dependencies).
* **GXBRIEL.VPN.Application**: Orchestration, auto-selection engine, failover coordinator, telemetry providers, and private route orchestration.
* **GXBRIEL.VPN.Infrastructure**: Subscription parsers, health check probe executor, SQLite persistent storage, and network baselines.
* **GXBRIEL.VPN.CoreAdapters**: Process lifecycle and config generation compilers for sing-box and Xray-core.
* **GXBRIEL.VPN.Windows**: Windows API integration, WinINet proxy manager, WFP privacy lock, and memory optimization.
* **GXBRIEL.VPN.App**: Fluent WPF user interface with reactive MVVM patterns.

### Build and Run

#### Prerequisites
* Windows 10 (Build 19041+) or Windows 11 (x64)
* [.NET 9.0 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)

#### Building from Source
```powershell
# Clone the repository
git clone https://github.com/gxbriel-17/GXBRIEL_VPN.git
cd GXBRIEL_VPN

# Build the solution
dotnet build GXBRIEL_VPN.sln -c Release

# Run automated tests
dotnet test tests/GXBRIEL.VPN.Tests.Unit/GXBRIEL.VPN.Tests.Unit.csproj

# Run application
dotnet run --project src/GXBRIEL.VPN.App/GXBRIEL.VPN.App.csproj -c Release
```

---

<a name="русский"></a>
## Русский

### Обзор проекта
**GXBRIEL VPN** — это современный клиент для Windows (.NET 9 / WPF), созданный для обеспечения высокой скорости, стабильности и конфиденциальности. Программа объединяет возможности передовых прокси-ядер (sing-box, Xray-core) с интеллектуальной системой маршрутизации и автоматическим подбором серверов.

### Основные возможности

* **Поддержка современных протоколов и ядер**:
  * Полноценная интеграция с **sing-box** и **Xray-core**.
  * Поддержка протоколов: **VLESS** (XTLS Reality, Vision, XHTTP, gRPC, WebSocket), **VMess**, **Trojan**, **Shadowsocks**, **Hysteria 2**, **TUIC** и **WireGuard**.
* **Режимы подключения**:
  * **Режим TUN**: Полный перехват трафика системы на L3-уровне через высокоскоростной драйвер Wintun с защитой от утечек DNS и IPv6.
  * **Системный прокси**: Легковесный режим работы через системные настройки Windows (WinINet) для браузеров и офисных приложений.
  * **Private Route (Tor over VPN)**: Луковая маршрутизация Tor Expert Bundle поверх активного VPN-туннеля с автоматической блокировкой утечек (fail-closed Privacy Lock).
* **Бесшовное тестирование серверов и скорости без прокси**:
  * Тестирование пинга (TCP / HTTP) и скорости серверов **без отключения активного VPN**.
  * Прямая привязка к физическому сетевому интерфейсу гарантирует, что проверочные пакеты отправляются в обход активного туннеля напрямую к узлу, обеспечивая чистые и точные измерения задержки и пропускной способности.
* **Визуальный мониторинг скорости в реальном времени**:
  * Анимированный график скорости скачивания и отдачи, индикаторы пиковой скорости, общего объема данных и времени сессии.
  * Отказоустойчивый сбор метрик: Clash API streaming, Xray stats query и автоматический опрос статистики драйвера Wintun.
* **Умная маршрутизация (Smart Routing)**:
  * Гибкие сценарии: «Умный режим» (обход локальной сети и разрешенных сервисов, проксирование заблокированных), «Весь трафик» или «Только выбранные приложения».
  * Поддержка списков GeoIP, GeoSite и пользовательских правил доменов.
* **Автовыбор лучшего сервера и переключение при сбоях (Failover)**:
  * Взвешенный расчет рейтинга серверов на основе пинга, истории стабильности, протокола и проверенной скорости.
  * Быстрое переподключение на резервный сервер при падении узла.
* **Безопасность и интеграция с Windows**:
  * Аварийный выключатель (Kill Switch) на базе Windows Filtering Platform (WFP).
  * Контроль дочерних процессов через Windows Job Objects (исключает зависание фоновых процессов ядер).
  * Удобная работа в системном трее: мгновенное открытие окна в один клик, быстрое подключение и переключение режимов из контекстного меню.

### Сборка и запуск

#### Требования
* Windows 10 (версия 19041+) или Windows 11 (x64)
* [.NET 9.0 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)

#### Сборка из исходников
```powershell
# Клонирование репозитория
git clone https://github.com/gxbriel-17/GXBRIEL_VPN.git
cd GXBRIEL_VPN

# Сборка проекта
dotnet build GXBRIEL_VPN.sln -c Release

# Запуск тестов
dotnet test tests/GXBRIEL.VPN.Tests.Unit/GXBRIEL.VPN.Tests.Unit.csproj

# Запуск приложения
dotnet run --project src/GXBRIEL.VPN.App/GXBRIEL.VPN.App.csproj -c Release
```

---

### Архитектура решения
Проект построен по принципам Чистой Архитектуры (Clean Architecture):
* `src/GXBRIEL.VPN.Domain` — Доменные сущности, контракты, модели узлов и парсеры протоколов.
* `src/GXBRIEL.VPN.Application` — Бизнес-логика, координация подключения, автовыбор узлов, телеметрия трафика.
* `src/GXBRIEL.VPN.Infrastructure` — Работа с базой данных SQLite, опрос состояния узлов (health check), загрузка подписок.
* `src/GXBRIEL.VPN.CoreAdapters` — Адаптеры управления жизненным циклом и компиляция конфигураций для sing-box и Xray.
* `src/GXBRIEL.VPN.Windows` — Низкоуровневая интеграция с Windows API, системным прокси WinINet и фильтрацией WFP.
* `src/GXBRIEL.VPN.App` — Пользовательский интерфейс WPF (MVVM, Fluent Dark Theme).

---

### Лицензия / License
The repository does not currently declare a license for the GXBRIEL VPN application code. Third-party components and routing datasets remain subject to their own licenses; see [docs/CORE_LICENSES.md](docs/CORE_LICENSES.md).

В репозитории пока не указана лицензия на исходный код приложения GXBRIEL VPN. Сторонние компоненты и наборы правил маршрутизации распространяются на условиях собственных лицензий; см. [docs/CORE_LICENSES.md](docs/CORE_LICENSES.md).
