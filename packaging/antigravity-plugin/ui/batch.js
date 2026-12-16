import { call } from "./bridge.js";
import {
    tr,
    el,
    btn,
    input,
    select,
    group,
    tabs,
    action,
    toast,
    basename,
    dialog,
    svgIcon,
} from "./elements.js";

import { quicklookButton, executingDialog } from "./storage.js";
import { backendText } from "./strings.js";

const modes = () => [
    ["rename", tr("批量改名", "批次重新命名", "Rename")],
    ["create", tr("批量创建", "批次建立", "Create")],
    ["convert", tr("格式转换", "格式轉換", "Convert")],
    ["organize", tr("复制整理", "複製整理", "Organize")],
];

function parentDir(path) {
    if (!path) return "";
    const norm = path.replace(/[\\/]+$/, "");
    const idx = Math.max(norm.lastIndexOf("\\"), norm.lastIndexOf("/"));
    return idx > 0 ? norm.slice(0, idx) : "";
}

function staleReasonText(reason) {
    if (reason === "params")
        return tr(
            "规则参数已更改，当前预览已失效",
            "規則參數已變更，目前預覽已失效",
            "Preview rules changed. Current preview is out of date.",
        );
    if (reason === "staging" || reason === "staging_changed")
        return tr(
            "暂存区内容已变更，当前预览已失效",
            "暫存區內容已變更，目前預覽已失效",
            "Staged items changed after preview. Generate a fresh preview.",
        );
    if (reason === "input_changed" || reason === "input_unverifiable")
        return tr(
            "源文件在预览后发生变更，当前预览已失效",
            "來源檔案在預覽後發生變更，目前預覽已失效",
            "Source file changed after preview. Generate a fresh preview.",
        );
    if (reason === "destination_changed")
        return tr(
            "目标位置已发生变更，当前预览已失效",
            "目標位置已發生變更，目前預覽已失效",
            "Destination changed after preview. Generate a fresh preview.",
        );
    if (reason === "batch_undo_unavailable")
        return tr(
            "当前批次已不可撤销（目标文件可能已被修改或移动）",
            "目前批次已無法復原（目標檔案可能已被修改或移動）",
            "Undo is no longer available for this batch.",
        );
    if (reason === "expired" || reason === "replaced_or_unknown" || reason === "stale")
        return tr(
            "批处理预览已过期或失效，请重新生成预览",
            "批次預覽已過期或失效，請重新產生預覽",
            "Batch preview expired or is stale. Preview again before executing.",
        );
    return reason || "";
}

