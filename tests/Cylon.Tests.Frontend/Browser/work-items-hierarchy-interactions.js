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
        dependencies: [itemId(7)],
        verificationCriteria: [],
        createdAt: timestamp,
        updatedAt: null,
        currentExecutionId: null,
        attemptCount: 0
    });
    hierarchy[6].dependencies = ["70000000-0000-4000-8000-000000000001"];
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
    let planDetailReads = 0;
    let creationCount = 0;
    let listReadsAfterCreation = 0;
    const itemReadsAfterCreation = new Set();
    const handler = async route => {
        const request = route.request();
        const path = new URL(request.url()).pathname;
        if (request.method() === "POST") {
            assert.equal(path, `/api/work-items/${itemId(1)}/decomposition`);
            assert.equal(request.headers()["if-match"], '"1"');
            const body = request.postDataJSON();
            assert.equal(body.children.length, 1);
            assert.equal(body.children[0].title, "Browser created child");
            hierarchy.push({ ...hierarchy[0], id: itemId(9), parentId: itemId(1),
                title: "Browser created child", status: "backlog" });
            creationCount++;
            await route.fulfill({ json: { ids: [itemId(9)] } });
            return;
        }
        assert.equal(request.method(), "GET");
        if (path === "/api/work-items") {
            if (creationCount) listReadsAfterCreation++;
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
        } else if (path === `/api/plans/${planId}`) {
            planDetailReads++;
            await route.fulfill({ headers: { ETag: '"1"' }, json: plan });
        } else if (path.endsWith("/executions") || path.endsWith("/reviews")) {
            await route.fulfill({ json: { items: [] } });
        } else if (path.endsWith("/changes")) {
            await route.fulfill({ status: 204 });
        } else {
            const item = hierarchy.find(value => path === `/api/work-items/${value.id}`);
            assert.ok(item, `Unexpected API read: ${path}`);
            if (creationCount) itemReadsAfterCreation.add(item.id);
            await route.fulfill({ headers: { ETag: '"1"' }, json: item });
        }
    };
    const row = index => page.locator(`#work-item-tree-row-${itemId(index).replaceAll("-", "")}`);
    const targetTitle = "Deep match target";
    const targetId = itemId(7);
    const targetIdN = targetId.replaceAll("-", "");

    await page.route("**/api/**", handler);
    try {
        await page.addInitScript(() => {
            sessionStorage.removeItem("cylon.work-items.expanded");
            window.EventSource = class {
                addEventListener() { }
                close() { }
            };
        });
        await page.goto(`${origin.origin}/work-items?status=backlog&status=ready&status=done&status=cancelled&kind=implementation&plan=${planId}`);
        await page.getByRole("treegrid", { name: "Deep hierarchy fixture work item hierarchy" }).waitFor();
        assert.ok(!new URL(page.url()).searchParams.has("plan"),
            "Legacy plan filters must be removed from the URL.");
        assert.equal(await page.getByText("Plan filter", { exact: true }).count(), 0,
            "The toolbar must not expose a plan filter.");
        assert.equal(await page.locator(".work-item-tree-row").count(), 1,
            "The unexpanded hierarchy must show only its root.");
        assert.equal(await row(1).getAttribute("aria-level"), "1");
        assert.equal(await row(1).getAttribute("aria-expanded"), "false");
        const planGroupToggle = () => page.getByRole("button", {
            name: /(?:Expand|Collapse) Deep hierarchy fixture group/
        });
        await planGroupToggle().click();
        assert.equal(await page.locator(".work-item-tree-row").count(), 0,
            "The plan group control must expand or collapse rows only.");
        assert.equal(planDetailReads, 0,
            "Expanding the plan group must not select or load its plan.");
        await page.getByRole("button", { name: "Expand all", exact: true }).click();
        assert.equal(await page.locator(".work-item-tree-row").count(), hierarchy.length,
            "Expand all must open closed plan groups and nested branches.");
        await page.getByRole("button", { name: "Collapse all", exact: true }).click();
        assert.equal(await page.locator(".work-item-tree-row").count(), 0,
            "Collapse all must close plan groups and nested branches.");
        await planGroupToggle().click();
        assert.equal(await page.locator(".work-item-tree-row").count(), 1);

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
        assert.equal(await page.locator(".work-item-tree-row").count(), 0);
        await planGroupToggle().click();

        await page.getByRole("textbox", { name: "Search work items" }).fill(targetTitle);
        await page.locator(`#work-item-tree-row-${targetIdN}`).waitFor();
        await page.getByRole("button", { name: "Collapse all", exact: true }).click();
        assert.equal(await page.locator(".work-item-tree-row").count(), 0,
            "Collapse all must close the plan group during search.");
        await page.getByRole("button", { name: "Expand all", exact: true }).click();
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
        const staticTree = panel.locator(".work-item-inspector-hierarchy-tree");
        await staticTree.getByRole("button", { name: "Level 5 branch", exact: true }).waitFor();
        await staticTree.getByText(targetTitle, { exact: true }).waitFor();
        assert.equal(await staticTree.getByText("Level 4 branch", { exact: true }).count(), 0,
            "The static tree must not repeat ancestors beyond the direct parent.");
        await panel.getByRole("heading", { name: "Dependencies", exact: true }).waitFor();
        assert.equal(await panel.locator('[data-dependency-list="depends-on"]')
            .getByText("70000000-0000-4000-8000-000000000001", { exact: true }).count(), 1,
        "Unknown dependency IDs must remain visible.");
        await panel.locator('[data-dependency-list="required-by"]')
            .getByRole("button", { name: /Unmatched sibling/ }).waitFor();
        await panel.locator('[data-dependency-list="required-by"]')
            .getByRole("button", { name: /Unmatched sibling/ }).click();
        await panel.getByRole("heading", { name: "Unmatched sibling", exact: true }).waitFor();
        await panel.locator('[data-dependency-list="depends-on"]')
            .getByRole("button", { name: /Deep match target/ }).click();
        await panel.getByRole("heading", { name: targetTitle, exact: true }).waitFor();
        await staticTree.getByRole("button", { name: "Level 5 branch", exact: true }).click();
        await panel.getByRole("heading", { name: "Level 5 branch", exact: true }).waitFor();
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
        const inspector = page.getByRole("complementary", { name: "Work item details" });
        const selection = () => {
            const query = new URL(page.url()).searchParams;
            return { branch: query.get("branch"), item: query.get("item") };
        };
        await row(2).click();
        await inspector.getByRole("heading", { name: "Level 1 branch", exact: true }).waitFor();
        assert.equal(await row(2).getAttribute("aria-selected"), "true",
            "Explorer selection must mark the explorer row.");
        assert.equal(JSON.stringify(selection()), JSON.stringify({ branch: itemId(2), item: itemId(2) }),
            "Explorer selection must set the selected row and inspected item in the URL.");
        assert.equal(await page.locator(".work-item-branch-pane").count(), 0,
            "Hierarchy must not render a middle branch pane.");
        await inspector.locator(`[data-inspector-child-id="${itemId(3).replaceAll("-", "")}"]`).click();
        await inspector.getByRole("heading", { name: "Level 2 branch", exact: true }).waitFor();
        assert.equal(await row(2).getAttribute("aria-selected"), "true",
            "Inspector navigation must preserve the selected explorer row.");
        assert.equal(JSON.stringify(selection()), JSON.stringify({ branch: itemId(2), item: itemId(3) }),
            "Inspector navigation must change only the inspected item in the URL.");

        await inspector.getByRole("button", { name: "Close work item details" }).click();
        await inspector.waitFor({ state: "detached" });

        let acceptPlanNavigation = false;
        let planNavigationDialogs = 0;
        const planNavigationDialog = async dialog => {
            assert.ok(dialog.message().includes("unsaved plan changes"),
                "Plan navigation must explain that unsaved changes can be lost.");
            planNavigationDialogs++;
            if (acceptPlanNavigation)
                await dialog.accept();
            else
                await dialog.dismiss();
        };
        page.on("dialog", planNavigationDialog);
        const planInspector = page.getByRole("complementary", { name: "Plan editor" });
        await page.getByRole("button", { name: "Open plan Deep hierarchy fixture" }).click();
        await planInspector.getByRole("tab", { name: "Content" }).waitFor();
        assert.equal(planDetailReads, 1, "Selecting a plan must load its full detail.");
        await planInspector.getByRole("button", { name: "Edit", exact: true }).click();
        await planInspector.getByRole("textbox", { name: "Title" }).fill("Unsaved plan title");
        await page.getByRole("button", { name: "Collapse Deep hierarchy fixture group" }).click();
        await page.getByRole("button", { name: "Expand Deep hierarchy fixture group" }).click();
        assert.equal(await planInspector.getByRole("textbox", { name: "Title" }).inputValue(),
            "Unsaved plan title", "Group expansion must not select another record or lose plan drafts.");
        assert.equal(planNavigationDialogs, 0,
            "Group expansion must not prompt to discard plan drafts.");
        await row(1).click();
        await planInspector.getByRole("textbox", { name: "Title" }).waitFor();
        assert.equal(await planInspector.getByRole("textbox", { name: "Title" }).inputValue(),
            "Unsaved plan title", "Cancelling navigation must preserve the plan draft.");
        assert.equal(planNavigationDialogs, 1);
        acceptPlanNavigation = true;
        await row(1).click();
        const workItemInspector = page.getByRole("complementary", { name: "Work item details" });
        await workItemInspector.getByRole("heading", { name: "Level 0 branch", exact: true }).waitFor();
        assert.equal(planNavigationDialogs, 2,
            "Leaving the plan inspector must require an explicit discard decision.");
        const associatedPlanPrecedesDescription = await workItemInspector.evaluate(element =>
            Boolean(element.querySelector("[data-inspector-plan]")?.compareDocumentPosition(
                element.querySelector("[data-inspector-description]")) & Node.DOCUMENT_POSITION_FOLLOWING));
        assert.ok(associatedPlanPrecedesDescription,
            "The associated plan must appear before the work item description.");
        await page.setViewportSize({ width: 390, height: 844 });
        for (const selector of ["[data-inspector-plan-row] .work-item-inspector-row-title",
            "[data-inspector-current] .work-item-inspector-row-title"]) {
            const fits = await workItemInspector.locator(selector).evaluate(element => {
                const original = element.textContent;
                element.textContent = "UnbrokenTitle".repeat(20);
                const fits = element.scrollWidth <= element.clientWidth;
                element.textContent = original;
                return fits;
            });
            assert.ok(fits, `${selector} must wrap long titles at narrow widths.`);
        }
        await page.setViewportSize({ width: 1440, height: 900 });
        const treePlan = workItemInspector.locator("[data-inspector-plan-row]");
        await treePlan.getByRole("button", { name: "Deep hierarchy fixture", exact: true }).waitFor();
        const titleAddChild = workItemInspector.locator("header").getByRole("button", { name: "Add child" });
        await titleAddChild.click();
        assert.equal(await titleAddChild.getAttribute("aria-expanded"), "true", "Add child opens the form.");
        assert.equal(await workItemInspector.locator("#work-item-inspector-add-child").isVisible(), true);
        await titleAddChild.click();
        await treePlan.getByRole("button", { name: "Deep hierarchy fixture", exact: true }).click();
        await planInspector.getByRole("tab", { name: "Content" }).waitFor();
        await planInspector.getByRole("button", { name: "Back to work item" }).click();
        await workItemInspector.getByRole("heading", { name: "Level 0 branch", exact: true }).waitFor();
        page.off("dialog", planNavigationDialog);

        await page.getByRole("button", { name: "Collapse all", exact: true }).click();
        const viewGroup = page.getByRole("group", { name: "Work item view", exact: true });
        const viewControls = {
            Hierarchy: viewGroup.getByRole("checkbox", { name: "Hierarchy", exact: true }),
            "Flat List": viewGroup.getByRole("checkbox", { name: "Flat List", exact: true })
        };
        assert.equal(await viewGroup.getByRole("checkbox").count(), 2,
            "The view selector must contain two named choices.");
        const assertSelectedView = async selected => {
            for (const [view, control] of Object.entries(viewControls))
                assert.equal(await control.getAttribute("aria-checked"), String(view === selected),
                    `${view} selection state`);
        };
        await assertSelectedView("Hierarchy");
        await viewControls.Hierarchy.focus();
        await page.keyboard.press("Tab");
        assert.equal(await viewControls["Flat List"].evaluate(element => element === document.activeElement),
            true, "Keyboard focus must move from Hierarchy to Flat List.");
        await page.keyboard.press("Enter");
        const flatList = page.getByRole("table", { name: "Flat list of work items" });
        await flatList.waitFor();
        assert.equal(new URL(page.url()).searchParams.get("view"), "list",
            "Selecting Flat List must preserve its URL view state.");
        await assertSelectedView("Flat List");
        assert.equal(await flatList.locator("tbody tr").count(), hierarchy.length,
            "Flat List must show each matching item as one row.");
        assert.equal(await flatList.locator(`[data-work-item-id="${targetIdN}"]`).count(), 1);
        const parentPath = flatList.locator(`[data-work-item-id="${targetIdN}"] .work-item-parent-path`);
        assert.equal(await parentPath.getByRole("button").count(), 6,
            "The deep item's parent path must include all six ancestors.");
        const dialog = page.getByRole("dialog", { name: "Work item details" });
        if (await dialog.isVisible())
            await dialog.getByRole("button", { name: "Close work item details" }).click();
        const title = flatList.getByRole("button", { name: "Show details for Level 0 branch", exact: true });
        const boundsBefore = await flatList.boundingBox();
        await title.click();
        await dialog.getByRole("heading", { name: "Level 0 branch", exact: true }).waitFor();
        const boundsAfter = await flatList.boundingBox();
        assert.equal(boundsAfter.width, boundsBefore.width, "Opening details must preserve table width.");
        await dialog.getByRole("tab", { name: "Children" }).click();
        await dialog.getByRole("button", { name: /Level 1 branch/ }).click();
        await dialog.getByRole("heading", { name: "Level 1 branch", exact: true }).waitFor();
        await dialog.getByRole("button", { name: "Close work item details" }).click();
        await dialog.waitFor({ state: "detached" });
        await page.waitForFunction(element => document.activeElement === element, await title.elementHandle());
        await parentPath.getByRole("button", { name: "Level 2 branch", exact: true }).click();
        await dialog.getByRole("heading", { name: "Level 2 branch", exact: true }).waitFor();
        await dialog.getByRole("button", { name: "Close work item details" }).click();

        await viewControls.Hierarchy.click();
        await row(1).click();
        const creationInspector = page.getByRole("complementary", { name: "Work item details" });
        await creationInspector.getByRole("heading", { name: "Level 0 branch", exact: true }).waitFor();
        await creationInspector.locator("header").getByRole("button", { name: "Add child" }).click();
        const form = creationInspector.getByRole("region", { name: "Add child work item" });
        await form.getByLabel("Title", { exact: true }).fill("Browser created child");
        await form.getByLabel("Title", { exact: true }).press("Tab");
        await form.getByRole("button", { name: "Add child", exact: true }).click();
        await form.getByRole("status").getByText("Child created. Current item and children are refreshed.").waitFor();
        await creationInspector.locator(`[data-inspector-child-id="${itemId(9).replaceAll("-", "")}"]`)
            .getByText("Browser created child", { exact: true }).waitFor();
        assert.equal(creationCount, 1, "The form must submit one decomposition request.");
        assert.equal(listReadsAfterCreation, 0, "Child creation must avoid a full list refresh.");
        assert.ok(itemReadsAfterCreation.has(itemId(9)), "The page must fetch the created child by ID.");
        assert.ok(itemReadsAfterCreation.has(itemId(1)), "The page must fetch the changed parent by ID.");

        return {
            result: "PASS",
            checks: [
                "A six-level hierarchy expands and collapses through row and scope controls.",
                "Deep filtering preserves every ancestor and removes an unmatched sibling.",
                "The inspector shows only the direct parent, current item, and direct children.",
                "Dependencies show separate lists, unknown IDs, status, and item navigation.",
                "Panel navigation works through breadcrumbs, direct children, and flat-list parent paths.",
                "At 1440px, explorer selection opens the inspector and preserves the selected row in the URL.",
                "Inspector links update the inspected item without changing the selected explorer row.",
                "The labeled toggle group keeps one view selected and switches views with keyboard controls.",
                "Hierarchy and Flat List render distinct views.",
                "Child creation submits decomposition and refreshes the changed hierarchy rows by ID."
            ]
        };
    } finally {
        await page.unroute("**/api/**", handler);
    }
}
