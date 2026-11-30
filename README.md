<div align="center">

<img src="src/FileAssistant.App/Assets/AppIcons/cobalt.png" width="88" alt="纸鸢 FileKite Logo" />

# 纸鸢 · FileKite

**为 Windows 10 / 11 打造的现代原生全能文件工作台**  
`C#` · `.NET 10 LTS` · `WinUI 3` · 100% 本地离线 · 零广告 · 零遥测

[![Release](https://img.shields.io/github/v/release/Markio520/FileKite?color=2F6FEB&label=Release)](https://github.com/Markio520/FileKite/releases/latest)
[![Stars](https://img.shields.io/github/stars/Markio520/FileKite?style=flat&color=F59E0B)](https://github.com/Markio520/FileKite/stargazers)
[![Downloads](https://img.shields.io/github/downloads/Markio520/FileKite/total?color=10B981&label=Downloads)](https://github.com/Markio520/FileKite/releases)
[![License](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Windows-10%2F11_(x64)-0078D4.svg)](https://github.com/Markio520/FileKite/releases/latest)

**简体中文** · [English](README_EN.md)

### [⬇️ 立即下载免安装版 (v1.2.0)](https://github.com/Markio520/FileKite/releases/latest)

[核心功能](#核心功能速览) · [为什么选它](#为什么选择-纸鸢--filekite) · [v1.2.0 亮点](#v120-更新亮点) · [常见问题](#常见问题) · [开发者构建](#开发者构建与源码结构)

<br />

<!-- 根据 GitHub 当前深浅色主题自动切换对应配色截图 -->
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/workbench-organize-dark.png" />
  <source media="(prefers-color-scheme: light)" srcset="assets/screenshots/workbench-space-light.png" />
  <img alt="纸鸢 FileKite 原生 WinUI 3 工作台实拍" src="assets/screenshots/workbench-space-light.png" width="100%" />
</picture>

</div>

---

## 核心功能速览

| 模块 | 核心能力 |
| :--- | :--- |
| **🔍 全盘秒搜 & `Alt+Space` 悬浮搜索** | 自研 NTFS MFT + SQLite 索引（USN 增量同步 + 拼音检索），全局一键唤起，支持应用收藏、最近启动与多维筛选。 |
| **📊 磁盘空间分析（Treemap）** | MFT 极速整盘扫描，区分逻辑大小与实际占用，提供目录树、大文件排行、类型容量条与交互式矩形树图。 |
| **🧹 独立文件查重工作台** | 精确重复查重，自动跳过系统与软件安装目录；支持切换保留原件、全屏对比、多选安全回收与跨重启指纹复用。 |
| **📦 文件暂存区 & 空格快速预览** | 跨目录收集文件引用而不移动原件；按空格键秒看图片、PDF、文本与视频首帧，支持多图并排对比。 |
| **🗂️ 批量复制与自动归类整理** | 保留层级、子目录平铺、按类型/日期/后缀/前缀自动建夹（优先读取 EXIF/MP4 拍摄时间），跨卷移动强制 `SHA-256` 核验并支持撤回。 |
| **✏️ 批量创建与改名** | 混合多层目录树与模板文件批量创建；规则改名与逐项自定义改名，行内实时预览目标路径并支持持久恢复。 |
| **🔄 100% 本地离线格式转换** | 内置 `Magick.NET`、`PDFium`、`PdfPig`、`FFmpeg`，按需下载私有 `LibreOffice` 引擎，图片/PDF/音视频/文档全离线互转。 |
| **🗑️ 一步弹窗软件卸载与清理** | 集成适配 `BCUninstaller`，支持通用自主卸载、官方向导/静默卸载、文件占用排查与卸载后残留清理；压缩包内置 `卸载 FileKite.exe`。 |

---

## 为什么选择 纸鸢 · FileKite？

日常整理 Windows 文件，往往需要同时安装五六个风格割裂、甚至夹带广告或云端上传的工具。**FileKite** 用一套原生 WinUI 3 云母工作台把它们整合成**单个免安装离线软件**：

| 常见场景 | 传统做法 | 纸鸢 · FileKite |
| :--- | :--- | :--- |
| 全盘秒搜 + 快捷启动 | 分别装搜索工具和启动器 | 自研 MFT 索引 + `Alt+Space` 悬浮搜索一步到位 |
| 清理大文件与磁盘占用 | 单独装磁盘分析软件 | 原生目录树 + 交互式矩形树图 + 安全回收站 |
| 查找重复文件 | 收费或容易误删系统文件 | 自动排除系统/软件目录，逐组核对原件后回收 |
| 图片/PDF/音视频/文档转换 | 上传在线网站（隐私泄露风险） | 纯本机离线引擎，断网同样可用 |
| 批量改名与文件整理 | 命令行脚本或老旧界面 | 行内实时目标预览 + `SHA-256` 核验 + 一键撤回 |
| 卸载软件与清理残留 | 控制面板常留目录与注册表 | 一步弹窗核对目录/登记/残留 + 进程占用排查 |

---

## 更多界面实拍

| 8 套深浅色云母主题与 5 款纸鸢图标 | 纯本机离线引擎管理 |
| :---: | :---: |
| ![外观主题与图标](assets/screenshots/settings-themes-icons.png) | ![本机离线引擎管理](assets/screenshots/settings-offline-engines.png) |

| 深色「炭黑微光」· 批量整理预览 | 浅色「沙白画廊」· 空间矩形树图 |
| :---: | :---: |
| ![深色工作台](assets/screenshots/workbench-organize-dark.png) | ![浅色工作台](assets/screenshots/workbench-space-light.png) |

---

## v1.2.0 更新亮点

- **`Alt+Space` 悬浮搜索**：全局一键唤起，支持常用应用收藏、最近启动、文件类型筛选与快捷操作。
- **独立文件查重工作台**：三栏核对体验，支持精确重复查重、自定义保留原件、全屏对比与安全回收；整盘扫描自动跳过系统目录与软件运行位置。
- **资源管理器右键集成**：在任意文件、文件夹或磁盘右键，直接发送到暂存、改名、转换或空间分析。
- **一步弹窗自主卸载**：双击软件即可在弹窗内核对安装目录、卸载登记与可选残留，自动排查文件占用。
- **全局样式统一 & 内置卸载程序**：统一全软件顶栏、表头、侧栏卡片与底部执行区；首次开窗自动展示 GitHub 正式版更新说明（可跳过当前版本、断网静默）；便携包内置 **`卸载 FileKite.exe`**。
- 完整历史见 [**CHANGELOG.md**](CHANGELOG.md)。

---

## 快速上手（普通用户）

无需安装 `.NET` 或配置环境，解压即用：
1. 前往 [**GitHub Releases**](https://github.com/Markio520/FileKite/releases/latest) 下载 `FileKite-v1.2.0-win-x64.zip`；
2. **完整解压**压缩包到任意目录，直接双击 **`FileKite.exe`** 启动；
3. 如需卸载，双击同目录的 **`卸载 FileKite.exe`** 即可自动清理开机自启、右键菜单与程序文件（可选清除本地配置与索引）。

---

## 常见问题

- **Q：为什么首次运行可能弹出 Windows SmartScreen 蓝色提示？**  
  A：本项目为个人开源免费软件，尚未购买昂贵的商业 EV 代码签名证书。你可以在 [Releases](https://github.com/Markio520/FileKite/releases/latest) 页面核对 SHA-256 校验值，或直接从源码自行编译；确认无误后点击「更多信息 → 仍要运行」即可。
- **Q：真的完全离线、不上传我的文件吗？**  
  A：是的。搜索索引、查重、空间扫描、预览与格式转换全部在本机完成，不收集任何遥测数据。联网仅发生在两处：你主动下载可选 `LibreOffice` 引擎时，以及检查 GitHub 正式版更新时（断网自动静默，也可在设置中关闭）。
- **Q：解压后移动文件夹位置有影响吗？**  
  A：请保持根目录的 `FileKite.exe` 与 `app/` 子文件夹在同一目录下即可自由移动；如果你开启了开机自启或右键菜单，移动后在设置里重新开关一次即可更新路径。

---

## 开发者构建与源码结构

<details>
<summary><b>展开查看：环境要求、编译命令与项目目录结构</b></summary>

### 环境要求
- **系统**：Windows 10（1809+）或 Windows 11（推荐 x64）
- **SDK**：`.NET 10 SDK`（受控版本见 [global.json](global.json)）

首次编译时，构建脚本会自动拉取并校验固定 SHA-256 的 `BCUninstaller 6.3` 源码包与 `FFmpeg` LGPL 构建包至本地忽略目录 `artifacts/dependencies/`。

```powershell
# 1. 检查本地 .NET SDK 与构建工具链
.\scripts\check-environment.ps1

# 2. 编译解决方案（Debug 或 Release）
.\scripts\build.ps1 -Configuration Release -Architecture x64

# 3. 以非打包自包含模式直接启动应用
.\scripts\run.ps1 -Configuration Release -Architecture x64 -Unpackaged

# 4. 运行自动化回归测试套件
.\scripts\test.ps1

# 5. 生成免安装便携发布包 (.zip，含 FileKite.exe 与 卸载 FileKite.exe)
.\scripts\package-release.ps1 -Version 1.2.0 -Architecture x64
```

### 项目结构

```text
FileKite/
├── src/
│   ├── FileAssistant.App/               # WinUI 3 桌面界面、ViewModel、主题样式与自定义控件
│   ├── FileAssistant.Core/              # 纯业务规则、操作计划、冲突检查与引擎接口（零 UI 依赖）
│   ├── FileAssistant.Infrastructure/    # 文件系统、SQLite 存储、查重引擎与本地转换实现
│   ├── FileAssistant.Indexing/          # 自研文件索引核心与查询引擎
│   ├── FileAssistant.Indexing.Windows/  # Windows NTFS MFT 枚举与 USN 日志增量同步
│   ├── FileAssistant.SpaceScan/         # 独立按需只读提权磁盘扫描辅助进程
│   ├── FileAssistant.BcuCore/           # BCUninstaller 6.3 核心卸载与残留扫描适配层
│   └── FileAssistant.CleanupHost/       # 独立按需提权卸载与清理执行宿主
├── tests/                               # Core / Infrastructure / Indexing / App 四套 xUnit 自动化测试
├── engines/                             # 本地处理引擎固定版本清单（manifest.json）与架构说明
├── scripts/                             # 环境检查、依赖还原、编译、运行、测试与发布打包脚本
└── third-party/                         # 第三方开源许可证原文、NOTICE 与对应源码获取说明
```

> 为兼容早期版本的用户配置与本地数据目录，解决方案内部工程名与命名空间沿用 `FileAssistant`。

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

## 开源许可与致谢

- 本项目自有源代码采用 **[Apache License 2.0](LICENSE)** 开源许可（Copyright 2026 Markio520）。
- 应用内集成或调用的第三方开源组件（`BCUninstaller`、`Magick.NET`、`PDFium`、`PdfPig`、`FFmpeg`、`LibreOffice`、`SQLite`、`Windows App SDK` 等）均保留其各自的开源许可证与版权声明，详见 [third-party/README.md](third-party/README.md) 与 [third-party/SOURCE-ACCESS.md](third-party/SOURCE-ACCESS.md)。
- 如果这个项目帮到了你，欢迎点一颗 **Star ⭐** 支持持续更新！
