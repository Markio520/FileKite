# 纸鸢 · FileKite AI 工作台

纸鸢桌面版随附 `FileKite.McpServer.exe`。各智能体使用标准 MCP stdio 启动它，共用同一组工具、同一份工作台 HTML 和同一个纸鸢资料目录。主程序关闭时也能使用。同一 Windows 用户和登录会话中，相同资料目录的客户端通过当前用户专用 Named Pipe 共用一个独立窗口和一个暂存筐。每条 stdio 连接单独持有待执行方案、预检票据和指令回执。界面确认会回到提出该方案的连接。

每条 stdio 连接保留一个 `FileKite.McpServer.exe`。原生版收到第一批输入才连接共享服务。相同 Windows 用户、登录会话、资料目录下，首个代理按需启动同目录的 `FileKite.McpHost.exe`，后续连接复用这个服务。已运行的旧版托管宿主也可以继续接收新连接。客户端接入命令、`--profile` 和 `FileKite/1` 管道握手不变。更新时先让旧连接自行结束，仍在运行的旧宿主继续执行旧版逻辑。

关闭标准输入或断开输出会结束对应连接的请求。已连通的原生代理在无响应数据时每五秒用一次零字节写入检查输出管道。其他连接可继续使用。最后一条连接和小窗都关闭后，共享服务退出。打开独立小窗时才创建 WebView2。最小化先隐藏渲染控件，约 0.6 秒后尝试暂停页面活动。持续约 46 秒后，若处于空闲的暂存、搜索或基础空间浏览页，宿主可在内存中保留本次视图并关闭渲染控件。再次显示会按需恢复，浏览器进程实际退出时间由 WebView2 决定。

等待选区、对话框、进行中的请求、未完成的编辑、方案核对和清理等状态保留原控件。恢复数据仅用于同一连接的同一次视图，内容超过约 51.2 万个 JSON 字符时也保留原控件。新连接接管时使用自己的打开参数，不能沿用上一连接的查询与当前位置。共享暂存、确认票据、撤销及连接关闭规则不变。详见[本机验收](filekite-stages-4-5-20261214.md)。

## 接入客户端

在 **设置 → AI 插件** 选择客户端，点击「复制接入配置」。配置预览显示本次安装的实际服务路径及 `--profile`。重载客户端后，让它「用纸鸢打开暂存工作台」。在 Windows 下使用独立小窗需要本机已安装 Edge WebView2 Runtime。

| 客户端 | 使用复制内容的位置 |
| --- | --- |
| Antigravity App / agy | 使用下方插件安装脚本可同时获得顾问技能和侧边栏入口。手动接入服务时可把 JSON 的 `filekite` 条目合入 MCP 设置。 |
| Codex CLI | 在 PowerShell 执行 `codex mcp add filekite -- '<服务绝对路径>' --profile '<资料目录>'`。用 `codex mcp get filekite` 查看注册信息。 |
| Claude Code | 在 PowerShell 执行 `claude mcp add --scope user --transport stdio filekite -- '<服务绝对路径>' --profile '<资料目录>'`。用 `claude mcp get filekite` 查看注册信息。 |
| DeepSeek Harness（DSH） | 将 YAML 插件条目加入当前 `cordis.yml` 插件清单。实例使用 `@deepseek-ai/dsh-mcp-client`、`transport: stdio`，示例设置五分钟工具等待期。 |
| Cursor | 将 `filekite` 条目合入 `mcp.json` 的 `mcpServers`。 |
| VS Code | 将 `filekite` 条目合入 `mcp.json` 的 `servers`，条目包含 `type: "stdio"`。 |
| 通用 stdio JSON | 适用于 Claude Desktop 等接受 `mcpServers` 的客户端。其他配置格式可复用同一 `command` 和 `args`。 |

