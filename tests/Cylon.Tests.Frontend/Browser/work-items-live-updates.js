async (page) => {
    const assert = {
        ok(value, message) {
            if (!value) throw new Error(message);
        },
        equal(actual, expected, message = "Unexpected value") {
            if (actual !== expected) throw new Error(`${message}: expected ${expected}, got ${actual}`);
        }
    };
    const origin = page.url().split("/work-items")[0];
    assert.ok(/^http:\/\/(127\.0\.0\.1|localhost|\[::1\])(?::\d+)?$/.test(origin),
        "Navigate to the worktree's loopback application before running this test.");

    const itemId = "60000000-0000-4000-8000-000000000001";
    const itemIdN = itemId.replaceAll("-", "");
    const timestamp = "2026-11-10T12:00:00Z";
    let currentItem = {
        id: itemId,
        parentId: null,
        planId: null,
        title: "Current item",
        description: "Current description",
        version: 1,
        status: "inProgress",
        kind: "implementation",
        dependencies: [],
        verificationCriteria: [],
        createdAt: timestamp,
        updatedAt: null,
        currentExecutionId: "70000000-0000-4000-8000-000000000001",
        attemptCount: 1
    };
    let listReads = 0;
    let detailReads = 0;

    await page.addInitScript(() => {
        class TestEventSource extends EventTarget {
            static instances = [];
            constructor(url) {
                super();
                this.url = url;
                TestEventSource.instances.push(this);
            }
            close() { this.closed = true; }
            open() { this.dispatchEvent(new Event("open")); }
            fail() { this.dispatchEvent(new Event("error")); }
            message(data) {
                this.dispatchEvent(new MessageEvent("work-item-change", { data: JSON.stringify(data) }));
            }
            reset() {
                this.dispatchEvent(new MessageEvent("work-item-reset", {
                    data: JSON.stringify({ id: null, version: null })
                }));
            }
        }
        globalThis.EventSource = TestEventSource;
        globalThis.__workItemChangeSources = TestEventSource.instances;
    });

    await page.route("**/api/**", async route => {
        const request = route.request();
        assert.equal(request.method(), "GET", "The live-update scenario must not mutate repository records.");
        const path = request.url().replace(origin, "").split("?")[0];
        if (path === "/api/work-items") {
            listReads++;
            await route.fulfill({
                json: {
                    page: 1,
                    pageSize: 100,
                    totalCount: 1,
                    unfilteredTotalCount: 1,
                    totalPages: 1,
                    items: [currentItem]
                }
            });
        } else if (path === "/api/plans") {
            await route.fulfill({ json: { page: 1, pageSize: 100, totalCount: 0, totalPages: 0, items: [] } });
        } else if (path === `/api/work-items/${itemId}`) {
            detailReads++;
            await route.fulfill({ headers: { ETag: `"${currentItem.version}"` }, json: currentItem });
        } else if (path.endsWith("/executions") || path.endsWith("/reviews")) {
            await route.fulfill({ json: { items: [] } });
        } else {
            throw new Error(`Unexpected API read: ${path}`);
        }
    });

    try {
        await page.goto(`${origin}/work-items`);
        await page.getByRole("treegrid").waitFor();
        await page.locator(`#work-item-tree-row-${itemIdN}`).click();
        const panel = page.getByRole("complementary", { name: "Work item details" });
        await panel.getByRole("heading", { name: "Current item", exact: true }).waitFor();
        assert.ok(await page.evaluate(() => Boolean(globalThis.__workItemChangeSources[0])),
            "The page must create an EventSource connection.");
        assert.equal(await page.evaluate(() => globalThis.__workItemChangeSources.length), 1);
        await page.evaluate(() => globalThis.__workItemChangeSources[0].open());
        await page.waitForTimeout(200);
        assert.equal(listReads, 1, "The initial stream connection must not trigger an extra refresh.");

        currentItem = { ...currentItem, title: "Safely refreshed item", version: 2 };
        await page.evaluate(id => {
            const stream = globalThis.__workItemChangeSources[0];
            stream.message({ id, version: 2 });
        }, itemId);
        await panel.getByRole("heading", { name: "Safely refreshed item", exact: true }).waitFor();
        assert.equal(listReads, 2, "A work-item notification must refresh the list once.");
        assert.equal(detailReads, 2, "The open item must refresh when it has no draft.");

        currentItem = { ...currentItem, title: "Reset refreshed item", version: 3 };
        await page.evaluate(() => globalThis.__workItemChangeSources[0].reset());
        await panel.getByRole("heading", { name: "Reset refreshed item", exact: true }).waitFor();
        assert.equal(listReads, 3, "An overflow reset must refresh the list.");
        assert.equal(detailReads, 3, "An overflow reset must refresh the open item when safe.");

        await panel.getByRole("tab", { name: "Activity", exact: true }).click();
        const summary = panel.getByRole("textbox", { name: "Completion summary" });
        await summary.fill("Keep this draft");
        currentItem = { ...currentItem, title: "Changed while drafting", version: 4 };
        for (let index = 0; index < 4; index++) {
            await page.evaluate(({ id, version }) => globalThis.__workItemChangeSources[0]
                .message({ id, version }), { id: itemId, version: index + 4 });
        }
        await page.getByRole("status")
            .filter({ hasText: "changed elsewhere" }).waitFor();
        await page.waitForTimeout(200);
        assert.equal(listReads, 4, "A burst of notifications must trigger one list refresh.");
        assert.equal(detailReads, 3, "A changed item must not replace an active draft.");
        assert.equal(await summary.inputValue(), "Keep this draft");
        await panel.getByRole("heading", { name: "Reset refreshed item", exact: true }).waitFor();

        currentItem = { ...currentItem, title: "Changed during disconnect", version: 8 };
        const reconnectRead = page.waitForResponse(response =>
            response.url().replace(origin, "").split("?")[0] === "/api/work-items" &&
            response.request().method() === "GET");
        await page.evaluate(() => {
            const stream = globalThis.__workItemChangeSources[0];
            stream.fail();
            stream.open();
        });
        await reconnectRead;
        await page.waitForTimeout(200);
        assert.equal(listReads, 5, "Reconnect must trigger exactly one authoritative list refresh.");
        assert.equal(detailReads, 3, "Reconnect must preserve the open draft.");
        assert.equal(await summary.inputValue(), "Keep this draft");

        currentItem = { ...currentItem, title: "Changed during overflow", version: 9 };
        const resetRead = page.waitForResponse(response =>
            response.url().replace(origin, "").split("?")[0] === "/api/work-items" &&
            response.request().method() === "GET");
        await page.evaluate(() => globalThis.__workItemChangeSources[0].reset());
        await resetRead;
        await page.waitForTimeout(200);
        assert.equal(listReads, 6, "An overflow reset must trigger one authoritative list refresh.");
        assert.equal(detailReads, 3, "An overflow reset must preserve the open draft.");
        assert.equal(await summary.inputValue(), "Keep this draft");

        return {
            result: "PASS",
            checks: [
                "The initial EventSource connection does not trigger a redundant refresh.",
                "A safe open-item notification refreshes the list and item details.",
                "An overflow reset refreshes the list and open details when safe.",
                "A burst of notifications debounces to one list refresh.",
                "An open-item notice appears without replacing the user's draft.",
                "An overflow reset preserves an open draft.",
                "Reconnect triggers one authoritative refresh and preserves the draft."
            ]
        };
    } finally {
        await page.unroute("**/api/**");
    }
}
