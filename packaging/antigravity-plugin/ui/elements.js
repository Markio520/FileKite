export const $ = (id) => document.getElementById(id);
const SVG_NS = "http://www.w3.org/2000/svg";

const ICONS = {
    space: [
        ["path", { d: "M21.21 15.89A10 10 0 1 1 8 2.83" }],
        ["path", { d: "M22 12A10 10 0 0 0 12 2v10z" }],
    ],
    search: [
        ["circle", { cx: "11", cy: "11", r: "7" }],
        ["path", { d: "m20 20-3.5-3.5" }],
    ],
    staging: [
        ["path", { d: "M21 8v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8" }],
        ["path", { d: "M1 3h22v5H1z" }],
        ["path", { d: "M10 12h4" }],
    ],
    batch: [
        ["path", { d: "M13 2 3 14h9l-1 8 10-12h-9l1-8z" }],
    ],
    cleanup: [
        ["path", { d: "M3 6h18" }],
        ["path", { d: "M8 6V4h8v2" }],
        ["path", { d: "M6 6l1 14h10l1-14" }],
    ],
    folder: [
        ["path", { d: "M3 6a2 2 0 0 1 2-2h5l2 2h7a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V6z", class: "ic-folder" }],
    ],
    file: [
        ["path", { d: "M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z" }],
        ["path", { d: "M14 2v6h6" }],
    ],
    spark: [
        ["path", { d: "m12 3-1.9 5.8a2 2 0 0 1-1.3 1.3L3 12l5.8 1.9a2 2 0 0 1 1.3 1.3L12 21l1.9-5.8a2 2 0 0 1 1.3-1.3L21 12l-5.8-1.9a2 2 0 0 1-1.3-1.3L12 3Z" }],
    ],
    dots: [
        ["circle", { cx: "5", cy: "12", r: "1.6", fill: "currentColor", stroke: "none" }],
        ["circle", { cx: "12", cy: "12", r: "1.6", fill: "currentColor", stroke: "none" }],
        ["circle", { cx: "19", cy: "12", r: "1.6", fill: "currentColor", stroke: "none" }],
    ],
    check: [
        ["path", { d: "M4 12.5 9.2 17.5 20 6.5" }],
    ],
    chevronLeft: [
        ["path", { d: "m15 18-6-6 6-6" }],
    ],
    pin: [
        ["path", { d: "M12 17v5" }],
        ["path", { d: "M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z" }],
    ],
    maximize: [["rect", { x: "5", y: "5", width: "14", height: "14", rx: "1" }]],
    restore: [
        ["rect", { x: "4", y: "8", width: "12", height: "12", rx: "1" }],
        ["path", { d: "M8 8V4h12v12h-4" }],
    ],
    preview: [
        ["path", { d: "M2 12Q12 -3 22 12Q12 27 2 12Z" }],
        ["circle", { cx: "12", cy: "12", r: "3" }],
    ],
    minimize: [
        ["path", { d: "M5 12h14" }],
    ],
    stage: [
        ["path", { d: "M21 8v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8" }],
        ["path", { d: "M12 3v9m-3-3 3 3 3-3" }],
    ],
    attach: [
        ["path", { d: "m18 11.5-7.2 7.2a4 4 0 0 1-5.6-5.6l8.3-8.3a2.6 2.6 0 0 1 3.7 3.7L9.4 16.3a1.2 1.2 0 0 1-1.7-1.7l7.1-7.1" }],
    ],
    copy: [
        ["rect", { x: "9", y: "9", width: "11", height: "11", rx: "2" }],
        ["path", { d: "M5 15H4.5A1.5 1.5 0 0 1 3 13.5v-9A1.5 1.5 0 0 1 4.5 3h9A1.5 1.5 0 0 1 15 4.5V5" }],
    ],
    trash: [
        ["path", { d: "M4.5 7h15" }],
        ["path", { d: "M9.5 4h5a1 1 0 0 1 1 1v2h-7V5a1 1 0 0 1 1-1Z" }],
        ["path", { d: "M6.5 7l.8 11.5a2 2 0 0 0 2 1.8h5.4a2 2 0 0 0 2-1.8L17.5 7" }],
    ],
    lock: [
        ["rect", { x: "5", y: "10.5", width: "14", height: "9.5", rx: "2" }],
        ["path", { d: "M8.5 10.5V7.5a3.5 3.5 0 0 1 7 0v3" }],
    ],
    refresh: [
        ["path", { d: "M21 12a9 9 0 1 1-2.64-6.36" }],
        ["path", { d: "M21 3v6h-6" }],
    ],
    sun: [
        ["circle", { cx: "12", cy: "12", r: "4" }],
        ["path", { d: "M12 2v2m0 16v2M4.93 4.93l1.41 1.41m11.32 11.32 1.41 1.41M2 12h2m16 0h2M4.93 19.07l1.41-1.41m11.32-11.32 1.41-1.41" }],
    ],
    moon: [
        ["path", { d: "M19.5 14.5A7.5 7.5 0 0 1 9.5 4.5a7.5 7.5 0 1 0 10 10Z" }],
    ],
    close: [
        ["path", { d: "M6 6 18 18M18 6 6 18" }],
    ],
    compass: [
        ["circle", { cx: "12", cy: "12", r: "8.5" }],
        ["polygon", { points: "15.8,8.2 13.7,13.7 8.2,15.8 10.3,10.3" }],
    ],
    unlock: [
        ["rect", { x: "5", y: "10.5", width: "14", height: "9.5", rx: "2" }],
        ["path", { d: "M8.5 10.5V7.5a3.5 3.5 0 0 1 6.7-1.4" }],
    ],
    organize: [
        ["path", { d: "M3.5 6.5A2 2 0 0 1 5.5 4.5h4.2l1.8 2h7A2 2 0 0 1 20.5 8.5v9a2 2 0 0 1-2 2h-13a2 2 0 0 1-2-2Z" }],
        ["path", { d: "M9 12h6M9 15.5h4" }],
    ],
    edit: [
        ["path", { d: "M15.5 5.5 18.5 8.5 9 18H6v-3l9.5-9.5Z" }],
        ["path", { d: "M13.5 7.5 16.5 10.5" }],
    ],
    convert: [
        ["path", { d: "M17 4.5 20 7.5 17 10.5" }],
        ["path", { d: "M4 11V9a1.5 1.5 0 0 1 1.5-1.5H20" }],
        ["path", { d: "M7 19.5 4 16.5 7 13.5" }],
        ["path", { d: "M20 13v2a1.5 1.5 0 0 1-1.5 1.5H4" }],
    ],
    shield: [
        ["path", { d: "M12 3.5 19 6.5v5.2c0 4.2-2.9 7.5-7 8.8-4.1-1.3-7-4.6-7-8.8V6.5l7-3Z" }],
        ["path", { d: "m9.2 12.2 2 2 3.8-4" }],
    ],
    target: [
        ["circle", { cx: "12", cy: "12", r: "8" }],
        ["circle", { cx: "12", cy: "12", r: "4.2" }],
        ["circle", { cx: "12", cy: "12", r: "1.2" }],
    ],
    reveal: [
        ["path", { d: "M14 4.5h5.5V10" }],
        ["path", { d: "M10.5 13.5 19.5 4.5" }],
        ["path", { d: "M19 13.5v4a2 2 0 0 1-2 2H6.5a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2h4" }],
    ],
    alert: [
        ["path", { d: "M12 9v4" }],
        ["path", { d: "M12 17h.01" }],
        ["path", { d: "M10.3 3.9 2.4 17.5A2 2 0 0 0 4.1 20.5h15.8a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0Z" }],
    ],
    profile: [
        ["path", { d: "M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7Z" }],
        ["path", { d: "M8 13h8" }],
    ],
    undo: [
        ["path", { d: "M9 14 4 9l5-5" }],
        ["path", { d: "M20 20v-7a4 4 0 0 0-4-4H4" }],
    ],
};

