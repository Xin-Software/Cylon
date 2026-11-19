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
    const itemId = index => `50000000-0000-4000-8000-${String(index).padStart(12, "0")}`;
    const timestamp = "2026-11-10T12:00:00Z";
    const hierarchy = Array.from({ length: 7 }, (_, index) => ({
        id: itemId(index + 1),
        parentId: index === 0 ? null : itemId(index),
        planId,
        title: index === 6 ? "Deep match target" : `Level ${index} branch`,
        description: `Description for level ${index}`,
        version: 1,
        status: index === 0 ? "backlog" : index === 6 ? "done" : "ready",
        kind: "implementation",
        dependencies: [],
        verificationCriteria: [],
        createdAt: timestamp,
        updatedAt: null,
        currentExecutionId: null,
        attemptCount: 0
    }));
    hierarchy.push({
        id: itemId(8),
        parentId: itemId(2),
        planId,
        title: "Unmatched sibling",
        description: "This branch must not appear in the filtered hierarchy.",
        version: 1,
        status: "cancelled",
        kind: "implementation",
        dependencies: [],
        verificationCriteria: [],
        createdAt: timestamp,
        updatedAt: null,
        currentExecutionId: null,
        attemptCount: 0
    });
    const plan = {
        id: planId,
        title: "Deep hierarchy fixture",
        body: "",
        checklist: [],
        status: "draft",
        version: 1,
        revision: 1,
        agreedRevision: null,
        agreedBy: null,
        agreedAt: null,
        createdAt: timestamp,
        updatedAt: null
    };
    const handler = async route => {
        const request = route.request();
        assert.equal(request.method(), "GET", "This browser scenario must remain read-only.");
        const path = new URL(request.url()).pathname;
        if (path === "/api/work-items") {
            await route.fulfill({
                json: {
                    page: 1,
                    pageSize: 100,
                    totalCount: hierarchy.length,
                    unfilteredTotalCount: hierarchy.length,
                    totalPages: 1,
                    items: hierarchy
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
            const item = hierarchy.find(value => path === `/api/work-items/${value.id}`);
            assert.ok(item, `Unexpected API read: ${path}`);
            await route.fulfill({ headers: { ETag: '"1"' }, json: item });
        }
    };
    const row = index => page.locator(`#work-item-tree-row-${itemId(index).replaceAll("-", "")}`);
    const targetTitle = "Deep match target";
    const targetId = itemId(7);
    const targetIdN = targetId.replaceAll("-", "");

    await page.route("**/api/**", handler);
    try {
        await page.addInitScript(() => sessionStorage.removeItem("cylon.work-items.expanded"));
        await page.goto(`${origin.origin}/work-items`);
        await page.getByRole("treegrid", { name: "Deep hierarchy fixture work item hierarchy" }).waitFor();
        assert.equal(await page.locator(".work-item-tree-row").count(), 1,
            "The unexpanded hierarchy must show only its root.");
        assert.equal(await row(1).getAttribute("aria-level"), "1");
        assert.equal(await row(1).getAttribute("aria-expanded"), "false");

        await page.getByRole("button", { name: "Expand Level 0 branch", exact: true }).click();
        await row(2).waitFor();
        assert.equal(await page.locator(".work-item-tree-row").count(), 2,
            "Expanding the root must reveal only its direct children.");
        await page.getByRole("button", { name: "Collapse Level 0 branch", exact: true }).click();
        assert.equal(await page.locator(".work-item-tree-row").count(), 1,
            "Collapsing the root must hide its descendants.");

        await page.getByRole("button", { name: "Expand all", exact: true }).click();
        assert.equal(await page.locator(".work-item-tree-row").count(), hierarchy.length,
            "Expand all must reveal every nested level and sibling.");
        assert.equal(await row(7).getAttribute("aria-level"), "7",
            "The fixture must contain six nested levels below its root.");
        await page.getByRole("button", { name: "Collapse all", exact: true }).click();
        assert.equal(await page.locator(".work-item-tree-row").count(), 1);

        await page.getByRole("textbox", { name: "Search work items" }).fill(targetTitle);
        await page.locator(`#work-item-tree-row-${targetIdN}`).waitFor();
        assert.equal(await page.locator(".work-item-tree-row").count(), 7,
            "Filtering must retain the target and its six ancestors only.");
        for (let index = 1; index <= 6; index++) {
            assert.equal(await row(index).getAttribute("data-context"), "true",
                `Ancestor ${index} must be a context row.`);
        }
        assert.equal(await row(7).getAttribute("data-context"), "false",
            "The matching target must remain a direct match.");
        assert.equal(await row(7).getAttribute("aria-level"), "7");
        assert.equal(await row(8).count(), 0, "The unmatched sibling must be filtered out.");

        await page.locator(`#work-item-tree-row-${targetIdN}`).click();
        const panel = page.getByRole("complementary", { name: "Work item details" });
        await panel.getByRole("heading", { name: targetTitle, exact: true }).waitFor();
        await panel.getByRole("navigation", { name: "Work item ancestors" })
            .getByRole("button", { name: "Level 3 branch", exact: true }).click();
        await panel.getByRole("heading", { name: "Level 3 branch", exact: true }).waitFor();
        await panel.getByRole("tab", { name: "Children", exact: true }).click();
        await panel.getByRole("button", { name: "Level 4 branch · Ready", exact: true }).click();
        await panel.getByRole("heading", { name: "Level 4 branch", exact: true }).waitFor();
        await panel.getByRole("button", { name: "Close work item details" }).click();
        await panel.waitFor({ state: "detached" });

        await page.getByRole("textbox", { name: "Search work items" }).fill("");
        await page.getByRole("button", { name: "Collapse all", exact: true }).click();
        await page.getByRole("button", { name: "Board", exact: true }).click();
        const board = page.locator(".work-item-board");
        await board.waitFor();
        assert.equal(await board.locator(".work-item-board-root").count(), 1,
            "The Board must show the matching branch root once.");
        await board.getByRole("button", { name: "Expand Level 0 branch", exact: true }).click();
        await board.getByText("Level 1 branch", { exact: true }).waitFor();
        assert.equal(await board.locator(".work-item-board-entry").count(), 2,
            "Board expansion must reveal direct children without duplicating descendants.");

        await page.getByRole("button", { name: "Flat List", exact: true }).click();
        const flatList = page.getByRole("table", { name: "Flat list of work items" });
        await flatList.waitFor();
        assert.equal(await flatList.locator("tbody tr").count(), hierarchy.length,
            "Flat List must show each matching item as one row.");
        assert.equal(await flatList.locator(`[data-work-item-id="${targetIdN}"]`).count(), 1);
        const parentPath = flatList.locator(`[data-work-item-id="${targetIdN}"] .work-item-parent-path`);
        assert.equal(await parentPath.getByRole("button").count(), 6,
            "The deep item's parent path must include all six ancestors.");
        await parentPath.getByRole("button", { name: "Level 2 branch", exact: true }).click();
        await page.getByRole("complementary", { name: "Work item details" })
            .getByRole("heading", { name: "Level 2 branch", exact: true }).waitFor();

        return {
            result: "PASS",
            checks: [
                "A six-level hierarchy expands and collapses through row and scope controls.",
                "Deep filtering preserves every ancestor and removes an unmatched sibling.",
                "Panel navigation works through ancestors, direct children, and flat-list parent paths.",
                "Board expansion and Flat List render distinct views without API mutations."
            ]
        };
    } finally {
        await page.unroute("**/api/**", handler);
    }
}
