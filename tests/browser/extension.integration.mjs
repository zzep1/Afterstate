import assert from "node:assert/strict";
import { once } from "node:events";
import { createInterface } from "node:readline";
import { chromium } from "playwright";

const folder = process.argv[2];
const origin = "chrome-extension://dkmioekiankgcadcogcncpfainfnoaeb/";
const base = "https://afterstate.invalid/";
const expected = [1, 4, 8].map(i => base + i);

// Both profiles are temporary. Fulfil the fake pages locally even on the second launch.
async function profile(args = []) {
    const context = await chromium.launchPersistentContext("", { channel: "chromium", headless: true, args });
    await context.route(base + "**", route => {
        const index = new URL(route.request().url()).pathname.slice(1);
        return route.fulfill({ contentType: "text/html; charset=utf-8", body: "<title>Страница " + index + "</title>" });
    });
    return context;
}

const reading = await profile(["--disable-extensions-except=" + folder, "--load-extension=" + folder]);
try {
    for (let i = 0; i < 10; i++) await (await reading.newPage()).goto(base + i);
    const popup = await reading.newPage();
    popup.on("pageerror", error => console.error(error));
    await popup.goto(origin + "popup.html");
    const rows = popup.locator("#rows input");
    await rows.nth(9).waitFor();
    assert.equal(await rows.count(), 10);
    assert.ok(await popup.locator("#send").isDisabled());
    await rows.nth(8).check();
    await popup.locator("#filter").fill("Страница 4");
    assert.equal(await rows.count(), 1);
    await popup.locator("#all").click();
    await popup.locator("#filter").fill("");
    await rows.nth(1).check();
    assert.equal(await popup.locator("#count").textContent(), "Выбрано 3 из 10");
    await popup.locator("#browser").selectOption("chrome");
    await popup.locator("#send").click();
    const status = popup.locator("#status.success, #status.error");
    await status.waitFor();
    assert.match(await status.innerText(), /^Передано — 3\./);
    assert.ok(await popup.locator("#send").isDisabled());
} finally {
    await reading.close();
}

// BrowserFixture now confirms the selection, reloads the desktop library, disconnects
// native messaging, runs the session and feeds the actual launch targets to this profile.
const input = createInterface({ input: process.stdin });
const next = once(input, "line");
console.log("TRANSFERRED");
const [line] = await next;
input.close();
const urls = JSON.parse(line);
assert.deepEqual(urls, expected);
const restored = await profile();
try {
    for (const url of urls) await (await restored.newPage()).goto(url);
    const pages = restored.pages().filter(p => p.url().startsWith(base));
    assert.deepEqual(pages.map(page => page.url()), expected);
    assert.deepEqual(await Promise.all(pages.map(page => page.title())), ["Страница 1", "Страница 4", "Страница 8"]);
    console.log("RESTORED");
} finally {
    await restored.close();
}