export function svgIcon(name, size = 15, strokeWidth = 1.8) {
    const svg = document.createElementNS(SVG_NS, "svg");
    svg.setAttribute("viewBox", "0 0 24 24");
    svg.setAttribute("width", String(size));
    svg.setAttribute("height", String(size));
    svg.setAttribute("fill", "none");
    svg.setAttribute("stroke", "currentColor");
    svg.setAttribute("stroke-width", String(strokeWidth));
    svg.setAttribute("stroke-linecap", "round");
    svg.setAttribute("stroke-linejoin", "round");
    svg.setAttribute("aria-hidden", "true");
    svg.setAttribute("class", "fk-svg");
    for (const [tag, attrs] of ICONS[name] || ICONS.file) {
        const node = document.createElementNS(SVG_NS, tag);
        for (const [k, v] of Object.entries(attrs)) node.setAttribute(k, v);
        svg.append(node);
    }
    return svg;
}

const APP_ICON_THEMES = {
    cobalt: { bg: "#f4f2e8", main: "#1d4ed8", light: "#3b82f6", dark: "#153a9e", accent: "#2563eb" },
    charcoal: { bg: "#f4f2e8", main: "#2c303a", light: "#434958", dark: "#191c22", accent: "#c24b44" },
    pine: { bg: "#f3f5f0", main: "#236b4a", light: "#2f9e6e", dark: "#184d35", accent: "#2f9e6e" },
    vermilion: { bg: "#f7f1ec", main: "#b84035", light: "#d65a4e", dark: "#8c2c23", accent: "#c24b44" },
    amber: { bg: "#f4f2ea", main: "#1e4b8f", light: "#d4882a", dark: "#15366b", accent: "#c87a41" },
};

