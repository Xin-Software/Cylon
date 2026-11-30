import { readFile } from "node:fs/promises";
import { strict as assert } from "node:assert";
import { test } from "node:test";

const source = await readFile(new URL(
    "../../../src/Cylon.Frontend/wwwroot/js/workItemPanel.js", import.meta.url), "utf8");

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

test("tab focus targets the selected tab", async () => {
    const { panel, first } = fixture();
    const module = await import(`data:text/javascript;base64,${Buffer.from(source).toString("base64")}`);
    first.setAttribute("id", "work-item-tab-details");
    module.focusTab(panel, "work-item-tab-details");
    assert.equal(document.activeElement, first);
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
