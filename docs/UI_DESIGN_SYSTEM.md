# GXBRIEL_VPN — Design System Specification (Stage 16.0)

**Project:** GXBRIEL_VPN  
**Version:** 1.0 (Stage 16)  
**Target Platform:** Windows 10 / Windows 11 (WPF / .NET 9)

---

## 1. Color Palette & Semantic Tokens

All colors in XAML are bound to semantic `SolidColorBrush` keys in `Styles/Colors.xaml`. No raw hardcoded hex codes are permitted in view markup.

### A. Background & Surface Hierarchy

| Token Name | Hex Code | Visual Level | Purpose / Description |
| :--- | :--- | :---: | :--- |
| `BackgroundPrimary` | `#0B0C0E` | Level 0 | Main window canvas and primary container background |
| `BackgroundSecondary` | `#101217` | Level 0.5 | Navigation sidebar background and chrome background |
| `SurfacePrimary` | `#15171F` | Level 1 | Standard content cards, panels, and data tables |
| `SurfaceSecondary` | `#1B1E28` | Level 1.5 | Sub-cards, input container backgrounds, hover states |
| `SurfaceElevated` | `#222634` | Level 2 | Selected item surfaces, modal dialogs, popovers, dropdown lists |

### B. Border & Divider Tokens

| Token Name | Hex Code | Purpose / Description |
| :--- | :--- | :--- |
| `BorderSubtle` | `#1C1F2A` | Low-contrast card separators and secondary list dividers |
| `BorderDefault` | `#262A38` | Default card borders, unselected input borders (1px) |
| `BorderHover` | `#3A4056` | Hover state for interactive cards and buttons |
| `BorderActive` | `#7C3AED` | Focused inputs, selected cards, active navigation indicators |

### C. Typography Tokens

| Token Name | Hex Code | Purpose / Description |
| :--- | :--- | :--- |
| `TextPrimary` | `#F8FAFC` | Main headings, active item text, prominent numerical metrics |
| `TextSecondary` | `#94A3B8` | Subheadings, section descriptions, active status labels |
| `TextMuted` | `#64748B` | Field captions, helper text, disabled labels, timestamps |
| `TextOnAccent` | `#FFFFFF` | Text rendered on top of `AccentPrimary` buttons |

### D. Accent & Brand Tokens (Violet)

| Token Name | Hex Code | Purpose / Description |
| :--- | :--- | :--- |
| `AccentPrimary` | `#7C3AED` | Primary brand violet CTA, active toggle, connected indicator |
| `AccentHover` | `#8B5CF6` | Hover state for primary action buttons |
| `AccentPressed` | `#6D28D9` | Pressed/active state for primary action buttons |
| `AccentSoft` | `#2D1E4E` | Subtle violet card highlights and selection container background |
| `AccentGlow` | `#4C1D95` | Ambient glow brush for active connection state |

### E. Status & Feedback Tokens

| Token Name | Solid Hex | Soft Background | Semantic Meaning |
| :--- | :--- | :--- | :--- |
| `Success` | `#10B981` | `#064E3B` | Connected, Healthy node, Update verified |
| `Warning` | `#F59E0B` | `#451A03` | Degraded, Quarantine probation, High latency |
| `Danger` | `#EF4444` | `#450A0A` | Disconnected, Dead node, Destructive action |
| `Info` | `#3B82F6` | `#1E3A8A` | Auto mode active, Core package info |

---

## 2. Typography Scale

The font family defaults to `Segoe UI Variable Text, Segoe UI, sans-serif` across all surfaces.

| Role | Font Size | Font Weight | Line Height | Tracking / Margin |
| :--- | :--- | :--- | :--- | :--- |
| **Display / Hero** | 28 pt | Bold (`Bold`) | 34 px | `0, 0, 0, 8` |
| **Page Title** | 20 pt | Semi-Bold (`SemiBold`) | 26 px | `0, 0, 0, 4` |
| **Section Title** | 15 pt | Semi-Bold (`SemiBold`) | 20 px | `0, 0, 0, 6` |
| **Card Title** | 13 pt | Medium (`Medium`) | 18 px | `0, 0, 0, 4` |
| **Body Primary** | 13 pt | Regular (`Normal`) | 18 px | `0, 0, 0, 0` |
| **Body Secondary** | 12 pt | Regular (`Normal`) | 16 px | `0, 0, 0, 0` |
| **Caption / Muted** | 11 pt | Regular (`Normal`) | 14 px | `0, 0, 0, 0` |
| **Metric Large** | 24 pt | Bold (`Bold`) | 30 px | `0, 0, 0, 2` |
| **Badge / Pill** | 10.5 pt | Semi-Bold (`SemiBold`) | 13 px | `0, 0, 0, 0` |

---

## 3. Spacing & Geometry Scale

### A. Spacing Tokens
- `Space-2xs`: `2px`
- `Space-xs`: `4px`
- `Space-sm`: `8px`
- `Space-md`: `12px`
- `Space-lg`: `16px`
- `Space-xl`: `20px`
- `Space-2xl`: `24px`
- `Space-3xl`: `32px`

### B. Corner Radius Tokens
- `Radius-sm`: `6px` (Small controls, badge pills, checkboxes)
- `Radius-md`: `10px` (Buttons, TextBoxes, ComboBoxes, list rows)
- `Radius-lg`: `14px` (Standard modular cards and dialog containers)
- `Radius-xl`: `18px` (Hero connection status card)
- `Radius-pill`: `999px` (Action pills, status dot indicators)

---

## 4. Control Dimensions & Heights

| Control Type | Default Height | Padding | Corner Radius |
| :--- | :--- | :--- | :--- |
| **Primary Button** | 38 px | `16, 8` | `Radius-md` (10px) |
| **Small / Pill Button** | 30 px | `12, 4` | `Radius-sm` (6px) |
| **Large Action Button** | 48 px | `24, 12` | `Radius-md` (10px) |
| **TextBox / ComboBox** | 36 px | `12, 6` | `Radius-sm` (6px) |
| **Navigation Item** | 42 px | `14, 10` | `Radius-md` (10px) |
| **Status Badge** | 22 px | `8, 3` | `Radius-pill` (999px) |

---

## 5. Interactive States Specification

- **Navigation Item**:
  - *Default*: Background `Transparent`, Text `TextSecondary` (`#94A3B8`), Border `Transparent`.
  - *Hover*: Background `SurfaceSecondary` (`#1B1E28`), Text `TextPrimary` (`#F8FAFC`), Left indicator `AccentHover` (`#8B5CF6`).
  - *Selected*: Background `AccentSoft` (`#2D1E4E`), Text `#FFFFFF`, Left indicator bar `AccentPrimary` (`#7C3AED`) 3px thick, Border `BorderActive` (`#7C3AED`).
- **Primary Button**:
  - *Default*: Background `AccentPrimary` (`#7C3AED`), Foreground `#FFFFFF`, Border `0`.
  - *Hover*: Background `AccentHover` (`#8B5CF6`), Cursor `Hand`.
  - *Pressed*: Background `AccentPressed` (`#6D28D9`).
  - *Disabled*: Background `#2A2D3A`, Foreground `#64748B`.
- **Secondary / Card Button**:
  - *Default*: Background `SurfaceSecondary` (`#1B1E28`), Foreground `TextPrimary`, Border `BorderDefault` 1px.
  - *Hover*: Background `SurfaceElevated` (`#222634`), Border `BorderHover`.
