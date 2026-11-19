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
        for (const item of hierarchy.filter(item => item.parentId)) {
            const offset = await page.locator(
                `#work-item-tree-row-${item.id.replaceAll("-", "")} .work-item-tree-indent`
            ).evaluate((indent, parentId) => {
                const range = document.createRange();
                range.setStart(indent.firstChild, indent.textContent.length - 1);
                range.setEnd(indent.firstChild, indent.textContent.length);
                const connector = range.getBoundingClientRect();
                const expander = document.querySelector(
                    `#work-item-tree-row-${parentId.replaceAll("-", "")} .work-item-tree-expander`
                ).getBoundingClientRect();
                return Math.abs(connector.x + connector.width / 2 - expander.x - expander.width / 2);
            }, item.parentId);
            assert.ok(offset <= 1, `${item.title}: the connector must align within 1px of its parent chevron.`);
        }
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
        await panel.getByRole("list", { name: "Children" })
            .getByRole("button", { name: /^Level 4 branch\b/ }).click();
        await panel.getByRole("heading", { name: "Level 4 branch", exact: true }).waitFor();
        await panel.getByRole("button", { name: "Close work item details" }).click();
        await panel.waitFor({ state: "detached" });

        await page.getByRole("textbox", { name: "Search work items" }).fill("");
        await page.setViewportSize({ width: 1440, height: 900 });
        await page.getByRole("button", { name: "Expand all", exact: true }).click();
        const branchHeading = page.locator("#work-item-branch-heading");
        const inspector = page.getByRole("complementary", { name: "Work item details" });
        const branchRows = page.locator(".work-item-branch-row");
        const selection = () => {
            const query = new URL(page.url()).searchParams;
            return { branch: query.get("branch"), item: query.get("item") };
        };
        await row(2).click();
        await branchHeading.filter({ hasText: "Level 1 branch" }).waitFor();
        await inspector.getByRole("heading", { name: "Level 1 branch", exact: true }).waitFor();
        assert.equal(await row(2).getAttribute("aria-selected"), "true",
            "Explorer selection must mark the explorer row.");
        assert.equal(JSON.stringify(selection()), JSON.stringify({ branch: itemId(2), item: itemId(2) }),
            "Explorer selection must set the branch and the inspected item in the URL.");
        assert.equal(await page.locator("[data-branch-summary]").textContent().then(text => text.trim()),
            "2 children · 6 descendants");

        const childrenTab = page.getByRole("tab", { name: "Children (2)", exact: true });
        const descendantsTab = page.getByRole("tab", { name: "All Descendants (6)", exact: true });
        assert.equal(await childrenTab.getAttribute("aria-selected"), "true", "Children must be the initial tab.");
        assert.equal(await branchRows.count(), 2, "Children must list only direct children.");
        await descendantsTab.click();
        assert.equal(await descendantsTab.getAttribute("aria-selected"), "true");
        assert.equal(await childrenTab.getAttribute("aria-selected"), "false");
        assert.equal(await branchRows.count(), 6, "All Descendants must list every nested descendant.");
        await descendantsTab.press("ArrowLeft");
        assert.equal(await childrenTab.getAttribute("aria-selected"), "true", "Arrow Left must select Children.");
        assert.equal(await branchRows.count(), 2);
        await childrenTab.press("ArrowRight");
        assert.equal(await descendantsTab.getAttribute("aria-selected"), "true", "Arrow Right must select All Descendants.");

        await page.getByRole("button", { name: "Inspect Level 4 branch", exact: true }).click();
        await inspector.getByRole("heading", { name: "Level 4 branch", exact: true }).waitFor();
        assert.equal(await page.getByRole("button", { name: "Inspect Level 4 branch", exact: true })
            .getAttribute("aria-current"), "true", "Row inspection must mark the inspected row.");
        assert.equal(await branchHeading.textContent().then(text => text.trim()), "Level 1 branch",
            "Row inspection must keep the selected branch.");
        assert.equal(await descendantsTab.getAttribute("aria-selected"), "true", "Row inspection must keep the tab.");
        assert.equal(await branchRows.count(), 6, "Row inspection must keep the branch rows.");
        assert.equal(await row(2).getAttribute("aria-selected"), "true",
            "Row inspection must keep the explorer selection.");
        assert.equal(JSON.stringify(selection()), JSON.stringify({ branch: itemId(2), item: itemId(5) }),
            "Row inspection must change only the inspected item in the URL.");

        await inspector.getByRole("button", { name: "Close work item details" }).click();
        await inspector.waitFor({ state: "detached" });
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
                "At 1440px, explorer selection sets the branch and inspector, and both persist in the URL.",
                "Children and All Descendants tabs switch by mouse and arrow keys with accurate counts.",
                "Branch row inspection updates only the inspector and keeps the branch, tab, rows, and explorer selection.",
                "Board expansion and Flat List render distinct views without API mutations."
            ]
        };
    } finally {
        await page.unroute("**/api/**", handler);
    }
}
