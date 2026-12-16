import * as host from "./bridge.js";
import { commands } from "./commands.js";
import {
    $,
    el,
    btn,
    group,
    input,
    bytes,
    dialog,
    onDialogClosed,
    action,
    toast,
    tr,
    basename,
    svgIcon,
    showRecoveryBar,
    hideRecoveryBar,
} from "./elements.js";
import { t, backendText } from "./strings.js";

const MAX_AI_PATHS = 10;

async function inspect(paths) {
    const items = [];
    for (let i = 0; i < paths.length; i += MAX_AI_PATHS) {
        const batch = paths.slice(i, i + MAX_AI_PATHS);
        const r = await host.call("inspect_path", { paths: batch });
        if (r.items?.length !== batch.length) throw new Error(t("unavailable"));
        for (const report of r.items)
            items.push({
                ...report,
                children: report.children?.slice(0, 5),
                extensions: report.extensions?.slice(0, 5),
            });
    }
    return items;
}

function openNarrowSelectionDialog(module, paths, jump, plan, view) {
    const picked = new Set(paths.slice(0, MAX_AI_PATHS));
    const counter = el("span", "caption");
    const list = el("div", "narrow-list fk-scroll");
    const continueBtn = btn("", null, "cmd-send");

    function sync() {
        counter.textContent = tr(
            `已选 ${picked.size} / ${MAX_AI_PATHS} 项（共 ${paths.length} 项）`,
            `已選 ${picked.size} / ${MAX_AI_PATHS} 項（共 ${paths.length} 項）`,
            `Selected ${picked.size} / ${MAX_AI_PATHS} (of ${paths.length})`,
        );
        continueBtn.textContent = tr(
            `继续选择 AI 指令 (${picked.size} 项) →`,
            `繼續選擇 AI 指令 (${picked.size} 項) →`,
            `Continue to AI (${picked.size}) →`,
        );
        continueBtn.disabled = picked.size === 0 || picked.size > MAX_AI_PATHS;
    }

    function renderList() {
        list.replaceChildren(
            ...paths.map((p) => {
                const checked = picked.has(p);
                const row = el("label", "narrow-row" + (checked ? " selected" : ""));
                const box = el("input");
                box.type = "checkbox";
                box.checked = checked;
                box.onchange = () => {
                    if (box.checked) {
                        if (picked.size >= MAX_AI_PATHS) {
                            box.checked = false;
                            toast(t("limit"));
                            return;
                        }
                        picked.add(p);
                    } else {
                        picked.delete(p);
                    }
                    row.classList.toggle("selected", box.checked);
                    sync();
                };
                const info = el(
                    "div",
                    "narrow-info",
                    el("strong", "truncate", basename(p)),
                    el("small", "truncate mono", p),
                );
                info.title = p;
                row.append(box, info);
                return row;
            }),
        );
        sync();
    }

    const firstTenBtn = btn(
        tr("仅选前 10 项", "僅選前 10 項", "First 10"),
        () => {
            picked.clear();
            for (const p of paths.slice(0, MAX_AI_PATHS)) picked.add(p);
            renderList();
        },
        "sort-btn",
    );
    const clearBtn = btn(
        tr("清空", "清空", "Clear"),
        () => {
            picked.clear();
            renderList();
        },
        "sort-btn",
    );
    const cancelBtn = btn(tr("取消", "取消", "Cancel"), () => d.close(), "sort-btn");
    continueBtn.onclick = () => {
        const subset = paths.filter((p) => picked.has(p)).slice(0, MAX_AI_PATHS);
        if (!subset.length) return;
        d.close();
        commandDrawer(module, subset, jump, plan, view);
    };

    const notice = el(
        "div",
        "stale-banner",
        el("span", "stale-ic", svgIcon("alert", 15)),
        el(
            "div",
            "stale-text",
            el(
                "strong",
                "",
                tr(
                    `单次向 AI 发送最多支持 ${MAX_AI_PATHS} 项（当前共 ${paths.length} 项）`,
                    `單次向 AI 傳送最多支援 ${MAX_AI_PATHS} 項（目前共 ${paths.length} 項）`,
                    `AI commands support up to ${MAX_AI_PATHS} items at once (${paths.length} selected).`,
                ),
            ),
            el(
                "small",
                "",
                tr(
                    "请缩小选择范围后再发送，或直接使用前 10 项继续。",
                    "請縮小選取範圍後再傳送，或直接使用前 10 項繼續。",
                    "Narrow your selection below, or continue with the first 10 items.",
                ),
            ),
        ),
    );

    renderList();
    const d = dialog(
        tr("缩小 AI 发送范围", "縮小 AI 傳送範圍", "Narrow selection for AI"),
        notice,
        el("div", "across", counter, group(firstTenBtn, clearBtn)),
        list,
        el("div", "across", cancelBtn, continueBtn),
    );
    continueBtn.focus();
}