function origamiKiteSvg(appIcon) {
    const c = APP_ICON_THEMES[appIcon] || APP_ICON_THEMES.cobalt;
    const svg = document.createElementNS(SVG_NS, "svg");
    svg.setAttribute("viewBox", "0 0 24 24");
    svg.setAttribute("width", "20");
    svg.setAttribute("height", "20");
    svg.setAttribute("aria-hidden", "true");
    svg.setAttribute("class", "brand-svg");
    const shapes = [
        ["rect", { x: "0", y: "0", width: "24", height: "24", rx: "5.5", fill: c.bg }],
        ["polygon", { points: "4.5,5.5 12.2,6.8 11.2,12.8", fill: c.main }],
        ["polygon", { points: "3.2,6.8 11.2,12.8 8.4,10.8", fill: c.dark }],
        ["polygon", { points: "12.2,6.8 18.2,13.1 11.2,12.8", fill: c.light }],
        ["polygon", { points: "11.2,12.8 18.2,13.1 11.6,17.2", fill: c.main }],
        ["polygon", { points: "15.2,9.8 19.2,7.3 18.2,13.1", fill: c.main }],
        ["polygon", { points: "19.2,7.3 20.9,9.3 19.0,9.0", fill: c.accent }],
        ["polygon", { points: "11.2,12.8 11.6,17.2 8.2,21.0", fill: c.light }],
        ["polygon", { points: "11.6,17.2 12.6,19.2 8.2,21.0", fill: c.dark }],
    ];
    for (const [tag, attrs] of shapes) {
        const node = document.createElementNS(SVG_NS, tag);
        for (const [k, v] of Object.entries(attrs)) node.setAttribute(k, v);
        svg.append(node);
    }
    return svg;
}

export function brandIcon(appIcon = "cobalt", hasAppIconPng = false) {
    const wrap = el("div", "brand-logo");
    wrap.setAttribute("aria-hidden", "true");
    if (hasAppIconPng) {
        const img = document.createElement("img");
        img.className = "brand-img";
        img.alt = "";
        img.src = "https://filekite-workbench.invalid/app-icon.png?v=" + encodeURIComponent(appIcon || "cobalt");
        img.onerror = () => wrap.replaceChildren(origamiKiteSvg(appIcon));
        wrap.append(img);
        return wrap;
    }
    wrap.append(origamiKiteSvg(appIcon));
    return wrap;
}

