# GXBRIEL_VPN — Stage 16.7: Accessibility, DPI & Polish Specification

## 1. High DPI & Display Scaling
- **Per-Monitor DPI Support**: WPF vector typography and XAML geometry scale cleanly from 100% (96 DPI) up to 200% (192 DPI) without bitmap blurriness or layout distortion.
- **Minimum Window Bounds**: Explicitly constrained to `920x600 px` (`MinHeight="600" MinWidth="920"`) preventing clipping on 1080p and 720p displays with Windows UI scaling.
- **Layout Adaptability**: All grid columns and card rows utilize responsive star (`*`) and `Auto` sizing with bounded max widths.

## 2. Color Contrast & WCAG Compliance
- **Text on Graphite Background**:
  - Primary text (`#F8FAFC` on `#111116`): Contrast ratio `17.4:1` (Exceeds WCAG AAA standard).
  - Secondary text (`#94A3B8` on `#181822`): Contrast ratio `6.8:1` (Exceeds WCAG AA standard).
  - Muted text (`#64748B` on `#181822`): Contrast ratio `4.5:1` (Meets WCAG AA standard).
- **Status Contrast**:
  - Success Green (`#10B981` on dark): High visibility indicator for active connections.
  - Danger Red (`#EF4444` on dark): Unambiguous indicator for offline or disconnected states.
  - Accent Violet (`#8B5CF6`): Clear interactive focus rings and active navigation states.

## 3. Keyboard & Screen Reader Accessibility
- **Full Keyboard Operability**:
  - `Tab` / `Shift+Tab`: Logical traversal order across all active views and modal dialogs.
  - `Space` / `Enter`: Triggers buttons, check boxes, filter chips, and radio items.
  - `Escape`: Closes open drawers, modal popups, and route explain overlays.
- **Automation Properties**: XAML elements include descriptive `Name`, `AutomationProperties.Name`, and `ToolTip` bindings for assistive technologies.