export function renderBatch(ctx) {
    const { state, toolbar, canvas, show, ask } = ctx;
    const b = state.batch;
    const plan = b.plan;
    const isStale = Boolean(b.staleReason && plan && !plan.executed && !plan.undone);

    const resolvePaths = () =>
        plan?.inputPaths?.length
            ? plan.inputPaths
            : b.paths.length
              ? b.paths
              : state.staging.items.map((i) => i.path);

    toolbar.append(
        el(
            "div",
            "top-row",
            tabs(modes(), b.kind, (kind) => ctx.setBatchKind(kind)),
            ask(
                tr("让 AI 调规则", "讓 AI 調規則", "Refine with AI"),
                resolvePaths,
                "ask-pill",
                tr("AI 调整规则 ▾", "AI 調整規則 ▾", "AI ▾"),
            ),
        ),
    );

    const panel = el("div", "sub-panel");
    const cfg = el("details", "batch-rules");
    cfg.open = !plan || isStale;
    cfg.append(
        el(
            "summary",
            "",
            tr("预览规则设置", "預覽規則設定", "Preview rules") +
                " · " +
                (b.paths.length || state.staging.count || 0) +
                " " +
                tr("项来源", "項來源", "source items"),
        ),
    );

    const pattern = input(b.pattern, tr("命名规则，如 {date}_{name}_{n}", "命名規則，如 {date}_{name}_{n}", "Pattern, e.g. {date}_{name}_{n}"));
    pattern.id = "batch-pattern";
    const format = select(
        b.conversionTargets.map((s) => [s, s.toUpperCase()]),
        b.format,
        tr("输出格式", "輸出格式", "Output format"),
    );
    format.id = "batch-format";
    format.disabled = b.targetsPending || !b.conversionTargets.length;
    const destination = input(
        b.destination,
        b.kind === "create" ? tr("必填，请输入已有目录的完整路径", "必填，請輸入現有目錄的完整路徑", "Required: full path to an existing folder") :
        tr("输出目录（可选，留空则在源目录下新建子目录）", "輸出目錄（選填）", "Output folder (optional)"),
    );
    destination.id = "batch-destination";
    destination.required = b.kind === "create";
    const layout = select(
        [
            ["extension", tr("按扩展名", "依副檔名", "By extension")],
            ["flat", tr("平铺", "平舖", "Flat")],
            ["preserve", tr("保留结构", "保留結構", "Keep structure")],
            ["classify", tr("按类型", "依類型", "By type")],
        ],
        b.layout,
        tr("整理模式", "整理模式", "Organization"),
    );
    layout.id = "batch-layout";
    for (const control of [pattern, destination, layout]) control.disabled = b.targetsPending;

    const fields = el("div", "formline");
    const label = (text, c) => el("label", "", text, c);
    const drafts = b.renameRules ||= {};
    const advanced = el("details");
    advanced.append(el("summary", "", tr("更多改名规则", "更多改名規則", "More rename rules")));
    const choices = {
        unchanged: tr("保持原样", "保持原樣", "Unchanged"), upper: tr("大写", "大寫", "Uppercase"), lower: tr("小写", "小寫", "Lowercase"),
        input: tr("输入顺序", "輸入順序", "Input order"), name: tr("名称", "名稱", "Name"), modified: tr("修改时间", "修改時間", "Modified"),
    };
    for (const [key, title, initial] of [
        ["prefix", tr("前缀","前綴","Prefix"), ""], ["suffix", tr("后缀","後綴","Suffix"), ""],
        ["find", tr("查找","尋找","Find"), ""], ["replacement", tr("替换为","取代為","Replace with"), ""],
        ["delete", tr("删除文字","刪除文字","Delete text"), ""], ["removeAt", tr("删除起点","刪除起點","Remove at"), 0],
        ["removeCount", tr("删除长度","刪除長度","Remove count"), 0], ["start", tr("起始编号","起始編號","Start"), 1],
        ["step", tr("步长","步長","Step"), 1], ["digits", tr("编号位数","編號位數","Digits"), 2],
        ["case", tr("大小写","大小寫","Case"), ["unchanged","upper","lower"]],
        ["order", tr("排序","排序","Order"), ["input","name","modified"]],
        ["numberPerDirectory", tr("按目录编号","按目錄編號","Number per folder"), false],
        ["renameFolders", tr("改名文件夹","重新命名資料夾","Rename folders"), true],
        ["folderContents", tr("处理目录内容","處理目錄內容","Folder contents"), false],
        ["includeSubfolders", tr("包含子目录","包含子目錄","Include subfolders"), false],
    ]) {
        const value = drafts[key] ?? initial;
        const c = Array.isArray(initial) ? select(initial.map(v => [v, choices[v] || v]), drafts[key] || initial[0], title) : input(String(value), title);
        if (typeof initial === "number") c.type = "number";
        if (typeof initial === "boolean") { c.type = "checkbox"; c.checked = value; }
        c.oninput = () => { drafts[key] = c.type === "checkbox" ? c.checked : c.type === "number" ? (Number.isFinite(c.valueAsNumber) ? c.valueAsNumber : initial) : c.value; edit(); };
        advanced.append(label(title, c));
    }
    const mode = select([["copy",tr("复制","複製","Copy")],["move",tr("移动","移動","Move")]], b.move ? "move" : "copy", tr("操作","操作","Operation"));
    const conflict = select([["number",tr("自动编号","自動編號","Number")],["skip",tr("跳过","略過","Skip")]], b.conflict || "number", tr("冲突","衝突","Conflict"));
    mode.onchange = () => { b.move = mode.value === "move"; edit(); };
    conflict.onchange = () => { b.conflict = conflict.value; edit(); };
    const lines = el("textarea");
    if (b.kind === "create") {
        lines.value = b.entriesText || "";
        lines.placeholder = tr("每行一项：目录以 / 结尾，模板文件用「相对路径 | 模板绝对路径」",
            "每行一項：目錄以 / 結尾，範本用「相對路徑 | 範本路徑」",
            "One entry per line: folder/ or relative file path | absolute template path");
        lines.oninput = () => { b.entriesText = lines.value; edit(); };
        fields.append(label(tr("创建位置（必填）","建立位置（必填）","Destination (required)"), destination), label(tr("目录和文件清单","目錄與檔案清單","Folders and files"), lines));
    } else if (b.kind === "rename") {
        lines.value = b.namesText || "";
        lines.placeholder = tr("每行一项：源完整路径 | 新名称","每行一項：來源完整路徑 | 新名稱","One mapping per line: full source path | new name");
        lines.oninput = () => { b.namesText = lines.value; edit(); };
        advanced.append(label(tr("逐项改名","逐項改名","Individual names"), lines));
        fields.append(label(tr("命名规则", "命名規則", "Name pattern"), pattern), advanced);
    } else {
        fields.append(
            b.kind === "convert"
                ? label(tr("输出格式", "輸出格式", "Format"), format)
                : label(tr("整理模式", "整理模式", "Layout"), layout),
        );
        if (b.kind === "organize") fields.append(label(tr("操作","操作","Operation"), mode), label(tr("冲突","衝突","Conflict"), conflict));
        fields.append(label(tr("输出目录（可选）", "輸出目錄（選填）", "Output folder (optional)"), destination));
    }

    const previewBtn = btn(
        tr("生成 Diff 预览", "產生 Diff 預覽", "Preview Diff"),
        action(ctx.previewBatch),
        "sort-btn primary-soft",
    );
    previewBtn.disabled = b.targetsPending || (b.kind === "convert" && !b.conversionTargets.length);

    cfg.append(
        fields,
        el(
            "div",
            "across",
            el(
                "span",
                "caption",
                tr("来源", "來源", "Source") +
                    " · " +
                    (b.paths.length || state.staging.count || 0) +
                    " " +
                    tr("项", "項", "items"),
            ),
            previewBtn,
        ),
    );
    if (b.kind === "convert" && !b.targetsPending && !b.conversionTargets.length) {
        cfg.append(
            el(
                "p",
                "hint",
                tr(
                    "当前输入没有共同的可用格式。请加入可转换文件，或按类型分批。",
                    "目前輸入沒有共同的可用格式。請加入可轉換檔案，或依類型分批。",
                    "No common output format. Add convertible files or split the batch by type.",
                ),
            ),
        );
    }
    panel.append(cfg);

    let staleHost = el("div", "stale-host");
    let diffList = null;
    let executeBtn = null;

    function buildStaleBanner(reason) {
        const repreviewBtn = btn(
            tr("一键重新预览", "一鍵重新預覽", "Re-preview now"),
            action(ctx.previewBatch),
            "cmd-send stale-btn",
        );
        repreviewBtn.disabled = b.targetsPending || (b.kind === "convert" && !b.conversionTargets.length);
        return el(
            "div",
            "stale-banner",
            el("span", "stale-ic", svgIcon("alert", 15)),
            el(
                "div",
                "stale-text",
                el("strong", "", staleReasonText(reason)),
                el(
                    "small",
                    "",
                    tr(
                        "为防止误操作，当前执行入口已锁定；点击右侧按钮立即刷新 Diff。",
                        "為避免誤操作，目前執行入口已鎖定；請點擊右側重新整理 Diff。",
                        "Execution is locked until a fresh Diff preview is generated.",
                    ),
                ),
            ),
            repreviewBtn,
        );
    }

    function syncStaleBanner() {
        if (b.staleReason && b.plan && !b.plan.executed && !b.plan.undone) {
            staleHost.replaceChildren(buildStaleBanner(b.staleReason));
            diffList?.classList.add("is-stale");
            if (executeBtn) executeBtn.disabled = true;
        } else {
            staleHost.replaceChildren();
            diffList?.classList.remove("is-stale");
        }
    }

    function edit() {
        Object.assign(b, {
            pattern: pattern.value,
            format: format.value,
            layout: layout.value,
            destination: destination.value,
        });
        b.generation++;
        if (b.plan && !b.plan.executed && !b.plan.undone) {
            b.staleReason = "params";
            syncStaleBanner();
        }
    }
    [pattern, destination].forEach((c) => (c.oninput = edit));
    [format, layout].forEach((c) => (c.onchange = edit));

    panel.append(staleHost);

    if (!plan) {
        panel.append(
            el(
                "div",
                "empty-state",
                el("strong", "", tr("尚未生成批处理预览", "尚未產生批次預覽", "No batch preview yet")),
                el(
                    "span",
                    "",
                    tr(
                        "可在暂存筐或文件行的「问 AI」中发起批处理，也可直接点击上方「生成 Diff 预览」。",
                        "可在暫存區或檔案列的「問 AI」發起批次處理，也可直接點擊上方「產生 Diff 預覽」。",
                        "Start from Staging, a file's Ask AI menu, or click Preview Diff above.",
                    ),
                ),
            ),
        );
        canvas.append(panel);
        return;
    }

    const rows = plan.rows || [];
    const conflicts = rows.filter((r) => ["conflict", "failed", "skipped"].includes(r.status)).length;
    const readyCount = rows.filter((r) => r.status === "ready").length;
    const skipped = rows.filter(row => row.status === "skipped").length;
    const undoNote = plan.kind === "rename" || plan.move
        ? tr("撤销会按恢复记录还原名称或位置。", "復原會依記錄還原名稱或位置。", "Undo uses the recovery log to restore names or locations.")
        : tr("撤销会核对新建的输出，将未改动的文件及空目录移入回收站。", "復原會核對新增輸出，將未變更的檔案及空目錄移入資源回收筒。", "Undo checks newly created outputs and recycles unchanged files and empty folders.");
    const title = plan.move ? tr("移动整理", "移動整理", "Move files") : modes().find(([k]) => k === b.kind)[1];
    const badgeText = isStale
        ? tr("预览已失效", "預覽已失效", "Stale preview")
        : plan.undone
          ? tr("已撤销", "已復原", "Undone")
          : plan.executed
            ? tr("已本机执行 ✓", "已於本機執行 ✓", "Executed locally ✓")
            : conflicts
              ? `${conflicts} ${tr("冲突 / 跳过", "衝突 / 略過", "issues / skipped")}`
              : tr("0 冲突 · 就绪", "0 衝突 · 就緒", "0 conflicts · Ready");
    const badgeClass = isStale || conflicts ? "mini-tag sys" : "mini-tag ok";

    const ruleSummary = (plan.summary && backendText(plan.summary)) || (b.kind === "create" ? b.destination :
        b.kind === "rename" ? (b.namesText ? tr("逐项改名", "逐項改名", "Individual names") : b.pattern) :
        b.kind === "convert" ? b.format.toUpperCase() : b.layout);


    panel.append(
        el(
            "div",
            "diff-summary",
            el("div", "diff-summary-text", el("strong", "", title), el("span", "caption", ruleSummary)),
            el("span", badgeClass, badgeText),
        ),
    );

    const statusNames = {
        ready: tr("就绪", "就緒", "Ready"),
        success: tr("成功", "成功", "Done"),
        skipped: tr("跳过", "略過", "Skipped"),
        conflict: tr("冲突", "衝突", "Conflict"),
        failed: tr("失败", "失敗", "Failed"),
    };

    diffList = el("div", "diff-list" + (isStale ? " is-stale" : ""));
    for (const row of rows) {
        const srcName = row.source ? basename(row.source) : tr("新建", "新增", "New");
        const tgtName = row.target ? basename(row.target) : "—";
        const srcDir = parentDir(row.source);
        const tgtDir = parentDir(row.target);
        const movedDir = tgtDir && srcDir && tgtDir.toLowerCase() !== srcDir.toLowerCase();
        const isIssue = ["conflict", "failed"].includes(row.status);
        const isSkip = row.status === "skipped";

        const line = el(
            "div",
            "diff-main",
            el("span", "diff-src", srcName),
            el("span", "diff-arrow", "→"),
            el(
                "span",
                isIssue ? "diff-new is-err" : isSkip ? "diff-new is-muted" : "diff-new",
                tgtName,
            ),
        );
        line.title = `${row.source} → ${row.target || ""}`;

        const subText = (row.message && backendText(row.message)) || (movedDir || b.kind === "create" ? tgtDir : "");
        const left = el("div", "diff-left", line, subText ? el("div", "diff-sub mono", subText) : null);
        const tagClass = isIssue
            ? "mini-tag danger"
            : isSkip
              ? "mini-tag"
              : "mini-tag ok";
        diffList.append(
            el("div", "diff-row", left, row.source || plan.executed ? quicklookButton(plan.executed && !plan.undone ? row.target : row.source) : null, el("span", tagClass, statusNames[row.status] || backendText(row.status))),
        );
    }
    panel.append(diffList);

    if (plan.planId) {
        const isUndo = !!plan.canUndo;
        executeBtn = btn(
            "",
            () => {
                if (b.plan !== plan || state.module !== "batch" || b.staleReason) return;
                const modalTitle = isUndo
                    ? tr("确认撤销此批次？", "確認復原本批次？", "Undo this batch?")
                    : tr("执行已预览的变更？", "執行已預覽的變更？", "Apply these previewed changes?");
                const cancel = btn(tr("取消", "取消", "Cancel"), () => d.close(), "sort-btn");
                const yes = btn(
                    isUndo ? tr("确认撤销", "確認復原", "Undo batch") : tr("确认执行", "確認執行", "Confirm"),
                    action(async () => {
                        if (b.plan !== plan || state.module !== "batch" || b.staleReason) return;
                        d.close();
                        executeBtn.disabled = true;
                        const ticket = ++b.generation;
                        try {
                            const label = isUndo ? tr("正在撤销…", "正在復原…", "Undoing batch…") : tr("正在执行批处理…", "正在執行批次處理…", "Running batch…");
                            const receipt = await executingDialog(label, () =>
                                call(isUndo ? "batch_undo" : "batch_execute", { planId: plan.planId, confirmed: true }));
                            await ctx.loadStaging().catch(error => toast(backendText(error.message)));
                            if (ticket !== b.generation || state.module !== "batch") return;
                            state.selected.clear();
                            b.staleReason = "";
                            b.plan = { ...plan, ...receipt, canExecute: false };
                            show();
                            toast(backendText(receipt.summary));
                        } catch (error) {
                            if (ticket === b.generation && state.module === "batch") {
                                b.staleReason = error?.reason || error?.code || error?.message || "expired";
                                show();
                            }
                            throw error;
                        }
                    }),
                    "cmd-send",
                );
                const d = dialog(
                    modalTitle,
                    el("p", "hint", isUndo ? title :
                        tr(`就绪 ${readyCount} 项 · 跳过 ${skipped} 项`, `就緒 ${readyCount} 項 · 略過 ${skipped} 項`, `${readyCount} ready · ${skipped} skipped`)),
                    el("p", "caption", undoNote),
                    el("div", "across", cancel, yes),
                );
                cancel.focus();
            },
            isUndo ? "sort-btn" : "cmd-send",
        );
        if (isUndo) executeBtn.append(svgIcon("undo", 13), el("span", "", tr("撤销本次操作", "復原本次操作", "Undo batch")));
        else executeBtn.textContent = tr(`确认执行 ${readyCount || rows.length} 项`, `確認執行 ${readyCount || rows.length} 項`, `Confirm & run (${readyCount || rows.length})`);
        executeBtn.disabled = isStale || !(isUndo || (plan.canExecute && !plan.executed && !plan.undone));

        panel.append(
            el(
                "div",
                "diff-footer",
                el(
                    "span",
                    "caption",
                    plan.undone ? tr("已撤销", "已復原", "Undone") : plan.executed && !isUndo ? tr("本批次没有可撤销的操作", "此批次沒有可復原的操作", "Nothing to undo in this batch") : undoNote,
                ),
                !plan.executed && !plan.undone ? btn(tr("取消方案","取消方案","Cancel plan"), action(async () => {
                    const ticket = b.generation;
                    await call("cancel_review", { id: plan.planId });
                    if (ticket !== b.generation || b.plan !== plan || state.module !== "batch") return;
                    b.plan = null; b.staleReason = ""; show();
                }), "sort-btn") : null,
                executeBtn,
            ),
        );
    }

    syncStaleBanner();
    canvas.append(panel);
}

