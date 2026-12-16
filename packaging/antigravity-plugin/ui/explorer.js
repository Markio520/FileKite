import * as host from "./bridge.js";
import { setLocale, t, backendText } from "./strings.js";
import {
    $,
    el,
    btn,
    group,
    input,
    dialog,
    tabs,
    bytes,
    formatTime,
    tr,
    action,
    toast,
    basename,
    svgIcon,
    brandIcon,
    openCtxMenu,
    closeCtxMenu,
    hideRecoveryBar,
} from "./elements.js";
import { commandDrawer, recycleDialog, attachOrCopy } from "./path-actions.js";
import { previewBatch, renderBatch } from "./batch.js";
import { releaseInactiveStorage } from "./commands.js";
import { renderCleanup, refreshCleanup } from "./cleanup.js";

import { storagePanel, configureQuicklook, quicklook, quicklookButton, shredDialog } from "./storage.js";

const state = {
    module: "space",
    tab: "tree",
    path: "",
    query: "",
    searchPath: "",
    storage: null,
    type: "all",
    page: null,
    volumes: [],
    staging: { items: [], count: 0, totalBytes: 0 },
    selected: new Set(),
    lastSelectedPath: "",
    localFilter: "",
    categoryFilter: null,
    hoveredCategory: null,
    sort: "size",
    editingPath: false,
    viewId: "",
    sessionId: "",
    batch: {
        kind: "rename",
        paths: [],
        plan: null,
        staleReason: "",
        pattern: "{date}_{name}_{n}",
        format: "",
        formatScope: "",
        conversionTargets: [],
        targetsPending: false,
        layout: "extension",
        destination: "",
        generation: 0,
    },
    cleanup: { kind: "duplicates", path: "", result: null, sequence: 0 },
};

const modules = () => [
    ["space", tr("空间", "空間", "Space"), tr("空间占用分析", "空間佔用分析", "Disk usage")],
    ["search", tr("搜索", "搜尋", "Search"), tr("全盘秒搜", "全碟搜尋", "File search")],
    ["staging", tr("暂存", "暫存", "Stage"), tr("暂存筐（跨模块中转）", "暫存區（跨模組中轉）", "Staging basket")],
    ["batch", tr("批处理", "批次", "Batch"), tr("AI 批处理计划预览", "AI 批次計畫預覽", "AI batch preview")],
    ["cleanup", tr("清理", "清理", "Clean"), tr("查重、残留与占用解锁", "查重、殘留與佔用解鎖", "Duplicates, remnants & locks")],
];

let revision = 0,
    stagingRevision = 0,
    busy = false,
    pendingInitial = false,
    received = false,
    hostReady = false,
    searchTimer;

const titlebar = $("titlebar"),
    toolbar = $("toolbar"),
    listHead = $("list-head"),
    canvas = $("canvas");

function itemTime(item) {
    return item?.modifiedUtc || item?.modified || "";
}

function volIndexState(v) {
    if (!v) return { name: false, space: false };
    const hasSplit = typeof v.spaceIndexed === "boolean" || typeof v.nameIndexed === "boolean";
    const space = hasSplit ? Boolean(v.spaceIndexed) : Boolean(v.indexed);
    const name = hasSplit ? Boolean(v.nameIndexed || v.spaceIndexed) : Boolean(v.indexed);
    return { name, space };
}

function classifyEntry(entry) {
    if (!entry) return "files";
    if (entry.isDirectory || entry.kind === "directory") return "folders";
    const name = entry.name || basename(entry.path) || "";
    const ext = name.includes(".") ? name.split(".").at(-1).toLowerCase() : "";
    if (/^(mp4|mov|mkv|avi|webm|wmv|flv|m4v|mp3|wav|flac|aac|m4a|ogg|png|jpe?g|gif|webp|bmp|tiff?|avif|heic|svg|psd|raw|ico)$/.test(ext))
        return "media";
    if (/^(pdf|txt|md|docx?|xlsx?|pptx?|csv|tsv|rtf|odt|ods|odp|json|xml|ya?ml|cs|js|mjs|ts|tsx|jsx|py|html?|css|sql|db|sqlite3?|log|ini|toml)$/.test(ext))
        return "documents";
    return "files";
}

function categoryMeta() {
    return {
        folders: { id: "folders", label: tr("文件夹", "資料夾", "Folders"), color: "var(--cat-folder)" },
        media: { id: "media", label: tr("视频与图片", "影片與圖片", "Media"), color: "var(--cat-media)" },
        documents: { id: "documents", label: tr("文档与代码", "文件與程式碼", "Documents"), color: "var(--cat-doc)" },
        files: { id: "files", label: tr("其他文件", "其他檔案", "Other files"), color: "var(--cat-img)" },
    };
}

function normalizeInitial(o) {
    clearTimeout(searchTimer);
    closeCtxMenu();
    hideRecoveryBar();
    if (document.activeElement?.id === "query") document.activeElement.blur();
    state.batch.generation++;
    const bar = $("waiting-banner");
    bar.hidden = !o.waitForSelection;
    bar.textContent = tr("等待回传选区中 · 选好后点击发送，或关闭继续对话",
        "等待回傳選區中 · 選好後點擊傳送，或關閉繼續對話", "Waiting for selection · Send your selection or close to continue the conversation.");
    if (state.sessionId !== (o?.sessionId || "")) {
        Object.assign(state.batch, { plan: null, paths: [], namesText: "", entriesText: "", renameRules: {},
            destination: "", pattern: "{date}_{name}_{n}", move: false, conflict: "number", staleReason: "" });
        state.cleanup.path = "";
        state.staging = { items: [], count: 0, totalBytes: 0 };
        stagingRevision++;
    }
    state.storage = null;
    state.viewId = o?.viewId || "";
    state.sessionId = o?.sessionId || "";
    state.module = modules().some((m) => m[0] === o.module)
        ? o.module
        : o.tab === "search" || o.query
          ? "search"
          : "space";
    state.tab = ["large", "growth", "migrate"].includes(o.tab) ? o.tab : "tree";
    state.path = o.path || "";
    state.searchPath = state.module === "search" ? state.path : "";
    state.query = o.query || "";
    state.type = "all";
    state.volumes = o.volumes || [];
    state.page = o.page || null;
    state.selected.clear();
    state.lastSelectedPath = "";
    state.localFilter = "";
    state.categoryFilter = null;
    state.hoveredCategory = null;
    state.editingPath = false;
    state.cleanup.sequence++;
    state.cleanup.result = null;
    state.cleanup.pushedPaths = null;
    if (state.module === "cleanup") {
        state.cleanup.kind = ["duplicates", "locks", "shred", "residue"].includes(o.tab) ? o.tab : "duplicates";
        state.cleanup.path = o.path || "";
    }
    if (state.module === "batch") {
        const k = o.tab === "copy" ? "organize" : o.tab;
        state.batch.kind = ["rename", "create", "convert", "organize"].includes(k) ? k : o.batchPlan?.kind || "rename";
        state.batch.paths = o.path ? [o.path] : [];
        state.batch.targetsPending = true;
        state.batch.conversionTargets = [];
        state.batch.plan = null;
        state.batch.staleReason = "";
    }
    if (o.staging?.items) state.staging = o.staging;
    if ($("drawer").open) $("drawer").close();
    toast();
}

async function loadStaging() {
    const ticket = ++stagingRevision;
    const r = await host.call("staging", { action: "list" });
    if (ticket === stagingRevision && r.items) state.staging = r;
}

async function stageChange(which, paths) {
    const token = ++stagingRevision;
    const next = await host.call("staging", { action: which, ...(paths ? { paths } : {}) });
    if (token === stagingRevision && next.items) state.staging = next;
    else await loadStaging();
    if (which !== "add") state.selected.clear();
    if (state.batch.plan && state.batch.plan.fromStaging && !state.batch.plan.executed && !state.batch.plan.undone) {
        state.batch.staleReason = "staging";
    }
    show();
    toast(tr("暂存筐", "暫存區", "Staging") + " · " + state.staging.count + " " + t("entries"));
}
const stage = (paths) => stageChange("add", paths);
configureQuicklook({ ask, stageChange });

function visiblePath() {
    return state.module === "search" ? state.searchPath : state.path;
}

function volume() {
    const path = visiblePath().toLowerCase();
    return state.volumes.find((v) => path.startsWith(v.path.toLowerCase()));
}

function defaultVolumePath() {
    return (
        state.volumes.find((v) => volIndexState(v).space)?.path ||
        state.volumes.find((v) => volIndexState(v).name)?.path ||
        state.volumes[0]?.path ||
        ""
    );
}

