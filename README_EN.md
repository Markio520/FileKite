<div align="center">

<img src="src/FileAssistant.App/Assets/AppIcons/cobalt.png" width="88" alt="FileKite Logo" />

# FileKite (纸鸢)

**A modern, native, 100% offline file-operations workbench for Windows 10 / 11**  
`C#` · `.NET 10 LTS` · `WinUI 3` · Zero cloud uploads · Zero telemetry

[![Release](https://img.shields.io/github/v/release/Markio520/FileKite?color=2F6FEB&label=Release)](https://github.com/Markio520/FileKite/releases/latest)
[![Stars](https://img.shields.io/github/stars/Markio520/FileKite?style=flat&color=F59E0B)](https://github.com/Markio520/FileKite/stargazers)
[![Downloads](https://img.shields.io/github/downloads/Markio520/FileKite/total?color=10B981&label=Downloads)](https://github.com/Markio520/FileKite/releases)
[![License](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Windows-10%2F11_(x64)-0078D4.svg)](https://github.com/Markio520/FileKite/releases/latest)

[简体中文](README.md) · **English**

### [⬇️ Download Portable (v1.2.1)](https://github.com/Markio520/FileKite/releases/latest)

[Features](#at-a-glance) · [Why FileKite](#why-filekite) · [What's New](#whats-new-in-v120) · [FAQ](#faq) · [Build from Source](#build--project-structure)

<br />

<img alt="FileKite Warm Sand Gallery Native WinUI 3 Workbench" src="assets/screenshots/workbench-space-light.png" width="100%" />

</div>

---

## At a Glance

| Module | Highlights |
| :--- | :--- |
| **🔍 Instant Search & `Alt+Space` Launcher** | Custom NTFS MFT + SQLite index (live USN sync), global quick-search overlay with app favorites, recent launches, and multi-criteria filters. |
| **📊 Disk Space Analysis (Treemap)** | Fast MFT volume scanning separating logical vs. allocated size, with directory tree, large-file ranking, segmented type bar, and interactive Treemap. |
| **🧹 Dedicated Duplicate Finder** | Exact duplicate detection that automatically skips Windows & installed-app directories; custom keep-original marking, side-by-side compare, and safe Recycle Bin cleanup. |
| **📦 File Staging & Spacebar Preview** | Collect file references across folders without moving originals; press `Space` to preview images, PDFs, text, and video frames, or compare images side by side. |
| **🗂️ Batch Copy & Auto-Organize** | Preserve hierarchy, flatten nested folders, or auto-sort by type/date/extension/prefix (reads EXIF/MP4 capture dates); cross-volume moves verify `SHA-256` with one-click undo. |
| **✏️ Batch Create & Rename** | Multi-level folder & valid template file creation; rule-based or per-item custom renaming with live inline target previews and crash-safe recovery. |
| **🔄 100% Offline Format Converter** | Bundled `Magick.NET`, `PDFium`, `PdfPig`, `FFmpeg`, plus optional on-demand private `LibreOffice` engine for images, PDFs, media, and Office/ODF documents offline. |
| **🗑️ One-Step Uninstaller & Cleanup** | Powered by adapted `BCUninstaller` core with one-step direct uninstall modal, vendor uninstaller fallback, Restart Manager lock detection, and residue cleanup. |

---

## Why FileKite?

Managing files on Windows usually means juggling 5–6 disconnected utilities with dated UIs, ads, or cloud-upload converters. **FileKite** unifies them into a single, native **WinUI 3 Mica** portable workbench:

| Everyday Task | Traditional Setup | FileKite (All-in-One Offline) |
| :--- | :--- | :--- |
| Instant Search & Quick Launch | Separate search tool + app launcher | Custom MFT index + `Alt+Space` floating search |
| Disk Space Cleanup | Separate disk analyzer | Native folder tree + interactive Treemap + Recycle Bin |
| Duplicate File Removal | Paid tools or risky auto-delete | Skips system/app folders, per-group review before recycle |
| Format Conversion | Online sites (privacy risk) | Pure local engines, works completely offline |
| Batch Rename & Organize | Scripts or legacy UIs | Inline live diff preview + `SHA-256` verify + undo |
| Clean Software Uninstall | Leftover folders & registry keys | One-step review modal + lock detection + residue scan |

---

## More Screenshots

| 8 Native Mica Palettes & 5 App Icons | Offline Conversion & Uninstall Engines |
| :---: | :---: |
| ![Themes and Icons](assets/screenshots/settings-themes-icons.png) | ![Offline Engine Manager](assets/screenshots/settings-offline-engines.png) |

| Dark "Charcoal Glow" · Batch Organize | Light "Sand Gallery" · Space Treemap |
| :---: | :---: |
| ![Dark Workbench](assets/screenshots/workbench-organize-dark.png) | ![Light Workbench](assets/screenshots/workbench-space-light.png) |

---

## What's New in v1.2.0

- **`Alt+Space` Floating Search**: Summon quick search anywhere with app favorites, recent launches, file-type filters, and instant actions.
- **Dedicated Duplicate Finder Workspace**: Three-pane review for exact duplicates with custom keep-original toggling, fullscreen compare, and safe Recycle Bin cleanup.
- **Explorer Context Menu Integration**: Right-click any file, folder, or drive to send directly to Staging, Batch Rename, Format Convert, or Space Analysis.
- **One-Step Direct Uninstall Modal**: Double-click any app to review its install folder, registry entry, and optional residues in one confirmation dialog, with automatic lock detection.
- **Global Style Unification & Built-in Uninstaller**: Unified headers, cards, toolbars, and footers across all modules; startup release announcements with version skip and silent offline mode; includes `卸载 FileKite.exe` inside the portable zip.
- Full release notes in [**CHANGELOG.md**](CHANGELOG.md).

---

## Quick Start (Users)

No `.NET` installation or runtime setup required:
1. Download `FileKite-v1.2.1-win-x64.zip` from [**GitHub Releases**](https://github.com/Markio520/FileKite/releases/latest).
2. **Extract the full ZIP** into a new, dedicated folder and double-click **`FileKite.exe`**.
3. To uninstall, run the supplied **`卸载 FileKite.exe`**. It removes matching package files and empty package folders. It keeps other files, user-created folders, and the uninstaller itself.

`app` contains `Runtime` (application runtime and language resources), `Engines` (conversion engines), and `Licenses` (third-party licenses).

**v1.2.0 notice:** The original uninstaller deletes the entire `app` folder and the adjacent `README.txt` and `LICENSE.txt`. If these locations contain other files, skip the original uninstaller and review your files first. See the [release notice](CHANGELOG.md#v120---2026-11-30).

---

## FAQ

- **Q: Why does Windows SmartScreen warn on first launch?**  
  A: FileKite is an independent open-source project without a commercial EV code-signing certificate. You can verify the SHA-256 digest on the [Releases](https://github.com/Markio520/FileKite/releases/latest) page or build directly from source; click *More info → Run anyway* to launch.
- **Q: Is it truly 100% offline with zero telemetry?**  
  A: Yes. Indexing, duplicate scanning, disk analysis, previews, and format conversions run strictly locally. Network access is only used when you explicitly download the optional `LibreOffice` engine or check GitHub Releases for updates (silent when offline, and toggleable in Settings).
- **Q: Can I move the extracted folder later?**  
  A: Yes—just keep `FileKite.exe` and the `app/` folder together. If you enabled login startup or Explorer context menus, toggle them once in Settings after moving to refresh the path.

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

# 4. Run automated xUnit regression tests
.\scripts\test.ps1

# 5. Package the portable release zip (includes FileKite.exe & uninstaller)
.\scripts\package-release.ps1 -Version 1.2.1 -Architecture x64
```

### Repository Layout

```text
FileKite/
├── src/
│   ├── FileAssistant.App/               # WinUI 3 UI, ViewModels, themes, and custom controls
│   ├── FileAssistant.Core/              # Pure domain rules, plans, conflict checks, interfaces
│   ├── FileAssistant.Infrastructure/    # File I/O, SQLite persistence, duplicate & conversion engines
│   ├── FileAssistant.Indexing/          # Custom file index core and query engine
│   ├── FileAssistant.Indexing.Windows/  # Windows NTFS MFT scanner & USN journal live sync
│   ├── FileAssistant.SpaceScan/         # On-demand read-only elevated disk scan helper
│   ├── FileAssistant.BcuCore/           # BCUninstaller 6.3 core adapter
│   └── FileAssistant.CleanupHost/       # On-demand elevated uninstall & cleanup host
├── tests/                               # Core / Infrastructure / Indexing / App xUnit test suites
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
