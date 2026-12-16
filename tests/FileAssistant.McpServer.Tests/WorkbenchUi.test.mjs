import { test } from "node:test";
import assert from "node:assert/strict";
import { recoveryHeadline } from "../../packaging/antigravity-plugin/ui/elements.js";
import { releaseInactiveStorage } from "../../packaging/antigravity-plugin/ui/commands.js";
import { backendText, setLocale } from "../../packaging/antigravity-plugin/ui/strings.js";

globalThis.document = { documentElement: {} };

test("nonblocking_open gives the local recovery path without reporting a timeout", () => {
    for (const [lang, saved, expired] of [
        ["en", "Command saved", "timed out"],
        ["zh-CN", "已保存", "超时"],
        ["zh-TW", "已儲存", "逾時"],
    ]) {
        setLocale(lang);
        const text = recoveryHeadline("nonblocking_open");
        assert.ok(text.includes(saved));
        assert.ok(!text.includes(expired));
        assert.ok(recoveryHeadline("request_cancelled").includes(expired));
        assert.notEqual(text, recoveryHeadline("reply_already_delivered"));
    }
});

test("inactive storage panels no longer pin the idle view after leaving a storage tab", () => {
    for (const tab of ["growth", "migrate"]) {
        const panel = { key: tab, panel: {}, previewId: null };
        const state = { module: "space", tab, storage: panel };
        releaseInactiveStorage(state);
        assert.equal(state.storage, panel);
        state.tab = "tree";
        releaseInactiveStorage(state);
        assert.equal(state.storage, null);
        Object.assign(state, { module: "search", tab, storage: panel });
        releaseInactiveStorage(state);
        assert.equal(state.storage, null);
    }
});

test("a pending migration check or review survives navigation until released", () => {
    const state = { module: "staging", tab: "migrate", storage: { previewId: "checking" } };
    releaseInactiveStorage(state);
    assert.equal(state.storage.previewId, "checking");
    state.storage.previewId = "review-1";
    releaseInactiveStorage(state);
    assert.equal(state.storage.previewId, "review-1");
    state.storage.previewId = null;
    releaseInactiveStorage(state);
    assert.equal(state.storage, null);
});

test("backend labels switch language without rewriting paths and unknown diagnostics", () => {
    setLocale("zh-CN");
    assert.equal(backendText("Healthy"), "正常");
    assert.equal(backendText("pending"), "待确认");
    assert.equal(backendText("Enter an existing destination folder."), "请输入已有的目标目录。");
    setLocale("zh-TW");
    assert.equal(backendText("SourceMissing"), "原位置遺失");
    assert.equal(backendText("D:\\Healthy\\a.txt"), "D:\\Healthy\\a.txt");
    setLocale("en");
    assert.equal(backendText("PDF 首页"), "First PDF page");
    assert.equal(backendText("Unknown diagnostic"), "Unknown diagnostic");
});
