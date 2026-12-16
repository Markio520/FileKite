import { call, canReveal, reveal, currentView } from "./bridge.js";
import { backendText } from "./strings.js";
import { el, btn, input, group, action, dialog, onDialogClosed, toast, tr, bytes, basename, svgIcon, select } from "./elements.js";

let quickActions;
export function configureQuicklook(actions) { quickActions = actions; }

export async function executingDialog(label, execute) {
    const progress = el("progress");
    progress.setAttribute("aria-label", label);
    const d = dialog(label, progress);
    d.querySelector(".cmd-head button").disabled = true;
    const block = event => { if (progress.isConnected) event.preventDefault(); };
    d.addEventListener("cancel", block);
    try { return await execute(); }
    finally {
        d.removeEventListener("cancel", block);
        if (progress.isConnected) d.close();
    }
}

export function quicklookButton(path) {
    const button = btn("", action(() => quicklook(path)), "more-btn", tr("快速预览", "快速預覽", "Quick Look"));
    button.append(svgIcon("preview", 14));
    button.dataset.previewPath = path;
    return button;
}

export async function quicklook(path) {
    const body = el("div", "preview-body", tr("正在读取…", "正在讀取…", "Loading…"));
    const footer = group();
    const d = dialog(basename(path), body, footer);
    if (quickActions) {
        const ask = quickActions.ask(tr("问 AI", "問 AI", "Ask AI"), [path]);
        if (ask) footer.append(ask);
        footer.append(btn(tr("暂存", "暫存", "Stage"), action(async () => {
            await quickActions.stageChange("add", [path]);
            if (body.isConnected) d.close();
        }), "sort-btn"));
    }
    if (canReveal()) footer.append(btn(tr("定位", "定位", "Reveal"), action(async () => {
        await reveal(path);
        if (body.isConnected) d.close();
    }), "sort-btn"));
    try {
        const result = await call("quicklook", { path });
        if (!d.open || !body.isConnected) return;
        body.replaceChildren(el("div", "caption mono", path), el("p", "caption",
            [result.isDirectory ? null : bytes(result.sizeBytes), new Date(result.modifiedUtc).toLocaleString()].filter(Boolean).join(" · ")));
        if (result.png) {
            const image = el("img", "quicklook-image");
            image.alt = result.name;
            image.src = "data:image/png;base64," + result.png;
            body.append(image);
        } else if (result.text != null) body.append(el("pre", "preview-text", result.text));
        if (result.message) body.append(el("p", "hint", backendText(result.message)));
    } catch (error) {
        if (!d.open || !body.isConnected) return;
        const alert = el("p", "hint alert-msg", backendText(error.message));
        alert.setAttribute("role", "alert");
        body.replaceChildren(el("div", "caption mono", path), alert);
    }
}

