import { currentBrowser, host, maxTabs, message, visiblePages } from "./tabs.mjs";

const byId = id => document.getElementById(id);
const filter = byId("filter"), count = byId("count"), rows = byId("rows");
const all = byId("all"), send = byId("send"), status = byId("status"), browser = byId("browser");
const selected = new Set();
let pages = [], visible = [], busy = false;

function inform(text, style = "") {
    status.textContent = text;
    status.className = style;
}

function refresh() {
    count.textContent = `Выбрано ${selected.size} из ${pages.length}`;
    send.disabled = busy || selected.size === 0;
    all.disabled = busy || visible.length === 0;
    all.textContent = visible.every(page => selected.has(page.url)) && visible.length ? "Снять выбор" : "Выбрать все";
    browser.disabled = filter.disabled = busy;
    for (const box of rows.querySelectorAll("input")) {
        box.checked = selected.has(box.value);
        box.disabled = busy || (!box.checked && selected.size === maxTabs);
    }
}

function render() {
    const query = filter.value.trim().toLocaleLowerCase();
    visible = pages.filter(page => [page.title, page.url].some(text => text.toLocaleLowerCase().includes(query)));
    rows.replaceChildren();
    for (const page of visible) {
        const row = document.createElement("label");
        row.className = "row";
        row.title = page.url;
        const box = document.createElement("input");
        box.type = "checkbox";
        box.value = page.url;
        box.addEventListener("change", () => {
            if (box.checked) selected.add(page.url);
            else selected.delete(page.url);
            inform(selected.size === maxTabs ? "Можно передать до 100 страниц за один раз." : "");
            refresh();
        });
        const copy = document.createElement("span");
        copy.className = "copy";
        const title = document.createElement("strong"), address = document.createElement("small");
        title.textContent = page.title;
        address.textContent = page.url;
        copy.append(title, address);
        row.append(box, copy);
        rows.append(row);
    }
    inform(visible.length ? "" : pages.length ? "Совпадений нет." : "В этом окне нет обычных страниц HTTP или HTTPS.");
    refresh();
}

all.addEventListener("click", () => {
    const clear = visible.every(page => selected.has(page.url));
    for (const page of visible) {
        if (clear) selected.delete(page.url);
        else if (selected.size < maxTabs) selected.add(page.url);
    }
    inform(selected.size === maxTabs ? "Можно передать до 100 страниц за один раз." : "");
    refresh();
});
filter.addEventListener("input", render);
send.addEventListener("click", async () => {
    let packet;
    try { packet = message(pages, selected, browser.value); }
    catch (error) { inform(error.message, "error"); return; }
    busy = true;
    refresh();
    inform("Передаём в Afterstate…");
    try {
        const answer = await chrome.runtime.sendNativeMessage(host, packet);
        if (!answer?.ok) {
            inform(answer?.error || "Откройте раздел «Вкладки» в Afterstate.", "error");
            return;
        }
        selected.clear();
        inform(`Передано — ${answer.count}. Проверьте список и сохраните сессию в Afterstate.`, "success");
    } catch {
        inform("Нет связи. В Afterstate откройте «Вкладки» и проверьте подключение расширения.", "error");
    } finally { busy = false; refresh(); }
});

browser.value = currentBrowser(navigator.userAgent);
try {
    pages = await visiblePages(chrome.tabs);
    render();
} catch {
    inform("Не удалось прочитать вкладки текущего окна.", "error");
}
