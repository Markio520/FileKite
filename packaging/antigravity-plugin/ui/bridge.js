import { App, applyDocumentTheme, applyHostStyleVariables } from "@modelcontextprotocol/ext-apps";
import { tr } from "./elements.js";
import { backendText } from "./strings.js";

const native = location.origin === "https://filekite-workbench.invalid" && window.chrome?.webview;
const app = native ? null : new App({ name: "FileKite", version: "1.3.0" }, {}, { autoResize: false });
const waiting = new Map();
const LIGHT_PALETTES = new Set(["sand", "frost", "linen", "studio"]);
const DARK_PALETTES = new Set(["charcoal", "ocean", "forest", "espresso"]);

let nextId = 0;
let viewId = "";
let caps = {};
let system = matchMedia("(prefers-color-scheme: dark)");
let hostTheme = null;
let manualTheme = null;
let preferredLight = "sand";
let preferredDark = "charcoal";
let shellListener = null;

export const shellState = {
    theme: "light",
    palette: "sand",
    appIcon: "cobalt",
    hasAppIcon: false,
    pinned: false,
    maximized: false,
    clientName: "",
    profile: "",
    profileMismatch: false,
};

function isDarkPalette(palette) {
    return DARK_PALETTES.has(palette);
}

function normalizePalette(palette, theme) {
    if (theme === "dark") {
        if (DARK_PALETTES.has(palette)) return palette;
        return preferredDark;
    }
    if (LIGHT_PALETTES.has(palette)) return palette;
    return preferredLight;
}

function applyAppearance(theme, palette) {
    const resolvedTheme = theme === "dark" ? "dark" : "light";
    const resolvedPalette = normalizePalette(palette, resolvedTheme);
    if (resolvedTheme === "dark") preferredDark = resolvedPalette;
    else preferredLight = resolvedPalette;
    shellState.theme = resolvedTheme;
    shellState.palette = resolvedPalette;
    document.documentElement.dataset.theme = resolvedTheme;
    document.documentElement.dataset.palette = resolvedPalette;
    applyDocumentTheme(resolvedTheme);
}

function paint() {
    const theme = manualTheme || hostTheme || (system.matches ? "dark" : "light");
    const palette = theme === "dark" ? preferredDark : preferredLight;
    applyAppearance(theme, palette);
}

export function toggleTheme() {
    const currentlyDark = document.documentElement.dataset.theme === "dark";
    const nextTheme = currentlyDark ? "light" : "dark";
    const nextPalette = nextTheme === "dark" ? preferredDark : preferredLight;
    manualTheme = nextTheme;
    applyAppearance(nextTheme, nextPalette);
    if (native) native.postMessage({ kind: "theme", value: nextTheme, palette: nextPalette });
    shellListener?.(shellState);
    return nextTheme;
}

let lastLocation = "";
export function reportLocation(location) {
    if (!native || !viewId) return;
    const message = { kind: "location", viewId, location };
    const key = JSON.stringify(message);
    if (key === lastLocation) return;
    lastLocation = key;
    native.postMessage(message);
}

export function windowAction(action) {
    if (!native) return;
    native.postMessage({ kind: "window", action });
}

function rpc(kind, params, seconds = 180) {
    const id = String(++nextId);
    return new Promise((resolve, reject) => {
        const timer = setTimeout(() => {
            waiting.delete(id);
            reject(
                new Error(
                    tr(
                        "操作仍未返回，请刷新后核对结果",
                        "操作仍未回傳，請重新整理並核對結果",
                        "No reply yet. Refresh to check the result.",
                    ),
                ),
            );
        }, seconds * 1000);
        waiting.set(id, { resolve, reject, timer });
        try {
            native.postMessage({ kind, id, viewId, ...params });
        } catch (e) {
            clearTimeout(timer);
            waiting.delete(id);
            reject(e);
        }
    });
}

