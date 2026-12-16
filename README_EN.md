<div align="center">

<img src="src/FileAssistant.App/Assets/AppIcons/cobalt.png" width="88" alt="FileKite Logo" />

# FileKite (纸鸢)

**A modern, native, offline-first file-operations workbench for Windows 10 / 11**  
`C#` · `.NET 10 LTS` · `WinUI 3` · Local-first · Zero ads · Zero telemetry

[![Release](https://img.shields.io/github/v/release/Markio520/FileKite?color=2F6FEB&label=Release)](https://github.com/Markio520/FileKite/releases/latest)
[![Stars](https://img.shields.io/github/stars/Markio520/FileKite?style=flat&color=F59E0B)](https://github.com/Markio520/FileKite/stargazers)
[![Downloads](https://img.shields.io/github/downloads/Markio520/FileKite/total?color=10B981&label=Downloads)](https://github.com/Markio520/FileKite/releases)
[![License](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Windows-10%2F11_(x64)-0078D4.svg)](https://github.com/Markio520/FileKite/releases/latest)

[简体中文](README.md) · **English**

### [⬇️ Download Portable (v1.5.0)](https://github.com/Markio520/FileKite/releases/latest)

[What's New in v1.5.0](#whats-new-in-v150) · [At a Glance](#at-a-glance) · [Why FileKite](#why-filekite) · [AI Workbench (MCP)](#ai-agent-integration-mcp-workbench) · [FAQ](#faq) · [Build from Source](#build--project-structure)

<br />

<img alt="FileKite Warm Sand Gallery Native WinUI 3 Workbench" src="assets/screenshots/workbench-space-light.png" width="100%" />

</div>

---

## What's New in v1.5.0

- **🧺 New Floating File Shelf**: supports **on-demand activation** (drag files with `Alt` / `Shift` / right-button, or quick island, shake, and edge triggers) and **pinned screen-edge docking** (semi-capsule handle, multi-monitor seam protection, smooth slide-in motion); adds **`Alt + B`** to collect selected Explorer files, tray show/hide toggle, deduplication, drag-out to other apps, selective handoff to batch workflows, and optional Staging sync.
- **⚡ Portable Delta Updater Baseline**: v1.5.0 ships the new portable updater and release manifest (`.manifest.json`) so future releases (`v1.6.0+`) can automatically apply verified delta updates with full-package fallback, resumable background downloads, SHA-256 checks, active-task guards, and rollback.
- **🧠 Safe TitleBar Memory Release & Unified Task Queue**: click the TitleBar memory button to reclaim idle caches while keeping search, analysis, duplicates, selections, and running jobs intact; right-click for deep release, preview cache cleanup, ending analysis, clearing duplicates, or resource stats; manual space scans, duplicate scans, recycling, and folder migrations now run in the unified task queue.
- **🛠️ Polished Batch, Search & Preview Workflows**: Staging adds broken-reference checks, undo for recent removals (`Ctrl+Z`), and drag-to-reorder; Rename/Create previews filter by conflicts/issues/changes; large copies support pause/resume/cancel, and Convert/Copy retries skip completed items; main search adds 200-item bidirectional paging, while `Alt+Space` Floating Search keeps stable background re-queries and journaled `F2` rename.
- **🤖 Native Zig MCP Proxy, Idle Release & Stability**: introduces a native Zig stdio proxy sharing one host/window across AI connections, idle WebView2 renderer release on minimize with safe view restoration, 20 documented MCP tools, full trilingual updates, and a fix for the tray menu reopen crash after system close.
- Full release history in [**CHANGELOG.md**](CHANGELOG.md).

---

## At a Glance

| Module | Highlights |
| :--- | :--- |
| **🎯 Quick Wheel & Game DND** | 4 native styles × 4/6/8 slots × 5 pages; unified trigger settings (`X1/X2`, Middle, or custom shortcut) in Shortcuts; auto-pause in fullscreen games. |
| **🔍 Instant Search & `Alt+Space` Launcher** | Custom NTFS MFT + SQLite index (live USN sync + Pinyin), Office/PDF `content:` full-text search with hit highlighting; launcher supports `:prefix` filters, `Ctrl+1~9` launch, 0ms calculator, and path jump. |
| **📊 Disk Space Analysis (Treemap)** | Fast MFT volume scanning separating logical vs. allocated size, with directory tree, large-file ranking, segmented type bar, space growth tracker, and lossless NTFS Junction folder migration. |
| **🧹 Dedicated Duplicate Finder** | Exact duplicate detection that automatically skips Windows & installed-app directories; fullscreen multi-copy compare, keep-original toggle, and safe Recycle Bin cleanup. |
| **📦 Floating Shelf, Staging & QuickLook** | Collect file references via drag or `Alt+B` without moving originals; inspect broken links & undo removals in Staging; press `Space` anywhere to preview images, PSD/AI, syntax-highlighted code/Markdown, PDFs, and video frames. |
| **🗂️ Batch Copy & Auto-Organize** | Preserve hierarchy, flatten nested folders, or auto-sort by type/date/extension/prefix (reads EXIF/MP4 capture dates); cross-volume moves verify `SHA-256` with undo. |
| **✏️ Batch Create & Rename** | Multi-level folder & valid template file creation; rule-based or per-item custom renaming with live inline target previews and crash-safe undo. |
| **🔄 100% Offline Format Converter** | Bundled `Magick.NET`, `PDFium`, `PdfPig`, `FFmpeg`, plus optional on-demand private `LibreOffice` engine for images, PDFs, media, and Office/ODF documents offline. |
| **🗑️ Uninstall, File Shredder & Locksmith** | Powered by adapted `BCUninstaller` core with one-step uninstall, residue cleanup, and 1/3-pass secure file shredding; Explorer context menu opens a standalone *Unlock file* window. |
| **🤖 FileKite AI Workbench (MCP)** | Bundled local MCP stdio server with theme-synced sidebar & standalone WebView2 window for Space, Search, Staging, previewed Batch actions, Safe Cleanup, and Unlock. |

---

## Why FileKite?

Managing files on Windows usually means juggling 5–6 disconnected utilities with dated UIs, ads, or cloud-upload converters. **FileKite** unifies them into a single, native **WinUI 3 Mica** portable workbench—staying **under 100 MB** in foreground use and dropping to **~10–15 MB** when idle in the tray:

| Everyday Task | Traditional Setup | FileKite (All-in-One Offline) |
| :--- | :--- | :--- |
| Quick Actions & Mouse Gestures | Separate gesture/radial utility that triggers mid-game | Native Quick Wheel (4 styles, custom triggers) + Fullscreen Game DND |
| Instant Search & Quick Launch | Separate search tool + app launcher | Custom MFT index + `Alt+Space` floating search + 0ms calculator |
| Disk Space Cleanup | Separate disk analyzer | Native folder tree + interactive Treemap + Recycle Bin |
| Duplicate File Removal | Paid tools or risky auto-delete | Skips system/app folders, fullscreen multi-copy review before recycle |
| Format Conversion | Online sites (privacy risk) | Pure local engines, works completely offline |
| Batch Rename & Organize | Scripts or legacy UIs | Inline live diff preview + `SHA-256` verify + one-click undo |
| Clean Software Uninstall & Unlock | Leftover registry keys & locked files | One-step review modal + residue scan + standalone *Unlock file* window |
| AI-Assisted Local File Organization | Risky shell commands with no visual review | Built-in MCP AI Workbench with visual diff preview, confirmation & undo |

---

## AI Agent Integration (MCP Workbench)

No Node.js or Python runtime required. FileKite ships with **`FileKite.McpServer.exe`**, which your AI client can invoke even when the main window is closed—sharing the same local index, 8 color palettes, and Recycle Bin safeguards:

1. Open **Settings → AI & MCP** inside FileKite.
2. Choose your client (**Antigravity**, **Codex CLI**, **Claude Code**, **Cursor**, **VS Code**, **DeepSeek Harness**, or generic stdio JSON) and click **Copy configuration**.
3. Reload your client and ask: *"Open FileKite workbench and check which folder uses the most disk space."*

- See [**docs/filekite-mcp.md**](docs/filekite-mcp.md) for the full 20-tool MCP protocol and security details.

---

## More Screenshots

| New Quick Wheel Editor (4 Styles × 4/6/8 Slots × 5 Pages) | FileKite AI Workbench (MCP Standalone Window · Theme Sync) |
| :---: | :---: |
| ![Quick Wheel Editor](assets/screenshots/settings-quick-wheel-light.png) | ![FileKite AI Workbench](assets/screenshots/mcp-ai-workbench-light.png) |

| 8 Native Mica Palettes & 5 App Icons | Offline Conversion & Uninstall Engines |
| :---: | :---: |
| ![Themes and Icons](assets/screenshots/settings-themes-icons.png) | ![Offline Engine Manager](assets/screenshots/settings-offline-engines.png) |

| Dark "Charcoal Glow" · Batch Organize | Light "Sand Gallery" · Space Treemap |
| :---: | :---: |
| ![Dark Workbench](assets/screenshots/workbench-organize-dark.png) | ![Light Workbench](assets/screenshots/workbench-space-light.png) |

---

## Quick Start (Users)

No `.NET` installation or runtime setup required:
1. Download `FileKite-v1.5.0-win-x64.zip` from [**GitHub Releases**](https://github.com/Markio520/FileKite/releases/latest).
2. **Extract the full ZIP** into a new, dedicated folder and double-click **`FileKite.exe`**.
3. **Future updates**: starting with v1.5.0, FileKite ships a portable delta updater and manifest so future releases (`v1.6.0+`) can use verified delta updates with automatic full-package fallback, resumable background downloads, and rollback (configurable in *Settings → About*).
4. **Safe uninstall**: run **`卸载 FileKite.exe`**. It removes only files matching its embedded `SHA-256` manifest and emptied package folders, preserving any user files, custom folders, and local profiles (with an optional checkbox to clear settings & index).

`app` contains `Runtime` (application runtime, MCP server & updater), `Engines` (offline conversion engines), and `Licenses` (third-party licenses).

---

## FAQ

- **Q: Why does Windows SmartScreen warn on first launch?**  
  A: FileKite is an independent open-source project without a commercial EV code-signing certificate. You can verify the `SHA-256` digest on the [Releases](https://github.com/Markio520/FileKite/releases/latest) page or build directly from source; click *More info → Run anyway* to launch.
- **Q: Is it truly offline with zero telemetry?**  
  A: Default desktop features (indexing, duplicate scanning, disk analysis, previews, Quick Wheel, conversions, and uninstall/unlock) run 100% locally with zero telemetry. Network access occurs only when you download the optional `LibreOffice` engine or check/download GitHub Releases updates (silent when offline and toggleable in Settings). If you opt in to the local MCP server, it only exchanges queried paths and local metadata with the AI client you connect on your machine.
- **Q: Will Quick Wheel or `Alt+Space` trigger accidentally during games or fullscreen video?**  
  A: No. Enable **Settings → Shortcuts → Do not disturb and scene pauses** to automatically release global hotkeys and wheel triggers during fullscreen apps or custom excluded processes.
- **Q: Can I move the extracted folder later?**  
  A: Yes—just keep `FileKite.exe` and the `app/` folder together. If you enabled login startup, Explorer context menus, or MCP integration, toggle or re-sync them once in Settings after moving to refresh the path.

---

## Build & Project Structure

<details>
<summary><b>Click to expand: Prerequisites, build commands, and repository layout</b></summary>

### Prerequisites
- **OS**: Windows 10 (1809+) or Windows 11 (x64)
- **SDK**: `.NET 10 SDK` (pinned in [global.json](global.json))

On first build, the scripts automatically fetch and SHA-256-verify pinned `BCUninstaller 6.3` source and `FFmpeg` LGPL binaries into the git-ignored `artifacts/dependencies/` directory.

```powershell
# 1. Verify local .NET SDK and build toolchain
.\scripts\check-environment.ps1

# 2. Build the solution (Debug or Release)
.\scripts\build.ps1 -Configuration Release -Architecture x64

# 3. Run the self-contained unpackaged app
.\scripts\run.ps1 -Configuration Release -Architecture x64 -Unpackaged

# 4. Run automated xUnit regression tests (all 5 suites)
.\scripts\test.ps1

# 5. Package the portable release zip and manifest (includes FileKite.exe & uninstaller)
.\scripts\package-release.ps1 -Version 1.5.0 -Architecture x64
```

### Repository Layout

```text
FileKite/
├── src/
│   ├── FileAssistant.App/               # WinUI 3 UI, ViewModels, themes, Quick Wheel editor, and custom controls
│   ├── FileAssistant.Core/              # Pure domain rules, plans, wheel/DND settings, and interfaces
│   ├── FileAssistant.Infrastructure/    # File I/O, SQLite, Win32 native radial wheel, updater download, and engines
│   ├── FileAssistant.Indexing/          # Custom file index core and query engine
│   ├── FileAssistant.Indexing.Windows/  # Windows NTFS MFT scanner & USN journal live sync
│   ├── FileAssistant.SpaceScan/         # On-demand read-only elevated disk scan helper
│   ├── FileAssistant.BcuCore/           # BCUninstaller 6.3 core adapter
│   ├── FileAssistant.CleanupHost/       # On-demand elevated uninstall & cleanup host
│   ├── FileAssistant.McpServer/         # FileKite AI Workbench MCP stdio server & standalone WebView2 host
│   └── FileAssistant.Updater/           # Standalone atomic in-app update applier with rollback
├── packaging/                           # MCP frontend source & Antigravity plugin manifest
├── tests/                               # Core / Infrastructure / Indexing / App / McpServer xUnit test suites
├── docs/                                # FileKite AI Workbench (MCP) integration & protocol guide
├── engines/                             # Pinned local engine manifest & documentation
├── scripts/                             # Environment, build, test, run, and release packaging scripts
└── third-party/                         # Third-party licenses, NOTICE, and source access docs
```

> Solution and assembly names retain `FileAssistant` for backward compatibility with existing user profiles and local data directories.

</details>

---

## Star History

<a href="https://www.star-history.com/#Markio520/FileKite&Date">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=Markio520/FileKite&type=Date&theme=dark" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/svg?repos=Markio520/FileKite&type=Date" />
   <img alt="Star History Chart" src="https://api.star-history.com/svg?repos=Markio520/FileKite&type=Date" width="100%" />
 </picture>
</a>

---

## License & Acknowledgments

- First-party source code is licensed under **[Apache License 2.0](LICENSE)** (Copyright 2026 Markio520).
- Bundled and invoked open-source components (`BCUninstaller`, `Magick.NET`, `PDFium`, `PdfPig`, `FFmpeg`, `LibreOffice`, `SQLite`, `Windows App SDK`, etc.) retain their respective licenses; see [third-party/README.md](third-party/README.md) and [third-party/SOURCE-ACCESS.md](third-party/SOURCE-ACCESS.md).
- If FileKite saves you time, please consider giving it a **Star ⭐**!
