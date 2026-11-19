import { readFile } from "node:fs/promises";
import { strict as assert } from "node:assert";
import { test } from "node:test";

const source = await readFile(new URL(
    "../../../src/Cylon.Frontend/wwwroot/js/workItemChanges.js", import.meta.url), "utf8");

class EventSourceStub extends EventTarget {
    static instances = [];

    constructor(url) {
        super();
        this.url = url;
        this.closed = false;
        EventSourceStub.instances.push(this);
    }

    close() {
        this.closed = true;
    }

    message(data) {
        this.dispatchEvent(new MessageEvent("work-item-change", { data: JSON.stringify(data) }));
    }

    open() {
        this.dispatchEvent(new Event("open"));
    }

    fail() {
        this.dispatchEvent(new Event("error"));
    }

    reset() {
        this.dispatchEvent(new MessageEvent("work-item-reset", { data: JSON.stringify({ id: null, version: null }) }));
    }
}

globalThis.EventSource = EventSourceStub;
const module = await import(`data:text/javascript;base64,${Buffer.from(source).toString("base64")}`);

test("named work-item-change events debounce into one authoritative refresh", async () => {
    EventSourceStub.instances = [];
    const calls = [];
    const subscription = module.subscribe({
        invokeMethodAsync: async (...args) => calls.push(args)
    }, 20);
    const source = EventSourceStub.instances[0];
    source.message({ id: "11111111-1111-4111-8111-111111111111", version: 2 });
    source.message({ id: "22222222-2222-4222-8222-222222222222", version: 3 });

    await new Promise(resolve => setTimeout(resolve, 40));

    assert.equal(calls.length, 1);
    assert.deepEqual(calls[0], [
        "OnWorkItemChangesAsync",
        ["11111111-1111-4111-8111-111111111111", "22222222-2222-4222-8222-222222222222"],
        false
    ]);
    module.unsubscribe(subscription);
});

test("reconnect schedules one refresh and does not refresh on initial open", async () => {
    EventSourceStub.instances = [];
    const calls = [];
    const subscription = module.subscribe({
        invokeMethodAsync: async (...args) => calls.push(args)
    }, 20);
    const source = EventSourceStub.instances[0];
    source.open();
    await new Promise(resolve => setTimeout(resolve, 30));
    assert.equal(calls.length, 0);

    source.fail();
    source.open();
    await new Promise(resolve => setTimeout(resolve, 40));

    assert.equal(calls.length, 1);
    assert.deepEqual(calls[0], ["OnWorkItemChangesAsync", [], true]);
    module.unsubscribe(subscription);
    assert.equal(source.closed, true);
});

test("overflow reset forces a refresh of the selected item", async () => {
    EventSourceStub.instances = [];
    const calls = [];
    const subscription = module.subscribe({
        invokeMethodAsync: async (...args) => calls.push(args)
    }, 20);
    const source = EventSourceStub.instances[0];
    source.reset();

    await new Promise(resolve => setTimeout(resolve, 40));

    assert.deepEqual(calls, [["OnWorkItemChangesAsync", [], true]]);
    module.unsubscribe(subscription);
});