export async function connect({ open, context, idle, pending, error, onShell }) {
    shellListener = onShell || null;
    if (!native) paint();
    system.addEventListener("change", () => {
        if (!native && !manualTheme) {
            paint();
            shellListener?.(shellState);
        }
    });
    if (native) {
        caps = { serverTools: {}, message: { text: {} } };
        native.addEventListener("message", (event) => {
            const m = event.data;
            if (m?.kind === "waitEnded" && m.viewId === viewId) {
                document.getElementById("waiting-banner").hidden = true;
                return;
            }
            if (m?.kind === "shell") {
                const incomingPalette = typeof m.palette === "string" ? m.palette : shellState.palette;
                const incomingTheme = m.theme === "dark" || m.theme === "light"
                    ? m.theme
                    : isDarkPalette(incomingPalette) ? "dark" : "light";
                if (typeof m.appIcon === "string" && m.appIcon) shellState.appIcon = m.appIcon;
                if (typeof m.hasAppIcon === "boolean") shellState.hasAppIcon = m.hasAppIcon;
                if (typeof m.pinned === "boolean") shellState.pinned = m.pinned;
                if (typeof m.maximized === "boolean") shellState.maximized = m.maximized;
                if (typeof m.clientName === "string") shellState.clientName = m.clientName;
                if (typeof m.profile === "string") shellState.profile = m.profile;
                applyAppearance(incomingTheme, incomingPalette);
                shellListener?.(shellState);
                return;
            }
            if (m?.kind === "open") {
                viewId = m.initial.viewId;
                if (m.initial?.clientName) shellState.clientName = m.initial.clientName;
                if (m.initial?.profile || m.initial?.profileDirectory || m.initial?.dataDirectory) {
                    shellState.profile = m.initial.profile || m.initial.profileDirectory || m.initial.dataDirectory;
                }
                if (typeof m.initial?.profileMismatch === "boolean") shellState.profileMismatch = m.initial.profileMismatch;
                context(m.initial?.locale || navigator.language, true);
                open(m.initial, m.resume);
                return;
            }
            if (m?.kind !== "reply" || !waiting.has(m.id)) return;
            const r = waiting.get(m.id);
            clearTimeout(r.timer);
            waiting.delete(m.id);
            if (m.error) r.reject(new Error(backendText(m.error)));
            else r.resolve(m.result);
        });
        native.postMessage({ kind: "ready" });
        return;
    }
    function host(c) {
        if (c?.theme) hostTheme = c.theme;
        if (c?.styles?.variables) applyHostStyleVariables(c.styles.variables);
        paint();
        shellListener?.(shellState);
        context(c?.locale);
    }
    app.ontoolinput = ({ arguments: args = {} }) => pending(args);
    app.ontoolresult = (r) => {
        try {
            const payload = data(r);
            if (payload?.clientName) shellState.clientName = payload.clientName;
            if (payload?.profile || payload?.profileDirectory || payload?.dataDirectory) {
                shellState.profile = payload.profile || payload.profileDirectory || payload.dataDirectory;
            }
            if (typeof payload?.profileMismatch === "boolean") shellState.profileMismatch = payload.profileMismatch;
            if (payload?.appearance && !manualTheme) {
                if (payload.appearance.appIcon) shellState.appIcon = payload.appearance.appIcon;
                const mode = payload.appearance.mode;
                const pal = payload.appearance.palette;
                const theme = mode === "dark" || mode === "light" ? mode : hostTheme || (system.matches ? "dark" : "light");
                applyAppearance(theme, pal);
                shellListener?.(shellState);
            }
            open(payload);
        } catch (e) {
            error(e);
        }
    };
    app.onhostcontextchanged = host;
    app.ontoolcancelled = () => error(new Error(tr("调用已取消", "呼叫已取消", "Call cancelled.")));
    await app.connect();
    caps = app.getHostCapabilities() || {};
    host(app.getHostContext());
    idle(!app.getHostContext()?.toolInfo);
}

function data(r) {
    if (r?.isError) {
        const text =
            (Array.isArray(r.content)
                ? r.content
                      .filter((c) => c.type === "text")
                      .map((c) => c.text)
                      .join("\n")
                : "") || "FileKite tool failed.";
        const err = new Error(backendText(text));
        if (r._meta && typeof r._meta === "object") {
            err.meta = r._meta;
            err.code = r._meta.errorCode || null;
            err.reason = r._meta.reason || null;
        }
        throw err;
    }
    if (r?.structuredContent) return r.structuredContent;
    if (Array.isArray(r?.content))
        throw new Error(
            r.content
                .filter((c) => c.type === "text")
                .map((c) => c.text)
                .join("\n") || "FileKite tool failed.",
        );
    if (native && r && typeof r === "object") return r;
    throw new Error(tr("纸鸢未返回数据", "紙鳶未回傳資料", "No data from FileKite."));
}

export const windowMode = Boolean(native);
export const currentView = () => viewId;
export const hasPendingRequests = () => waiting.size !== 0;
export const canReveal = () => Boolean(native);
export const available = () => Boolean(caps.serverTools);
export const canSend = () => Boolean(caps.message?.text);
export const canAttach = () => Boolean(caps.updateModelContext?.text);
export async function call(tool, args = {}) {
    const name = "filekite_" + tool;
    const r = native
        ? await rpc("tool", { name, arguments: args })
        : await app.callServerTool({ name, arguments: args }, { timeout: 180000 });
    return data(r);
}
export async function send(selection) {
    if (native) return rpc("submit", { selection }, 30);
    const text = JSON.stringify(selection);
    const r = await app.sendMessage({ role: "user", content: [{ type: "text", text }] });
    if (r.isError) throw new Error(tr("宿主未接受消息", "主機未接受訊息", "Message declined by host."));
}
export async function attach(entry) {
    const r = await app.updateModelContext({ content: [{ type: "text", text: JSON.stringify(entry) }] });
    if (r.isError)
        throw new Error(tr("未能附到输入框", "無法附到輸入框", "Could not attach to the conversation."));
}
export async function copy(text) {
    if (native) return rpc("copy", { text });
    await navigator.clipboard.writeText(text);
}
export async function reveal(path) {
    if (!native) throw new Error(tr("当前宿主不支持直接打开资源管理器", "目前主機不支援直接開啟檔案總管", "Host cannot open Explorer directly."));
    return rpc("reveal", { path });
}