export function el(tag, className = "", ...children) {
    const element = document.createElement(tag);
    if (className) element.className = className;
    element.append(...children.flat().filter((x) => x !== null && x !== undefined));
    return element;
}

export function btn(text, action, className = "", title = "") {
    const b = el("button", className, text);
    b.type = "button";
    if (title) {
        b.title = title;
        b.setAttribute("aria-label", title);
    }
    b.onclick = action;
    return b;
}

export function input(value, label, action) {
    const control = el("input", "field");
    control.value = value || "";
    control.placeholder = label;
    control.setAttribute("aria-label", label);
    if (action)
        control.addEventListener("keydown", (e) => {
            if (e.key === "Enter" && !e.isComposing && e.keyCode !== 229) {
                e.preventDefault();
                action();
            }
        });
    return control;
}

export function select(options, value, label) {
    const s = el("select");
    s.setAttribute("aria-label", label);
    options.forEach(([k, v]) => {
        const o = el("option", "", v);
        o.value = k;
        s.append(o);
    });
    s.value = value;
    return s;
}

export function group(...children) {
    return el("div", "group", ...children);
}

export const tr = (zh, tw, en) =>
    document.documentElement.lang === "en" ? en : document.documentElement.lang === "zh-TW" ? tw : zh;

export function bytes(n) {
    if (!Number.isFinite(n)) return tr("大小未知", "大小未知", "Unknown size");
    const units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
    let i = 0;
    while (n >= 1024 && i < units.length - 1) {
        n /= 1024;
        i++;
    }
    return n.toLocaleString(document.documentElement.lang, { maximumFractionDigits: 1 }) + " " + units[i];
}

export function formatTime(raw) {
    const d = raw ? new Date(raw) : null;
    return d && !Number.isNaN(d.getTime())
        ? d.toLocaleString(document.documentElement.lang, { dateStyle: "short", timeStyle: "short" })
        : "";
}

export const basename = (path) =>
    path
        ?.replace(/[\\/]+$/, "")
        .split(/[\\/]/)
        .at(-1) ||
    path ||
    "";

export function tabs(options, current, choose) {
    return el(
        "div",
        "seg-control",
        options.map(([id, title]) => {
            const b = btn(title, () => choose(id), id === current ? "active" : "");
            b.setAttribute("aria-pressed", String(id === current));
            return b;
        }),
    );
}

let toastTimer;
export function toast(text) {
    const node = $("toast");
    if (!node) return;
    clearTimeout(toastTimer);
    if (!text) {
        node.classList.remove("show");
        node.textContent = "";
        return;
    }
    node.textContent = text;
    node.classList.add("show");
    toastTimer = setTimeout(() => {
        node.classList.remove("show");
    }, text.length > 48 || text.includes("\n") ? 4600 : 2400);
}

export function dialog(title, ...items) {
    const d = $("drawer");
    if (d.open) d.close();
    const close = btn("", () => d.close(), "btn-ghost-ic", tr("关闭", "關閉", "Close"));
    close.append(svgIcon("close", 13));
    const h = el("h3", "", title);
    h.id = "drawer-title";
    const top = el("div", "cmd-head", el("div", "cmd-head-title", h), close);
    d.className = "cmd-dialog";
    d.replaceChildren(el("div", "cmd-card", top, ...items));
    d.showModal();
    close.focus();
    return d;
}

// A singleton dialog can reopen before its previous queued close event is delivered.
export function onDialogClosed(dialog, content, callback) {
    function closed() {
        if (dialog.open && content.isConnected) return;
        dialog.removeEventListener("close", closed);
        callback();
    }
    dialog.addEventListener("close", closed);
}