export function storagePanel(state, canvas, navigate) {
    const growth = state.tab === "growth";
    const key = JSON.stringify([state.sessionId, state.viewId, state.tab, state.path]);
    if (state.storage?.key === key || (!growth && state.storage?.previewId)) {
        canvas.append(state.storage.panel);
        return;
    }
    const panel = el("div", "sub-panel");
    const view = { key, panel, previewId: null };
    if (!state.storage?.previewId) state.storage = view;
    const root = input(state.path, tr("目录路径", "目錄路徑", "Folder path"));
    const target = input("", tr("目标目录（必须尚不存在）", "目標目錄（須尚不存在）", "New destination folder"));
    const results = el("div", "sub-panel");
    const controls = group();
    const output = (...items) => results.replaceChildren(...items);
    const run = (label, fn) => btn(label, action(fn), "sort-btn");
    const folder = () => root.value.trim();
    let generation = 0;
    for (const field of [root, target]) field.oninput = () => { generation++; output(); };
    async function display(fetch, render) {
        const ticket = ++generation;
        output(el("span", "hint", tr("正在读取…", "正在讀取…", "Loading…")));
        try {
            const data = await fetch();
            if (ticket === generation && (panel.isConnected || state.storage === view)) render(data);
        } catch (error) {
            if (ticket !== generation) return;
            const alert = el("p", "hint alert-msg", backendText(error.message));
            alert.setAttribute("role", "alert");
            output(alert);
        }
    }
    if (growth) {
        const choices = select([], "", tr("比较基线", "比較基線", "Baseline"));
        async function list() {
            const path = folder();
            const data = await call("space_growth", { action: "list", path });
            if (path !== folder() || !panel.isConnected) return;
            choices.replaceChildren(...data.snapshots.map(s => new Option(new Date(s.capturedAt).toLocaleString() + " · " + bytes(s.totalBytes), s.id)));
        }
        root.onchange = () => list().catch(e => toast(e.message));
        controls.append(run(tr("保存基线", "儲存基線", "Save baseline"), () => display(
            () => call("space_growth", { action: "capture", path: folder() }), r => {
                output(el("strong", "", tr("基线已保存", "基線已儲存", "Baseline saved") + " · " + bytes(r.baseline.totalBytes)));
                void list().catch(e => toast(e.message));
            })), choices, run(tr("比较增长", "比較增長", "Compare growth"), () => display(
            () => call("space_growth", { action: "compare", path: folder(), baselineId: choices.value || undefined }), r => {
                const signed = n => (n >= 0 ? "+" : "−") + bytes(Math.abs(n));
                output(el("strong", "", signed(r.netDeltaBytes)), el("small", "caption", backendText(r.scopeWarning)));
                const max = Math.max(1, ...r.items.map(i => Math.abs(i.deltaBytes)));
                for (const i of r.items) {
                    const meter = el("meter"); meter.max = max; meter.value = Math.abs(i.deltaBytes); meter.title = signed(i.deltaBytes);
                    const link = run(i.relativePath || i.name, () => navigate(i.fullPath));
                    link.disabled = i.isRemoved;
                    results.append(el("div", "across", link, meter, signed(i.deltaBytes)));
                }
            })));
        queueMicrotask(() => { if (folder()) void list().catch(e => toast(e.message)); });
    } else {
        let expiryTimer;
        function pending(id) {
            clearTimeout(expiryTimer);
            view.previewId = id;
            root.disabled = target.disabled = !!id;
            controls.querySelectorAll("button").forEach(b => b.disabled = !!id);
            if (!id && state.storage === view && (state.module !== "space" || state.tab !== "migrate")) state.storage = null;
        }
        async function review(args) {
            if (view.previewId) return;
            pending("checking");
            await display(() => call("folder_migrate", { ...args, confirmed: false }), r => {
                pending(r.previewId || null);
                if (r.previewId && r.expiresAt) {
                    expiryTimer = setTimeout(() => {
                        if (view.previewId !== r.previewId) return;
                        pending(null);
                        output(el("p", "hint", tr("预检已过期，请重新核对。", "預檢已過期，請重新核對。", "Preview expired. Review again.")));
                    }, Math.max(0, Date.parse(r.expiresAt) - Date.now()));
                }
                const cancel = run(tr("取消", "取消", "Cancel"), async () => {
                    yes.disabled = true;
                    try {
                        if (r.previewId) await call("cancel_review", { id: r.previewId });
                        pending(null);
                        output();
                    } finally { yes.disabled = !r.requiresConfirmation; }
                });
                const yes = run(tr("确认执行", "確認執行", "Confirm"), async () => {
                    if (!r.previewId || view.previewId !== r.previewId) return;
                    clearTimeout(expiryTimer);
                    cancel.disabled = true;
                    await display(() => call("folder_migrate", { ...args, previewId: r.previewId, confirmed: true }),
                        receipt => output(el("strong", "", backendText(receipt.message))));
                    pending(null);
                });
                yes.disabled = !r.requiresConfirmation;
                output(el("strong", "", args.action === "restore" ? tr("迁回原位置", "遷回原位置", "Restore to original location") :
                    tr("迁移并建立 NTFS 联接", "遷移並建立 NTFS 聯接", "Move and create NTFS junction")),
                    el("p", "mono", args.action === "restore" ? r.target + " → " + r.source : r.source + " → " + r.target),
                    el("p", "caption", bytes(r.plan?.totalBytes ?? r.record?.totalBytes)),
                    ...(r.plan?.warnings || []).map(w => el("p", "hint", backendText(w))), group(cancel, yes));
            });
            if (view.previewId === "checking") pending(null);
        }
        controls.append(run(tr("迁移预检", "遷移預檢", "Preview migration"), () => review({ action: "migrate", source: folder(), target: target.value.trim() })),
            run(tr("迁移记录", "遷移記錄", "Migration ledger"), () => display(() => call("folder_migrate", { action: "list" }), data => {
                output(...data.records.map(({record, health}) => el("div", "clean-card", record.sourcePath + " → " + record.targetPath,
                    el("span", "caption", backendText(health)), run(tr("核对迁回", "核對遷回", "Preview restore"), () => review({ action: "restore", recordId: record.id })))));
                if (!data.records.length) output(el("p", "hint", tr("没有迁移记录", "沒有遷移記錄", "No recorded migrations")));
            })));
    }
    panel.append(root);
    if (!growth) panel.append(target);
    panel.append(controls, results);
    canvas.append(panel);
}

export function shredDialog(paths, passes, review, done) {
    const cancel = btn(tr("取消", "取消", "Cancel"), () => d.close(), "sort-btn");
    const owner = currentView();
    let executing = false;
    const yes = btn(tr("确认永久粉碎", "確認永久粉碎", "Confirm permanent shredding"), action(async () => {
        if (executing || owner !== currentView()) return;
        executing = true;
        d.close();
        const r = await executingDialog(tr("正在粉碎…", "正在粉碎…", "Shredding…"),
            () => call("shred_paths", { paths, passes, confirmed: true, previewId: review.previewId }));
        if (owner !== currentView()) return;
        await done();
        toast(r.items.map(i => i.path + " · " + backendText(i.message)).join("\n"));
    }), "danger-solid");
    yes.disabled = !review.requiresConfirmation;
    const d = dialog(tr("永久粉碎 · 无法撤销", "永久粉碎 · 無法復原", "Permanent shredding · cannot be undone"),
        el("p", "hint", tr(`覆写 ${passes} 次。SSD 磨损均衡可能保留旧数据。`, `覆寫 ${passes} 次。SSD 可能保留舊資料。`, `${passes} overwrite pass(es). SSD wear leveling may retain old data.`)),
        el("ul", "paths mono fk-scroll", review.items.map(i => el("li", "", i.path + " · " + bytes(i.bytes)))),
        ...(review.issues || []).map(i => el("p", "hint", i.path + " · " + backendText(i.message))), group(cancel, yes));
    onDialogClosed(d, yes, () => {
        if (!executing && review.previewId && owner === currentView()) void call("cancel_review", { id: review.previewId }).catch(e => toast(e.message));
    });
    cancel.focus();
}
