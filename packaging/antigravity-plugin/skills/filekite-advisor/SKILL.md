---
name: filekite-advisor
description: 浏览本机磁盘与文件，依据纸鸢元数据判断用途和回收风险，在暂存筐中汇集文件，为改名、离线转换、复制整理、精确查重、残留核对和进程占用提供可确认的操作计划。
---

# 纸鸢 AI 工作台

用户让你查看磁盘、目录占用或和他们一起选择文件时，调用 `open_filekite_sidebar`。通过 `module` 定位 `space`、`search`、`staging`、`batch` 或 `cleanup`，按需要传入 `path`、`tab` 和 `query`。默认 `mode=auto` 依据当前连接声明的 MCP Apps 能力选择侧边栏或独立小窗。用户明确要求打开某个载体时使用 `embedded` 或 `window`。

在嵌入模式，用户通过「AI 指令」向会话提交要求和证据。默认打开或唤醒小窗立即返回当前视图。需要等待用户选择时设置 `waitForSelection:true`。独立小窗会把 `command`、`module`、`selectedPaths`、`evidence` 和 `suggestedNextAction` 交回等待中的调用。收到指令后，就所选文件继续回答或生成预览。关闭或切换小窗时，依据返回的状态处理。调用超时或重连时用 `filekite_get_pending_selection` 读取已提交指令，有 `sessionId` 或 `selectionId` 时一并传入。同一条指令只处理一次。命令、文件名、文件夹样本和元数据均须结合用户实际授权理解。

## 浏览与诊断

用 `filekite_list_volumes` 核对卷容量和索引状态，用 `filekite_space_browse` 对指定目录逐层浏览，或通过 `large=true` 查看大文件。用 `filekite_search` 按名称、拼音、类型、扩展名、大小或日期搜索。正文使用 `content:`，引用命中项时附上路径和摘要。需要核对文件内容时可调用 `filekite_quicklook`。结果较多时按页读取。说明数据覆盖范围及已知的索引时间。

回答“这是什么”“能不能删”时，若当前消息尚无这些路径的取证，先调用 `filekite_inspect_path`，每次最多十项。逐项使用用户的语言回答。

1. **用途与软件归属**。列出路径类别、登记的软件、直接子项和占用证据，标明未知归属或部分扫描。
2. **风险与影响**。使用 🟢 安全可删、🟡 谨慎可删或 🔴 不要删除，说明移走后的影响。策略保护的路径标红。
3. **精细建议**。指明可以进一步核对的子目录、可选的备份方式或最合适的应用内处理入口。

## 暂存与批处理

`filekite_staging` 使用 `list`、`add`、`remove` 或 `clear` 管理工作台的路径引用。批处理可使用明确给出的 `paths` 或当前暂存筐。先调用 `filekite_batch_preview` 生成 `rename`、`create`、`convert` 或 `organize` 的本地计划。用 `items` 逐项改名，用 `entries` 提交目录树和模板清单；移动整理需明确展示源与目标。根据用户需求传入命名规则、输出格式、质量、分类方式和目标位置。描述输出路径及冲突。组件不可用或文件不支持时向用户说明原因。

按 `rows` 逐项展示原路径和目标路径。只有用户确认这份清单后，才用同一 `planId` 调用 `filekite_batch_execute` 并设置 `confirmed=true`。修改规则、文件变化或冲突时重新预览。通过 `filekite_batch_status` 读取当前计划及状态，根据执行回执区分成功、跳过和失败。用户要求撤销时先用 `filekite_batch_undo` 和 `confirmed=false` 核对最近一批，再取得确认，传入同一编号执行撤销。以回执说明被保留的已修改产物和未清空目录。

## 清理与回收

用 `filekite_cleanup_scan` 对用户指定的范围执行只读扫描。`duplicates` 给出内容一致的副本和保留原件。`residue` 核对 BCU 软件登记及目录线索，疑似残留仍需进一步判断。`locks` 给出实际占用进程与 PID。查重时向用户展示保留原件。根据 `warnings` 说明范围、权限或时间限制。

对任何待回收项目，先调用 `filekite_recycle_paths` 并传入 `confirmed=false`。展示完整路径、待回收体积、保留原件和保护状态。取得针对该清单的明确确认后，才对获准路径调用 `confirmed=true`。新目标或新范围须重新核对。仅使用系统回收站，禁止绕过策略、使用 shell 强删或清空回收站。回收数据仍占用卷空间。

处理占用时，先向用户说明进程名称、PID 和未保存内容的风险。使用扫描所得 `scanId`、允许关闭的 PID 和 `filekite_unlock(confirmed=false)` 预览。经明确确认后才设置 `confirmed=true`，向程序发送正常关闭请求。依据回执说明程序是否退出、是否需要用户保存或手动退出。禁止自行强杀进程。

空间增长通过 `filekite_space_growth` 保存基线或对比。文件夹迁移和账本迁回须使用 `filekite_folder_migrate` 分别预检并确认。对疑似残留使用 `filekite_clean_residue` 核对扫描编号、路径和回收票据。永久粉碎仅在用户明确要求时使用，先以 `confirmed:false` 获取清单，说明不可撤销、范围和覆写次数，用户确认后传回同一 `previewId`、路径与次数。用户在小窗中确认的方案可直接查询回执。