export function commandDrawer(module, paths, jump, plan, view) {
    const cleanPaths = (paths || []).filter(Boolean);
    if (!cleanPaths.length) {
        toast(tr("请先选择至少一个文件或目录", "請先選取至少一個檔案或資料夾", "Select at least one file or folder first."));
        return;
    }
    if (cleanPaths.length > MAX_AI_PATHS) {
        openNarrowSelectionDialog(module, cleanPaths, jump, plan, view);
        return;
    }

    const choices = el("div", "cmd-list fk-scroll");
    const custom = input(
        "",
        tr("或直接输入你的问题，回车发送给 AI…", "或直接輸入你的問題，按 Enter 傳送給 AI…", "Or write a custom instruction and press Enter…"),
        () => sendButton.click(),
    );
    const sendLabel = tr("发送", "傳送", "Send");
    const sendButton = btn(
        sendLabel,
        action(() => submit(custom.value.trim())),
        "cmd-send",
    );
    const copyButton = btn(
        tr("复制带证据指令", "複製含證據指令", "Copy with evidence"),
        action(() => submit(custom.value.trim() || tr(...commands[module][0][1]), "", true)),
        "sort-btn",
    );
    const mode = !host.windowMode
        ? tr("侧边栏 · 直接发送至对话", "側邊欄 · 直接傳送至對話", "Sidebar · Sends to chat")
        : !$("waiting-banner").hidden
            ? tr("等待回传 · 直接回复当前对话", "等待回傳 · 直接回覆目前對話", "Waiting · Replies to this conversation")
            : tr("独立模式 · 本机保存后复制口令给 AI", "獨立模式 · 本機儲存後複製口令給 AI", "Independent · Saves locally. Copy the code for AI.");
    const progressNote = el("span", "caption", mode);
    const targetSub = el(
        "div",
        "cmd-target",
        cleanPaths.length === 1
            ? `${basename(cleanPaths[0])} · ${cleanPaths[0]}`
            : tr(`已选 ${cleanPaths.length} 个项目`, `已選 ${cleanPaths.length} 個項目`, `${cleanPaths.length} items selected`),
    );
    targetSub.title = cleanPaths.join("\n");

    const footerRow = el(
        "div",
        "across cmd-foot",
        progressNote,
        host.windowMode ? copyButton : null,
    );

    const d = dialog(
        tr("向 AI 发送指令", "向 AI 傳送指令", "Send command to AI"),
        targetSub,
        choices,
        el("div", "cmd-input-row", custom, sendButton),
        footerRow,
    );

    let busy = false;
    async function submit(command, batchKind = "", copyOnly = false) {
        if (!command || (busy && !copyOnly)) return;
        if (cleanPaths.length > MAX_AI_PATHS && host.windowMode && !copyOnly) throw new Error(t("limit"));
        if (!copyOnly) {
            busy = true;
            custom.value = command;
            sendButton.disabled = true;
            sendButton.textContent = tr("发送中…", "傳送中…", "Sending…");
            progressNote.textContent = tr("正在采集本地取证并发送…", "正在收集本機證據並傳送…", "Collecting local evidence…");
        }
        const selectedPaths = [...cleanPaths];
        try {
            const selection = {
                command,
                module,
                selectedPaths,
                suggestedNextAction: batchKind ? "filekite_batch_preview:" + batchKind : "respond",
            };
            if (!host.windowMode || copyOnly) selection.evidence = await inspect(selectedPaths);
            if (!d.open || !custom.isConnected) return;
            if (host.windowMode) selection.viewId = view.viewId;
            if (copyOnly && view.sessionId) selection.sessionId = view.sessionId;
            if (plan?.planId) selection.batchPlanId = plan.planId;
            let receipt;
            if (copyOnly) await host.copy(JSON.stringify(selection, null, 2));
            else {
                receipt = await host.send(selection);
            }
            if (!d.open || !custom.isConnected) return;
            if (host.windowMode && receipt?.accepted) $("waiting-banner").hidden = true;
            if (d.open) d.close();
            if (host.windowMode && (receipt?.delivered === false || receipt?.replyStatus === "saved")) {
                const ticket = { sessionId: receipt.sessionId, selectionId: receipt.selectionId };
                const recovery = "filekite_get_pending_selection(" + JSON.stringify(ticket) + ")";
                showRecoveryBar(
                    recovery,
                    async () => {
                        await host.copy(recovery);
                        hideRecoveryBar();
                        toast(
                            tr(
                                "已复制取回口令，粘贴到对话即可继续",
                                "已複製取回口令，貼到對話即可繼續",
                                "Copied recovery command. Paste it in your chat to continue.",
                            ),
                        );
                    },
                    null,
                    receipt.replyReason || "",
                );
            } else {
                toast(
                    copyOnly
                        ? tr("已复制带证据指令", "已複製含證據指令", "Copied with evidence")
                        : t("sent"),
                );
            }
            if (!copyOnly && batchKind) await jump(batchKind, selectedPaths);
        } finally {
            if (!copyOnly) {
                busy = false;
                sendButton.disabled = false;
                sendButton.textContent = sendLabel;
                progressNote.textContent = mode;
            }
        }
    }

    for (const [icon, labels, descriptions, kind] of commands[module]) {
        const label = tr(...labels);
        const b = btn(
            "",
            action(() => submit(label, kind)),
            "cmd-opt",
        );
        b.append(
            el("span", "cmd-opt-ic", svgIcon(icon, 15)),
            el("span", "cmd-opt-txt", el("strong", "", label), el("small", "", tr(...descriptions))),
            el("span", "cmd-opt-arr", "→"),
        );
        choices.append(b);
    }
    setTimeout(() => custom.focus(), 20);
}

