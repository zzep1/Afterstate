import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { createHash } from "node:crypto";
import { visiblePages, message, currentBrowser, host } from "../../browser/afterstate-tabs/tabs.mjs";

const tab = (index, extra = {}) => ({index, incognito: false, title: "Урок " + index, url: "https://example.org/" + index, ...extra});
const query = async options => {
    assert.deepEqual(options, {currentWindow: true});
    return Array.from({length: 10}, (_, i) => tab(9 - i, {other: "private metadata"}));
};

test("Request only the current window and pass only three selected pages in tab order", async () => {
    const pages = await visiblePages({query});
    const selected = new Set([8, 1, 4].map(i => tab(i).url));
    const data = message(pages, selected, "edge");
    assert.deepEqual(data, {version: 1, browser: "edge", tabs: [1, 4, 8].map(i =>
        ({title: "Урок " + i, url: tab(i).url, incognito: false}))});
});

test("Exclude private tabs, internal pages, non-web links, passwords and duplicates", async () => {
    const raw = [tab(1, {incognito: true}), tab(2, {incognito: undefined}), tab(3), tab(3),
        ...["edge://settings", "chrome://extensions", "about:blank", "file:///C:/Secret", "ftp://example.org",
            "javascript:alert(1)", "https://user:pass@example.org", "https://example.org/\nx", ""].map(url => tab(4, {url}))];
    const pages = await visiblePages({query: async () => raw});
    assert.deepEqual(pages, [{url: tab(3).url, title: "Урок 3", incognito: false}]);
});

test("Preserve paths, fragments and non-Latin titles without exposing other tab attributes", async () => {
    const pages = await visiblePages({query: async () => [
        tab(1, {url: "https://EXAMPLE.org/A#part", title: "Книга"}),
        tab(2, {url: "https://example.org/a#part", title: "bad\ntext"})]});
    assert.equal(pages[0].title, "Книга");
    assert.equal(pages[0].url, "https://example.org/A#part");
    assert.equal(pages[1].title, "example.org");
});

test("Pack only nonempty bounded selections", async () => {
    const raw = Array.from({length: 101}, (_, i) => tab(i));
    assert.throws(() => message(raw, new Set(), "chrome"));
    assert.throws(() => message(raw, new Set(raw.map(p => p.url)), "chrome"));
    const huge = raw.slice(0, 100).map(p => ({...p, url: p.url + "a".repeat(7800)}));
    assert.throws(() => message(huge, new Set(huge.map(p => p.url)), "chrome"));
    assert.equal(currentBrowser("Chrome/100 Edg/100"), "edge");
    assert.equal(currentBrowser("Chrome/100"), "chrome");
});

test("The manifest forbids private windows, uses only tabs and native messaging, and identifies the bundled host", async () => {
    const manifest = JSON.parse(await readFile(new URL("../../browser/afterstate-tabs/manifest.json", import.meta.url)));
    assert.equal(manifest.incognito, "not_allowed");
    assert.deepEqual(manifest.permissions, ["tabs", "nativeMessaging"]);
    assert.equal(manifest.host_permissions, undefined);
    assert.equal(manifest.background, undefined);
    assert.equal(manifest.content_scripts, undefined);
    const id = createHash("sha256").update(Buffer.from(manifest.key, "base64")).digest("hex").slice(0, 32)
        .replace(/[0-9a-f]/g, hex => String.fromCharCode(97 + parseInt(hex, 16)));
    const bridge = await readFile(new URL("../../src/Afterstate/BrowserSetup.cs", import.meta.url), "utf8");
    assert.ok(bridge.includes("chrome-extension://" + id + "/"));
    assert.ok(bridge.includes('"' + host + '"'));
});
