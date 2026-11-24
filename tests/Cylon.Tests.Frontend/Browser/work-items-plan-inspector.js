async (page) => {
    const assert = {
        ok(value, message) {
            if (!value) throw new Error(message);
        },
        equal(actual, expected, message = "Unexpected value") {
            if (actual !== expected) throw new Error(`${message}: expected ${expected}, got ${actual}`);
        }
    };
    const origin = new URL(page.url()).origin;
    assert.ok(["127.0.0.1", "localhost", "[::1]"].includes(new URL(origin).hostname),
        "Navigate to the worktree's loopback application before running this test.");

    const planId = "20000000-0000-4000-8000-000000000001";
    const item = {
        id: "50000000-0000-4000-8000-000000000001",
        parentId: null,
        planId,
        title: "Plan inspector fixture item",
        description: "Controlled item fixture.",
        version: 1,
        status: "ready",
        kind: "implementation",
        dependencies: [],
        verificationCriteria: [],
        createdAt: "2026-11-10T12:00:00Z",
        updatedAt: null,
        currentExecutionId: null,
        attemptCount: 0
    };
    let plan = {
        id: planId,
        title: "Plan inspector fixture",
        body: "Controlled plan body.",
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
    let planDetailReads = 0;
    const mutations = [];
    const handler = async route => {
        const request = route.request();
        const path = new URL(request.url()).pathname;
        if (request.method() === "GET") {
            if (path === "/api/work-items") {
                await route.fulfill({
                    json: {
                        page: 1,
                        pageSize: 100,
                        totalCount: 1,
                        unfilteredTotalCount: 1,
                        totalPages: 1,
                        items: [item]
                    }
                });
            } else if (path === "/api/plans") {
                await route.fulfill({
                    json: { page: 1, pageSize: 100, totalCount: 1, totalPages: 1, items: [plan] }
                });
            } else if (path === `/api/plans/${planId}`) {
                planDetailReads++;
                await route.fulfill({ headers: { ETag: `"${plan.version}"` }, json: plan });
            } else if (path.endsWith("/executions") || path.endsWith("/reviews")) {
                await route.fulfill({ json: { items: [] } });
            } else if (path === "/api/work-items/changes") {
                await route.fulfill({ contentType: "text/event-stream", body: "" });
            } else {
                assert.equal(path, `/api/work-items/${item.id}`, `Unexpected API read: ${path}`);
                await route.fulfill({ headers: { ETag: '"1"' }, json: item });
            }
            return;
        }

        assert.equal(request.method(), "PUT", "Only the controlled title-save fixture may write.");
        assert.equal(path, `/api/plans/${planId}/title`, "The browser must not write a repository plan.");
        assert.equal(request.headers()["if-match"], '"1"', "Plan edits must use the loaded ETag.");
        const body = request.postDataJSON();
        assert.equal(body.expectedRevision, 1, "Plan edits must use the loaded revision.");
        assert.equal(body.title, "Updated plan inspector fixture", "The browser must send the edited title.");
        assert.equal(body.attribution?.kind, "human", "Plan edits must keep human caller attribution.");
        mutations.push({ method: request.method(), path, body });
        plan = {
            ...plan,
            title: body.title,
            version: plan.version + 1,
            revision: plan.revision + 1
        };
        await route.fulfill({ status: 204 });
    };

    await page.route("**/api/**", handler);
    try {
        await page.setViewportSize({ width: 1440, height: 900 });
        await page.goto(`${origin}/work-items?view=tree`);
        await page.getByRole("treegrid", { name: "Plan inspector fixture work item hierarchy" }).waitFor();
        await page.getByRole("button", { name: "Open plan Plan inspector fixture", exact: true }).click();

        const inspector = page.getByRole("complementary", { name: "Plan editor" });
        await inspector.getByRole("heading", { name: "Plan inspector fixture", exact: true }).waitFor();
        const contentTab = inspector.getByRole("tab", { name: "Content" });
        const checklistTab = inspector.getByRole("tab", { name: "Checklist" });
        await contentTab.waitFor();
        await checklistTab.waitFor();
        assert.equal(await inspector.locator('[role="tab"]').count(), 2,
            "Both plan tabs must remain in the DOM.");
        assert.equal(await inspector.locator('[role="tabpanel"]').count(), 2,
            "Both controlled panels must remain in the DOM.");
        for (const tab of [contentTab, checklistTab]) {
            const controlledId = await tab.getAttribute("aria-controls");
            assert.ok(await inspector.locator(`#${controlledId}`).count(),
                "Each tab must control an existing panel.");
        }
        const contentPanel = inspector.locator(`#${await contentTab.getAttribute("aria-controls")}`);
        const checklistPanel = inspector.locator(`#${await checklistTab.getAttribute("aria-controls")}`);
        assert.equal(await contentPanel.isVisible(), true, "The selected panel must be visible.");
        assert.equal(await checklistPanel.isVisible(), false, "The inactive panel must be hidden.");

        await contentTab.focus();
        await page.keyboard.press("ArrowRight");
        assert.equal(await checklistTab.getAttribute("aria-selected"), "true",
            "Arrow Right must select the next tab.");
        assert.equal(await page.evaluate(() => document.activeElement.id), await checklistTab.getAttribute("id"),
            "Arrow Right must move focus to the selected tab.");
        assert.equal(await contentPanel.isVisible(), false, "Arrow Right must hide the prior panel.");
        assert.equal(await checklistPanel.isVisible(), true, "Arrow Right must show the selected panel.");
        await page.keyboard.press("Home");
        assert.equal(await contentTab.getAttribute("aria-selected"), "true",
            "Home must select the first tab.");
        assert.equal(await page.evaluate(() => document.activeElement.id), await contentTab.getAttribute("id"),
            "Home must move focus to the first tab.");
        await page.keyboard.press("End");
        assert.equal(await checklistTab.getAttribute("aria-selected"), "true",
            "End must select the last tab.");
        assert.equal(await page.evaluate(() => document.activeElement.id), await checklistTab.getAttribute("id"),
            "End must move focus to the last tab.");
        await page.keyboard.press("ArrowLeft");
        assert.equal(await contentTab.getAttribute("aria-selected"), "true",
            "Arrow Left must select the previous tab.");
        assert.equal(await page.evaluate(() => document.activeElement.id), await contentTab.getAttribute("id"),
            "Arrow Left must move focus to the selected tab.");
        assert.equal(planDetailReads, 1, "Plan selection must load its authoritative detail.");
        await inspector.getByRole("button", { name: "Edit", exact: true }).click();
        await inspector.getByRole("textbox", { name: "Title", exact: true })
            .fill("Updated plan inspector fixture");
        await inspector.getByRole("button", { name: "Save title", exact: true }).click();
        await inspector.getByRole("heading", { name: "Updated plan inspector fixture", exact: true }).waitFor();
        await inspector.getByRole("status").getByText(/Changes saved/).waitFor();
        assert.equal(planDetailReads, 2, "A successful edit must reload authoritative plan detail.");
        assert.equal(mutations.length, 1, "The browser must send one controlled mock edit.");
        await page.getByRole("treegrid", { name: "Updated plan inspector fixture work item hierarchy" }).waitFor();

        await inspector.getByRole("tab", { name: "Checklist" }).click();
        await inspector.getByRole("tabpanel").getByText(/ACCEPTANCE · 0 OF 0/).waitFor();
        await inspector.evaluate(element => {
            if (element.scrollWidth > element.clientWidth + 1)
                throw new Error("Plan inspector content overflows its container.");
        });
        await page.evaluate(() => {
            if (document.documentElement.scrollWidth > window.innerWidth + 1)
                throw new Error("The page overflows at a wide viewport.");
        });
        await page.setViewportSize({ width: 390, height: 844 });
        await inspector.evaluate(element => {
            if (element.scrollWidth > element.clientWidth + 1)
                throw new Error("Plan inspector content overflows at a narrow viewport.");
            if (document.documentElement.scrollWidth > window.innerWidth + 1)
                throw new Error("The page overflows at a narrow viewport.");
        });

        return {
            result: "PASS",
            planDetailReads,
            controlledMutations: mutations.length,
            checks: [
                "Selecting a plan loads the plan inspector using a mocked GET.",
                "The title editor sends its conditional write only to the controlled fixture.",
                "The plan editor reloads the updated revision after the mocked write.",
                "Content and Checklist use keyboard accessible tabs, and plan content stays within the panel.",
                "No browser request reaches a shared repository write endpoint."
            ]
        };
    } finally {
        await page.unroute("**/api/**", handler);
    }
}
