<div align="center">

<img src="docs/banner.svg" alt="OpenTaskbar — liquid-glass dock, Dynamic Island and menu bar for Windows" width="100%"/>

<br/>

**Turn the Windows taskbar into something you actually enjoy looking at.**<br/>
Real frosted glass · spring physics · a living Dynamic Island · built for 120 Hz smoothness.

<br/>

[![Download](https://img.shields.io/badge/Download-latest-0A84FF?style=for-the-badge&logo=windows11&logoColor=white)](https://github.com/AbdUlkaderAlmalky/open-taskbar/releases/latest)
[![Release](https://img.shields.io/github/v/release/AbdUlkaderAlmalky/open-taskbar?style=for-the-badge&color=30D158&label=latest)](https://github.com/AbdUlkaderAlmalky/open-taskbar/releases)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-00A4EF?style=for-the-badge&logo=windows&logoColor=white)](#-requirements)

[Features](#-features) · [Install](#-install) · [Shortcuts](#%EF%B8%8F-shortcuts) · [Build](#-build-from-source) · [Architecture](#-architecture)

</div>

---

## ✨ Highlights

<table>
<tr>
<td width="33%" valign="top">

### 🧊 Real glass
Not a screenshot trick: a live **DWM host backdrop** blurs whatever is behind it, with a lit rim, gloss and soft shadow. It even tints itself to match your wallpaper.

</td>
<td width="33%" valign="top">

### 🏝️ Dynamic Island
A notch that comes alive: music with album art, Claude Code activity, downloads, timers, volume and brightness, privacy dots and a drop-in file shelf.

</td>
<td width="33%" valign="top">

### ⚡ Butter-smooth
GPU-composited windows and a frame-synced spring engine. Animations run at your display's refresh rate and the app idles at near-zero CPU.

</td>
</tr>
</table>

---

## 🚀 Features

<details open>
<summary><b>🧲 The Dock</b></summary>

<br/>

- Hover **magnification**, launch bounce, and an attention bounce when an app needs you
- Pinned apps imported from your taskbar, with dots for running apps
- **Live window previews** on hover (real DWM thumbnails)
- **Stacks**: Downloads (or any folder you drop in) opens as a grid of files you can drag anywhere
- Drag to pin, drag sideways to reorder, drag up to remove
- Auto-hide: never / always / smart, or a full-width bar style
- A **Trash** at the end: drop files on it to move them to the Recycle Bin
- **Live icons**: an analog clock that ticks, a calendar showing today's date, **unread badges** (from the app's taskbar badge or a count in its title) and **progress bars** for downloads and copies

</details>

<details open>
<summary><b>🍏 The Menu Bar</b></summary>

<br/>

- A glass bar across the top: active app, Claude usage, battery, network, volume, search, date and time
- **System tray icons** live here too, so no background app is ever out of reach
- Reserves screen space, so maximized windows sit neatly underneath it
- The island becomes a **notch** fused to the top edge and responds to the cursor instantly
- **Control Center** under the status icons, laid out like macOS Tahoe: Wi‑Fi, Bluetooth, hotspot, microphone, dark mode, focus, hand control, now playing, display brightness and volume sliders, sound output, and quick launchers

</details>

<details open>
<summary><b>🏝️ The Dynamic Island</b></summary>

<br/>

| Live activity | What you see |
|---|---|
| 🎵 **Now playing** | Album art, an equalizer in the cover's color, media controls |
| ✳️ **Claude Code** | Project name, elapsed time and tokens while Claude works, plus a "done" banner |
| 📥 **Downloads** | Progress and speed of browser downloads, then a tap-to-open banner |
| ⏱️ **Focus timer** | A Pomodoro countdown ring |
| 🔊 **Volume / brightness HUD** | Shown right inside the island; scroll over it to change volume |
| 🟢🟠 **Privacy dots** | Green while the camera is in use, orange for the microphone |
| 📂 **File shelf** | Drop files on the island to park them, then drag them out later |
| 📋 **Clipboard history** | What you copied (text, images, files); click one to paste it into the app in front |

Click the island to open a **five-page panel**: Overview · Apps (top CPU/RAM) · Claude · Shelf · Clipboard. The mouse wheel flips between pages.

</details>

<details open>
<summary><b>✳️ Claude usage</b></summary>

<br/>

- **Weekly usage %**, calibrated against your plan's real limit and reset time
- Today's tokens (input / output / cache), burn rate and a 7-day chart
- Read **locally and incrementally** from Claude Code's logs (`~/.claude/projects`). Nothing is uploaded anywhere.
- An alert when you approach your limit

</details>

<details open>
<summary><b>🪄 System-wide extras</b></summary>

<br/>

- 🔍 **Spotlight** search to launch apps and files
- 🪟 **Mission Control**: every open window at a glance
- 🖥️ **Multi-monitor**: a dock, menu bar and island on every display, following hot-plugging
- 🎬 **Fullscreen aware**: everything slides away for games, videos and fullscreen browsers
- 🌗 **Light & dark** themes with any accent color
- 🌅 **Time-of-day glass**: rose at dawn, amber in the golden hour, violet at dusk and a deeper indigo at night, following today's sunrise and sunset
- ✨ **Interactive glass**: a soft light follows the cursor and catches the rim; a ring of light ripples out when an app opens
- 🖐️ **Hand control** (<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>H</kbd>): point your index finger at the webcam to move the pointer, dip it to click (twice to double-click), hold it down to drag, dip the middle finger to right-click. Runs locally with Windows ML; the camera is only on while you use it
- 🌍 **Arabic & English** UI with full right-to-left support, using the Cairo typeface
- 🔁 **Start with Windows**, and a crash-safe restore of the original taskbar
- 🔔 **Update notifications**: new GitHub releases show up as a banner in the island, with a one-click download

</details>

---

## 📦 Install

1. Download **OpenTaskbar-Setup-x.y.z.exe** from the [latest release](https://github.com/AbdUlkaderAlmalky/open-taskbar/releases/latest)
2. Run it. No admin rights needed, and .NET is bundled.
3. Enjoy. Right-click the dock or the island for settings.

> [!NOTE]
> Windows SmartScreen may warn about an unsigned app. Click **More info → Run anyway**.

> [!TIP]
> Uninstalling (Settings → Apps) restores the original Windows taskbar automatically.

### 🧩 Requirements

| | |
|---|---|
| **OS** | Windows 10 (1903+) or Windows 11 (recommended) |
| **GPU** | Any GPU with desktop composition |
| **Claude stats** | [Claude Code](https://claude.com/claude-code) on the same machine (optional) |

---

## ⌨️ Shortcuts

| Shortcut | Action |
|---|---|
| <kbd>Alt</kbd> + <kbd>Space</kbd> | Spotlight search |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>↑</kbd> | Mission Control |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>V</kbd> | Clipboard history |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>H</kbd> | Hand control on / off |
| Click island | Expand panel |
| Scroll over island | Volume (flips pages when expanded) |
| Right-click dock / island | Menu and settings |

Command line: `OpenTaskbar.exe --settings` · `--quit` · `--selftest`

---

## 🛠️ Build from source

```bash
dotnet build src/OpenTaskbar/OpenTaskbar.csproj -c Release
```

<details>
<summary><b>Build the installer</b></summary>

<br/>

Requires [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```bash
dotnet publish src/OpenTaskbar/OpenTaskbar.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist/app
```

```bash
powershell -File installer/make-defaults.ps1
```

```bash
ISCC installer/OpenTaskbar.iss
```

`make-defaults.ps1` turns your current settings into the installer's out-of-the-box look, with personal data (pins, shelf, Claude calibration) stripped. The output is `dist/OpenTaskbar-Setup-<version>.exe`.

</details>

---

## 🧬 Architecture

```
src/OpenTaskbar
├── Glass/          Windows.UI.Composition backdrop, GPU-composited transparent windows
├── Dock/           Dock, window tracking, previews, stacks
├── Island/         Dynamic Island, expanded panel, widgets (rings, meters, charts)
├── MenuBar/        Top bar, app-bar space reservation, tray icons
├── Spotlight/      Search window
├── MissionControl/ Window overview
├── Services/       Claude, system monitor, media (SMTC), volume, privacy, downloads, tray
├── Settings/       Settings window
└── Core/           Settings, spring physics & frame clock, themes, localization
```

<sub>Settings live in <code>%AppData%\OpenTaskbar\settings.json</code>. The Cairo font is embedded under the SIL Open Font License (<code>Assets/Fonts/OFL.txt</code>).</sub>

---

<div align="center">

Made with ❤️ and a lot of springs · If you like it, leave a ⭐

</div>