export async function recycleDialog(paths, refresh, reviewed = null, tool = "recycle_paths", extra = {}) {
    if (!paths.length) return;
    if (paths.length > MAX_AI_PATHS) throw new Error(t("limit"));
    const list = el(
        "ul",
        "paths mono fk-scroll",
        paths.map((p) => el("li", "", p)),
    );
    const detail = el("div", "hint", t("pending"));
    const cancel = btn(t("cancel"), () => d.close(), "sort-btn");
    const confirm = btn(t("confirm"), undefined, "danger-solid");
    const d = dialog(
        t("confirmTitle"),
        detail,
        list,
        el(
            "div",
            "across",
            el("span", "caption", tr("仅移入系统回收站", "僅移至資源回收筒", "Moves to the system Recycle Bin")),
            group(cancel, confirm),
        ),
    );
    d.classList.add("recycle");
    cancel.focus();
    confirm.disabled = true;
    const owner = host.currentView();
    let data;
    try {
        data = reviewed || await host.call(tool, { ...extra, paths, confirmed: false });
    } catch (error) {
        if (d.open && list.isConnected) {
            detail.setAttribute("role", "alert");
            detail.textContent = backendText(error.message || t("unavailable"));
            confirm.hidden = true;
        }
        return;
    }
    if (!d.open || !list.isConnected || owner !== host.currentView()) {
        if (data.previewId && owner === host.currentView())
            void host.call("cancel_review", { id: data.previewId }).catch(() => {});
        return;
    }
    const ok =
        data.confirmed === false &&
        data.requiresConfirmation &&
        data.items?.length === paths.length &&
        data.items.every((i) => !i.protected && ["pending", "covered"].includes(i.status)) &&
        data.items.some((i) => i.status === "pending");
    detail.textContent = ok ? t("total") + " · " + bytes(data.totalBytes) : t("blocked");
    list.replaceChildren(
        ...(data.items || []).map((i) =>
            el(
                "li",
                "",
                i.path,
                el(
                    "div",
                    "caption",
                    [bytes(i.allocatedBytes), backendText(i.protectionReason || i.message)].filter(Boolean).join(" · "),
                ),
            ),
        ),
    );
    confirm.disabled = !ok;
    let executed = false;
    onDialogClosed(d, list, () => {
        if (!executed && data.previewId && owner === host.currentView()) void host.call("cancel_review", { id: data.previewId }).catch(e => toast(e.message));
    });
    confirm.onclick = action(async () => {
        if (executed || !ok) return;
        executed = true;
        confirm.disabled = true;
        confirm.textContent = detail.textContent = tr("正在回收…", "正在回收…", "Recycling…");
        cancel.textContent = tr("关闭", "關閉", "Close");
        const args = { paths, confirmed: true };
        if (data.previewId) args.previewId = data.previewId;
        let receipt;
        try {
            receipt = await host.call(tool, { ...extra, ...args });
        } catch (error) {
            const message = backendText(error.message || t("failed"));
            if (d.open && list.isConnected) {
                detail.setAttribute("role", "alert");
                detail.textContent = message;
                confirm.hidden = true;
            } else if (owner === host.currentView()) toast(message);
            return;
        }
        if (owner !== host.currentView()) return;
        if (d.open && list.isConnected) d.close();
        let refreshError;
        try { await refresh(receipt); }
        catch (error) { refreshError = backendText(error.message || t("unavailable")); }
        if (owner !== host.currentView()) return;
        const issues = (receipt.items || [])
            .filter((i) => !["covered", "recycled"].includes(i.status))
            .map((i) => i.path + " · " + backendText(i.message || t("failed")));
        if (refreshError) issues.push(refreshError);
        toast(
            receipt.errorCode && issues.length
                ? issues.join("\n")
                : [t("done") + " · " + bytes(receipt.recycledBytes), ...issues].join("\n"),
        );
    });
}

export async function attachOrCopy(entry) {
    if (host.canAttach()) {
        await host.attach(entry);
        toast(t("attached"));
    } else {
        await host.copy(entry.path);
        toast(tr("已复制路径", "已複製路徑", "Path copied"));
    }
}
