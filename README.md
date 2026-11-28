# LUMOS

Hardware-agnostic mobile operating system written in C# (.NET 11), featuring smartphone and widescreen desktop modes, swappable UI designs powered by [LUMUI](https://github.com/open-system-query/lumui), and a modular app ecosystem.

[![License: GPL-3.0-only](https://img.shields.io/badge/License-GPL--3.0--only-blue.svg)](LICENSE)

<p>
  <img src="docs/media/lumos-hero.png" alt="LUMOS in Mosaic, Aura, and Quick Actions" width="100%" />
</p>

---

## Highlights

- **Swappable UI via [LUMUI](https://github.com/open-system-query/lumui):** Switch the entire look and feel live between [Mosaic](https://github.com/Open-System-Query/LUMOS-Design-Mosaic), [Aura](https://github.com/Open-System-Query/LUMOS-Design-Aura), or your own JSON themes, or customize any of the 14 individual shell components independently in **Settings → Theme → Presentation**.
- **Unified Live Data:** Apps publish live card information once through LUMUI; Mosaic displays it as Live Tiles and Aura displays the exact same live data as smoked-glass Widgets.
- **Phone and Desktop Modes:** Use LUMOS as a touch-first mobile OS on the handset, or connect an external display or [LUMOS-Companion](https://github.com/Open-System-Query/LUMOS-Companion) for a full widescreen desktop with side-by-side multitasking and shared clipboard.
- **Modular Applications:** 22 standalone first-party apps (`Battery`, `Browser`, `Calculator`, `Calendar`, `Camera`, `Clock`, `Compass`, `Files`, `Mail`, `Maps`, `Marketplace`, `Messenger`, `Music`, `Notes`, `People`, `Photos`, `Radio`, `Recorder`, `Tasks`, `Terminal`, `Video`, `Weather`) built against `LUMOS.Sdk`. All apps are uninstallable except `Marketplace`.
- **System Audio Routing:** Switch system-wide output between Speaker, wired Headphones, Bluetooth, and USB Companion with per-device remembered volume and a 20% default for new devices.
- **Privacy:** PIN lock with progressive lockout, USB lock gating, and per-app hardware/storage permissions.

<p>
  <img src="docs/media/phone-tour.gif" alt="LUMOS smartphone walkthrough" width="280" />
</p>

---

## Desktop Mode

Plug in a display or open [LUMOS-Companion](https://github.com/Open-System-Query/LUMOS-Companion) to use LUMOS in widescreen desktop mode, supporting both Mosaic and Aura workspaces, keyboard navigation, mouse drag-and-drop, and side-by-side split view.

<p>
  <img src="docs/media/desktop-tour.gif" alt="LUMOS desktop mode walkthrough" width="100%" />
</p>

---

## Custom Themes

You can create and apply custom themes as plain `.json` files with no recompilation, and the same `.json` file works in both **LUMOS** and **[LUMOS-Companion](https://github.com/Open-System-Query/LUMOS-Companion)**.

### 1. Author a Theme JSON

Save a file such as `midnight-glass.json`:

```json
{
  "id": "midnight-glass",
  "name": "Midnight Glass",
  "author": "Your Name",
  "version": "1.0.0",
  "description": "Deep indigo glass widgets paired with Mosaic desktop.",
  "homeScreen": "aura",
  "appDrawer": "aura",
  "bottomDock": "aura",
  "liveWidgets": "aura",
  "appChrome": "aura",
  "appIcons": "aura",
  "desktopWorkspace": "mosaic",
  "statusBar": "aura",
  "notificationShade": "aura_power",
  "timeline": "aura",
  "lockScreen": "aura",
  "taskSwitcher": "aura_cards",
  "keyboard": "aura",
  "toasts": "aura_pill",
  "accentPalette": [
    { "id": "electric-cyan", "name": "Electric Cyan", "hex": "#22D3EE" },
    { "id": "violet-spark", "name": "Violet Spark", "hex": "#A78BFA" }
  ],
  "personalizationSettings": [
    {
      "id": "midnight-glass.accent",
      "kind": "accent_swatches",
      "section": "ACCENT COLOR",
      "label": "Accent color",
      "description": "Highlight color for active controls"
    }
  ],
  "companion": {
    "baseStyle": "aura",
    "showTopBar": true,
    "topBarBadge": "Midnight Glass",
    "backdropColors": ["#0B1026", "#172554", "#1E1B4B"],
    "cardBackground": "#CC111827",
    "cardBottomColor": "#E60B1120",
    "cardBorder": "#4422D3EE",
    "accentColor": "#22D3EE",
    "buttonForeground": "#06131A",
    "cornerRadius": 10
  }
}
```

### 2. Install on LUMOS Core OS

Design packs install just like any other `.lumos` app, with zero hardcoded OS changes:

1. Package your folder containing `manifest.json` + `pack.json` into a `.lumos` bundle using **LDB (LUMOS Debug Bridge)**:
   ```sh
   ldb pack ./midnight-glass ./midnight-glass.lumos
   ```
2. Install it from **Marketplace**, tap the `.lumos` file in **Files** (enable **Settings → Privacy → Install unknown apps** for sideloaded packages), or install directly over USB:
   ```sh
   ldb install ./midnight-glass.lumos
   ```
3. Open **Settings → Theme → Presentation** and pick **Midnight Glass** under **Presentation pack** (switches live without rebooting).
4. To mix individual parts (Home screen, App drawer, Bottom dock, Live widgets, App layout, App icons, Desktop workspace, Status bar, Notification shade, Timeline, Lock screen, Task switcher, Keyboard, Toasts), pick overrides right below in **Individual components**.

For example design packs, see [LUMOS-Design-Mosaic](https://github.com/Open-System-Query/LUMOS-Design-Mosaic) and [LUMOS-Design-Aura](https://github.com/Open-System-Query/LUMOS-Design-Aura).

### 3. Apply to LUMOS-Companion

- Click **`+ Import JSON`** in the top-right theme bar of [LUMOS-Companion](https://github.com/Open-System-Query/LUMOS-Companion), **or**
- Place `.json` files in `%LOCALAPPDATA%\LUMOS-Companion\themes\` (Windows) / `~/.local/share/LUMOS-Companion/themes/` (Linux), **or**
- Launch with `LUMOS-Companion --theme path/to/midnight-glass.json`.

---

## Build

**Prerequisites:** .NET 11 SDK (see `global.json`).

```sh
# Build LUMOS OS, SDK, LDB (LUMOS Debug Bridge), and automated tests
dotnet build LUMOS.slnx -c Release
dotnet run --project Source/LUMOS.SelfTest -c Release

# Manage apps & .lumos packages on a connected device over USB with LDB
ldb devices
ldb apps
ldb install ./my-app.lumos
ldb launch <app-id>
ldb uninstall <app-id>
```

---

## Related Repositories

- **[LUMUI](https://github.com/open-system-query/lumui):** General-purpose semantic UI framework.
- **[LUMOS Marketplace](https://marketplace.lumosopensource.com):** Official app and design pack catalog & REST API.
- **[LUMOS-Design-Mosaic](https://github.com/Open-System-Query/LUMOS-Design-Mosaic):** Live-tile presentation pack.
- **[LUMOS-Design-Aura](https://github.com/Open-System-Query/LUMOS-Design-Aura):** Prismatic-backdrop, smoked-glass widget, and wave-dock presentation pack.
- **[LUMOS-Companion](https://github.com/Open-System-Query/LUMOS-Companion):** Cross-platform desktop companion window.

## License

GPL-3.0-only. See [LICENSE](LICENSE).