function jumpModule(module) {
    closeCtxMenu();
    if (module !== state.module) {
        state.batch.generation++;
        state.selected.clear();
        state.lastSelectedPath = "";
        state.localFilter = "";
        state.categoryFilter = null;
        state.hoveredCategory = null;
        state.editingPath = false;
        state.page = null;
        if (module === "search") state.searchPath = "";
        if (module === "batch") {
            state.batch.paths = [];
        }
    }
    state.module = module;
    if (!state.path && module === "space") state.path = defaultVolumePath();
    void refresh();
}

async function refresh(offset = 0, includeVolumes = false) {
    const id = ++revision;
    state.selected.clear();
    state.lastSelectedPath = "";
    busy = true;
    show();
    try {
        if (includeVolumes || (state.module === "space" && !state.volumes.length)) {
            const r = await host.call("list_volumes", {});
            if (id !== revision) return;
            state.volumes = r.volumes || [];
            if (state.module === "space" && !state.path) state.path = defaultVolumePath();
        }
        if (state.module === "space" || state.module === "search") {
            const isSearch = state.module === "search";
            let page = null;
            if (isSearch && (state.query || state.type !== "all"))
                page = await host.call("search", {
                    query: state.query,
                    path: state.searchPath || undefined,
                    type: state.type,
                    offset,
                    limit: 50,
                });
            if (!isSearch && state.path && !["growth", "migrate"].includes(state.tab))
                page = await host.call("space_browse", {
                    path: state.path,
                    large: state.tab === "large",
                    offset,
                    limit: 50,
                    ...(state.categoryFilter ? { kind: state.categoryFilter } : {}),
                });
            if (id === revision) state.page = page;
        } else if (state.module === "staging") await loadStaging();
        else if (state.module === "batch") await loadBatchStatus(true);
        else if (state.module === "cleanup") await loadStaging();
    } catch (err) {
        if (id === revision) {
            state.page = null;
            toast(err.message);
        }
    } finally {
        if (id === revision) {
            busy = false;
            show();
        }
    }
}

async function loadBatchStatus(restore) {
    const b = state.batch,
        ticket = ++b.generation;
    b.targetsPending = true;
    b.conversionTargets = [];
    show();
    try {
        const [status] = await Promise.all([
            host.call("batch_status", b.paths.length ? { paths: b.paths } : {}),
            loadStaging(),
        ]);
        if (ticket !== b.generation || state.module !== "batch") return false;
        b.conversionTargets = status.conversionTargets || [];
        const paths = b.paths.length ? b.paths : state.staging.items.map((item) => item.path);
        const scope = JSON.stringify(paths);
        if (b.formatScope !== scope || !b.conversionTargets.includes(b.format))
            b.format = b.conversionTargets.includes("webp") ? "webp" : b.conversionTargets[0] || "";
        b.formatScope = scope;
        if (restore) {
            const planned = status.inputPaths || [];
            const scopeMatches =
                paths.length > 0 &&
                planned.length === paths.length &&
                paths.every((path, index) => planned[index] === path);
            const ownReceipt = b.plan?.planId === status.planId && (status.executed || status.undone);
            if (status.planId && status.kind === b.kind && (scopeMatches || ownReceipt)) {
                b.plan = status;
                if (!status.executed && !status.undone) {
                    b.staleReason =
                        status.invalidationReason ||
                        (status.planStatus === "expired" || status.planStatus === "stale" ? status.planStatus : "");
                }
            } else if (b.plan && b.plan.kind === b.kind && !b.plan.executed && !b.plan.undone) {
                b.staleReason = b.plan.fromStaging && !scopeMatches ? "staging" : "expired";
            } else {
                b.plan = null;
                b.staleReason = "";
            }
        }
        return true;
    } finally {
        if (ticket === b.generation) {
            b.targetsPending = false;
            show();
        }
    }
}

async function setBatchKind(kind, paths) {
    const b = state.batch;
    state.module = "batch";
    state.selected.clear();
    b.kind = kind;
    b.plan = null;
    b.staleReason = "";
    if (paths) b.paths = [...paths];
    await loadBatchStatus(!paths);
}

function afterRecycle() {
    const expected = state.module === "cleanup" && state.cleanup.result;
    return async (receipt) => {
        await loadStaging();
        if (expected) await refreshCleanup(state, show, expected, receipt);
        else if (state.module === "staging" || state.module === "batch") show();
        else await refresh(state.page?.offset || 0, true);
    };
}

async function recycle(paths) {
    const residue = state.module === "cleanup" && state.cleanup.kind === "residue" ? state.cleanup.result : null;
    return recycleDialog(paths, afterRecycle(), null, residue ? "clean_residue" : "recycle_paths", residue ? { scanId: residue.scanId } : {});
}

function openAsk(paths) {
    commandDrawer(
        state.module,
        paths,
        (kind, selected) => setBatchKind(kind, selected),
        state.batch.plan,
        { viewId: state.viewId, sessionId: state.sessionId },
    );
}

function ask(label, pathsOrFn, style = "ask-pill", ariaLabel = "") {
    if (!host.canSend()) return null;
    const b = btn(
        "",
        (ev) => {
            ev?.stopPropagation();
            const resolved = typeof pathsOrFn === "function" ? pathsOrFn() : pathsOrFn;
            openAsk(resolved || []);
        },
        style,
    );
    b.append(svgIcon("spark", 12, 2), el("span", "", label));
    if (ariaLabel) {
        b.setAttribute("aria-label", ariaLabel);
        b.title = label;
    }
    return b;
}

function visibleEntries() {
    const raw = state.module === "staging" ? state.staging.items || [] : state.page?.entries || [];
    let list = [...raw];
    if (state.module === "space" && state.categoryFilter && state.page?.kind !== state.categoryFilter) {
        list = list.filter((item) => classifyEntry(item) === state.categoryFilter);
    }
    const filter = state.localFilter.trim().toLowerCase();
    if (filter) {
        list = list.filter((item) => {
            const name = (item.name || basename(item.path) || "").toLowerCase();
            const path = (item.path || "").toLowerCase();
            return name.includes(filter) || path.includes(filter);
        });
    }
    if (state.sort === "time") {
        // P2: Support both modifiedUtc (staging) and modified (space/search).
        list.sort((a, b) => (Date.parse(itemTime(b)) || 0) - (Date.parse(itemTime(a)) || 0));
    } else if (state.sort === "name") {
        list.sort((a, b) =>
            (a.name || basename(a.path)).localeCompare(b.name || basename(b.path), undefined, {
                numeric: true,
                sensitivity: "base",
            }),
        );
    } else if (state.sort === "size" && state.module !== "space") {
        list.sort((a, b) => (b.sizeBytes || -1) - (a.sizeBytes || -1));
    }
    return list;
}

function cycleSort() {
    const order = ["size", "time", "name"];
    state.sort = order[(order.indexOf(state.sort) + 1) % order.length];
    show();
}

function sortLabel() {
    if (state.sort === "time") return tr("时间 ↓", "時間 ↓", "Time ↓");
    if (state.sort === "name") return tr("名称 ↑", "名稱 ↑", "Name ↑");
    return tr("大小 ↓", "大小 ↓", "Size ↓");
}

function applySelectionPaths(paths, notifyCap = true) {
    state.selected.clear();
    const capped = paths.slice(0, 10);
    for (const p of capped) state.selected.add(p);
    if (notifyCap && paths.length > 10)
        toast(tr("已选前 10 项（单批安全上限）", "已選前 10 項（單批安全上限）", "Selected first 10 items (batch limit)"));
    show();
}

function selectAllVisible() {
    const entries = visibleEntries();
    if (!entries.length) return;
    const paths = entries.map((e) => e.path);
    const allChosen =
        paths.slice(0, 10).every((p) => state.selected.has(p)) &&
        state.selected.size >= Math.min(10, paths.length);
    if (allChosen) {
        state.selected.clear();
        state.lastSelectedPath = "";
        show();
    } else {
        applySelectionPaths(paths, true);
    }
}

async function copySelectedPaths() {
    const paths = [...state.selected];
    if (!paths.length) return;
    await host.copy(paths.join("\n"));
    toast(tr(`已复制 ${paths.length} 条路径`, `已複製 ${paths.length} 條路徑`, `Copied ${paths.length} path(s)`));
}