在仓库根目录运行以下命令安装或更新 Antigravity 插件。脚本发布独立的 x64 运行时到 `%USERPROFILE%\.gemini\config\plugins\filekite`，按内容哈希分目录，复制完成后才更新插件自己的启动配置。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\install-filekite-plugin.ps1
```

## 两种宿主如何调用

服务解析 `initialize.params.capabilities.extensions["io.modelcontextprotocol/ui"]` 和 `clientInfo.name`。当宿主声明 UI 扩展且接受资源类型 `text/html;profile=mcp-app` 时，`auto` 返回嵌入式页面初始数据。其余客户端通过同一入口打开独立 WebView2 小窗。可以显式传 `mode: "embedded"` 或 `"window"`。嵌入模式需要宿主实际渲染资源。

* **侧边栏**。Antigravity 的 `aux_pane` 打开 `ui://filekite/explorer.html`。页面用 `tools/call` 获取数据及取证，用 `ui/message` 将选定指令交给当前对话。支持 `ui/update-model-context` 的宿主也可附加路径上下文。权限随宿主声明变化。
* **独立小窗**。同一份嵌入资源加载到由服务创建的 Win32 窗口，可调整大小、置顶、最小化。页面从固定的本地虚拟 HTTPS 文档与原生桥通信。原生桥只连接本进程的随机 `127.0.0.1` 端口，每次窗口实例使用随机凭据，服务校验精确 Host、Origin 和 Bearer Token。
* **指令回传**。默认打开小窗即返回位置、卷状态和会话编号。需要用户当场选好并发送时传入 `waitForSelection:true`，服务会打开独立小窗并显示等待提示。默认模式的后续提交可用 `filekite_get_pending_selection` 读取。发送时服务重新读取所选路径的本地证据，再将 `{command,module,selectedPaths,evidence,suggestedNextAction,sessionId,selectionId}` 返回给发起请求的智能体。同一连接再次打开会复用窗口并定位，新请求接收下一条指令，先前的等待返回 `status: "superseded"`。关闭窗口会结束等待并返回 `status: "closed"`。
* **超时恢复**。在工具调用参数的 `_meta.progressToken` 提供字符串或数字，服务立即报告并约每五秒发送一次 `notifications/progress`。客户端仍可执行自己的硬超时。普通 stdio 断开后，已经打开的小窗可继续提交。每次提交先写入资料目录 `McpSelections`，24 小时内可按票据找回。同名客户端重连后先调用 `filekite_get_pending_selection({})` 获取会话票据，再传 `sessionId`，可选 `selectionId` 读取指定指令。可在窗口命令抽屉复制带证据指令。宿主强制终止服务进程时会同时关闭窗口；已落盘的回执可以恢复。

## 工具协议

所有客户端调用相同的 MCP 工具名和 JSON 参数。客户端展示名称可能带有 `mcp__filekite__` 前缀。六个已有工具保留原名和旧参数。

