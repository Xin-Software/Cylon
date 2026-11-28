import { readFile } from "node:fs/promises";
import { strict as assert } from "node:assert";
import { test } from "node:test";

const source = await readFile(new URL(
    "../../../src/Cylon.Frontend/wwwroot/js/workItemChanges.js", import.meta.url), "utf8");
const streams = [];
globalThis.fetch = async (url, options) => {
    let controller, closed = false;
    const body = new ReadableStream({ start(value) { controller = value; } });
    options.signal.addEventListener("abort", () => { if (!closed) { closed = true; controller.close(); } }, { once: true });
    streams.push({ url, options, send: text => controller.enqueue(new TextEncoder().encode(text)), close: () => { closed = true; controller.close(); } });
    return { ok: true, body };
};
const module = await import(`data:text/javascript;base64,${Buffer.from(source).toString("base64")}`);
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

test("plan changes notify only the matching project subscription", async () => {
    streams.length = 0;
    const first = [], second = [];
    const a = module.subscribe({ invokeMethodAsync: async (...args) => first.push(args) }, 10, "project-a");
    const b = module.subscribe({ invokeMethodAsync: async (...args) => second.push(args) }, 10, "project-b");
    await delay(5);
    streams[0].send('event: plan-change\ndata: {"id":"plan-a","version":2}\n\n');
    await delay(30);
    assert.deepEqual(first, [["OnPlanChangesAsync", ["plan-a"]]]);
    assert.deepEqual(second, []);
    module.unsubscribe(a);
    module.unsubscribe(b);
});

test("project subscriptions send their IDs and debounce their own events", async () => {
    streams.length = 0;
    const first = [], second = [];
    const a = module.subscribe({ invokeMethodAsync: async (...args) => first.push(args) }, 10, "project-a");
    const b = module.subscribe({ invokeMethodAsync: async (...args) => second.push(args) }, 10, "project-b");
    await delay(5);
    assert.equal(streams[0].options.headers["X-Cylon-Project"], "project-a");
    assert.equal(streams[1].options.headers["X-Cylon-Project"], "project-b");
    streams[0].send('event: work-item-change\ndata: {"id":"first"}\n');
    streams[0].send('\nevent: work-item-change\ndata: {"id":"another"}\n\n');
    streams[1].send('event: work-item-change\ndata: {"id":"second"}\n\n');
    await delay(30);
    assert.deepEqual(first, [["OnWorkItemChangesAsync", ["first", "another"], false]]);
    assert.deepEqual(second, [["OnWorkItemChangesAsync", ["second"], false]]);
    module.unsubscribe(a);
    module.unsubscribe(b);
});

test("reset and reconnect refresh authoritative data", async () => {
    streams.length = 0;
    const calls = [];
    const id = module.subscribe({ invokeMethodAsync: async (...args) => calls.push(args) }, 10);
    await delay(5);
    streams[0].send('event: work-item-reset\ndata: {}\n\n');
    await delay(30);
    assert.deepEqual(calls, [["OnWorkItemChangesAsync", [], true]]);
    streams[0].close();
    await delay(1050);
    assert.equal(streams.length, 2);
    await delay(30);
    assert.equal(calls.length, 2);
    assert.deepEqual(calls[1], ["OnWorkItemChangesAsync", [], true]);
    module.unsubscribe(id);
});