function choose(path, checked, control, shiftKey = false) {
    if (shiftKey && state.lastSelectedPath) {
        const list = visibleEntries().map((e) => e.path);
        const from = list.indexOf(state.lastSelectedPath);
        const to = list.indexOf(path);
        if (from >= 0 && to >= 0) {
            const [lo, hi] = from < to ? [from, to] : [to, from];
            let capped = false;
            for (let i = lo; i <= hi; i++) {
                if (checked) {
                    if (state.selected.size >= 10 && !state.selected.has(list[i])) {
                        capped = true;
                        break;
                    }
                    state.selected.add(list[i]);
                } else {
                    state.selected.delete(list[i]);
                }
            }
            state.lastSelectedPath = path;
            show();
            if (capped) toast(t("limit"));
            return;
        }
    }
    if (checked && state.selected.size >= 10) {
        if (control && "checked" in control) control.checked = false;
        toast(t("limit"));
        return;
    }
    if (checked) state.selected.add(path);
    else state.selected.delete(path);
    state.lastSelectedPath = path;
    show();
}

function selection() {
    const island = $("selection");
    const paths = [...state.selected];
    const recoveryOpen = $("recovery-bar")?.classList.contains("show");
    if (!paths.length || recoveryOpen) {
        island.classList.remove("show");
        return;
    }
    const items = [
        el("span", "island-count", `${tr("已选", "已選", "Selected")} ${paths.length} ${tr("项", "項", "")}`.trim()),
        el("span", "island-sep"),
    ];
    const askBtn = ask(tr("问 AI", "問 AI", "Ask AI"), paths, "island-btn primary", tr("AI 指令 ▾", "AI 指令 ▾", "AI ▾"));
    if (askBtn) items.push(askBtn);

    if (state.module === "staging") {
        items.push(
            btn(
                tr("移出", "移出", "Remove"),
                action(() => stageChange("remove", paths)),
                "island-btn",
            ),
        );
    } else {
        items.push(
            btn(
                tr("暂存", "暫存", "Stage"),
                action(() => stage(paths)),
                "island-btn",
            ),
        );
    }
    items.push(
        btn(
            tr("复制路径", "複製路徑", "Copy"),
            action(() => copySelectedPaths()),
            "island-btn",
            "Ctrl+C",
        ),
    );
    if (state.module !== "staging") {
        items.push(
            btn(
                tr("回收", "回收", "Recycle"),
                action(() => recycle(paths)),
                "island-btn danger",
                "Delete",
            ),
        );
    }
    const clearBtn = btn(
        "",
        () => {
            state.selected.clear();
            state.lastSelectedPath = "";
            show();
        },
        "island-btn island-close",
        t("clear") + " (Esc)",
    );
    clearBtn.append(svgIcon("close", 13));
    items.push(clearBtn);

    island.replaceChildren(...items);
    island.classList.add("show");
}

function renderTitlebar() {
    const shell = host.shellState;
    const isWindow = host.windowMode;
    titlebar.classList.toggle("embedded", !isWindow);

    const brandTitle = tr("纸鸢 · AI 工作台", "紙鳶 · AI 工作台", "FileKite AI Workbench");
    document.title = brandTitle;

    const brand = el(
        "div",
        "brand",
        brandIcon(shell.appIcon, shell.hasAppIcon),
        el("span", "brand-name", brandTitle),
    );

    const clientLabel = shell.clientName || (isWindow ? tr("本地窗口", "本機視窗", "Local Window") : "MCP Apps");
    const connPill = el("span", "conn-pill", el("i", "conn-dot"), el("span", "conn-label", clientLabel));
    connPill.title = shell.profile
        ? `${tr("已连接", "已連線", "Connected")}: ${clientLabel}\n${tr("资料目录", "資料目錄", "Profile")}: ${shell.profile}`
        : `${tr("已连接", "已連線", "Connected")}: ${clientLabel}`;
    brand.append(connPill);

    // P1: Display connected profile/data directory indicator cleanly (highlight when custom/isolated profile).
    if (shell.profile) {
        const shortProfile = basename(shell.profile);
        const profilePill = el(
            "span",
            "profile-pill" + (shell.profileMismatch ? " mismatch" : ""),
            svgIcon("profile", 11.5),
            el("span", "truncate", shortProfile),
        );
        profilePill.title =
            `${tr("连接资料目录", "連線資料目錄", "Connected profile directory")}: ${shell.profile}` +
            (shell.profileMismatch
                ? "\n" + tr("提示：当前使用独立资料目录（与桌面端默认目录不同）", "提示：目前使用獨立資料目錄", "Note: Using an isolated profile directory")
                : "");
        brand.append(profilePill);
    }

    const spacer = el("div", "title-spacer");

    // P1: Distinguish spaceIndexed vs nameIndexed vs unindexed cleanly.
    let indexChip = null;
    const v = volume();
    if (state.module === "space" && v) {
        const idx = volIndexState(v);
        if (idx.space) {
            indexChip = el(
                "span",
                "index-chip ok",
                el("i", "idx-dot"),
                el("span", "", `${t("indexed")} ${(v.entryCount || 0).toLocaleString()}`),
            );
            indexChip.title =
                tr("名称与空间索引已就绪", "名稱與空間索引已就緒", "Name & space index ready") +
                (v.updated ? " · " + formatTime(v.updated) : "");
        } else if (idx.name) {
            indexChip = el(
                "span",
                "index-chip partial",
                el("i", "idx-dot"),
                el("span", "", tr("仅名称索引", "僅名稱索引", "Name index only")),
            );
            indexChip.title = tr(
                "支持全盘秒搜文件名；目录总体积与大文件排行需在纸鸢建立完整空间索引",
                "支援全碟秒搜檔名；目錄總體積與大檔案排行需在紙鳶建立完整空間索引",
                "Fast filename search is ready; folder sizes and large files need a full space index.",
            );
        } else {
            indexChip = el("span", "index-chip none", el("i", "idx-dot"), el("span", "", t("notIndexed")));
            indexChip.title = t("needsIndex");
        }
    }

    const actions = el("div", "win-actions");
    if (isWindow) {
        const pinBtn = btn(
            "",
            () => host.windowAction("pin"),
            "win-icon-btn" + (shell.pinned ? " pinned" : ""),
            shell.pinned
                ? tr("取消窗口置顶", "取消視窗置頂", "Unpin window")
                : tr("固定窗口置顶", "固定視窗置頂", "Pin window on top"),
        );
        pinBtn.id = "pin-btn";
        pinBtn.setAttribute("aria-pressed", String(Boolean(shell.pinned)));
        pinBtn.append(svgIcon("pin", 14));
        actions.append(pinBtn);
    }

    const isDark = document.documentElement.dataset.theme === "dark";
    const themeBtn = btn(
        "",
        () => {
            const next = host.toggleTheme();
            renderTitlebar();
            toast(
                next === "dark"
                    ? tr("已切换至深色外观", "已切換至深色外觀", "Switched to dark theme")
                    : tr("已切换至浅色外观", "已切換至淺色外觀", "Switched to light theme"),
            );
        },
        "win-icon-btn",
        isDark
            ? tr("切换至浅色外观", "切換至淺色外觀", "Switch to light theme")
            : tr("切换至深色外观", "切換至深色外觀", "Switch to dark theme"),
    );
    themeBtn.id = "theme-toggle";
    themeBtn.append(svgIcon(isDark ? "sun" : "moon", 14));
    actions.append(themeBtn);

    if (isWindow) {
        const minBtn = btn(
            "",
            () => host.windowAction("minimize"),
            "win-icon-btn",
            tr("最小化", "最小化", "Minimize"),
        );
        minBtn.id = "min-btn";
        minBtn.append(svgIcon("minimize", 13, 1.7));

        const maxBtn = btn("", () => host.windowAction("toggleMaximize"), "win-icon-btn",
            shell.maximized ? tr("还原", "還原", "Restore") : tr("最大化", "最大化", "Maximize"));
        maxBtn.id = "max-btn";
        maxBtn.append(svgIcon(shell.maximized ? "restore" : "maximize", 13, 1.7));

        const closeBtn = btn(
            "",
            () => host.windowAction("close"),
            "win-icon-btn close",
            tr("关闭", "關閉", "Close"),
        );
        closeBtn.id = "close-btn";
        closeBtn.append(svgIcon("close", 13, 1.7));

        actions.append(el("div", "title-sep"), minBtn, maxBtn, closeBtn);
    }

    titlebar.replaceChildren(...[brand, spacer, indexChip, actions].filter(Boolean));
}

function renderRail() {
    const rail = $("rail");
    rail.setAttribute("aria-label", tr("工作台模块", "工作台模組", "Workbench modules"));
    rail.replaceChildren(
        ...modules().map(([key, label, title]) => {
            const b = btn("", () => jumpModule(key), "rail-item" + (state.module === key ? " active" : ""), title);
            b.append(svgIcon(key, 16), el("span", "", label));
            if (key === state.module) b.setAttribute("aria-current", "page");
            if (key === "staging" && state.staging.count) {
                b.append(el("span", "rail-badge", String(state.staging.count)));
            }
            return b;
        }),
    );
}

