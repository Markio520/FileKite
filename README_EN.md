<div align="center">

<img src="src/FileAssistant.App/Assets/AppIcons/cobalt.png" width="88" alt="FileKite Logo" />

# FileKite (纸鸢)

**A modern, native, 100% offline file-operations workbench for Windows 10 / 11**  
Built with `C#` · `.NET 10 LTS` · `WinUI 3` · Zero cloud uploads · Zero telemetry

[![License](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](LICENSE)
[![Release](https://img.shields.io/github/v/release/Markio520/FileKite?color=2F6FEB&label=Release)](https://github.com/Markio520/FileKite/releases/latest)
[![Platform](https://img.shields.io/badge/Platform-Windows_10%2F11_(x64)-0078D4.svg)](https://github.com/Markio520/FileKite/releases)
[![Framework](https://img.shields.io/badge/.NET-10.0_LTS_%7C_WinUI_3-512BD4.svg)](global.json)

[简体中文](README.md) · **English**

[**Download Portable (v1.2.0)**](https://github.com/Markio520/FileKite/releases/latest) · [**Changelog**](CHANGELOG.md) · [**Features**](#core-features) · [**Build from Source**](#build--run-developers) · [**License**](#license--acknowledgments)

</div>

---

## Why FileKite?

Managing files on Windows usually means juggling 5–6 disconnected utilities with outdated UIs, ads, or cloud-upload converters. **FileKite** unifies them into a single, fast, native **WinUI 3 Mica** portable app that runs **100% offline**:

| Daily Task | Traditional Workflow | FileKite (All-in-One Offline) |
| :--- | :--- | :--- |
| Instant Disk Search & Launcher | Separate search tool + app launcher | Custom NTFS MFT + SQLite index + `Alt+Space` floating search |
| Disk Space Analysis | Separate disk analyzer | Fast MFT full-volume scan + directory tree + interactive Treemap |
| Duplicate File Finder | Paid apps or risky auto-delete | Dedicated 3-pane workspace, skips system/app folders, Recycle Bin review |
| Batch Rename / Create / Organize | Scripts or legacy utilities | Inline target-path diff preview, `SHA-256` cross-volume verify & undo |
| Format Conversion (Images/PDF/Media/Docs) | Online websites (privacy risk) | Pure local engines (`Magick.NET`, `FFmpeg`, `PDFium`, on-demand `LibreOffice`) |
| Clean Software Uninstaller | Leftover files & registry keys | One-step direct uninstall dialog + vendor uninstaller + lock & residue cleanup |

---

## Screenshots

### Dark "Charcoal Glow" Workbench · Batch Copy & Auto-Organize Preview
![Dark Workbench: Copy and Organize](assets/screenshots/workbench-organize-dark.png)

### Light "Sand Gallery" Workbench · Disk Space Analysis & Interactive Treemap
![Light Workbench: Space Analysis](assets/screenshots/workbench-space-light.png)

### 8 Native Mica Palettes, 5 App Icons & Offline Engine Manager
| 8 Light/Dark Palettes & 5 App Icons | Offline Conversion & Uninstall Engines |
| :---: | :---: |
| ![Themes and Icons](assets/screenshots/settings-themes-icons.png) | ![Offline Engine Manager](assets/screenshots/settings-offline-engines.png) |

---

## What's New in v1.2.0

- **`Alt+Space` Floating Search**: Summon quick search anywhere with app favorites, recent launches, file-type filters, and instant actions.
- **Dedicated Duplicate Finder Workspace**: Three-pane review for exact duplicates with custom keep-original marking, side-by-side comparison, and safe Recycle Bin cleanup. Full-drive scans automatically skip Windows, installed software, and common dependency directories.
- **Explorer Context Menu Integration**: Right-click any file, folder, or drive to send directly to Staging, Batch Rename, Format Convert, or Space Analysis.
- **One-Step Uninstall Dialog & Direct Uninstall**: Double-click any app to review its install directory, registry entry, and optional residues in a single confirmation modal, with automatic file-lock detection and post-uninstall residue scanning.
- **Global UI Polish & Release Update Prompts**: Unified toolbar, table header, sidebar, bento card, and footer styling across all modules; startup release-note announcements with version skip and silent offline behavior; built-in `卸载 FileKite.exe` clean uninstaller inside the portable zip.
- Full release history in [**CHANGELOG.md**](CHANGELOG.md).

---

## Core Features

- **Instant Full-Disk Search**: Custom NTFS MFT + SQLite shared index with USN Journal live incremental sync, multi-criteria filters (name, type, size, date), and saved presets.
- **Disk Space Analysis**: Fast NTFS MFT volume scanning distinguishing logical vs. allocated size, with directory tree, large-file ranking, segmented type bar, and interactive Treemap.
- **Duplicate File Finder**: Categorized results (Video, Images, Archives, Large Files, Documents, Other), multi-select review, keep-original toggling, whole-group confirmation, and cross-restart fingerprint caching.
- **File Staging & Spacebar Quick Preview**: Gather file references across folders without moving originals; press `Space` to preview images, PDFs, text, and video thumbnails, or compare multiple images side by side.
- **Batch Copy & Organize**: Preserve directory hierarchy, flatten nested folders safely, auto-organize by type/date/extension/prefix (reading EXIF / MP4 capture dates), or clone empty folder trees; cross-volume moves enforce temp-file writes with full `SHA-256` verification and one-click undo.
- **Batch Create & Rename**: Unified three-pane workspace for multi-level folder/template creation and rule-based or per-item custom renaming with live inline target previews and crash-safe recovery.
- **100% Offline Format Conversion**: Built-in `Magick.NET`, `PDFium`, `PdfPig`, and `FFmpeg` (LGPL shared) for images, PDF split/merge, audio/video transcoding; optional on-demand private `LibreOffice` download inside *Settings → Engines* for Office/ODF ↔ PDF conversion completely offline.
- **Software Uninstaller & File Cleanup**: Powered by an adapted `BCUninstaller` (Apache-2.0) core for app detection and residue scanning, plus one-step direct uninstall, drag-and-drop file cleanup, Restart Manager lock detection, and on-demand elevation.
- **Native WinUI 3 Craft**: Mica layered materials, GPU circular ripple theme transitions, switchable Left Rail / Compact Top navigation, 8 color palettes, English / Simplified Chinese / Traditional Chinese UI, and 5 selectable app icons.

---

## Quick Start (Users)

No `.NET` installation or runtime setup required:
1. Download `FileKite-v1.2.0-win-x64.zip` from [**GitHub Releases**](https://github.com/Markio520/FileKite/releases/latest);
2. **Extract the entire zip** to any folder and double-click **`FileKite.exe`**;
3. To remove cleanly at any time, run **`卸载 FileKite.exe`** in the same folder (cleans up startup entries, Explorer context menus, and program files, with an optional toggle for local user data);
4. If Windows SmartScreen appears on first launch, click *More info → Run anyway*.

---

## Build & Run (Developers)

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
.\scripts\package-release.ps1 -Version 1.2.0 -Architecture x64
```

---

## License & Acknowledgments

- First-party source code is licensed under **[Apache License 2.0](LICENSE)** (Copyright 2026 Markio520).
- Bundled and invoked open-source components (`BCUninstaller`, `Magick.NET`, `PDFium`, `PdfPig`, `FFmpeg`, `LibreOffice`, `SQLite`, `Windows App SDK`, etc.) retain their respective licenses; see [third-party/README.md](third-party/README.md) and [third-party/SOURCE-ACCESS.md](third-party/SOURCE-ACCESS.md).
- If FileKite saves you time, please consider giving it a **Star ⭐**!
