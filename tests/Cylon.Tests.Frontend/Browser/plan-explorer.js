async (page) => {
    const origin = new URL(page.url()).origin;
    const plan = {
        id: "20000000-0000-4000-8000-000000000001",
        title: "Empty draft", body: "Draft content", checklist: [], status: "draft",
        version: 1, revision: 1, agreedRevision: null, agreedBy: null, agreedAt: null,
        createdAt: "2026-11-10T12:00:00Z", updatedAt: null
    };
    const handler = async route => {
        const path = new URL(route.request().url()).pathname;
        if (path === "/api/work-items")
            await route.fulfill({ json: { page: 1, pageSize: 100, totalCount: 0, unfilteredTotalCount: 0, totalPages: 0, items: [] } });
        else if (path === "/api/plans")
            await route.fulfill({ json: { page: 1, pageSize: 100, totalCount: 1, totalPages: 1, items: [plan] } });
        else if (path === `/api/plans/${plan.id}`)
            await route.fulfill({ headers: { ETag: '"1"' }, json: plan });
        else if (path === "/api/work-items/changes")
            await route.fulfill({ contentType: "text/event-stream", body: "" });
        else throw new Error(`Unexpected API request: ${path}`);
    };
    await page.route("**/api/**", handler);
    try {
        await page.setViewportSize({ width: 390, height: 844 });
        await page.goto(`${origin}/work-items?view=tree`);
        const selector = page.getByRole("combobox", { name: "Explorer" });
        await selector.waitFor();
        if (await selector.inputValue() !== "work-items") throw new Error("Work items must be the default explorer.");
        await selector.selectOption("plans");
        await page.getByRole("button", { name: /Empty draft.*Draft/ }).click();
        await page.locator('.work-items-workspace[data-stage="inspector"]').waitFor();
        await page.getByText("Draft content").waitFor();
        if (await selector.isVisible()) throw new Error("The explorer must be hidden in the narrow inspector stage.");
        await page.getByRole("button", { name: "Back to explorer" }).click();
        await page.locator('.work-items-workspace[data-stage="explorer"]').waitFor();
        await selector.selectOption("work-items");
        await page.getByLabel("Work item hierarchy").waitFor();
    } finally {
        await page.unroute("**/api/**", handler);
    }
};
