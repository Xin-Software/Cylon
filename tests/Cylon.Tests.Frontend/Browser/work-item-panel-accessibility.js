async (page) => {
    const origin = new URL(page.url()).origin;
    const item = {
        id: "10000000-0000-4000-8000-000000000001", parentId: null, planId: null,
        title: "Responsive focus fixture", description: "Read-only accessibility fixture",
        version: 1, status: "backlog", kind: "implementation", dependencies: [],
        verificationCriteria: [], createdAt: "2026-11-10T12:00:00Z", updatedAt: null,
        currentExecutionId: null, attemptCount: 0
    };
    const check = (value, message) => { if (!value) throw new Error(message); };
    const handler = async route => {
        check(route.request().method() === "GET", "The browser test must not mutate records.");
        const path = new URL(route.request().url()).pathname;
        if (path === "/api/work-items" || path === "/api/plans")
            await route.fulfill({ json: { page: 1, pageSize: 100, totalCount: path.endsWith("plans") ? 0 : 1,
                unfilteredTotalCount: 1, totalPages: 1, items: path.endsWith("plans") ? [] : [item] } });
        else if (path.endsWith("/executions") || path.endsWith("/reviews"))
            await route.fulfill({ json: { items: [] } });
        else if (path === "/api/work-items/changes")
            await route.fulfill({ contentType: "text/event-stream", body: "" });
        else {
            check(path === `/api/work-items/${item.id}`, `Unexpected API read: ${path}`);
            await route.fulfill({ headers: { ETag: '"1"' }, json: item });
        }
    };
    await page.route("**/api/**", handler);
    try {
        await page.setViewportSize({ width: 1440, height: 900 });
        await page.goto(`${origin}/work-items?view=list`);
        const row = page.locator(`[data-work-item-id="${item.id.replaceAll("-", "")}"]`).first();
        await row.getByRole("button", { name: `Show details for ${item.title}`, exact: true }).click();
        const dialog = page.getByRole("dialog", { name: "Work item details" });
        await dialog.waitFor({ state: "visible" });
        for (const width of [320, 390, 767, 768, 1440]) {
            await page.setViewportSize({ width, height: 900 });
            check(await dialog.evaluate(element => element.matches(":modal")), `Native modal at ${width}`);
            check(await dialog.locator('[role="dialog"]').count() === 0, `One modal owner at ${width}`);
            const title = row.getByRole("button", { name: `Show details for ${item.title}`, exact: true });
            check(await title.evaluate(element => !element.matches(":focus")), `Background focus at ${width}`);
            await title.evaluate(element => element.focus());
            check(!await title.evaluate(element => element === document.activeElement), `Background isolation at ${width}`);
        }
        await page.setViewportSize({ width: 390, height: 900 });
        await page.keyboard.press("Escape");
        await dialog.waitFor({ state: "detached" });
        const title = row.getByRole("button", { name: `Show details for ${item.title}`, exact: true });
        await page.waitForFunction(element => document.activeElement === element, await title.elementHandle());
        await title.click();
        await dialog.waitFor({ state: "visible" });
        await dialog.getByRole("button", { name: "Close work item details" }).click();
        await dialog.waitFor({ state: "detached" });
        return "PASS: native modal at all widths, background isolation, Escape, focus restoration and reopen.";
    } finally {
        await page.unroute("**/api/**", handler);
    }
}
