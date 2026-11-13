import { readFile } from "node:fs/promises";
import { strict as assert } from "node:assert";
import { test } from "node:test";

const source = await readFile(new URL(
    "../../../src/Cylon.Frontend/wwwroot/js/workItemPanel.js", import.meta.url), "utf8");
const styles = await readFile(new URL(
    "../../../src/Cylon.Frontend/wwwroot/css/app.css", import.meta.url), "utf8");

function fixture() {
    const media = new EventTarget();
    media.matches = false;
    globalThis.matchMedia = () => media;
    class Element extends EventTarget {
        constructor(parent = null) {
            super();
            this.parentElement = parent;
            this.children = [];
            this.attributes = new Map();
            this.inert = false;
            parent?.children.push(this);
        }
        setAttribute(name, value) { this.attributes.set(name, value); }
        getAttribute(name) { return this.attributes.get(name) ?? null; }
        removeAttribute(name) { this.attributes.delete(name); }
        focus() { document.activeElement = this; }
        contains(element) { return element === this || this.children.some(child => child.contains(element)); }
        querySelectorAll() { return this.children; }
        querySelector(selector) {
            return this.children.find(child => `#${child.getAttribute("id")}` === selector) ?? null;
        }
        getClientRects() { return [{}]; }
        closest() { return null; }
    }
    const body = new Element();
    const header = new Element(body);
    const layout = new Element(body);
    const content = new Element(layout);
    const panel = new Element(layout);
    panel.setAttribute("role", "complementary");
    const first = new Element(panel);
    const last = new Element(panel);
    globalThis.document = { body, activeElement: panel };
    return { media, header, content, panel, first, last };
}

function tab(panel, shiftKey = false) {
    const event = new Event("keydown", { cancelable: true });
    Object.defineProperties(event, { key: { value: "Tab" }, shiftKey: { value: shiftKey } });
    panel.dispatchEvent(event);
    return event;
}

test("mobile contains Tab and isolates the obscured page; desktop remains non-modal", async () => {
    const { media, header, content, panel, first, last } = fixture();
    const module = await import(`data:text/javascript;base64,${Buffer.from(source).toString("base64")}`);
    module.configurePanel(panel);
    assert.equal(panel.getAttribute("role"), "complementary");
    assert.equal(panel.getAttribute("aria-modal"), null);
    assert.equal(header.inert, false);
    last.focus();
    assert.equal(tab(panel).defaultPrevented, false);

    media.matches = true;
    media.dispatchEvent(new Event("change"));
    assert.equal(panel.getAttribute("role"), "dialog");
    assert.equal(panel.getAttribute("aria-modal"), "true");
    assert.equal(header.inert, true);
    assert.equal(content.inert, true);
    assert.equal(panel.inert, false);
    last.focus();
    assert.equal(tab(panel).defaultPrevented, true);
    assert.equal(document.activeElement, first);
    assert.equal(tab(panel, true).defaultPrevented, true);
    assert.equal(document.activeElement, last);
    panel.focus();
    tab(panel);
    assert.equal(document.activeElement, first);

    media.matches = false;
    media.dispatchEvent(new Event("change"));
    assert.equal(panel.getAttribute("role"), "complementary");
    assert.equal(panel.getAttribute("aria-modal"), null);
    assert.equal(header.inert, false);
    assert.equal(content.inert, false);
    last.focus();
    assert.equal(tab(panel).defaultPrevented, false);
    module.releasePanel(panel);
});

test("closing removes isolation and listeners without clearing pre-existing inert state", async () => {
    const { media, header, content, panel, last } = fixture();
    const module = await import(`data:text/javascript;base64,${Buffer.from(source).toString("base64")}`);
    header.inert = true;
    media.matches = true;
    module.configurePanel(panel);
    module.configurePanel(panel);
    assert.equal(content.inert, true);
    module.releasePanel(panel);
    assert.equal(content.inert, false);
    assert.equal(header.inert, true);
    last.focus();
    assert.equal(tab(panel).defaultPrevented, false);
    media.dispatchEvent(new Event("change"));
    assert.equal(content.inert, false);
});

test("the panel uses a full-screen overlay below 768 pixels", () => {
    const mobileStyles = styles.match(/@media \(max-width: 767px\) \{([\s\S]*)/)?.[1];
    assert.ok(mobileStyles, "The mobile breakpoint must start below 768 pixels.");
    assert.match(mobileStyles, /\.work-item-panel\s*\{[^}]*position:\s*fixed/);
    assert.match(mobileStyles, /\.work-item-panel\s*\{[^}]*inset:\s*0/);
    assert.match(mobileStyles, /\.work-item-panel\s*\{[^}]*width:\s*100vw/);
    assert.match(mobileStyles, /\.work-item-panel\s*\{[^}]*height:\s*100dvh/);
});

test("tab focus targets the selected tab and mobile wrapping omits inactive tabs", async () => {
    const { media, panel, first, last } = fixture();
    const module = await import(`data:text/javascript;base64,${Buffer.from(source).toString("base64")}`);
    first.setAttribute("id", "work-item-tab-details");
    last.setAttribute("id", "work-item-tab-children");
    last.setAttribute("tabindex", "-1");
    module.focusTab(panel, "work-item-tab-details");
    assert.equal(document.activeElement, first);
    media.matches = true;
    module.configurePanel(panel);
    tab(panel);
    assert.equal(document.activeElement, first);
    module.releasePanel(panel);
});

test("tab arrow keys prevent browser scrolling without preventing ordinary Tab", async () => {
    const { panel, first } = fixture();
    const module = await import(`data:text/javascript;base64,${Buffer.from(source).toString("base64")}`);
    module.configurePanel(panel);
    for (const key of ["ArrowLeft", "ArrowRight", "Home", "End", "Tab"]) {
        const event = new Event("keydown", { cancelable: true });
        first.closest = selector => selector === "[role='tab']" ? first : null;
        Object.defineProperties(event, { key: { value: key }, target: { value: first } });
        panel.dispatchEvent(event);
        assert.equal(event.defaultPrevented, key !== "Tab");
    }
    module.releasePanel(panel);
});
