<div align="center">

<img src="src/FileAssistant.App/Assets/AppIcons/cobalt.png" width="88" alt="纸鸢 FileKite Logo" />

# 纸鸢 · FileKite

**为 Windows 10 / 11 打造的现代原生全能文件工作台**  
`C#` · `.NET 10 LTS` · `WinUI 3` · 本机离线优先 · 零广告 · 零遥测

[![Release](https://img.shields.io/github/v/release/Markio520/FileKite?color=2F6FEB&label=Release)](https://github.com/Markio520/FileKite/releases/latest)
[![Stars](https://img.shields.io/github/stars/Markio520/FileKite?style=flat&color=F59E0B)](https://github.com/Markio520/FileKite/stargazers)
[![Downloads](https://img.shields.io/github/downloads/Markio520/FileKite/total?color=10B981&label=Downloads)](https://github.com/Markio520/FileKite/releases)
[![License](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Windows-10%2F11_(x64)-0078D4.svg)](https://github.com/Markio520/FileKite/releases/latest)

**简体中文** · [English](README_EN.md)

### [⬇️ 立即下载免安装版 (v1.3.0)](https://github.com/Markio520/FileKite/releases/latest)

[v1.3.0 重磅更新](#v130-重磅更新亮点) · [核心功能](#核心功能速览) · [为什么选它](#为什么选择-纸鸢--filekite) · [AI 工作台 (MCP)](#ai-智能体接入mcp-工作台) · [常见问题](#常见问题) · [开发者构建](#开发者构建与源码结构)

<br />

<img alt="纸鸢 FileKite 暖白「沙白画廊」原生 WinUI 3 工作台实拍" src="assets/screenshots/workbench-space-light.png" width="100%" />

</div>

---

## v1.3.0 重磅更新亮点

- **🎯 全新「快捷轮盘」（Quick Wheel）**：
  - 提供 **4 套原生视觉样式**（浮玉分瓣 / 流光圆盘 / 卡片星环 / 极简细环）、**4 / 6 / 8 格**自由配置与**最多 5 页**旋切翻页（滚轮、`Tab` 或点击中心盘即时切换）；编辑页顶栏采用精简 `[样式 | 格数]` 胶囊。
  - **呼出触发统一归入快捷键设置**：在「设置 → 快捷键 → 全局唤起热键」中自由选择鼠标侧键 `X1` / `X2`、鼠标中键、`Alt + Q` 或**任意自定义键盘组合键录制**（支持 `Ctrl / Alt / Win` 组合或 `F1–F24` 功能键，自动检测全局热键冲突并支持「恢复默认」联动重置）。
  - 内置「纸鸢」「文件与软件」「系统与按键」三大动作库，支持桌面文件 / 文件夹 / 软件直接拖入绑定、一键同步悬浮搜索「常用软件」、批量连填，以及自定义快捷键动作与上传本地 `PNG / ICO` 图标；采用 Win32 分层窗口按需创建、松手即销毁，日常待机零多余窗口占用。
- **🎮 游戏与全屏免打扰模式**：进入全屏游戏/应用、演示模式或命中自定义排除进程名单时，自动释放系统全局热键与快捷轮盘触发，离开后无缝恢复，告别误触。
- **🤖 纸鸢 AI 工作台（内置 MCP Server）**：
  - 随包集成 `FileKite.McpServer.exe`，在「设置 → AI 插件」一键复制接入配置并支持自动同步至 **Antigravity、Codex CLI、Claude Code、Cursor、VS Code、DeepSeek Harness** 及通用 stdio 客户端。
  - 全新原生质感独立 WebView2 小窗与侧边栏工作台：40px 融合纯图标顶栏实时同步主程序 **8 套浅/深配色与完整纸鸢图标**，2 层极简顶栏、可悬停聚焦并点击筛选大文件的分段容量条、行尾零按钮减负（悬停 2 键 + 全行右键菜单 + 底部浮动动作岛）、批处理绿色行内 Diff 预览与非阻断底部超时提示条；所有改名、转换、整理、回收与进程解锁均遵循先可视化预检、确认执行与可撤销流程。
- **⚡ 应用内静默更新 & 冷启动搜索 14× 提速**：
  - 发现 GitHub 新版后支持后台静默下载并完成大小 / `SHA-256` / ZIP CRC 校验，确认后由独立更新器 `FileAssistant.Updater.exe` 等待任务完成并原子替换重启（失败自动回滚，完整保留用户资料与外置引擎）。
  - 首次冷启动建库优先遍历常用目录并分批发布，实测普通权限首次命中耗时由 **12.3 秒缩短至约 0.87 秒**，并可在「设置 → 搜索与索引」按需开启 NTFS 极速建库。
- 完整更新记录见 [**CHANGELOG.md**](CHANGELOG.md)。

---

## 核心功能速览

| 模块 | 核心能力 |
| :--- | :--- |
| **🎯 快捷轮盘 & 游戏免打扰** | 4 套样式 × 4/6/8 格 × 5 页旋切翻页；快捷键设置统一自定义鼠标侧键 `X1/X2`、中键或键盘组合键呼出；全屏游戏自动暂停热键。 |
| **🔍 全盘秒搜 & `Alt+Space` 悬浮搜索** | 自研 NTFS MFT + SQLite 索引（USN 增量同步 + 拼音检索），首次冷搜秒级命中；悬浮窗支持常用软件拖拽排序、0ms 本地计算器与路径直达。 |
| **📊 磁盘空间分析（Treemap）** | MFT 极速整盘扫描，区分逻辑大小与实际占用，提供目录树、大文件排行、类型容量条与交互式矩形树图。 |
| **🧹 独立文件查重工作台** | 精确重复查重，自动跳过系统与软件安装目录；支持切换保留原件、全屏多副本对比、多选安全回收与跨重启指纹复用。 |
| **📦 文件暂存区 & 空格快速预览** | 跨目录收集文件引用而不移动原件；按空格键秒看图片、PDF、文本与视频首帧，支持多图并排对比。 |
| **🗂️ 批量复制与自动归类整理** | 保留层级、子目录平铺、按类型/日期/后缀/前缀自动建夹（优先读取 EXIF/MP4 拍摄时间），跨卷移动强制 `SHA-256` 核验并支持撤回。 |
| **✏️ 批量创建与改名** | 混合多层目录树与模板文件批量创建；规则改名与逐项自定义改名，行内实时预览目标路径并支持跨重启撤销恢复。 |
| **🔄 100% 本地离线格式转换** | 内置 `Magick.NET`、`PDFium`、`PdfPig`、`FFmpeg`，按需下载私有 `LibreOffice` 引擎，图片/PDF/音视频/文档全离线互转。 |
| **🗑️ 自主软件卸载 & 独立文件解锁** | 集成适配 `BCUninstaller`，支持双击精简卸载、Steam/注册表残留清理；资源管理器右键支持独立「解除文件占用」窗口。 |
| **🤖 纸鸢 AI 工作台（MCP）** | 随包附带本地 MCP stdio 服务与同步 8 套主题的独立小窗/侧边栏，安全协作完成空间浏览、搜索、暂存、预检批处理、回收与解锁。 |

---

## 为什么选择 纸鸢 · FileKite？

日常整理 Windows 文件，往往需要同时安装五六个风格割裂、甚至夹带广告或云端上传的工具。**FileKite** 用一套原生 WinUI 3 云母工作台把它们整合成**单个免安装便携软件**，前台稳态内存控制在 **100 MB 以下**，隐藏托盘待机可回落至 **10–15 MB**：

| 常见场景 | 传统做法 | 纸鸢 · FileKite |
| :--- | :--- | :--- |
| 高频操作与鼠标手势 | 额外装手势/轮盘软件，且容易游戏误触 | 原生快捷轮盘（4 样式、快捷键页统一自定义触发）+ 全屏游戏自动免打扰 |
| 全盘秒搜 + 快捷启动 | 分别装搜索工具和启动器 | 自研索引 + `Alt+Space` 悬浮搜索 + 0ms 计算器一步到位 |
| 清理大文件与磁盘占用 | 单独装磁盘分析软件 | 原生目录树 + 交互式矩形树图 + 安全回收站 |
| 查找重复文件 | 收费或容易误删系统文件 | 自动排除系统/软件目录，全屏多副本核对原件后回收 |
| 图片/PDF/音视频/文档转换 | 上传在线网站（隐私泄露风险） | 纯本机离线引擎，断网同样可用 |
| 批量改名与文件整理 | 命令行脚本或老旧界面 | 行内实时目标预览 + `SHA-256` 核验 + 一键撤回 |
| 卸载软件与解除文件占用 | 控制面板残留多、文件被锁删不掉 | 双击自主卸载 + 残留核对 + 右键独立「解除文件占用」小窗 |
| 让 AI 帮手整理本地文件 | 手写危险 Shell 命令、缺乏可视化确认 | 内置 MCP AI 工作台，所有改名/转换/回收/解锁先可视化预检再确认执行 |

---

## AI 智能体接入（MCP 工作台）

无需单独配置 Node 或 Python 环境，纸鸢主程序已内置 **`FileKite.McpServer.exe`**，即使主窗口关闭也可直接由 AI 客户端拉起使用，共享同一份本地索引、8 套主题外观与安全回收策略：

1. 打开纸鸢 **「设置 → AI 插件」**。
2. 选择你使用的客户端（**Antigravity** / **Codex CLI** / **Claude Code** / **Cursor** / **VS Code** / **DeepSeek Harness** / 通用 stdio JSON），点击 **「复制接入配置」** 并按提示粘贴执行。
3. 重载客户端后，直接对 AI 说 **「用纸鸢打开工作台，看看哪个文件夹最占空间」** 即可。

- 完整协议、14 项 MCP 工具参数与安全机制说明见 [**纸鸢 AI 工作台指南 (docs/filekite-mcp.md)**](docs/filekite-mcp.md)。

---

## 更多界面实拍

| 全新「快捷轮盘」编辑页（4 样式 × 4/6/8 格 × 5 页） | 纸鸢 AI 工作台（MCP 独立小窗 · 同步 8 套主题） |
| :---: | :---: |
| ![快捷轮盘编辑页](assets/screenshots/settings-quick-wheel-light.png) | ![纸鸢 AI 工作台](assets/screenshots/mcp-ai-workbench-light.png) |

| 8 套深浅色云母主题与 5 款纸鸢图标 | 纯本机离线引擎管理 |
| :---: | :---: |
| ![外观主题与图标](assets/screenshots/settings-themes-icons.png) | ![本机离线引擎管理](assets/screenshots/settings-offline-engines.png) |

| 深色「炭黑微光」· 批量整理预览 | 浅色「沙白画廊」· 空间矩形树图 |
| :---: | :---: |
| ![深色工作台](assets/screenshots/workbench-organize-dark.png) | ![浅色工作台](assets/screenshots/workbench-space-light.png) |

---

## 快速上手（普通用户）

无需安装 `.NET` 或配置环境，解压即用：
1. 前往 [**GitHub Releases**](https://github.com/Markio520/FileKite/releases/latest) 下载 `FileKite-v1.3.0-win-x64.zip`。
2. **完整解压**压缩包到全新的独立文件夹，双击 **`FileKite.exe`** 启动。
3. **后续升级**：v1.3.0 起内置应用内静默更新，发现正式新版后可自动后台下载并校验，确认后一键原子替换重启（也可在「设置 → 关于」关闭或改为手动检查）。
4. **安全卸载**：双击包内的 **`卸载 FileKite.exe`**。卸载器仅移除与内置 `SHA-256` 清单一致的程序文件及已清空的包内目录，完整保留用户混放文件、自定义目录与本地配置（如需清除配置与索引可另行勾选）。

`app` 目录按 `Runtime`（主程序、运行库与 MCP/更新辅助进程）、`Engines`（离线转换引擎）和 `Licenses`（第三方开源许可）分组。

---

## 常见问题

- **Q：为什么首次运行可能弹出 Windows SmartScreen 蓝色提示？**  
  A：本项目为个人开源免费软件，尚未购买商业 EV 代码签名证书。你可以在 [Releases](https://github.com/Markio520/FileKite/releases/latest) 页面核对 `SHA-256` 校验值，或直接从源码自行编译；确认无误后点击「更多信息 → 仍要运行」即可。
- **Q：真的完全离线、不上传我的文件吗？**  
  A：默认桌面功能（搜索索引、查重、空间扫描、预览、快捷轮盘、格式转换与卸载清理）100% 在本机离线运行，不收集任何遥测数据。联网仅发生在你主动下载可选 `LibreOffice` 引擎以及检查/下载 GitHub 正式版更新时（断网自动静默，均可在设置中关闭）。若你主动启用可选的 MCP 插件，仅向你本机连接的 AI 客户端返回查询的路径与本地元数据。
- **Q：打游戏或全屏看视频时会不会误触快捷轮盘或 `Alt+Space`？**  
  A：不会。v1.3.0 新增「设置 → 快捷键 → 免打扰与场景暂停」，默认支持全屏应用检测与自定义排除进程名单，进入游戏自动释放热键与轮盘钩子，切回桌面立即恢复。
- **Q：解压后移动文件夹位置有影响吗？**  
  A：保持根目录的 `FileKite.exe` 与 `app/` 子文件夹在同一目录下即可自由移动；如果你开启了开机自启、右键菜单或 AI 插件接入，移动后在设置中重新切换或同步一次即可自动刷新路径。

---

## 开发者构建与源码结构

<details>
<summary><b>展开查看：环境要求、编译命令与项目目录结构</b></summary>

### 环境要求
- **系统**：Windows 10（1809+）或 Windows 11（推荐 x64）
- **SDK**：`.NET 10 SDK`（受控版本见 [global.json](global.json)）

首次编译时，构建脚本会自动拉取并校验固定 `SHA-256` 的 `BCUninstaller 6.3` 源码包与 `FFmpeg` LGPL 构建包至本地忽略目录 `artifacts/dependencies/`。

```powershell
# 1. 检查本地 .NET SDK 与构建工具链
.\scripts\check-environment.ps1

# 2. 编译解决方案（Debug 或 Release）
.\scripts\build.ps1 -Configuration Release -Architecture x64

# 3. 以非打包自包含模式直接启动应用
.\scripts\run.ps1 -Configuration Release -Architecture x64 -Unpackaged

# 4. 运行自动化回归测试套件（五套 xUnit）
.\scripts\test.ps1

# 5. 生成免安装便携发布包 (.zip，含 FileKite.exe 与 卸载 FileKite.exe)
.\scripts\package-release.ps1 -Version 1.3.0 -Architecture x64
```

### 项目结构

```text
FileKite/
├── src/
│   ├── FileAssistant.App/               # WinUI 3 桌面界面、ViewModel、主题样式、快捷轮盘编辑页与自定义控件
│   ├── FileAssistant.Core/              # 纯业务规则、操作计划、轮盘/免打扰配置与引擎接口（零 UI 依赖）
│   ├── FileAssistant.Infrastructure/    # 文件系统、SQLite 存储、Win32 原生悬浮轮盘、更新下载与本地转换实现
│   ├── FileAssistant.Indexing/          # 自研文件索引核心与查询引擎
│   ├── FileAssistant.Indexing.Windows/  # Windows NTFS MFT 枚举与 USN 日志增量同步
│   ├── FileAssistant.SpaceScan/         # 独立按需只读提权磁盘扫描辅助进程
│   ├── FileAssistant.BcuCore/           # BCUninstaller 6.3 核心卸载与残留扫描适配层
│   ├── FileAssistant.CleanupHost/       # 独立按需提权卸载与清理执行宿主
│   ├── FileAssistant.McpServer/         # 纸鸢 AI 工作台 MCP stdio 服务与独立 WebView2 小窗宿主
│   └── FileAssistant.Updater/           # 独立应用内静默更新替换与回滚进程
├── packaging/                           # MCP 前端源码与 Antigravity 插件打包清单
├── tests/                               # Core / Infrastructure / Indexing / App / McpServer 五套 xUnit 自动化测试
├── docs/                                # 纸鸢 AI 工作台（MCP）接入与协议文档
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
