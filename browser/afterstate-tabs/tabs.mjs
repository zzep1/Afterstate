export const host = "app.afterstate.tabs";
export const maxTabs = 100;
export const maxBytes = 512 * 1024;

// Called only by the extension popup, after the user opens it.
export async function visiblePages(tabs) {
    const current = await tabs.query({ currentWindow: true });
    const pages = [];
    const seen = new Set();
    for (const tab of current.sort((a, b) => a.index - b.index)) {
        if (tab.incognito !== false || !tab.url || tab.url.length > 8192 || /[\u0000-\u001f\u007f]/u.test(tab.url)) continue;
        let url;
        try { url = new URL(tab.url); } catch { continue; }
        if (!["http:", "https:"].includes(url.protocol) || url.username || url.password ||
            url.href.length > 8192 || seen.has(url.href)) continue;
        seen.add(url.href);
        const title = tab.title?.trim();
        pages.push({
            title: title && title.length <= 300 && !/[\u0000-\u001f\u007f]/u.test(title) ? title : url.hostname,
            url: url.href,
            incognito: false
        });
    }
    return pages;
}

export function message(pages, selected, browser) {
    const tabs = pages.filter(page => selected.has(page.url) && page.incognito === false);
    if (!tabs.length || tabs.length > maxTabs) throw new Error("Выберите от 1 до 100 страниц.");
    const packet = { version: 1, browser, tabs };
    if (new TextEncoder().encode(JSON.stringify(packet)).length > maxBytes)
        throw new Error("Список слишком большой. Отправьте страницы частями.");
    return packet;
}

export function currentBrowser(agent) {
    return /\bEdg\//.test(agent) ? "edge" : "chrome";
}
