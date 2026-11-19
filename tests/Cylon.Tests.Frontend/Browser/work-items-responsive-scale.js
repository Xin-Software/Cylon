async (page) => {
    const assert = {
        ok(value, message) {
            if (!value) throw new Error(message);
        },
        equal(actual, expected, message = "Unexpected value") {
            if (actual !== expected) throw new Error(`${message}: expected ${expected}, got ${actual}`);
        }
    };
    const origin = new URL(page.url());
    assert.ok(["127.0.0.1", "localhost", "[::1]"].includes(origin.hostname),
        "Navigate to the worktree's loopback application before running this test.");

    const planId = "20000000-0000-4000-8000-000000000001";
    const items = Array.from({ length: 320 }, (_, index) => ({
        id: `50000000-0000-4000-8000-${String(index + 1).padStart(12, "0")}`,
        parentId: null,
        planId,
        title: `Responsive fixture ${String(index + 1).padStart(3, "0")}`,
        description: `Description for responsive fixture ${index + 1}`,
        version: 1,
        status: "ready",
        kind: "implementation",
        dependencies: [],
        verificationCriteria: [],
        createdAt: "2026-11-10T12:00:00Z",
        updatedAt: null,
        currentExecutionId: null,
        attemptCount: 0
    }));
    const itemsById = new Map(items.map(item => [item.id, item]));
    const plan = {
        id: planId,
        title: "Performance fixture plan",
        body: "",
        checklist: [],
        status: "draft",
        version: 1,
        revision: 1,
        agreedRevision: null,
        agreedBy: null,
        agreedAt: null,
        createdAt: "2026-11-10T12:00:00Z",
        updatedAt: null
    };
    const handler = async route => {
        const request = route.request();
        assert.equal(request.method(), "GET", "The browser scenario must reject API mutations.");
        const url = new URL(request.url());
        const path = url.pathname;
        if (path === "/api/work-items") {
            const pageNumber = Number(url.searchParams.get("page") ?? "1");
            const start = (pageNumber - 1) * 100;
            await route.fulfill({
                json: {
                    page: pageNumber,
                    pageSize: 100,
                    totalCount: items.length,
                    unfilteredTotalCount: items.length,
                    totalPages: Math.ceil(items.length / 100),
                    items: items.slice(start, start + 100)
                }
            });
        } else if (path === "/api/plans") {
            await route.fulfill({
                json: { page: 1, pageSize: 100, totalCount: 1, totalPages: 1, items: [plan] }
            });
        } else if (path.endsWith("/executions") || path.endsWith("/reviews")) {
            await route.fulfill({ json: { items: [] } });
        } else if (path.endsWith("/changes")) {
            await route.fulfill({ contentType: "text/event-stream", body: "" });
        } else {
            const id = path.split("/").at(-1);
            const item = itemsById.get(id);
            assert.ok(item, `Unexpected API read: ${path}`);
            await route.fulfill({ headers: { ETag: '"1"' }, json: item });
        }
    };
    const assertNoHorizontalPageOverflow = async view => {
        const fits = await page.evaluate(() =>
            document.documentElement.scrollWidth <= document.documentElement.clientWidth &&
            document.body.scrollWidth <= document.documentElement.clientWidth);
        assert.ok(fits, `${view} must not create horizontal page overflow at 390px.`);
    };

    await page.route("**/api/**", handler);
    try {
        await page.setViewportSize({ width: 390, height: 900 });
        await page.goto(`${origin.origin}/work-items?view=tree`);
        const tree = page.getByRole("treegrid", { name: "Performance fixture plan work item hierarchy" });
        await tree.waitFor();
        assert.equal(await tree.locator(".work-item-tree-row").count(), items.length,
            "Hierarchy must render all items loaded across API pages.");
        await assertNoHorizontalPageOverflow("Hierarchy");

        const firstRow = tree.locator(".work-item-tree-row").first();
        assert.equal(await firstRow.getAttribute("tabindex"), "0", "A hierarchy row must receive keyboard focus.");
        await firstRow.press("Enter");
        await page.getByRole("dialog", { name: "Work item details" }).waitFor();
        await assertNoHorizontalPageOverflow("Hierarchy detail panel");
        await page.keyboard.press("Escape");
        await page.getByRole("dialog", { name: "Work item details" }).waitFor({ state: "detached" });

        await page.getByRole("button", { name: "Board", exact: true }).press("Enter");
        const board = page.locator(".work-item-board");
        await board.waitFor();
        assert.equal(await board.locator(".work-item-board-root").count(), items.length,
            "Board must render every root once.");
        await assertNoHorizontalPageOverflow("Board");

        await page.getByRole("button", { name: "Flat List", exact: true }).press("Enter");
        const flatList = page.getByRole("table", { name: "Flat list of work items" });
        await flatList.waitFor();
        await page.waitForFunction(expected =>
            document.querySelectorAll(".work-items-flat-list tbody tr").length === expected, items.length);
        assert.equal(await flatList.locator("tbody tr").count(), items.length,
            "Flat List must render all items loaded across API pages.");
        await assertNoHorizontalPageOverflow("Flat List");
        return {
            result: "PASS",
            checks: [
                "320 work items render in Hierarchy, Board, and Flat List at 390px.",
                "Hierarchy rows open the details dialog with Enter and close it with Escape.",
                "No view creates horizontal page overflow.",
                "Every intercepted API request is GET-only."
            ]
        };
    } finally {
        await page.unroute("**/api/**", handler);
    }
}
