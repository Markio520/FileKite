<div align="center">

<img src="src/FileAssistant.App/Assets/AppIcons/cobalt.png" width="88" alt="纸鸢 FileKite Logo" />

# 纸鸢 · FileKite

**面向 Windows 10 / 11 的现代原生本地文件操作工作台**  
基于 `C#` · `.NET 10 LTS` · `WinUI 3` 构建 · 纯本机离线运行 · 零云端上传 · 零遥测

[![License](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](LICENSE)
[![Release](https://img.shields.io/github/v/release/Markio520/FileKite?color=2F6FEB&label=Release)](https://github.com/Markio520/FileKite/releases/latest)
[![Platform](https://img.shields.io/badge/Platform-Windows_10%2F11_(x64)-0078D4.svg)](https://github.com/Markio520/FileKite/releases)
[![Framework](https://img.shields.io/badge/.NET-10.0_LTS_%7C_WinUI_3-512BD4.svg)](global.json)

**简体中文** · [English](README_EN.md)

[**下载免安装版 (v1.2.0)**](https://github.com/Markio520/FileKite/releases/latest) · [**更新日志**](CHANGELOG.md) · [**核心功能**](#核心功能) · [**快速构建**](#快速构建与运行) · [**开源许可**](#开源许可与致谢)

</div>

---

## 为什么选择 纸鸢 · FileKite？

日常整理 Windows 文件，往往需要同时安装五六个风格割裂、甚至夹带广告或云端上传的小工具。**纸鸢 · FileKite** 用一套统一的原生 WinUI 3 云母工作台把它们整合成**单个免安装离线软件**：

| 常见痛点 | 传统做法 | 纸鸢 · FileKite（全离线一体化） |
| :--- | :--- | :--- |
| 全盘秒搜 & 快捷启动 | 单独装搜索工具 + 启动器 | 自研 NTFS MFT + SQLite 索引 + `Alt+Space` 悬浮搜索 |
| 查找大文件与磁盘占用 | 单独装磁盘扫描工具 | MFT 极速整盘扫描 + 目录树 + 交互式矩形树图（Treemap） |
| 清理重复文件 | 收费或易误删系统文件 | 独立查重工作台，自动跳过系统/软件目录，逐组核对原件后安全回收 |
| 批量改名 / 建目录 / 归类 | 脚本或老旧界面工具 | 行内实时预览目标路径、跨卷 `SHA-256` 核验、支持撤回 |
| 格式转换（图/PDF/音视频/文档） | 上传在线网站（隐私风险） | 纯本机离线引擎（Magick.NET / FFmpeg / PDFium / 按需 LibreOffice） |
| 彻底卸载软件与残留 | 系统控制面板常留残留 | 一步弹窗自主卸载 + 官方卸载入口 + 文件占用排查与残留清理 |

---

## 界面实拍

### 深色「炭黑微光」工作台 · 批量复制与自动分类预览
![深色工作台：复制与整理](assets/screenshots/workbench-organize-dark.png)

### 浅色「沙白画廊」工作台 · 磁盘空间分析与交互式矩形树图
![浅色工作台：磁盘空间分析](assets/screenshots/workbench-space-light.png)

### 多套原生云母配色、国风纸鸢图标与本地离线引擎管理
| 8 套深浅色主题与 5 款应用图标 | 纯本机离线转换与卸载引擎管理 |
| :---: | :---: |
| ![外观主题与图标](assets/screenshots/settings-themes-icons.png) | ![本机离线引擎管理](assets/screenshots/settings-offline-engines.png) |

---

## v1.2.0 更新亮点

- **`Alt+Space` 悬浮搜索**：全局一键唤起，支持常用应用收藏、最近启动、文件类型筛选与快捷操作。
- **独立文件查重工作台**：三栏核对体验，支持精确重复查重、自定义保留原件、全屏对比与安全回收；整盘扫描自动跳过系统目录与已识别软件运行位置。
- **资源管理器右键集成**：在任意文件、文件夹或磁盘空白处右键，直接发送到暂存、改名、转换或空间分析。
- **软件卸载一步弹窗与通用自主卸载**：双击软件即可在弹窗内一步核对安装目录、卸载登记与可选残留，自动排查文件占用，卸载后可继续检查残留。
- **全局视觉统一与启动更新提醒**：统一全软件顶栏、表头、右栏卡片与底部执行区；首次启动自动展示 GitHub 正式版更新说明（支持跳过当前版本、断网静默）；便携压缩包内置「`卸载 FileKite.exe`」。
- 完整更新记录见 [**CHANGELOG.md**](CHANGELOG.md)。

---

## 核心功能

- **全盘秒搜与多维筛选**：自研 NTFS MFT + SQLite 共享索引（含 USN 日志增量同步与拼音检索），支持按名称、文件类型、大小区间、修改日期筛选及常用条件保存。
- **磁盘空间分析**：MFT 快速整盘扫描，区分逻辑大小与磁盘实际分配空间，提供目录树、大文件排行、文件类型彩色容量条与交互式矩形树图（Treemap）。
- **独立文件查重**：按视频、图片、压缩与安装包、大文件、文档、其他分类展示，支持多选、切换保留原件、整组安全回收与跨重启指纹缓存复用。
- **文件暂存区与空格快速预览**：跨目录收集文件引用而不改动磁盘原件；按空格键快速预览图片、PDF、文本与音视频首帧，支持多图并排对比。
- **复制与整理**：支持保留目录层级、子目录扁平提取（撞名自动附加来源文件夹名）、按类型/日期/后缀/文件名前缀自动建夹归类（优先解析 EXIF / MP4 真实拍摄时间）、仅复刻空目录结构；跨卷移动强制执行临时文件写入与 `SHA-256` 全量核验，支持一键撤回移动。
- **批量创建与改名**：统一三栏工作区，支持混合多层目录树与有效模板文件批量创建，以及前后缀、替换、序号补零、日期组合与逐项自定义改名，行内实时预览目标路径并支持持久恢复。
- **本地离线格式转换**：内置 `Magick.NET`、`PDFium`、`PdfPig` 与 `FFmpeg`（LGPL shared），支持常见图片、PDF 拆合、音视频转码与提取；按需在「设置 → 引擎管理」中一键下载私有 `LibreOffice` 引擎完成 Office / ODF 文档互转与导出 PDF，断网可用。
- **软件卸载与清理**：集成适配 `BCUninstaller`（Apache-2.0）核心识别与残留扫描能力，支持一步弹窗自主卸载、官方静默/向导卸载、拖拽文件清理、进程占用检测（Restart Manager）与按需提权清理。
- **现代原生工作台体验**：云母（Mica）分层材质、GPU 圆形波纹切色、左侧分组导航与单行融合顶栏自由切换、8 套深浅配色、简繁英三语界面与 5 款内置应用图标。

---

## 下载即用（普通用户）

无需安装 `.NET` 或配置环境：
1. 前往 [**GitHub Releases**](https://github.com/Markio520/FileKite/releases/latest) 下载最新的 `FileKite-v1.2.0-win-x64.zip`；
2. **完整解压**压缩包到任意目录，直接双击 **`FileKite.exe`** 即可启动；
3. 如需彻底移除，直接双击同目录下的 **`卸载 FileKite.exe`** 即可自动清理开机自启、右键菜单与程序文件（可选清除本地配置与索引）；
4. 首次启动若出现 Windows SmartScreen 提示，点击「更多信息 → 仍要运行」即可。

---

## 项目结构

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

> **兼容性说明**：为兼容早期版本的用户配置与本地数据目录，解决方案内部工程名与命名空间沿用 `FileAssistant`。

---

## 快速构建与运行（开发者）

- **系统要求**：Windows 10（1809+）或 Windows 11（推荐 x64）
- **SDK 要求**：`.NET 10 SDK`（受控版本见 [global.json](global.json)）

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

# 5. 生成瘦身后的免安装便携发布包 (.zip，含 FileKite.exe 与 卸载 FileKite.exe)
.\scripts\package-release.ps1 -Version 1.2.0 -Architecture x64
```

---

## 开源许可与致谢

- 本项目自有源代码采用 **[Apache License 2.0](LICENSE)** 开源许可（Copyright 2026 Markio520）。
- 应用内集成或调用的第三方开源组件（包括 `BCUninstaller`、`Magick.NET`、`PDFium`、`PdfPig`、`FFmpeg`、`LibreOffice`、`SQLite`、`Windows App SDK` 等）均保留其各自的开源许可证与版权声明，详见 [third-party/README.md](third-party/README.md) 与 [third-party/SOURCE-ACCESS.md](third-party/SOURCE-ACCESS.md)。
- 如果这个项目帮你省下了时间，欢迎点一颗 **Star ⭐** 支持持续更新！
