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
    const roots = Array.from({ length: 320 }, (_, index) => ({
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
    const children = [1, 2].map(index => ({
        ...roots[0],
        id: `60000000-0000-4000-8000-${String(index).padStart(12, "0")}`,
        parentId: roots[0].id,
        title: `Responsive child ${index}`,
        description: `Description for responsive child ${index}`
    }));
    const items = [...roots, ...children];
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

    const panes = {
        explorer: page.locator(".work-items-workspace > .work-item-explorer"),
        branch: page.locator(".work-items-workspace > .work-item-branch-pane"),
        inspector: page.locator(".work-items-workspace > .work-item-inspector-pane")
    };
    const assertStage = async stage => {
        await panes[stage].waitFor({ state: "visible" });
        for (const [name, pane] of Object.entries(panes))
            assert.equal(await pane.isVisible(), name === stage, `${name} visibility in the ${stage} stage`);
    };
    const activeElement = () => page.evaluate(() => ({
        id: document.activeElement?.id ?? "",
        label: document.activeElement?.getAttribute("aria-label") ?? "",
        row: document.activeElement?.closest("[data-branch-item-id]")?.dataset.branchItemId ?? ""
    }));
    const waitForActive = (predicate, message) =>
        page.waitForFunction(predicate, null, { timeout: 5000 }).catch(() => { throw new Error(message); });

    await page.route("**/api/**", handler);
    try {
        await page.setViewportSize({ width: 390, height: 900 });
        await page.goto(`${origin.origin}/work-items?view=tree`);
        const tree = page.getByRole("treegrid", { name: "Performance fixture plan work item hierarchy" });
        await tree.waitFor();
        assert.equal(await tree.locator(".work-item-tree-row").count(), roots.length,
            "Hierarchy must render all root items loaded across API pages.");
        await assertStage("explorer");
        await assertNoHorizontalPageOverflow("Hierarchy explorer stage");

        const firstRow = tree.locator(".work-item-tree-row").first();
        assert.equal(await firstRow.getAttribute("tabindex"), "0", "A hierarchy row must receive keyboard focus.");
        await firstRow.press("Enter");
        await assertStage("branch");
        await waitForActive(() => document.activeElement?.id === "work-item-branch-heading",
            "Explorer selection must move focus to the branch heading.");
        await assertNoHorizontalPageOverflow("Hierarchy branch stage");
        assert.equal(await page.getByRole("dialog").count(), 0, "The narrow inspector must not open a dialog.");

        await page.getByRole("button", { name: `Inspect ${children[1].title}`, exact: true }).press("Enter");
        await assertStage("inspector");
        await waitForActive(() => document.activeElement?.id === "work-item-detail-panel",
            "Branch selection must move focus to the inspector.");
        await page.getByRole("heading", { name: children[1].title, exact: true }).waitFor();
        assert.equal(await page.locator("[inert]").count(), 0, "The inspector stage must not isolate the page.");
        await assertNoHorizontalPageOverflow("Hierarchy inspector stage");

        await page.keyboard.press("Tab");
        assert.equal((await activeElement()).label, "Back to branch", "Tab must reach the inspector Back control.");
        await page.keyboard.press("Enter");
        await assertStage("branch");
        await waitForActive(() => document.activeElement?.closest("[data-branch-item-id]") !== null,
            "Back to branch must restore focus to the inspected row.");
        assert.equal((await activeElement()).row, children[1].id.replaceAll("-", ""),
            "Back to branch must focus the originating branch row.");

        await page.locator("#work-item-branch-heading").focus();
        await page.keyboard.press("Shift+Tab");
        assert.equal((await activeElement()).label, "Back to explorer", "Shift+Tab must reach the branch Back control.");
        await page.keyboard.press("Space");
        await assertStage("explorer");
        await waitForActive(() => document.activeElement?.classList.contains("work-item-tree-row"),
            "Back to explorer must restore focus to the branch row.");
        assert.equal(await firstRow.evaluate(element => element === document.activeElement), true,
            "Back to explorer must focus the originating explorer row.");

        await page.goto(`${origin.origin}/work-items?view=tree&branch=${roots[0].id}&item=${children[0].id}`);
        await assertStage("inspector");
        await page.getByRole("heading", { name: children[0].title, exact: true }).waitFor();

        await page.setViewportSize({ width: 1440, height: 900 });
        for (const [name, pane] of Object.entries(panes))
            assert.ok(await pane.isVisible(), `The ${name} pane must be visible at 1440px.`);
        assert.equal(await page.locator(".work-items-stage-back:visible").count(), 0,
            "Back controls must be hidden at 1440px.");
        const boxes = await Promise.all(Object.values(panes).map(pane => pane.boundingBox()));
        assert.ok(boxes[0].x < boxes[1].x && boxes[1].x < boxes[2].x && boxes[0].y === boxes[2].y,
            "The three panes must sit side by side at 1440px.");
        await page.setViewportSize({ width: 390, height: 900 });
        await page.goto(`${origin.origin}/work-items?view=tree`);
        await tree.waitFor();

        await page.getByRole("button", { name: "Board", exact: true }).press("Enter");
        const board = page.locator(".work-item-board");
        await board.waitFor();
        assert.equal(await board.locator(".work-item-board-root").count(), roots.length,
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
                "322 work items render in Hierarchy, Board, and Flat List at 390px.",
                "At 390px, Hierarchy shows one stage at a time and selection advances explorer, branch, and inspector.",
                "Keyboard-reachable Back controls return to the previous stage and restore focus to the originating row.",
                "A branch and item deep link opens the inspector stage at 390px.",
                "At 1440px, the explorer, branch, and inspector panes sit side by side without Back controls.",
                "No view creates horizontal page overflow.",
                "Every intercepted API request is GET-only."
            ]
        };
    } finally {
        await page.unroute("**/api/**", handler);
    }
}