export async function previewBatch(state, show) {
    const b = state.batch,
        ticket = ++b.generation;
    if (b.targetsPending || (b.kind === "convert" && !b.conversionTargets.includes(b.format))) return;
    const args = { kind: b.kind, confirmed: false };
    if (b.paths.length && b.kind !== "create") args.paths = b.paths;
    if (b.kind === "create") {
        if (!b.destination.trim()) {
            document.getElementById("batch-destination")?.focus();
            throw new Error(tr("请选择已有的创建目标目录。", "請選擇現有的建立目標目錄。", "Enter an existing destination folder."));
        }
        args.entries = (b.entriesText || "").split(/\r?\n/).map(s => s.trim()).filter(Boolean).map(line => {
            const [path, template] = line.split("|").map(s => s.trim());
            const isDirectory = /[\\/]$/.test(path);
            return { relativePath: path.replace(/[\\/]+$/, ""), isDirectory, ...(template ? { template } : {}) };
        });
    }
    if (b.kind === "rename") {
        Object.assign(args, b.renameRules);
        if (b.namesText?.trim()) {
            delete args.paths;
            args.items = b.namesText.split(/\r?\n/).filter(s => s.trim()).map(line => {
                const [source, target] = line.split("|").map(s => s.trim());
                return { source, target };
            });
        }
    }
    if (b.kind === "rename" && b.pattern.trim()) args.pattern = b.pattern.trim();
    if (b.kind === "convert") args.format = b.format;
    if (b.kind === "organize") Object.assign(args, { layout: b.layout, move: !!b.move, conflict: b.conflict || "number" });
    if (b.kind !== "rename" && b.destination.trim()) args.destination = b.destination.trim();
    const plan = await call("batch_preview", args);
    if (ticket === b.generation && state.module === "batch") {
        b.plan = plan;
        b.staleReason = "";
        state.selected.clear();
        show();
    }
}
