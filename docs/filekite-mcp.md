# 纸鸢 · FileKite AI 工作台

纸鸢桌面版随附 `FileKite.McpServer.exe`。各智能体使用标准 MCP stdio 启动它，共用同一组工具、同一份工作台 HTML 和同一个纸鸢资料目录。主程序关闭时也能使用。每条 stdio 连接独立持有自己的窗口、未执行方案、回收预览和指令回执。相同资料目录中的 AI 工作台暂存筐可在连接之间共享。

客户端为每条 stdio 连接启动一个服务进程。客户端保留连接时，任务管理器中可以同时看到多个 `FileKite.McpServer.exe`。收到输入关闭或检测到输出管道断开后，服务会结束连接。若独立小窗仍打开，服务保留小窗和提交回执，关窗后退出。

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
* **指令回传**。小窗开启时原工具请求保持等待，用户仍可在窗口内浏览、搜索、暂存、预检和批处理。发送时服务重新读取所选路径的本地证据，再将 `{command,module,selectedPaths,evidence,suggestedNextAction,sessionId,selectionId}` 返回给发起请求的智能体。同一连接再次打开会复用窗口并定位，新请求接收下一条指令，先前的等待返回 `status: "superseded"`。关闭窗口会结束等待并返回 `status: "closed"`。
* **超时恢复**。在工具调用参数的 `_meta.progressToken` 提供字符串或数字，服务立即报告并约每五秒发送一次 `notifications/progress`。客户端仍可执行自己的硬超时。普通 stdio 断开后，已经打开的小窗可继续提交。每次提交先写入资料目录 `McpSelections`，24 小时内可按票据找回。同名客户端重连后先调用 `filekite_get_pending_selection({})` 获取会话票据，再传 `sessionId`，可选 `selectionId` 读取指定指令。可在窗口命令抽屉复制带证据指令。宿主强制终止服务进程时会同时关闭窗口；已落盘的回执可以恢复。

## 工具协议

所有客户端调用相同的 MCP 工具名和 JSON 参数。客户端展示名称可能带有 `mcp__filekite__` 前缀。六个已有工具保留原名和旧参数。

| 工具 | 常用入参和结果 |
| --- | --- |
| `open_filekite_sidebar` | 全部可选。接受 `module,tab,path,query,mode`。模块为 `space/search/staging/batch/cleanup`。空间支持 `space/large`，批处理支持 `rename/convert/organize`，清理支持 `duplicates/residue/locks`。旧式 `{tab:"search",query:"ext:pdf"}` 可直接使用。 |
| `filekite_list_volumes` | `{}` 返回真实卷容量、可用空间、索引覆盖及更新时间。 |
| `filekite_space_browse` | `path` 必填，`large,offset,limit` 可选。返回分层目录或大文件排行；未建库时可浏览当前一层。 |
| `filekite_search` | `query` 必填，`path,type,offset,limit` 可选。支持拼音、`ext:`、`size:`、`dm:`，结果含索引覆盖状态。 |
| `filekite_inspect_path` | `paths` 一至十项，返回本地体积、归属、占用、保护标记与直接子项样本。 |
| `filekite_recycle_paths` | 先传 `paths,confirmed:false` 读取预检。用户确认具体清单后，对相同路径传 `confirmed:true`。变动、受保护或无法安全核验的项目会返回原因。移入系统回收站后仍占用该卷空间。 |
| `filekite_get_pending_selection` | 读取本会话最新小窗指令，或按票据恢复。结果的 `available` 表示是否已找到指令。 |
| `filekite_staging` | `action: list/add/remove/clear`。添加、移出使用 `paths`；清空只移除引用。返回条目、数量、已知体积和未知大小项数。 |
| `filekite_batch_preview` | `kind: rename/convert/organize`，提供 `paths` 或使用暂存筐。改名接受 `pattern,prefix,suffix,digits`，转换接受 `format,quality,destination`，整理接受 `layout,destination`。返回 `planId`、逐项 `source/target/status` 与冲突。 |
| `filekite_batch_execute` | `planId,confirmed`。默认只看方案。明确确认后执行对应 Diff 并复核输入和目标。 |
| `filekite_batch_status` | 查询当前方案与撤销状态，传 `paths` 可查询共同转换目标，省略时按暂存项计算。 |
| `filekite_batch_undo` | `planId,confirmed`。撤销本连接最近一批已执行操作。改名使用恢复日志，复制和转换只回收身份未变的本批输出，保留被修改的文件和含其他内容的目录。 |
| `filekite_cleanup_scan` | `kind: duplicates/residue/locks,paths`，查重可传 `minBytes`。返回内容相同的分组及保留项、BCU 注册和卸载痕迹，或带 `scanId` 的占用进程。扫描范围受限时会给出说明。 |
| `filekite_unlock` | `scanId,pids,confirmed`。先核对进程及风险，再明确确认。复核进程身份后向可安全关闭的应用请求正常关闭，应用可能要求保存工作。 |