| 工具 | 常用入参和结果 |
| --- | --- |
| `open_filekite_sidebar` | 全部可选。接受 `module,tab,path,query,mode,waitForSelection`。模块为 `space/search/staging/batch/cleanup`。空间支持 `space/large/growth/migrate`，批处理支持 `rename/create/convert/organize`，清理支持 `duplicates/residue/locks/shred`。旧式 `{tab:"search",query:"ext:pdf"}` 可直接使用。 |
| `filekite_list_volumes` | `{}` 返回真实卷容量、可用空间、索引覆盖及更新时间。 |
| `filekite_space_browse` | `path` 必填，`large,offset,limit` 可选。返回分层目录或大文件排行；未建库时可浏览当前一层。 |
| `filekite_search` | `query` 必填，`path,type,offset,limit` 可选。支持拼音、`ext:`、`size:`、`dm:`，正文查询可使用 `content:关键词` 搜索 Office、PDF 和文本，命中行的 `snippet` 可随来源路径一起引用。搜索沿用资料目录的正文体积限制。 |
| `filekite_inspect_path` | `paths` 一至十项，返回本地体积、归属、占用、保护标记与直接子项样本。 |
| `filekite_recycle_paths` | 先传 `paths,confirmed:false` 读取预检。用户确认具体清单后，对相同路径传 `confirmed:true`。变动、受保护或无法安全核验的项目会返回原因。移入系统回收站后仍占用该卷空间。 |
| `filekite_get_pending_selection` | 读取本会话最新小窗指令，或按票据恢复。结果的 `available` 表示是否已找到指令。 |
| `filekite_staging` | `action: list/add/remove/clear`。添加、移出使用 `paths`；清空只移除引用。返回条目、数量、已知体积和未知大小项数。 |
| `filekite_batch_preview` | `kind` 支持 `rename/create/convert/organize`。改名可给 `items:[{source,target}]` 逐项命名，或使用 NamingRules 的查找替换、删除、大小写、编号、排序和文件夹范围参数。创建用 `destination` 和 `entries:[{relativePath,isDirectory,template?}]`。整理接受 `layout,destination,move,conflict`，冲突策略为 `skip/number`。返回 `planId`、逐项 `source/target/status` 与冲突。 |
| `filekite_batch_execute` | `planId,confirmed`。默认只看方案。明确确认后执行对应 Diff 并复核输入和目标。 |
| `filekite_batch_status` | 查询当前方案与撤销状态，传 `paths` 可查询共同转换目标，省略时按暂存项计算。 |
| `filekite_batch_undo` | `planId,confirmed`。撤销本连接最近一批已执行操作。改名使用恢复日志，复制和转换只回收身份未变的本批输出，保留被修改的文件和含其他内容的目录。 |
| `filekite_cleanup_scan` | `kind: duplicates/residue/locks,paths`，查重可传 `minBytes`。返回内容相同的分组及保留项、BCU 注册和卸载痕迹，或带 `scanId` 的占用进程。扫描范围受限时会给出说明。 |
| `filekite_quicklook` | 提供 `path`，返回本地元数据、文本片段或 PNG 缩略图。支持 PDF 首页。工作台可用文件行的预览按钮或选中后的空格键打开。 |
| `filekite_space_growth` | `action: list/capture/compare, path, baselineId?`，与桌面共用空间快照。 |
| `filekite_folder_migrate` | `action:list` 读取迁移账本。用 `action:migrate,source,target` 或 `action:restore,recordId` 做预检。确认时传回相同参数、`previewId` 和 `confirmed:true`。 |
| `filekite_shred_paths` | 显式传入 `confirmed:false,paths,passes:1或3`。核对不可撤销的完整路径、覆写次数和保护状态。确认时传回同一票据、路径和次数。票据限当前连接，五分钟有效。 |
| `filekite_clean_residue` | 已登记软件可在卸载后重新核对。确认时刷新安装登记，对有卸载线索且通过路径核验的条目传 `scanId,paths,confirmed:false`。核对归属与清单后带回 `previewId` 确认移入系统回收站。 |
| `filekite_cancel_review` | 用 `id` 撤销当前连接的待执行方案或预检票据。 |
| `filekite_unlock` | `scanId,pids,confirmed`。先核对进程及风险，再明确确认。复核进程身份后向可安全关闭的应用请求正常关闭，应用可能要求保存工作。 |

独立小窗打开期间，智能体发起的批处理预览、清理扫描、回收及粉碎预检会切换到对应模块，用户可在小窗核对、确认或取消。批量创建和移动整理使用引擎的恢复账本，确认前可检查逐项目标。

## 本机联调

1. **Antigravity 侧边栏**。运行安装脚本并在 Installed MCP Servers 重载 filekite。在对话右侧选择 **＋ → Plugins → 纸鸢 AI 工作台**，或说「用纸鸢打开工作台，搜索 ext:pdf」。选中一个测试文件，打开「AI 指令 ▾」并写入问题，确认当前对话收到该路径及本地证据。
2. **Codex 或 Claude Code**。从「AI 插件」设置页复制并执行对应命令，打开新会话，说「调用 open_filekite_sidebar 打开暂存，等我在窗口选择指令」。在独立窗口浏览测试目录，选择文件与 AI 指令，检查工具回包和同一对话的回答。再次打开时可指定 `{"module":"cleanup","tab":"locks"}`，已有窗口会定位到占用解锁。
3. **批处理与安全清理**。用临时目录的副本加入暂存，预览改名，核对原名、目标、冲突，确认执行后再撤销。清理模块可先扫描同内容的测试副本，核对保留项。回收时预检抽屉先显示完整路径与占用，取消即结束；只有确认选中样本后才会实际移入回收站。

日常搜索使用 `%LOCALAPPDATA%\FileAssistant\Indexes` 的已有索引。自定义资料目录可传 `--profile <绝对路径>`。扫描受权限或预算限制时，界面显示覆盖状态和可得的数据。正式页面以同一份 `packaging/antigravity-plugin/ui/explorer.html` 随服务分发。修改页面源码后，在该目录执行 `npm ci`、`npm run build`，再构建服务。

## 原生代理构建与多连接验收（2026-12-14）

