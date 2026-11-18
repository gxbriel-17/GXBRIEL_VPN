# GXBRIEL_VPN — Stage 16.6: Onboarding & System Tray Specification

## 1. Overview
This specification covers first-run user onboarding, setup workflows, and persistent Windows system tray integration.

## 2. Onboarding Modal Wizard
When launched for the first time without configured subscriptions or servers, GXBRIEL_VPN displays a multi-step guided wizard:

- **Step 1: Приветствие и выбор режима работы**
  - Explains the difference between `Умный режим (Smart Russia)` (bypasses Russian banking/government sites) and `Весь трафик`.
- **Step 2: Добавление подписки или серверов**
  - Input field for subscription link with automatic format detection (Clash, Base64, raw URI).
  - Previews parsed node count.
- **Step 3: Автоматическая проверка качества**
  - Runs quick baseline latency checks across candidate nodes.
  - Automatically selects the optimal server for immediate connection.
- **Step 4: Готово к работе**
  - Confirms system proxy status and offers one-click `Начать использование`.

## 3. System Tray Menu & Behavior
- **Left-Click on Tray Icon**: Restores and brings the main GXBRIEL_VPN window to front.
- **Right-Click Context Menu**:
  - `GXBRIEL_VPN (Подключено · Smart Russia)` (Status header).
  - `Отключить / Подключить` (Quick toggle).
  - `Режим`:
    - `● Умный режим (Россия)`
    - `○ Весь трафик`
  - `Серверы` (Quick server selector submenu).
  - `Открыть окно` (Show main window).
  - `Выход` (Restores system proxy settings and exits cleanly).
- **Single Instance Handling**:
  - Second process launch sends `ShowWindow` IPC command over Named Pipe to active instance and exits.