## 本机联调

1. **Antigravity 侧边栏**。运行安装脚本并在 Installed MCP Servers 重载 filekite。在对话右侧选择 **＋ → Plugins → 纸鸢 AI 工作台**，或说「用纸鸢打开工作台，搜索 ext:pdf」。选中一个测试文件，打开「AI 指令 ▾」并写入问题，确认当前对话收到该路径及本地证据。
2. **Codex 或 Claude Code**。从「AI 插件」设置页复制并执行对应命令，打开新会话，说「调用 open_filekite_sidebar 打开暂存，等我在窗口选择指令」。在独立窗口浏览测试目录，选择文件与 AI 指令，检查工具回包和同一对话的回答。再次打开时可指定 `{"module":"cleanup","tab":"locks"}`，已有窗口会定位到占用解锁。
3. **批处理与安全清理**。用临时目录的副本加入暂存，预览改名，核对原名、目标、冲突，确认执行后再撤销。清理模块可先扫描同内容的测试副本，核对保留项。回收时预检抽屉先显示完整路径与占用，取消即结束；只有确认选中样本后才会实际移入回收站。

日常搜索使用 `%LOCALAPPDATA%\FileAssistant\Indexes` 的已有索引。自定义资料目录可传 `--profile <绝对路径>`。扫描受权限或预算限制时，界面显示覆盖状态和可得的数据。正式页面以同一份 `packaging/antigravity-plugin/ui/explorer.html` 随服务分发。修改页面源码后，在该目录执行 `npm ci`、`npm run build`，再构建服务。

## 工作台验收与变更清单

[构建、专项测试和主机联调记录](filekite-workbench-acceptance.md)

## 旧版六工具侧边栏验收记录

- Windows x64 Release 完整解决方案构建为 0 警告、0 错误。五套测试共 962 项通过，0 失败、0 跳过。其中 Core 199 项、App 302 项、Indexing 85 项、Infrastructure 352 项、MCP Server 24 项。真实 C、D 盘 MFT 比对与取消均已运行；稀疏文件的最后一个不完整簇按 Windows 的口径计量。[构建](../artifacts/mcp-1203/accept-build.log) · [完整回归](../artifacts/mcp-1203/accept-test.log)
- 官方 Antigravity CLI 严格校验通过，插件列表显示 filekite 已启用。按已安装的启动配置实测六个工具，C、D 两盘索引可读，隔离样本实际进入回收站。WinUI 构建目录中的服务也能独立启动。资源为 729,078 字节，开发期热加载通过。[插件校验](../artifacts/mcp-1203/plugin-validation.json) · [已安装插件](../artifacts/mcp-1203/installed-plugin.json) · [stdio 测试](../artifacts/mcp-1203/stdio-acceptance.json)
- 官方 AppBridge 的 Chromium 沙盒覆盖窄栏、主题切换、单选与批量问 AI、附加上下文、预检、取消和确认回收。真实 Antigravity 对话内的渲染与模型回复留给用户体验。
- 桌面主程序以隔离资料在私有桌面启动并正常退出。WinUI 设置卡片在私有桌面逐一验证简中、繁中和英文的浅深主题，以及真实服务路径、两种配置与复制反馈。配置通过进程内 DataPackage 回读，验收期间未写入用户当前桌面的剪贴板。[原生记录与截图](../artifacts/mcp-1203/settings-ui/mcp-settings.json)