function openRowContextMenu(x, y, entry, rowEl) {
    const path = entry.path;
    const isStaging = state.module === "staging";
    const items = [
        {
            icon: "spark",
            label: tr("向 AI 提问 / 发指令…", "向 AI 提問 / 發指令…", "Ask AI about this…"),
            onClick: () => openAsk([path]),
        },
        "---",
        isStaging
            ? {
                  icon: "close",
                  label: tr("移出暂存筐", "移出暫存區", "Remove from staging"),
                  onClick: () => stageChange("remove", [path]),
              }
            : {
                  icon: "stage",
                  label: tr("加入暂存筐", "加入暫存區", "Add to staging"),
                  onClick: () => stage([path]),
              },
    ];
    if (host.canAttach()) {
        items.push({
            icon: "attach",
            label: t("attach"),
            onClick: () => attachOrCopy(entry),
        });
    }
    items.push({
        icon: "copy",
        label: tr("复制完整路径", "複製完整路徑", "Copy full path"),
        onClick: async () => {
            await host.copy(path);
            toast(tr("已复制路径", "已複製路徑", "Path copied"));
        },
    });
    if (host.canReveal()) {
        items.push({
            icon: "reveal",
            label: tr("在资源管理器中定位", "在檔案總管中定位", "Reveal in Explorer"),
            onClick: async () => {
                await host.reveal(path);
                toast(tr("已在资源管理器中定位", "已在檔案總管中定位", "Revealed in Explorer"));
            },
        });
    }
    if (!isStaging) {
        items.push("---", {
            icon: entry.protected ? "lock" : "trash",
            label: entry.protected
                ? tr("受保护项（不可回收）", "受保護項（不可回收）", "Protected (cannot recycle)")
                : tr("移入系统回收站…", "移至資源回收筒…", "Move to Recycle Bin…"),
            danger: !entry.protected,
            disabled: Boolean(entry.protected),
            onClick: () => recycle([path]),
        });
    }
    openCtxMenu(x, y, items, rowEl);
}

let rowPath = "";
function activateRow(row) {
    const previous = canvas.querySelector('.file-row[tabindex="0"]');
    if (previous && previous !== row) previous.tabIndex = -1;
    row.tabIndex = 0;
    rowPath = row.dataset.path;
}

function drawRow(e, scale) {
    const path = e.path,
        name = e.name || basename(path),
        folder = e.isDirectory || e.kind === "directory",
        chosen = state.selected.has(path),
        isSys = Boolean(e.protected);

    const row = el("div", "file-row" + (chosen ? " selected" : ""));

    row.dataset.path = path;
    row.tabIndex = -1;
    row.addEventListener("focusin", () => activateRow(row));
    row.onkeydown = (event) => {
        if (event.target !== row || event.isComposing || event.altKey || event.ctrlKey || event.metaKey) return;
        if (event.key === "ArrowUp" || event.key === "ArrowDown") {
            event.preventDefault();
            const next = event.key === "ArrowUp" ? row.previousElementSibling : row.nextElementSibling;
            if (next?.classList.contains("file-row")) next.focus();
        } else if (event.key === "Enter") {
            event.preventDefault();
            if (event.repeat) return;
            if (folder) row.ondblclick(event);
            else void quicklook(path).catch(error => toast(error.message));
        }
    };
    const chk = el("span", "chk", chosen ? svgIcon("check", 10, 2.4) : null);
    const chkWrap = el("div", "chk-wrap", chk);
    chkWrap.onclick = (ev) => {
        ev.stopPropagation();
        activateRow(row);
        choose(path, !chosen, null, ev.shiftKey);
    };

    const iconWrap = el(
        "span",
        "file-ic" + (folder ? " folder" : "") + (isSys ? " sys" : ""),
        svgIcon(folder ? "folder" : "file", 15),
    );

    const nameEl = el("span", "file-name", name);
    nameEl.title = path;
    const tagText = isSys
        ? tr("受保护", "受保護", "SYS")
        : e.partial
          ? t("partial")
          : "";
    const nameLine = el(
        "div",
        "file-name-line",
        nameEl,
        tagText ? el("span", "mini-tag" + (isSys ? " sys" : ""), tagText) : null,
    );

    const metaWrap = el("div", "file-meta", nameLine);
    if (state.module !== "space") {
        const sub = el("div", "file-sub mono", path);
        sub.title = path;
        metaWrap.append(sub);
        if (e.snippet) metaWrap.append(el("span", "file-sub", e.snippet));
    }

    const fileMain = el("div", "file-main", iconWrap, metaWrap);

    const sizeCell = el("div", "file-size-cell");
    if (state.module === "space" && Number.isFinite(e.sizeBytes) && scale > 0) {
        const fill = el("i");
        fill.style.width = Math.max(2, Math.min(100, (100 * e.sizeBytes) / scale)) + "%";
        sizeCell.append(el("span", "size-bar", fill));
    }
    sizeCell.append(el("span", "size-val", bytes(e.sizeBytes)));

    // P2: Read modifiedUtc || modified for Staging & Space & Search.
    const dateCell = el("div", "file-date", formatTime(itemTime(e)) || "—");

    const askBtn = ask(tr("问 AI", "問 AI", "Ask AI"), [path], "ask-pill", tr("AI 指令 ▾", "AI 指令 ▾", "AI ▾"));
    const moreBtn = btn(
        "",
        (ev) => {
            ev.stopPropagation();
            const rect = moreBtn.getBoundingClientRect();
            openRowContextMenu(rect.right - 176, rect.bottom + 4, e, row);
        },
        "more-btn",
        tr("更多操作", "更多操作", "More actions"),
    );
    moreBtn.append(svgIcon("dots", 14));
    const hoverActs = el("div", "hover-acts", quicklookButton(path), askBtn, moreBtn);

    row.onclick = (ev) => {
        if (ev.target.closest("button")) return;
        activateRow(row);
        choose(path, !chosen, null, ev.shiftKey);
    };
    if (folder) {
        row.ondblclick = (ev) => {
            if (ev.target.closest("button")) return;
            state.module = "space";
            state.tab = "tree";
            state.path = path;
            state.categoryFilter = null;
            state.editingPath = false;
            void refresh();
        };
    }
    row.oncontextmenu = (ev) => {
        ev.preventDefault();
        openRowContextMenu(ev.clientX, ev.clientY, e, row);
    };

    row.append(chkWrap, fileMain, sizeCell, dateCell, hoverActs);
    return row;
}

function applyCapHoverVisuals(container) {
    const focus = state.hoveredCategory || state.categoryFilter;
    container.querySelectorAll("[data-cap]").forEach((node) => {
        if (node.classList.contains("static")) return;
        const id = node.dataset.cap;
        const active = id === state.categoryFilter || id === state.hoveredCategory;
        const dim = Boolean(focus && id !== focus);
        node.classList.toggle("active", active);
        node.classList.toggle("dim", dim);
    });
}

