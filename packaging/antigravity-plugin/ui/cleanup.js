import { call } from "./bridge.js";
import * as host from "./bridge.js";
import {
    el,
    btn,
    input,
    select,
    group,
    tabs,
    dialog,
    action,
    tr,
    toast,
    bytes,
    basename,
    svgIcon,
    openCtxMenu,
} from "./elements.js";

import { quicklookButton, shredDialog, executingDialog } from "./storage.js";
import { backendText } from "./strings.js";
import { recycleDialog } from "./path-actions.js";

export async function refreshCleanup(state, show, expected, receipt) {
    const clean = state.cleanup;
    if (state.module !== "cleanup" || clean.result !== expected) return;
    const ticket = ++clean.sequence;
    const kind = clean.kind;
    const removed = new Set((receipt?.items || []).filter(i => i.status === "recycled").map(i => i.path.toLowerCase()));
    const scope = (expected.scope || clean.pushedPaths || (clean.path.trim() ? [clean.path.trim()] : state.staging.items.map(i => i.path)))
        .filter(path => !removed.has(path.toLowerCase()));
    const current = () => ticket === clean.sequence && clean.result === expected && state.module === "cleanup" && clean.kind === kind;
    const canvas = document.getElementById("canvas");
    const top = canvas?.scrollTop;
    try {
        const next = scope.length ? await call("cleanup_scan", {
            kind, paths: scope, ...(kind === "duplicates" && Number.isFinite(expected.minBytes) ? { minBytes: expected.minBytes } : {}),
        }) : { kind, items: [], groups: [], locks: [] };
        if (!current()) return;
        clean.result = { ...next, scope };
        const eligible = new Set(kind === "duplicates"
            ? next.groups.flatMap(g => g.items.filter(item => item.path !== g.keepPath).map(item => item.path))
            : (next.items || []).filter(item => item.status === "possibleResidue").map(item => item.path));
        for (const path of state.selected) if (!eligible.has(path)) state.selected.delete(path);
        if (!eligible.has(state.lastSelectedPath)) state.lastSelectedPath = "";
    } catch (error) {
        if (!current()) return;
        clean.result = { ...expected, refreshError: backendText(error.message), scanId: null };
        state.selected.clear();
    }
    show();
    if (canvas && top) canvas.scrollTop = top;
}