Windows 构建时在 PATH 提供 `zig.exe`，或把环境变量 `FileKiteZig` 设为该程序的绝对路径。本次使用 Zig 0.14.1 编译 `Proxy/main.c`，已验证 x64，x86、ARM64 仅交叉编译了代理。运行时无需 Zig。原生版需同时分发 `FileKite.McpServer.exe`、`FileKite.McpHost.exe`、原有托管组件和 `Workbench`。未找到编译器时默认沿用托管 stdio 入口，每条连接仍有 .NET 开销。

共享服务按需创建浏览、取证和批处理组件，复用序列化后的固定工具目录和内嵌页面内容。请求 ID、客户端能力、确认、取消、撤销和待处理方案按连接隔离。查重结束后只保留核对所需的分组。累计分配超过 8 MiB 时，所有 stdio 请求结束并持续空闲约 15 秒后回收托管堆。该动作不清除有效预检票据。

本机使用 Windows 私有桌面、独立测试资料和 x64 Release。旧版取本轮修改前源码。私有提交与私有工作集均按进程合计，单位 MiB，包含全部代理、共享服务及其 WebView2 子进程。单连接和 13 连接各用一份新资料做启动测试。时间和内存存在波动。

| 场景 | 旧版私有提交 | 新版私有提交 | 旧版私有工作集 | 新版私有工作集 |
| --- | ---: | ---: | ---: | ---: |
| 单连接初始化并获取工具列表 | 10.04 | 11.78 | 7.16 | 8.32 |
| 13 连接启动后后台空闲约 30 秒 | 117.29 | 32.07 | 80.32 | 22.57 |
| 13 连接，小窗最小化约 20 秒 | 289.48 | 191.73 | 175.44 | 108.55 |
| 13 连接，关闭小窗后继续空闲 | 132.43 | 38.65 | 94.03 | 27.65 |

13 条连接从启动到取得工具目录的累计 CPU 时间由约 1,531 ms 降至 328 ms，两轮墙钟时间均约 172 ms。后台空闲阶段两版逻辑读写均为 0 字节，新版计入 78 次零字节管道探测。最小化阶段仍包含六个 WebView2 子进程，新版逻辑读写约为 50 / 201 KiB，旧版约为 21 / 172 KiB。逻辑读写包含进程通信，不能据此推断物理磁盘流量。

另测 11 条连接并发初始化，私有提交中位数由 108.81 降至 31.25 MiB。共读取 33 次工作台页面后闲置 16 秒，私有提交由 373.96 降至 52.17 MiB。验证了原有安装版、托管回退版与原生代理双向接入，独立会话共用同一窗口，断开首条连接、仅关闭输出、取消等待及关闭最后一个小窗。MCP 测试 80 项通过。[本机测试索引](../artifacts/tri-mcp/README.md)

## 工作台验收与变更清单

[构建、专项测试和主机联调记录](filekite-workbench-acceptance.md)

## 旧版六工具侧边栏验收记录

- Windows x64 Release 完整解决方案构建为 0 警告、0 错误。五套测试共 962 项通过，0 失败、0 跳过。其中 Core 199 项、App 302 项、Indexing 85 项、Infrastructure 352 项、MCP Server 24 项。真实 C、D 盘 MFT 比对与取消均已运行；稀疏文件的最后一个不完整簇按 Windows 的口径计量。[构建](../artifacts/mcp-1203/accept-build.log) · [完整回归](../artifacts/mcp-1203/accept-test.log)
- 官方 Antigravity CLI 严格校验通过，插件列表显示 filekite 已启用。按已安装的启动配置实测六个工具，C、D 两盘索引可读，隔离样本实际进入回收站。WinUI 构建目录中的服务也能独立启动。资源为 729,078 字节，开发期热加载通过。[插件校验](../artifacts/mcp-1203/plugin-validation.json) · [已安装插件](../artifacts/mcp-1203/installed-plugin.json) · [stdio 测试](../artifacts/mcp-1203/stdio-acceptance.json)
- 官方 AppBridge 的 Chromium 沙盒覆盖窄栏、主题切换、单选与批量问 AI、附加上下文、预检、取消和确认回收。真实 Antigravity 对话内的渲染与模型回复留给用户体验。
- 桌面主程序以隔离资料在私有桌面启动并正常退出。WinUI 设置卡片在私有桌面逐一验证简中、繁中和英文的浅深主题，以及真实服务路径、两种配置与复制反馈。配置通过进程内 DataPackage 回读，验收期间未写入用户当前桌面的剪贴板。[原生记录与截图](../artifacts/mcp-1203/settings-ui/mcp-settings.json)