function buildCapacityBar(v) {
    const page = state.page;
    const entries = page?.entries || [];
    const meta = categoryMeta();
    const serverCats = Array.isArray(page?.categories) && page.categories.length
        ? page.categories
        : Array.isArray(v.categories) && v.categories.length
          ? v.categories
          : null;

    const sums = { folders: 0, media: 0, documents: 0, files: 0 };
    let listedTotal = 0;

    if (serverCats) {
        for (const c of serverCats) {
            const key = c.kind === "other" ? "files" : c.kind;
            if (key in sums && Number.isFinite(c.bytes) && c.bytes > 0) {
                sums[key] += c.bytes;
                listedTotal += c.bytes;
            }
        }
    } else {
        for (const entry of entries) {
            if (!Number.isFinite(entry.sizeBytes) || entry.sizeBytes <= 0) continue;
            const cat = classifyEntry(entry);
            sums[cat] = (sums[cat] || 0) + entry.sizeBytes;
            listedTotal += entry.sizeBytes;
        }
    }

    const totalBytes = Math.max(v.totalBytes || 0, v.usedBytes || 0, listedTotal, 1);
    const usedBytes = Math.max(v.usedBytes || 0, listedTotal);
    const freeBytes = Math.max(0, v.freeBytes ?? (totalBytes - usedBytes));
    const layerAttributed = Math.min(usedBytes, Math.max(listedTotal, page?.attributedBytes || 0));
    const otherUsed = Math.max(0, usedBytes - listedTotal);

    const segments = [];
    for (const id of ["folders", "media", "documents", "files"]) {
        if (sums[id] > 0) {
            segments.push({
                id,
                label: meta[id].label,
                bytes: sums[id],
                color: meta[id].color,
                static: false,
            });
        }
    }
    if (otherUsed > 0 && segments.length > 0) {
        segments.push({
            id: "otherUsed",
            label: tr("其他已用", "其他已用", "Other used"),
            bytes: otherUsed,
            color: "var(--border-strong)",
            static: true,
        });
    } else if (segments.length === 0 && usedBytes > 0) {
        segments.push({
            id: "used",
            label: t("used"),
            bytes: usedBytes,
            color: "var(--cat-doc)",
            static: true,
        });
    }
    if (freeBytes > 0) {
        segments.push({
            id: "free",
            label: t("free"),
            bytes: freeBytes,
            color: "var(--field-bg)",
            static: true,
        });
    }

    const wrap = el("div", "cap-wrap");
    const strip = el("div", "cap-strip");
    const legend = el("div", "cap-legend");

    const toggleCategory = (catId) => {
        if (state.categoryFilter === catId) {
            state.categoryFilter = null;
            state.hoveredCategory = null;
            void refresh(0, false);
            return;
        }
        state.categoryFilter = catId;
        state.hoveredCategory = null;
        state.selected.clear();
        if (catId === "folders") {
            state.tab = "tree";
        } else if (state.tab !== "large" && volIndexState(v).space) {
            state.tab = "large";
        }
        void refresh(0, false);
    };

    for (const seg of segments) {
        const weight = Math.max(0.015, seg.bytes / totalBytes);
        const segBtn = document.createElement("button");
        segBtn.type = "button";
        segBtn.className = "cap-seg" + (seg.static ? " static" : "");
        segBtn.dataset.cap = seg.id;
        segBtn.style.flexGrow = String(weight);
        segBtn.style.flexBasis = "0";
        segBtn.style.background = seg.color;
        segBtn.title = `${seg.label} · ${bytes(seg.bytes)}${seg.static ? "" : tr(" · 点击筛选该分类大文件", " · 點擊篩選該分類大檔案", " · Click to filter large files")}`;

        const dot = el("span", "leg-dot");
        dot.style.background = seg.color;
        const legBtn = document.createElement("button");
        legBtn.type = "button";
        legBtn.className = "leg-item" + (seg.static ? " static" : "");
        legBtn.dataset.cap = seg.id;
        legBtn.title = segBtn.title;
        legBtn.append(dot, el("span", "", `${seg.label} ${bytes(seg.bytes)}`));

        if (!seg.static) {
            for (const target of [segBtn, legBtn]) {
                target.onmouseenter = () => {
                    state.hoveredCategory = seg.id;
                    applyCapHoverVisuals(wrap);
                };
                target.onmouseleave = () => {
                    state.hoveredCategory = null;
                    applyCapHoverVisuals(wrap);
                };
                target.onclick = () => toggleCategory(seg.id);
            }
        } else {
            segBtn.tabIndex = -1;
            legBtn.tabIndex = -1;
        }

        strip.append(segBtn);
        legend.append(legBtn);
    }

    if (state.categoryFilter && meta[state.categoryFilter]) {
        const clearBtn = btn(
            `${tr("已筛选", "已篩選", "Filtered")}：${meta[state.categoryFilter].label} ✕`,
            () => {
                state.categoryFilter = null;
                void refresh(0, false);
            },
            "leg-clear",
        );
        legend.append(clearBtn);
    } else if (layerAttributed > 0 && page?.attributedBytes) {
        legend.append(
            el("span", "leg-meta", `${t("attributed")} ${bytes(page.attributedBytes)}`),
        );
    }

    wrap.append(strip, legend);
    applyCapHoverVisuals(wrap);
    return wrap;
}

function buildFilterBox() {
    const field = input(state.localFilter, tr("筛选当前页…", "篩選目前頁…", "Filter page…"));
    field.id = "local-filter";
    field.type = "search";
    field.className = "filter-input";
    field.oninput = () => {
        state.localFilter = field.value;
        show();
    };
    return el("div", "filter-box", svgIcon("search", 12, 2), field);
}