export function renderCleanup(ctx) {
    const { state, toolbar, canvas, show, ask, stage, recycle } = ctx;
    const clean = state.cleanup,
        result = clean.result;
    const kinds = [
        ["duplicates", tr("精确查重", "精確查重", "Duplicates")],
        ["residue", tr("软件残留", "軟體殘留", "Remnants")],
        ["locks", tr("占用解锁", "佔用解鎖", "File locks")],
        ["shred", tr("粉碎", "粉碎", "Shred")],
    ];
    const paths = () => clean.pushedPaths || (clean.path.trim() ? [clean.path.trim()] : state.staging.items.map((i) => i.path));
    const liveReviewed = () => (state.selected.size ? [...state.selected] : paths());

    toolbar.append(
        el(
            "div",
            "top-row",
            tabs(kinds, clean.kind, (k) => {
                clean.kind = k;
                clean.result = null;
                clean.sequence++;
                state.selected.clear();
                state.lastSelectedPath = "";
                show();
            }),
            ask(
                tr("AI 辅助判断", "AI 輔助判斷", "Ask AI"),
                liveReviewed,
                "ask-pill",
                tr("AI 辅助判断 ▾", "AI 輔助判斷 ▾", "AI ▾"),
            ),
        ),
    );

    const placeholder = state.staging.count
        ? tr(
              `输入绝对路径，或留空扫描暂存筐（${state.staging.count} 项）…`,
              `輸入絕對路徑，或留空掃描暫存區（${state.staging.count} 項）…`,
              `Absolute path, or leave blank for ${state.staging.count} staged item(s)…`,
          )
        : tr("输入绝对路径，或先在空间/搜索暂存文件…", "輸入絕對路徑，或先加入暫存項目…", "Enter an absolute path or stage items first…");

    const field = input(clean.path, placeholder, () => scan.click());
    field.id = "cleanup-path";
    field.className = "cleanup-input mono";
    field.oninput = () => {
        // P0: Immediately invalidate in-flight scans and clear stale results/selection when target path changes.
        clean.pushedPaths = null;
        clean.path = field.value;
        clean.sequence++;
        const hadStale = Boolean(clean.result || state.selected.size);
        clean.result = null;
        state.selected.clear();
        state.lastSelectedPath = "";
        if (hadStale) show();
    };

    const scan = btn(
        "",
        action(async () => {
            const scope = paths();
            if (!scope.length)
                throw new Error(
                    tr(
                        "请指定扫描路径，或先加入暂存项。",
                        "請指定掃描路徑，或先加入暫存項目。",
                        "Enter a path or stage items first.",
                    ),
                );
            const sequence = ++clean.sequence,
                kind = clean.kind;
            if (kind === "shred") {
                const passes = clean.passes || 1;
                const r = await call("shred_paths", { paths: scope, passes, confirmed: false });
                if (sequence === clean.sequence && state.module === "cleanup") shredDialog(scope, passes, r, async () => {
                    await ctx.loadStaging().catch(error => toast(backendText(error.message)));
                    if (sequence === clean.sequence && state.module === "cleanup") {
                        state.selected.clear();
                        show();
                    }
                });
                return;
            }
            const next = await call("cleanup_scan", { kind, paths: scope });
            if (sequence === clean.sequence && state.module === "cleanup" && clean.kind === kind) {
                clean.result = { ...next, scope };
                state.selected.clear();
                state.lastSelectedPath = "";
                show();
            }
        }),
        "sort-btn primary-soft",
        tr("开始扫描当前目标", "開始掃描目前目標", "Scan target"),
    );
    scan.append(svgIcon("search", 13), el("span", "", tr("扫描", "掃描", "Scan")));

    const passes = select([["1",tr("1 次覆写","1 次覆寫","1 pass")], ["3",tr("3 次覆写","3 次覆寫","3 passes")]],
        String(clean.passes || 1), tr("粉碎次数","粉碎次數","Overwrite passes"));
    passes.onchange = () => { clean.passes = Number(passes.value); clean.sequence++; };
    if (clean.kind === "shred") scan.textContent = tr("粉碎预检","粉碎預檢","Preview shredding");
    toolbar.append(el("div", "nav-bar", field, clean.kind === "shred" ? passes : null, scan));
    if (clean.pushedPaths?.length > 1) toolbar.append(el("small", "caption mono", clean.pushedPaths.join(" · ")));

    const panel = el("div", "sub-panel");
    if (!result) {
        panel.append(
            el(
                "div",
                "empty-state",
                el("strong", "", tr("指定范围开始清理扫描", "指定範圍開始清理掃描", "Ready to scan")),
                el(
                    "span",
                    "",
                    tr(
                        "输入目录路径或使用暂存筐，可检查完全重复文件、软件残留或当前进程占用。",
                        "輸入目錄路徑或使用暫存區，可檢查重複檔案、軟體殘留或目前程序佔用。",
                        "Enter a folder path or use staged items to inspect duplicates, software remnants or file locks.",
                    ),
                ),
            ),
        );
        canvas.append(panel);
        return;
    }

    if (result.refreshError) {
        panel.append(el("p", "hint alert-msg", tr("刷新失败，请重新扫描。", "重新整理失敗，請再次掃描。", "Refresh failed. Scan again.") + " " + result.refreshError));
    }

    function openItemMenu(x, y, path, allowRecycle, rowEl) {
        const items = [
            {
                icon: "spark",
                label: tr("向 AI 提问 / 复核…", "向 AI 提問 / 複核…", "Ask AI to review…"),
                onClick: () => ctx.openAsk([path]),
            },
            "---",
            {
                icon: "stage",
                label: tr("加入暂存筐", "加入暫存區", "Add to staging"),
                onClick: () => stage([path]),
            },
            {
                icon: "copy",
                label: tr("复制完整路径", "複製完整路徑", "Copy full path"),
                onClick: async () => {
                    await host.copy(path);
                    toast(tr("已复制路径", "已複製路徑", "Path copied"));
                },
            },
        ];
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
        if (allowRecycle && !result.refreshError) {
            items.push("---", {
                icon: "trash",
                label: tr("移入系统回收站…", "移至資源回收筒…", "Move to Recycle Bin…"),
                danger: true,
                onClick: () => recycle([path]),
            });
        }
        openCtxMenu(x, y, items, rowEl);
    }

    function rowActions(path, allowRecycle = true) {
        const moreBtn = btn(
            "",
            (ev) => {
                ev.stopPropagation();
                const rect = moreBtn.getBoundingClientRect();
                openItemMenu(rect.right - 176, rect.bottom + 4, path, allowRecycle, moreBtn.closest(".clean-item"));
            },
            "more-btn",
            tr("更多操作", "更多操作", "More actions"),
        );
        moreBtn.append(svgIcon("dots", 14));
        return group(
            quicklookButton(path),
            ask(tr("问 AI", "問 AI", "Ask AI"), [path], "ask-pill", tr("AI 复核 ▾", "AI 複核 ▾", "AI ▾")),
            moreBtn,
        );
    }

    function selector(path, disabled) {
        const c = el("input");
        c.type = "checkbox";
        c.disabled = disabled || !!result.refreshError;
        c.checked = state.selected.has(path);
        c.setAttribute("aria-label", tr("选择 ", "選取 ", "Select ") + path);
        c.onchange = () => ctx.choose(path, c.checked, c);
        return c;
    }

    if (clean.kind === "duplicates") {
        const groups = result.groups || [];
        if (Number.isFinite(result.totalGroups) && result.totalGroups > groups.length) {
            panel.append(
                el(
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
                                `已显示前 ${groups.length} 组，共发现 ${result.totalGroups} 组重复文件`,
                                `已顯示前 ${groups.length} 組，共發現 ${result.totalGroups} 組重複檔案`,
                                `Showing ${groups.length} of ${result.totalGroups} duplicate groups`,
                            ),
                        ),
                        el(
                            "small",
                            "",
                            tr("缩小扫描目录范围可查看全部重复组。", "縮小掃描目錄範圍可查看全部重複組。", "Narrow the scan path to view all groups."),
                        ),
                    ),
                ),
            );
        }
        for (const g of groups) {
            // P2: Display true totalCount (falling back to count / items.length) and explicit truncation notice.
            const shownCount = g.items?.length || 0;
            const totalCount = Number.isFinite(g.totalCount)
                ? g.totalCount
                : Number.isFinite(g.count)
                  ? g.count
                  : shownCount;
            const isTruncated = totalCount > shownCount || Boolean(g.truncated);

            const groupCard = el(
                "div",
                "clean-card",
                el(
                    "div",
                    "clean-card-head",
                    el(
                        "div",
                        "clean-card-title",
                        el("strong", "truncate", basename(g.keepPath || g.items?.[0]?.path)),
                        el(
                            "span",
                            "mini-tag",
                            `${totalCount} ${tr("份完全相同", "份完全相同", "identical copies")} · ${tr("可释放", "可釋放", "Reclaim")} ${bytes(g.reclaimableBytes)}`,
                        ),
                        isTruncated
                            ? el(
                                  "span",
                                  "mini-tag sys",
                                  tr(`仅示 ${shownCount}/${totalCount}`, `僅示 ${shownCount}/${totalCount}`, `Showing ${shownCount}/${totalCount}`),
                              )
                            : null,
                    ),
                ),
            );

            for (const e of g.items || []) {
                const keep = e.keep || e.path === g.keepPath;
                const body = el(
                    "div",
                    "clean-item-info",
                    el("div", "mono truncate", e.path),
                    el("div", "caption", bytes(e.sizeBytes)),
                );
                body.title = e.path;
                const itemEl = el(
                    "div",
                    "clean-item " + (keep ? "keep" : ""),
                    el(
                        "div",
                        "clean-item-left",
                        selector(e.path, keep),
                        body,
                    ),
                    el(
                        "div",
                        "clean-item-right",
                        el(
                            "span",
                            keep ? "mini-tag ok" : "mini-tag sys",
                            keep
                                ? tr("保留原件", "保留原件", "Keep original")
                                : tr("可回收副本", "可回收副本", "Duplicate"),
                        ),
                        rowActions(e.path, !keep),
                    ),
                );
                itemEl.oncontextmenu = (ev) => {
                    ev.preventDefault();
                    openItemMenu(ev.clientX, ev.clientY, e.path, !keep, itemEl);
                };
                groupCard.append(itemEl);
            }

            if (isTruncated) {
                groupCard.append(
                    el(
                        "div",
                        "clean-trunc",
                        svgIcon("alert", 13),
                        el(
                            "span",
                            "",
                            tr(
                                `该组共 ${totalCount} 份重复文件，当前已截断展示前 ${shownCount} 份；缩小扫描路径可查看其余副本。`,
                                `該組共 ${totalCount} 份重複檔案，目前已截斷顯示前 ${shownCount} 份；縮小掃描路徑可查看其餘副本。`,
                                `Truncated to ${shownCount} of ${totalCount} copies. Narrow the scan path to inspect all.`,
                            ),
                        ),
                    ),
                );
            }
            panel.append(groupCard);
        }
    } else if (clean.kind === "residue") {
        for (const e of result.items || []) {
            const owner = typeof e.ownership === "string" ? e.ownership : e.ownership?.status;
            const ownershipLabels = {
                registeredInstall: tr("已登记安装位置", "已登記的安裝位置", "Registered installation"),
                possibleProductData: tr("可能属于在装软件", "可能屬於已安裝軟體", "Possible installed app data"),
                possibleResidue: tr("疑似软件残留，需核对", "疑似軟體殘留，須核對", "Possible remnants; review first"),
                noRegisteredMatch: tr("未匹配到安装登记", "未找到相符的安裝登記", "No matching installation record"),
                unknown: tr("软件归属未知", "軟體歸屬未知", "Unknown ownership"),
            };
            const matches = e.ownership?.matches?.map((match) => match.name).filter(Boolean) || [];
            const card = el(
                "div",
                "clean-card clean-item",
                el(
                    "div",
                    "clean-card-head",
                    el("div", "clean-item-left", selector(e.path, owner !== "possibleResidue"), el("strong", "", e.name || basename(e.path))),
                    el("span", "mini-tag", bytes(e.sizeBytes)),
                ),
                el("div", "caption mono truncate", e.path),
                el(
                    "div",
                    "across",
                    el(
                        "span",
                        "caption",
                        [backendText(e.message || e.reason || ownershipLabels[owner] || owner), ...matches].filter(Boolean).join(" · "),
                    ),
                    result.scanId && ["possibleResidue","registeredInstall","possibleProductData"].includes(owner) ? btn(
                        owner === "possibleResidue" ? tr("核对并清理","核對並清理","Review cleanup") :
                            tr("核对卸载后残留","核對卸載後殘留","Check after uninstall"),
                        action(() => recycleDialog([e.path], async receipt => {
                            await ctx.loadStaging().catch(error => toast(backendText(error.message)));
                            await refreshCleanup(state, show, result, receipt);
                        }, null, "clean_residue", { scanId: result.scanId })),
                        "sort-btn") : null,
                    rowActions(e.path, owner === "possibleResidue"),
                ),
            );
            card.oncontextmenu = (ev) => {
                ev.preventDefault();
                openItemMenu(ev.clientX, ev.clientY, e.path, owner === "possibleResidue", card);
            };
            panel.append(card);
        }
    } else {
        for (const p of result.locks || []) {
            const path =
                p.path ||
                result.items?.find((e) => e.locks?.some((lock) => lock.pid === p.pid))?.path ||
                (paths().length === 1 ? paths()[0] : "");
            const risk = tr(
                "关闭应用可能中断写入或丢失未保存内容",
                "關閉應用程式可能中斷寫入或遺失未儲存內容",
                "Closing this app can interrupt writes or lose unsaved work.",
            );
            const closeBtn = btn(
                "",
                action(async () => {
                    const ticket = clean.sequence;
                    const current = () => state.module === "cleanup" && clean.result === result && ticket === clean.sequence;
                    const preview = await call("unlock", {
                        scanId: result.scanId,
                        pids: [p.pid],
                        confirmed: false,
                    });
                    if (!current()) return;
                    const candidate = preview.items?.find((i) => i.pid === p.pid);
                    if (candidate?.status && ["protected", "failed", "blocked"].includes(candidate.status))
                        throw new Error(candidate.message || risk);
                    const cancel = btn(tr("取消", "取消", "Cancel"), () => d.close(), "sort-btn");
                    const yes = btn(
                        tr("确认请求关闭", "確認請求關閉", "Confirm close request"),
                        action(async () => {
                            d.close();
                            if (!current()) return;
                            const receipt = await executingDialog(tr("正在请求关闭…", "正在要求關閉…", "Requesting close…"), () => call("unlock", {
                                scanId: result.scanId,
                                pids: [p.pid],
                                confirmed: true,
                            }));
                            if (!current()) return;
                            await refreshCleanup(state, show, result);
                            toast(receipt.items?.map((i) => i.name + " · " + backendText(i.message || i.status)).join("\n"));
                        }),
                        "danger-solid",
                    );
                    const d = dialog(p.name + " (PID " + p.pid + ")", el("p", "hint", risk), el("div", "across", cancel, yes));
                    cancel.focus();
                }),
                "sort-btn",
            );
            closeBtn.append(svgIcon("unlock", 13), el("span", "", tr("请求关闭", "請求關閉", "Request close")));
            closeBtn.disabled = !p.canClose || !result.scanId;

            const card = el(
                "div",
                "clean-card clean-item",
                el("div", "clean-card-head", el("strong", "", `${p.name} (PID ${p.pid})`), closeBtn),
                path ? el("div", "mono caption truncate", path) : null,
                el(
                    "div",
                    "across",
                    el("span", "caption", risk),
                    path ? rowActions(path, false) : null,
                ),
            );
            if (path) {
                card.oncontextmenu = (ev) => {
                    ev.preventDefault();
                    openItemMenu(ev.clientX, ev.clientY, path, false, card);
                };
            }
            panel.append(card);
        }
    }

    if (!panel.childElementCount) {
        panel.append(
            el(
                "div",
                "empty-state",
                el("strong", "", tr("未发现匹配项", "未找到符合項目", "No matches found")),
                el("span", "", tr("在指定范围内没有找到匹配项。", "在指定範圍內未找到符合項目。", "No matches in the scanned scope.")),
            ),
        );
    }
    if (result.scanId) panel.append(btn(tr("关闭此次扫描","關閉此次掃描","Dismiss scan"), action(async () => {
        const ticket = clean.sequence;
        await call("cancel_review", { id: result.scanId });
        if (clean.result !== result || ticket !== clean.sequence || state.module !== "cleanup") return;
        clean.result = null; state.selected.clear(); show();
    }), "sort-btn"));
    if (result.warnings?.length) panel.append(el("p", "hint", result.warnings.map(w => backendText(w)).join("\n")));
    canvas.append(panel);
}