export function recoveryHeadline(replyReason) {
    if (replyReason === "nonblocking_open")
        return tr("独立模式 · 指令已保存，可复制口令交给 AI", "獨立模式 · 指令已儲存，可複製口令交給 AI", "Independent mode · Command saved. Copy the code to share it with AI.");
    if (replyReason === "reply_already_delivered")
        return tr("本轮对话已交付上一条指令，新指令已本地暂存", "本輪對話已交付上一條指令，新指令已本機暫存", "Previous reply delivered. New command saved locally.");
    if (replyReason === "request_cancelled")
        return tr("原对话请求已取消或超时，指令已本地暂存", "原對話請求已取消或逾時，指令已本機暫存", "Original request timed out or was cancelled. Command saved locally.");
    return tr("指令已保存在本机", "指令已儲存在本機", "Command saved locally.");
}

export function showRecoveryBar(recoveryCall, onCopy, onDismiss, reason = "") {
    const bar = $("recovery-bar");
    if (!bar) return;
    const copyBtn = btn(
        tr("复制取回口令", "複製取回口令", "Copy recovery command"),
        action(async () => {
            await onCopy();
        }),
        "cmd-send recovery-btn",
    );
    const closeBtn = btn(
        "",
        () => {
            hideRecoveryBar();
            onDismiss?.();
        },
        "btn-ghost-ic",
        tr("关闭", "關閉", "Dismiss"),
    );
    closeBtn.append(svgIcon("close", 13));
    const headline = recoveryHeadline(reason);
    const textWrap = el(
        "div",
        "recovery-text",
        el("strong", "", headline),
        el(
            "small",
            "",
            tr(
                "复制取回口令发送给 AI 即可继续读取完整取证",
                "複製取回口令傳送給 AI 即可繼續讀取完整取證",
                "Copy and send the recovery command to continue with full evidence.",
            ),
        ),
    );
    textWrap.title = recoveryCall;
    bar.replaceChildren(el("i", "recovery-dot"), textWrap, copyBtn, closeBtn);
    bar.classList.add("show");
    $("selection")?.classList.remove("show");
}

export function hideRecoveryBar() {
    const bar = $("recovery-bar");
    if (!bar) return;
    bar.classList.remove("show");
}

let activeMenuRow = null;
export function closeCtxMenu() {
    const menu = $("ctx-menu");
    if (menu) menu.classList.remove("open");
    if (activeMenuRow) {
        activeMenuRow.classList.remove("menu-open");
        activeMenuRow = null;
    }
}

export function openCtxMenu(x, y, items, rowEl) {
    const menu = $("ctx-menu");
    if (!menu) return;
    closeCtxMenu();
    if (rowEl) {
        activeMenuRow = rowEl;
        rowEl.classList.add("menu-open");
    }
    const nodes = [];
    for (const item of items) {
        if (item === "---") {
            nodes.push(el("div", "ctx-div"));
            continue;
        }
        const b = btn(
            "",
            (ev) => {
                ev.stopPropagation();
                closeCtxMenu();
                void item.onClick();
            },
            "ctx-item" + (item.danger ? " danger" : ""),
        );
        b.setAttribute("role", "menuitem");
        if (item.disabled) b.disabled = true;
        if (item.icon) b.append(svgIcon(item.icon, 13.5));
        b.append(el("span", "", item.label));
        nodes.push(b);
    }
    menu.replaceChildren(...nodes);
    menu.classList.add("open");
    const rect = menu.getBoundingClientRect();
    const maxLeft = Math.max(8, window.innerWidth - rect.width - 8);
    const maxTop = Math.max(8, window.innerHeight - rect.height - 8);
    menu.style.left = Math.max(8, Math.min(x, maxLeft)) + "px";
    menu.style.top = Math.max(8, Math.min(y, maxTop)) + "px";
}

export function action(fn) {
    return async (e) => {
        const b = e?.currentTarget;
        if (b) b.disabled = true;
        try {
            await fn();
        } catch (err) {
            const message = err.message || String(err),
                d = $("drawer");
            if (d.open) {
                const card = d.querySelector(".cmd-card") || d;
                let status = card.querySelector("[role=alert]");
                if (!status) {
                    status = el("p", "hint alert-msg");
                    status.setAttribute("role", "alert");
                    card.append(status);
                }
                status.textContent = message;
            } else toast(message);
        } finally {
            if (b) b.disabled = false;
        }
    };
}