function drawSpace() {
    const v = volume();
    const volGroup = el(
        "div",
        "vol-group",
        state.volumes.map((item) => {
            const idx = volIndexState(item);
            const drive = item.path.replace(/\\$/, "");
            const volLabel = item.label ? `${drive} ${item.label}` : drive;
            const control = btn(
                "",
                () => {
                    state.path = item.path;
                    state.categoryFilter = null;
                    state.hoveredCategory = null;
                    state.editingPath = false;
                    void refresh();
                },
                "vol-pill" + (item === v ? " active" : ""),
            );
            control.append(
                el("span", "", volLabel),
                el("span", "pct", `${bytes(item.usedBytes)} / ${bytes(item.totalBytes)}`),
            );
            if (idx.name && !idx.space) {
                control.append(el("span", "vol-tag", tr("仅搜", "僅搜", "Search")));
            }
            const statusText = idx.space
                ? t("indexed")
                : idx.name
                  ? tr("仅名称索引（无空间统计）", "僅名稱索引（無空間統計）", "Name index only (no space stats)")
                  : t("notIndexed");
            control.title = [item.path, item.label, `${bytes(item.freeBytes)} ${t("free")}`, statusText]
                .filter(Boolean)
                .join(" · ");
            return control;
        }),
    );

    const viewTabs = tabs(
        [
            ["tree", tr("目录树", "目錄樹", "Folders")],
            ["large", t("large")],
            ["growth", tr("增长", "增長", "Growth")],
            ["migrate", tr("迁移", "遷移", "Migrate")],
        ],
        state.tab,
        (k) => {
            state.tab = k;
            if (k === "tree") state.categoryFilter = null;
            void refresh();
        },
    );

    toolbar.append(el("div", "top-row", volGroup, viewTabs));
    if (v) toolbar.append(buildCapacityBar(v));
    if (["growth", "migrate"].includes(state.tab)) {
        storagePanel(state, canvas, path => { state.path = path; state.tab = "tree"; void refresh(); });
        return;
    }

    if (state.editingPath) {
        const pathBox = input(
            state.path,
            tr("输入或粘贴目录路径并回车…", "輸入或貼上目錄路徑並按 Enter…", "Paste a folder path and press Enter…"),
            () => {
                const raw = pathBox.value.trim().replace(/^["']+|["']+$/g, "");
                state.editingPath = false;
                if (raw) {
                    state.path = raw;
                    state.categoryFilter = null;
                    void refresh();
                } else show();
            },
        );
        pathBox.id = "path-input";
        pathBox.className = "cleanup-input mono";
        pathBox.onkeydown = (ev) => {
            if (ev.key === "Escape") {
                ev.stopPropagation();
                state.editingPath = false;
                show();
            }
        };
        const goBtn = btn(
            tr("前往", "前往", "Go"),
            () => {
                const raw = pathBox.value.trim().replace(/^["']+|["']+$/g, "");
                state.editingPath = false;
                if (raw) {
                    state.path = raw;
                    state.categoryFilter = null;
                    void refresh();
                } else show();
            },
            "cmd-send",
        );
        const cancelBtn = btn(
            "",
            () => {
                state.editingPath = false;
                show();
            },
            "btn-ghost-ic",
            tr("取消", "取消", "Cancel"),
        );
        cancelBtn.append(svgIcon("close", 13));
        toolbar.append(el("div", "nav-bar", pathBox, goBtn, cancelBtn));
        setTimeout(() => {
            pathBox.focus();
            pathBox.select();
        }, 0);
        return;
    }

    const trail = state.page?.breadcrumbs || [];
    const upBtn = btn(
        "",
        () => {
            if (trail.length < 2) return;
            state.path = trail.at(-2).path;
            state.categoryFilter = null;
            void refresh();
        },
        "btn-ghost-ic",
        t("up"),
    );
    upBtn.disabled = trail.length < 2;
    upBtn.append(svgIcon("chevronLeft", 14, 1.9));

    const crumbs = el("div", "crumbs");
    const visibleTrail =
        trail.length > 4
            ? [trail[0], { ellipsis: true, path: trail[trail.length - 3].path }, trail[trail.length - 2], trail[trail.length - 1]]
            : trail;
    visibleTrail.forEach((c, i) => {
        if (i) crumbs.append(el("span", "crumb-sep", "›"));
        if (c.ellipsis) {
            const dots = btn(
                "…",
                () => {
                    state.path = c.path;
                    state.categoryFilter = null;
                    void refresh();
                },
                "crumb",
                c.path,
            );
            crumbs.append(dots);
            return;
        }
        const cb = btn(
            c.name,
            () => {
                state.path = c.path;
                state.categoryFilter = null;
                void refresh();
            },
            "crumb" + (i === visibleTrail.length - 1 ? " current" : ""),
            c.path,
        );
        crumbs.append(cb);
    });
    if (!trail.length && state.path) crumbs.append(el("span", "crumb current", state.path));

    const editBtn = btn(
        "",
        () => {
            state.editingPath = true;
            show();
        },
        "btn-ghost-ic",
        tr("输入路径 (Ctrl+L)", "輸入路徑 (Ctrl+L)", "Edit path (Ctrl+L)"),
    );
    editBtn.append(svgIcon("edit", 12.5));

    const sortBtn = btn(
        sortLabel(),
        cycleSort,
        "sort-btn",
        tr("切换排序（大小 / 时间 / 名称）", "切換排序（大小 / 時間 / 名稱）", "Cycle sort (size / time / name)"),
    );

    const refreshBtn = btn(
        "",
        () => refresh(0, true),
        "btn-ghost-ic",
        tr("刷新当前目录 (F5)", "重新整理目前目錄 (F5)", "Refresh (F5)"),
    );
    refreshBtn.disabled = busy || !host.available();
    refreshBtn.append(svgIcon("refresh", 13.5, 1.9));

    toolbar.append(el("div", "nav-bar", upBtn, crumbs, editBtn, buildFilterBox(), sortBtn, refreshBtn));
}

function chooseSearchScope() {
    const label = tr("搜索目录", "搜尋資料夾", "Search folder");
    const apply = (path) => {
        state.searchPath = path.trim();
        d.close();
        void refresh();
    };
    const path = input(state.searchPath || state.path, tr("输入绝对目录路径", "輸入絕對目錄路徑", "Enter an absolute folder path"),
        () => apply(path.value));
    const d = dialog(label, path, group(
        btn(t("all"), () => apply(""), "sort-btn"),
        btn(t("find"), () => apply(path.value), "cmd-send")));
    path.focus();
    path.select();
}

function drawSearch() {
    const field = input(state.query, t("query"), () => {
        clearTimeout(searchTimer);
        run();
    });
    field.type = "search";
    field.id = "query";
    field.className = "filter-input";
    function run() {
        state.query = field.value.trim();
        void refresh();
    }
    let composing = false;
    field.oncompositionstart = () => {
        composing = true;
        clearTimeout(searchTimer);
    };
    function schedule() {
        if (!composing) {
            clearTimeout(searchTimer);
            searchTimer = setTimeout(run, 420);
        }
    }
    field.oncompositionend = () => {
        composing = false;
        schedule();
    };
    field.oninput = schedule;

    const searchBox = el("div", "filter-box search-main", svgIcon("search", 13, 2), field);
    const findBtn = btn(
        t("find"),
        () => {
            clearTimeout(searchTimer);
            run();
        },
        "sort-btn primary-soft",
    );
    const sortBtn = btn(sortLabel(), cycleSort, "sort-btn");
    toolbar.append(el("div", "nav-bar", searchBox, findBtn, sortBtn));

    const types = ["all", "documents", "images", "video", "archives", "folders", "files", "audio", "executables"];
    const typePills = el(
        "div",
        "seg-control wrap-seg",
        types.map((k) =>
            btn(
                k === "all" ? t("types_all") : t(k),
                () => {
                    state.type = k;
                    state.query = field.value.trim();
                    clearTimeout(searchTimer);
                    void refresh();
                },
                state.type === k ? "active" : "",
            ),
        ),
    );
    const scopeChip = btn(state.searchPath ? basename(state.searchPath) : t("all"), () => {
        clearTimeout(searchTimer);
        state.query = field.value.trim();
        chooseSearchScope();
    }, "sort-btn", state.searchPath || tr("切换搜索范围", "切換搜尋範圍", "Change search scope"));
    toolbar.append(el("div", "top-row", typePills, scopeChip));
}

function drawTableHead(rows) {
    const allSelected =
        rows.length > 0 &&
        rows.slice(0, 10).every((r) => state.selected.has(r.path)) &&
        state.selected.size >= Math.min(10, rows.length);
    const chk = el("span", "chk" + (allSelected ? " checked" : ""), allSelected ? svgIcon("check", 10, 2.4) : null);
    chk.id = "head-chk";
    chk.title = tr("全选当前页（最多 10 项 · Ctrl+A）", "全選目前頁（最多 10 項 · Ctrl+A）", "Select page (up to 10 · Ctrl+A)");
    chk.onclick = selectAllVisible;

    const nameHeader = el(
        "span",
        "",
        `${tr("名称", "名稱", "Name")}（${rows.length} ${t("entries")} · ${tr("悬停或右键操作", "懸停或右鍵操作", "hover or right-click")}）`,
    );
    listHead.hidden = false;
    listHead.replaceChildren(
        el("div", "chk-wrap", chk),
        nameHeader,
        el("span", "col-right", state.module === "space" ? tr("占用大小", "佔用大小", "Size") : tr("大小", "大小", "Size")),
        el("span", "col-right col-date", tr("修改日期", "修改日期", "Modified")),
    );
}

function drawEntries() {
    const page = state.page;
    const rawRows = page?.entries || [];
    const rows = visibleEntries();

    drawTableHead(rows);

    const v = volume();
    const idx = volIndexState(v);
    if (page?.notice || page?.source === "needsIndex" || (state.module === "space" && v && idx.name && !idx.space)) {
        const noticeText =
            state.module === "space" && v && idx.name && !idx.space && (page?.source === "needsIndex" || page?.source === "directory")
                ? tr(
                      "当前卷仅建立名称索引（支持全盘秒搜），目录总占用与大文件排行需在纸鸢建立完整空间索引。",
                      "目前磁碟區僅建立名稱索引（支援全碟秒搜），目錄總佔用與大檔案排行需在紙鳶建立完整空間索引。",
                      "This volume has a name-only index (fast search ready). Build a full space index in FileKite for folder totals and large files.",
                  )
                : ["needsIndex", "partialIndex", "directory"].includes(page?.source)
                  ? t(page.source)
                  : backendText(page?.notice);
        if (noticeText) canvas.append(el("div", "inline-notice", svgIcon("alert", 13.5), el("span", "", noticeText)));
    }

    if (!rows.length) {
        canvas.append(
            el(
                "div",
                "empty-state",
                el(
                    "strong",
                    "",
                    busy
                        ? t("loading")
                        : state.categoryFilter
                          ? tr("当前分类下没有匹配条目", "目前分類下沒有符合項目", "No items in this category")
                          : state.localFilter
                            ? tr("当前页没有匹配筛选的项目", "目前頁沒有符合篩選的項目", "No items match the filter")
                            : state.module === "search" && !state.query && state.type === "all"
                              ? t("enterQuery")
                              : state.module === "space" && !state.path && state.volumes.length
                                ? t("chooseVolume")
                                : t("empty"),
                ),
            ),
        );
    } else {
        const scale = page?.attributedBytes || Math.max(0, ...rawRows.map((r) => r.sizeBytes || 0));
        canvas.append(...rows.map((row) => drawRow(row, scale)));
    }

    if (page && (page.offset || page.hasMore)) {
        const prev = btn(t("prev"), () => refresh(Math.max(0, page.offset - page.limit)), "sort-btn");
        prev.disabled = busy || !page.offset;
        const next = btn(t("next"), () => refresh(page.offset + (page.limit || 50)), "sort-btn");
        next.disabled = busy || !page.hasMore;
        canvas.append(
            el(
                "div",
                "pager",
                el("span", "caption", `${page.offset + 1}–${page.offset + rawRows.length} / ${page.total}`),
                group(prev, next),
            ),
        );
    }
}

function drawStaging() {
    const s = state.staging;
    const size = bytes(s.totalBytes) + (s.unknownSizes ? ` + ${s.unknownSizes} ${t("unknown")}` : "");
    const title = el(
        "div",
        "staging-title",
        el("strong", "", `${tr("暂存筐", "暫存區", "Staging")} · ${s.count} ${t("entries")}`),
        el("span", "caption", s.count ? size : tr("跨模块中转，不改动原件", "跨模組中轉，不改動原件", "Cross-module basket, originals untouched")),
    );

    const askAllLabel =
        state.selected.size > 0
            ? tr(`已选 ${state.selected.size} 项问 AI`, `已選 ${state.selected.size} 項問 AI`, `Ask AI (${state.selected.size})`)
            : tr("整批问 AI", "整批問 AI", "Ask AI");

    const askAllBtn = ask(
        askAllLabel,
        () => (state.selected.size ? [...state.selected] : s.items.map((i) => i.path)),
        "ask-pill",
        tr("AI 指令 ▾", "AI 指令 ▾", "AI ▾"),
    );
    if (askAllBtn && !s.count) askAllBtn.disabled = true;

    const toBatchBtn = btn(
        tr("送入批处理 →", "送入批次 →", "Send to Batch →"),
        () => jumpModule("batch"),
        "sort-btn",
    );
    toBatchBtn.disabled = !s.count;

    const clearBtn = btn(
        tr("清空", "清空", "Clear"),
        action(() => stageChange("clear")),
        "sort-btn",
    );
    clearBtn.disabled = !s.count;

    toolbar.append(el("div", "top-row", title, group(askAllBtn, toBatchBtn, clearBtn)));

    if (s.count > 10) {
        toolbar.append(
            el(
                "div",
                "inline-notice compact",
                svgIcon("alert", 13),
                el(
                    "span",
                    "",
                    tr(
                        `暂存筐当前共 ${s.count} 项，向 AI 发送单次上限为 10 项；点击「整批问 AI」前可先勾选或按弹窗缩小范围。`,
                        `暫存區目前共 ${s.count} 項，向 AI 傳送單次上限為 10 項；點擊「整批問 AI」前可先勾選或縮小範圍。`,
                        `${s.count} items staged (AI limit is 10 per request). Select items or narrow your batch when asking AI.`,
                    ),
                ),
            ),
        );
    }

    if (s.count) {
        toolbar.append(
            el(
                "div",
                "nav-bar",
                buildFilterBox(),
                btn(sortLabel(), cycleSort, "sort-btn"),
                el("div", "title-spacer"),
                el("span", "caption", tr("勾选可批量操作，右键可单条处理", "勾選可批次操作", "Check to batch, right-click for item menu")),
            ),
        );
    }

    const stagedRows = visibleEntries();
    if (busy && !s.count) {
        canvas.append(el("div", "hint", t("loading")));
        return;
    }
    if (!s.count) {
        listHead.hidden = true;
        canvas.append(
            el(
                "div",
                "empty-state",
                el("strong", "", tr("暂存筐为空", "暫存區為空", "Staging basket is empty")),
                el(
                    "span",
                    "",
                    tr(
                        "在空间、搜索或清理页勾选文件并点击「暂存」，即可跨模块批量交接给 AI 或批处理。",
                        "在空間、搜尋或清理頁勾選檔案並點擊「暫存」，即可跨模組批次交接給 AI。",
                        "Stage files from Space, Search or Cleanup to hand them off to AI or Batch.",
                    ),
                ),
            ),
        );
        return;
    }

    drawTableHead(stagedRows);
    if (!stagedRows.length) {
        canvas.append(
            el(
                "div",
                "empty-state",
                el("strong", "", tr("暂存筐没有匹配筛选的项目", "暫存區沒有符合篩選的項目", "No staged items match the filter")),
            ),
        );
        return;
    }
    canvas.append(...stagedRows.map((i) => drawRow(i, 0)));
}

function show(opts = {}) {
    releaseInactiveStorage(state);
    const restoringRow = document.activeElement?.classList.contains("file-row");
    const firstFrame = (!received && !hostReady) || pendingInitial;
    canvas.classList.toggle("is-loading", busy || firstFrame);
    canvas.setAttribute("aria-busy", String(busy || firstFrame));
    if (firstFrame) {
        renderTitlebar();
        renderRail();
        canvas.replaceChildren(el("div", "hint", t("loading")));
        return;
    }
    const activeId = document.activeElement?.id;
    const preserveIds = ["query", "local-filter", "cleanup-path"];
    const focused = !opts.clearFilterInput && preserveIds.includes(activeId);
    const pos = focused ? [document.activeElement.selectionStart, document.activeElement.selectionEnd] : null;
    const draft = focused
        ? activeId === "local-filter"
            ? state.localFilter
            : activeId === "cleanup-path"
              ? state.cleanup.path
              : document.activeElement.value
        : null;

    const tab = state.module === "batch" ? state.batch.kind : state.module === "cleanup" ? state.cleanup.kind :
        state.module === "space" ? (state.tab === "tree" ? "space" : state.tab) : state.module;
    const path = state.module === "space" ? state.path : state.module === "search" ? state.searchPath :
        state.module === "cleanup" ? state.cleanup.path : state.module === "batch" ? state.batch.paths[0] : null;
    host.reportLocation({ module: state.module, tab, ...(path ? { path } : {}), query: state.module === "search" ? state.query : "" });
    renderTitlebar();
    renderRail();
    toolbar.replaceChildren();
    canvas.replaceChildren();
    listHead.hidden = true;
    listHead.replaceChildren();

    const ctx = {
        state,
        toolbar,
        canvas,
        show,
        ask,
        openAsk,
        stage,
        loadStaging,
        recycle,
        refresh,
        choose,
        setBatchKind: (kind) => setBatchKind(kind).catch((error) => toast(error.message)),
        previewBatch: () => previewBatch(state, show),
    };

    if (state.module === "batch") renderBatch(ctx);
    else if (state.module === "cleanup") renderCleanup(ctx);
    else if (state.module === "staging") drawStaging();
    else {
        if (state.module === "space") drawSpace();
        else drawSearch();
        if (state.module !== "space" || !["growth", "migrate"].includes(state.tab)) drawEntries();
    }
    const rows = [...canvas.querySelectorAll(".file-row")];
    if (rows.length) {
        const current = rows.find(row => row.dataset.path === rowPath) || rows[0];
        current.tabIndex = 0;
        if (restoringRow) current.focus({ preventScroll: true });
    }
    selection();

    if (opts.clearFilterInput && $("local-filter")) {
        $("local-filter").value = "";
    } else if (focused && $(activeId)) {
        const f = $(activeId);
        if (draft !== null) f.value = draft;
        f.focus({ preventScroll: true });
        if (pos && pos[0] !== null && pos[1] !== null) {
            try {
                f.setSelectionRange(pos[0], pos[1]);
            } catch {}
        }
    }
}

// Only a quiescent browsing view can be rebuilt. Never persist UI data, tickets,
// pending actions, undo callbacks or a half-entered query in the browser profile.
if (host.windowMode) {
    window.fileKiteIdleView = () => {
        releaseInactiveStorage(state);
        if (!received || busy || pendingInitial || host.hasPendingRequests() || state.editingPath ||
            state.batch.plan || state.batch.targetsPending || state.cleanup.result || state.storage ||
            !["space", "search", "staging"].includes(state.module) ||
            (state.module === "space" && !["tree", "large"].includes(state.tab)) ||
            !$("waiting-banner").hidden || document.querySelector("dialog[open], .recovery-bar.show, .ctx-menu.open") ||
            ($("query") && $("query").value !== state.query) ||
            window.getSelection()?.toString()) return null;
        const active = document.activeElement;
        const focus = ["query", "local-filter"].includes(active?.id)
            ? { id: active.id, start: active.selectionStart, end: active.selectionEnd } : null;
        return { state: { ...state, selected: [...state.selected], hoveredCategory: null }, top: canvas.scrollTop, focus };
    };
}

function accept(o, resume) {
    ++revision;
    busy = false;
    received = true;
    pendingInitial = false;
    const recyclePush = o.review?.tool === "filekite_recycle_paths";
    if (recyclePush && o.sessionId && state.sessionId === o.sessionId) {
        // Same connection, new view ticket: keep the current module, selection, filters and editor DOM.
        state.viewId = o.viewId;
        $("waiting-banner").hidden = !o.waitForSelection;
        canvas.classList.remove("is-loading");
        canvas.setAttribute("aria-busy", "false");
        void recycleDialog(o.review.arguments.paths, afterRecycle(), o.review.data).catch(e => toast(e.message));
        return;
    }
    normalizeInitial(o);
    if (resume?.state?.viewId === o.viewId && resume?.state?.sessionId === o.sessionId &&
        o.viewId && o.sessionId && host.windowMode) {
        Object.assign(state, resume.state, { selected: new Set(resume.state.selected) });
        show();
        canvas.scrollTop = resume.top;
        const focus = resume.focus;
        if (focus && $(focus.id)) {
            $(focus.id).focus({ preventScroll: true });
            $(focus.id).setSelectionRange(focus.start, focus.end);
        }
        return;
    }
    const review = o.review;
    busy = !review && host.available() && !state.page && (state.module === "staging" || state.module === "batch" ||
        (state.module === "space" && !!state.path) || (state.module === "search" && !!state.query));
    show();
    if (review) {
        const a = review.arguments;
        if (review.tool === "filekite_batch_preview") {
            const b = state.batch;
            b.plan = review.data;
            b.paths = review.data.fromStaging ? [] : review.data.inputPaths;
            b.targetsPending = false;
            b.renameRules = Object.fromEntries(Object.entries(a).filter(([key]) => [
                "prefix","suffix","find","replacement","delete","removeAt","removeCount","start","step","digits","case","order",
                "numberPerDirectory","renameFolders","folderContents","includeSubfolders"].includes(key)));
            b.namesText = (a.items || []).map(i => i.source + " | " + i.target).join("\n");
            b.entriesText = (a.entries || []).map(i => i.relativePath + ((i.isDirectory ?? !i.template) ? "/" : "") +
                (i.template ? " | " + i.template : "")).join("\n");
            Object.assign(b, { pattern: a.pattern ?? "{date}_{name}_{n}", layout: a.layout || "extension",
                format: a.format || "", destination: a.destination || "", move: !!a.move, conflict: a.conflict || "number" });
            show();
            if (b.kind === "convert") void loadBatchStatus(false).catch(e => toast(e.message));
        } else if (review.tool === "filekite_cleanup_scan") {
            state.cleanup.result = review.data;
            state.cleanup.pushedPaths = a.paths;
            state.cleanup.path = a.paths.length === 1 ? a.paths[0] : "";
            show();
        } else if (review.tool === "filekite_recycle_paths") {
            void recycleDialog(a.paths, afterRecycle(), review.data).catch(e => toast(e.message));
        } else if (review.tool === "filekite_shred_paths") {
            state.cleanup.path = a.paths.length === 1 ? a.paths[0] : "";
            state.cleanup.pushedPaths = a.paths;
            state.cleanup.passes = review.data.passes;
            show();
            shredDialog(a.paths, review.data.passes, review.data, async () => {
                await loadStaging();
                show();
            });
        }
        return;
    }
    if (host.available()) void hydrate();
}

async function hydrate() {
    if (!received || !host.available()) return;
    if (
        state.module === "staging" ||
        state.module === "batch" ||
        (!state.page && (state.path || state.query) && ["space", "search"].includes(state.module))
    )
        await refresh();
    if (state.module !== "staging" && state.module !== "batch") {
        try {
            await loadStaging();
            show();
        } catch (e) {
            toast(e.message);
        }
    }
}

// Native window drag + double-click maximize on 40px fused titlebar
titlebar.addEventListener("mousedown", (ev) => {
    if (!host.windowMode || ev.button !== 0) return;
    if (ev.target.closest("button, input, a, select")) return;
    if (ev.detail === 2) host.windowAction("toggleMaximize");
    else host.windowAction("drag");
});

window.addEventListener("click", () => closeCtxMenu());
window.addEventListener("blur", () => closeCtxMenu());
canvas.addEventListener("scroll", () => closeCtxMenu(), { passive: true });
$("drawer").addEventListener("click", (ev) => {
    if (ev.target === $("drawer") && !$("drawer").querySelector(".cmd-head button:disabled")) $("drawer").close();
});

document.addEventListener("keydown", (e) => {
    const tag = document.activeElement?.tagName;
    const inText =
        (tag === "INPUT" && document.activeElement.type !== "checkbox") ||
        tag === "TEXTAREA" ||
        tag === "SELECT";
    const drawerOpen = $("drawer").open;
    if (e.code === "Space" && !inText && !e.target.closest("input,[contenteditable=true]") && !drawerOpen && !e.repeat && !e.isComposing) {
        const row = e.target.closest(".file-row,.diff-row,.clean-item");
        const path = row?.querySelector("[data-preview-path]")?.dataset.previewPath ||
            (!e.target.closest("button,a") && state.lastSelectedPath);
        if (path && (!e.target.closest("button") || e.target.dataset.previewPath)) {
            e.preventDefault();
            void quicklook(path).catch(error => toast(error.message));
            return;
        }
    }

    if (e.key === "Escape") {
        if ($("ctx-menu")?.classList.contains("open")) {
            closeCtxMenu();
            return;
        }
        if (drawerOpen) return; // Native dialog handles Escape.
        if (state.editingPath) {
            state.editingPath = false;
            show();
            return;
        }
        // P2: Clear both state.localFilter AND the visible input value synchronously.
        const localInput = $("local-filter");
        if (state.localFilter || localInput?.value) {
            state.localFilter = "";
            if (localInput) localInput.value = "";
            show({ clearFilterInput: true });
            return;
        }
        if (state.categoryFilter) {
            state.categoryFilter = null;
            void refresh(0, false);
            return;
        }
        if (state.selected.size) {
            state.selected.clear();
            state.lastSelectedPath = "";
            show();
        }
        return;
    }

    if (drawerOpen) return;

    if (e.key === "F5") {
        e.preventDefault();
        if (!busy && host.available()) void refresh(0, true);
        return;
    }
    if (e.altKey && !e.ctrlKey && !e.metaKey) {
        const idx = ["1", "2", "3", "4", "5"].indexOf(e.key);
        if (idx >= 0) {
            e.preventDefault();
            jumpModule(["space", "search", "staging", "batch", "cleanup"][idx]);
            return;
        }
        if (e.key === "ArrowLeft" && state.module === "space") {
            const trail = state.page?.breadcrumbs || [];
            if (trail.length >= 2) {
                e.preventDefault();
                state.path = trail.at(-2).path;
                state.categoryFilter = null;
                void refresh();
            }
            return;
        }
    }
    if ((e.ctrlKey || e.metaKey) && !e.altKey && e.key.toLowerCase() === "l") {
        if (state.module === "space") {
            e.preventDefault();
            state.editingPath = true;
            show();
        }
        return;
    }
    if ((e.ctrlKey || e.metaKey) && !e.altKey && e.key.toLowerCase() === "f") {
        e.preventDefault();
        const local = $("local-filter");
        if (local) {
            local.focus();
            local.select();
        } else {
            jumpModule("search");
            setTimeout(() => $("query")?.focus(), 0);
        }
        return;
    }
    if (inText) return;
    if ((e.ctrlKey || e.metaKey) && !e.altKey && e.key.toLowerCase() === "a") {
        if (["space", "search", "staging"].includes(state.module)) {
            e.preventDefault();
            selectAllVisible();
        }
        return;
    }
    if ((e.ctrlKey || e.metaKey) && !e.altKey && e.key.toLowerCase() === "c") {
        if (state.selected.size && !window.getSelection()?.toString()) {
            e.preventDefault();
            void copySelectedPaths().catch((err) => toast(err.message));
        }
        return;
    }
    if (e.key === "/" && !e.ctrlKey && !e.metaKey && !e.altKey) {
        e.preventDefault();
        const local = state.module === "search" ? $("query") : $("local-filter");
        if (local) local.focus();
        else { jumpModule("search"); $("query")?.focus(); }
        return;
    }
    if (e.key === "Backspace" && state.module === "space") {
        const trail = state.page?.breadcrumbs || [];
        if (trail.length >= 2) {
            e.preventDefault();
            state.path = trail.at(-2).path;
            state.categoryFilter = null;
            void refresh();
        }
        return;
    }
    if (e.key === "Delete" && state.selected.size && state.module !== "staging") {
        e.preventDefault();
        void recycle([...state.selected]).catch((err) => toast(err.message));
    }
});

setLocale(navigator.language);
show();
void host
    .connect({
        open: accept,
        onShell: () => renderTitlebar(),
        pending: () => {
            ++revision;
            busy = true;
            pendingInitial = true;
            if ($("drawer").open) $("drawer").close();
            show();
        },
        context: (locale, opening = false) => {
            if (locale) setLocale(locale);
            if (!opening) show();
        },
        idle: async (unbound) => {
            if (hostReady) return;
            hostReady = true;
            if (received) {
                await hydrate();
                return;
            }
            if (!pendingInitial && unbound && host.available()) {
                const id = revision;
                try {
                    const r = await host.call("list_volumes", {});
                    if (id === revision) {
                        state.volumes = r.volumes || [];
                        if (state.module === "space" && !state.path) state.path = defaultVolumePath();
                        busy = false;
                        await loadStaging();
                        show();
                    }
                } catch (e) {
                    toast(e.message);
                }
            }
        },
        error: (e) => {
            pendingInitial = false;
            hostReady = true;
            busy = false;
            toast(e.message);
            show();
        },
    })
    .catch((e) => { pendingInitial = false; hostReady = true; busy = false; show(); toast(e.message); });
