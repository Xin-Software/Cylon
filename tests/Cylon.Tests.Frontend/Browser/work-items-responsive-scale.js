async (page) => {
    const assert = {
        ok(value, message) {
            if (!value) throw new Error(message);
        },
        equal(actual, expected, message = "Unexpected value") {
            if (actual !== expected) throw new Error(`${message}: expected ${expected}, got ${actual}`);
        }
    };
    const origin = page.url().match(/^(https?:\/\/[^/]+)/)?.[1];
    const hostname = origin?.match(/^https?:\/\/([^/:]+)/)?.[1];
    assert.ok(["127.0.0.1", "localhost", "[::1]"].includes(hostname),
        "Navigate to the worktree's loopback application before running this test.");

    const planId = "20000000-0000-4000-8000-000000000001";
    const roots = Array.from({ length: 320 }, (_, index) => ({
        id: `50000000-0000-4000-8000-${String(index + 1).padStart(12, "0")}`,
        parentId: null,
        planId,
        title: index === 0
            ? `Responsive fixture 001 — ${"long title ".repeat(16)}`
            : `Responsive fixture ${String(index + 1).padStart(3, "0")}`,
        description: index === 0
            ? "Long item description. ".repeat(180)
            : `Description for responsive fixture ${index + 1}`,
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
    const children = Array.from({ length: 24 }, (_, index) => ({
        ...roots[0],
        id: `60000000-0000-4000-8000-${String(index + 1).padStart(12, "0")}`,
        parentId: index === 0 ? roots[0].id : `60000000-0000-4000-8000-${String(index).padStart(12, "0")}`,
        title: index === 23
            ? `Deep work item ${index + 1} — ${"constrained title ".repeat(12)}`
            : `Responsive child ${index + 1}`,
        description: index === 23
            ? "Long deep-item description for panel scrolling. ".repeat(140)
            : `Description for responsive child ${index + 1}`
    }));
    const items = [...roots, ...children];
    const itemsById = new Map(items.map(item => [item.id, item]));
    const plan = {
        id: planId,
        title: "Performance fixture plan",
        body: "Long plan content for panel scrolling. ".repeat(240),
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
        const requestUrl = request.url();
        const path = requestUrl.match(/^https?:\/\/[^/]+([^?#]*)/)?.[1] ?? "/";
        if (path === "/api/work-items") {
            const pageNumber = Number(requestUrl.match(/[?&]page=([^&#]*)/)?.[1] ?? "1");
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
        } else if (path === `/api/plans/${planId}`) {
            await route.fulfill({ headers: { ETag: '"1"' }, json: plan });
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
    const assertDocumentFits = async (view, width, height) => {
        const dimensions = await page.evaluate(() => ({
            viewportWidth: window.innerWidth,
            viewportHeight: window.innerHeight,
            scrollWidth: document.documentElement.scrollWidth,
            scrollHeight: document.documentElement.scrollHeight
        }));
        const horizontalDelta = dimensions.scrollWidth - dimensions.viewportWidth;
        const verticalDelta = dimensions.scrollHeight - dimensions.viewportHeight;
        assert.ok(horizontalDelta <= 1,
            `${view} at ${width}x${height} has ${horizontalDelta}px horizontal document overflow.`);
        assert.ok(verticalDelta <= 1,
            `${view} at ${width}x${height} has ${verticalDelta}px vertical document overflow.`);
        return { view, width, height, horizontalDelta, verticalDelta };
    };
    const assertNoHorizontalPageOverflow = async view => {
        const fits = await page.evaluate(() =>
            document.documentElement.scrollWidth <= document.documentElement.clientWidth &&
            document.body.scrollWidth <= document.documentElement.clientWidth);
        assert.ok(fits, `${view} must not create horizontal page overflow at 390px.`);
    };
    const assertScrollablePanel = async (selector, label) => {
        const metrics = await page.locator(selector).evaluate(element => ({
            scrollHeight: element.scrollHeight,
            clientHeight: element.clientHeight,
            scrollWidth: element.scrollWidth,
            clientWidth: element.clientWidth,
            overflowX: getComputedStyle(element).overflowX,
            overflowY: getComputedStyle(element).overflowY
        }));
        assert.ok(metrics.scrollHeight > metrics.clientHeight,
            `${label} must contain vertically overflowing fixture content.`);
        assert.ok(["auto", "scroll"].includes(metrics.overflowY),
            `${label} must scroll vertically inside the panel.`);
        return metrics;
    };

    const panes = {
        explorer: page.locator(".work-items-workspace > .work-item-explorer"),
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
        row: document.activeElement?.closest(".work-item-tree-row")?.dataset.workItemId ?? ""
    }));
    const waitForActive = (predicate, message) =>
        page.waitForFunction(predicate, null, { timeout: 5000 }).catch(() => { throw new Error(message); });

    await page.route("**/api/**", handler);
    try {
        await page.setViewportSize({ width: 390, height: 900 });
        await page.goto(`${origin}/work-items?view=tree`);
        const tree = page.getByRole("treegrid", { name: "Performance fixture plan work item hierarchy" });
        await tree.waitFor();
        assert.equal(await tree.locator(".work-item-tree-row").count(), roots.length,
            "Hierarchy must render all root items loaded across API pages.");
        await assertStage("explorer");
        await assertNoHorizontalPageOverflow("Hierarchy explorer stage");

        const firstRow = tree.locator(".work-item-tree-row").first();
        assert.equal(await firstRow.getAttribute("tabindex"), "0", "A hierarchy row must receive keyboard focus.");
        await firstRow.press("Enter");
        await assertStage("inspector");
        await waitForActive(() => document.activeElement?.id === "work-item-detail-panel",
            "Explorer selection must move focus directly to the inspector.");
        await page.getByRole("heading", { name: roots[0].title, exact: true }).waitFor();
        assert.equal(await page.locator("[inert]").count(), 0, "The inspector stage must not isolate the page.");
        await assertNoHorizontalPageOverflow("Hierarchy inspector stage");

        await page.keyboard.press("Tab");
        assert.equal((await activeElement()).label, "Back to explorer", "Tab must reach the inspector Back control.");
        await page.keyboard.press("Enter");
        await assertStage("explorer");
        await waitForActive(() => document.activeElement?.classList.contains("work-item-tree-row"),
            "Back to explorer must restore focus to the selected tree row.");
        assert.equal(await firstRow.evaluate(element => element === document.activeElement), true,
            "Back to explorer must focus the originating explorer row.");

        await page.goto(`${origin}/work-items?view=tree&branch=${roots[0].id}&item=${children[0].id}`);
        await assertStage("inspector");
        await page.getByRole("heading", { name: children[0].title, exact: true }).waitFor();

        await page.setViewportSize({ width: 1440, height: 900 });
        for (const [name, pane] of Object.entries(panes))
            assert.ok(await pane.isVisible(), `The ${name} pane must be visible at 1440px.`);
        assert.equal(await page.locator(".work-items-stage-back:visible").count(), 0,
            "Back controls must be hidden at 1440px.");
        const boxes = await Promise.all(Object.values(panes).map(pane => pane.boundingBox()));
        assert.ok(boxes[0].x < boxes[1].x && boxes[0].y === boxes[1].y,
            "The explorer and inspector must sit side by side at 1440px.");
        await page.setViewportSize({ width: 390, height: 900 });
        await page.goto(`${origin}/work-items?view=tree`);
        await tree.waitFor();

        const viewGroup = page.getByRole("group", { name: "Work item view", exact: true });
        const boardView = viewGroup.getByRole("checkbox", { name: "Board", exact: true });
        await boardView.press("Enter");
        const board = page.locator(".work-item-board");
        await board.waitFor();
        assert.equal(await boardView.getAttribute("aria-checked"), "true",
            "The keyboard-selected Board view must be marked selected.");
        assert.equal(await viewGroup.getByRole("checkbox", { checked: true }).count(), 1,
            "Only one view may stay selected.");
        assert.equal(await board.locator(".work-item-board-root").count(), roots.length,
            "Board must render every root once.");
        await assertNoHorizontalPageOverflow("Board");

        const flatListView = viewGroup.getByRole("checkbox", { name: "Flat List", exact: true });
        await flatListView.press("Enter");
        const flatList = page.getByRole("table", { name: "Flat list of work items" });
        await flatList.waitFor();
        await page.waitForFunction(expected =>
            document.querySelectorAll(".work-items-flat-list tbody tr").length === expected, items.length);
        assert.equal(await flatListView.getAttribute("aria-checked"), "true",
            "The keyboard-selected Flat List view must be marked selected.");
        assert.equal(await viewGroup.getByRole("checkbox", { checked: true }).count(), 1,
            "Only one view may stay selected after switching.");
        assert.equal(await flatList.locator("tbody tr").count(), items.length,
            "Flat List must render all items loaded across API pages.");
        await assertNoHorizontalPageOverflow("Flat List");

        const viewportMeasurements = [];
        const panelMeasurements = [];
        for (const viewport of [
            { width: 390, height: 844 },
            { width: 1024, height: 768 },
            { width: 1440, height: 900 },
            { width: 1440, height: 600 }
        ]) {
            await page.setViewportSize(viewport);
            await page.goto(`${origin}/work-items?view=tree`);
            const hierarchyTree = page.getByRole("treegrid", {
                name: "Performance fixture plan work item hierarchy"
            });
            await hierarchyTree.waitFor();
            viewportMeasurements.push(await assertDocumentFits("Hierarchy explorer", viewport.width, viewport.height));
            panelMeasurements.push({
                view: "Hierarchy explorer",
                ...(await assertScrollablePanel(".work-item-explorer .work-items-pane-body", "Hierarchy explorer"))
            });

            const rootRow = hierarchyTree.locator(".work-item-tree-row").first();
            for (let index = 0; index < children.length; index++) {
                const parent = index === 0
                    ? rootRow
                    : page.locator(`#work-item-tree-row-${children[index - 1].id.replaceAll("-", "")}`);
                const child = page.locator(`#work-item-tree-row-${children[index].id.replaceAll("-", "")}`);
                await parent.focus();
                await parent.press("ArrowRight");
                await child.waitFor();
            }
            const deepestRow = page.locator(
                `#work-item-tree-row-${children.at(-1).id.replaceAll("-", "")}`
            );
            const dot = await deepestRow.locator(".work-item-status-dot").boundingBox();
            assert.ok(dot, "The deepest explorer row must show its status dot.");
            assert.ok(Math.abs(dot.width - dot.height) <= 1,
                `Status dot dimensions must match under deep nesting; got ${dot.width}x${dot.height}.`);
            assert.ok(Math.abs(dot.width - 7.2) <= 1,
                `Status dots must retain their intended 7.2px width; got ${dot.width}px.`);

            await deepestRow.press("Enter");
            const inspector = page.locator(".work-item-inspector-pane > .work-item-panel");
            await inspector.waitFor();
            viewportMeasurements.push(await assertDocumentFits("Hierarchy item inspector", viewport.width, viewport.height));
            panelMeasurements.push({
                view: "Hierarchy item inspector",
                ...(await assertScrollablePanel(".work-item-inspector-pane > .work-item-panel", "Hierarchy inspector"))
            });
            await inspector.locator("button").last().scrollIntoViewIfNeeded();
            assert.ok(await inspector.evaluate(element => element.scrollTop > 0),
                "The hierarchy inspector must expose its lower controls through panel scrolling.");

            if (viewport.width < 768) {
                const toolbarButton = page.getByRole("button", { name: "New work item", exact: true });
                const toolbarButtonBox = await toolbarButton.boundingBox();
                assert.ok(toolbarButtonBox && toolbarButtonBox.y + toolbarButtonBox.height <= viewport.height + 1,
                    "The wrapped Work Items toolbar must keep New work item reachable.");
            }

            await inspector.getByRole("button", { name: `Open plan ${plan.title}`, exact: true }).click();
            await page.getByRole("heading", { name: plan.title, exact: true }).waitFor();
            viewportMeasurements.push(await assertDocumentFits("Hierarchy plan inspector", viewport.width, viewport.height));
            const planInspector = page.locator(".work-item-inspector-pane > .work-item-panel");
            panelMeasurements.push({
                view: "Hierarchy plan inspector",
                ...(await assertScrollablePanel(".work-item-inspector-pane > .work-item-panel", "Long plan inspector"))
            });
            const finalPlanControl = planInspector.locator("button").last();
            await finalPlanControl.scrollIntoViewIfNeeded();
            const planControlReachability = await finalPlanControl.evaluate(control => {
                const panel = control.closest(".work-item-panel");
                const panelRect = panel.getBoundingClientRect();
                const controlRect = control.getBoundingClientRect();
                return {
                    panelScrollTop: panel.scrollTop,
                    controlInsidePanel: controlRect.top >= panelRect.top && controlRect.bottom <= panelRect.bottom
                };
            });
            assert.ok(planControlReachability.panelScrollTop > 0 && planControlReachability.controlInsidePanel,
                "The plan inspector must keep its lower controls reachable by scrolling.");

            await planInspector.getByRole("button", { name: /Back to (explorer|work item)/ }).click();
            if (viewport.width < 768) {
                const backToExplorer = page.getByRole("button", { name: "Back to explorer", exact: true });
                if (await backToExplorer.isVisible())
                    await backToExplorer.click();
            } else {
                await page.getByRole("button", { name: "Close work item details", exact: true }).click();
            }

            const viewGroupForBoard = page.getByRole("group", { name: "Work item view", exact: true });
            await viewGroupForBoard.getByRole("checkbox", { name: "Board", exact: true }).press("Enter");
            const boardPanel = page.locator(".work-item-board");
            await boardPanel.waitFor();
            viewportMeasurements.push(await assertDocumentFits("Board", viewport.width, viewport.height));
            panelMeasurements.push({
                view: "Board",
                ...(await assertScrollablePanel(".work-item-board-column", "Board column"))
            });
            await boardPanel.getByRole("button", {
                name: `Show details for ${roots[0].title}`,
                exact: true
            }).click();
            const boardInspector = page.locator("#work-item-detail-panel");
            await boardInspector.waitFor({ state: "visible" });
            viewportMeasurements.push(await assertDocumentFits("Board with item inspector", viewport.width, viewport.height));
            panelMeasurements.push({
                view: "Board item inspector",
                ...(await assertScrollablePanel("#work-item-detail-panel", "Board item inspector"))
            });
            await boardInspector.getByRole("button", { name: "Close work item details", exact: true }).click();
            await boardInspector.waitFor({ state: "detached" });

            const viewGroupForList = page.getByRole("group", { name: "Work item view", exact: true });
            await viewGroupForList.getByRole("checkbox", { name: "Flat List", exact: true }).press("Enter");
            const listPanel = page.locator(".work-item-flat-list-scroll");
            await listPanel.waitFor();
            viewportMeasurements.push(await assertDocumentFits("Flat List", viewport.width, viewport.height));
            panelMeasurements.push({
                view: "Flat List",
                ...(await assertScrollablePanel(".work-item-flat-list-scroll", "Flat List"))
            });
            await page.getByRole("button", {
                name: `Show details for ${roots[0].title}`,
                exact: true
            }).click();
            const listInspector = page.locator("#work-item-detail-panel");
            await listInspector.waitFor({ state: "visible" });
            viewportMeasurements.push(await assertDocumentFits("Flat List with item inspector", viewport.width, viewport.height));
            panelMeasurements.push({
                view: "Flat List item inspector",
                ...(await assertScrollablePanel("#work-item-detail-panel", "Flat List item inspector"))
            });
            await listInspector.getByRole("button", { name: "Close work item details", exact: true }).click();
            await listInspector.waitFor({ state: "detached" });
        }
        return {
            result: "PASS",
            viewportMeasurements,
            panelMeasurements,
            checks: [
                "344 work items render in Hierarchy, Board, and Flat List at 390px.",
                "At 390px, Hierarchy shows the explorer or inspector, and selection opens the inspector directly.",
                "The inspector Back control restores keyboard focus to the selected explorer row.",
                "A branch and item deep link opens the inspector stage at 390px.",
                "At 1440px, the explorer and inspector panes sit side by side without Back controls.",
                "All three views and their open item inspectors avoid document overflow at all four plan viewports.",
                "Explorer, inspector, board, flat-list, and docked item panels contain their own vertical overflow.",
                "Deeply nested status dots retain equal 7.2px dimensions.",
                "Every intercepted API request is GET-only."
            ]
        };
    } finally {
        await page.unroute("**/api/**", handler);
    }
}
