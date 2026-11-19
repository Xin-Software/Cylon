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
        const panel = page.locator("#work-item-detail-panel");
        await page.waitForFunction(() => document.querySelector("#work-item-detail-panel")?.getAttribute("role") === "complementary");
        for (const width of [320, 390, 767, 768, 1440]) {
            await page.setViewportSize({ width, height: 900 });
            const mobile = width < 768;
            await page.waitForFunction(expected =>
                document.querySelector("#work-item-detail-panel")?.getAttribute("role") === expected,
                mobile ? "dialog" : "complementary");
            check(await panel.getAttribute("aria-modal") === (mobile ? "true" : null), `Modal semantics at ${width}`);
            check(await page.locator(".work-items-content").evaluate(element => !!element.closest("[inert]")) === mobile,
                `Page isolation at ${width}`);
            check(await page.locator("header, .app-bar").first().evaluate(element => !!element.closest("[inert]")) === mobile,
                `Header isolation at ${width}`);
            if (mobile) {
                const controls = panel.locator(
                    ":is(button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), a[href], [tabindex]):not([tabindex='-1']):visible");
                check(await controls.count() > 1, `Visible controls at ${width}`);
                await controls.last().focus();
                check(await controls.last().evaluate(element => element === document.activeElement), "The last control must take focus.");
                await page.keyboard.press("Tab");
                check(await controls.first().evaluate(element => element === document.activeElement), "Tab must wrap to first control.");
                await page.keyboard.press("Shift+Tab");
                check(await controls.last().evaluate(element => element === document.activeElement), "Shift+Tab must wrap to last control.");
            }
        }
        await page.setViewportSize({ width: 390, height: 900 });
        await page.waitForFunction(() => document.querySelector("#work-item-detail-panel")?.getAttribute("role") === "dialog");
        await page.keyboard.press("Escape");
        await panel.waitFor({ state: "detached" });
        await page.waitForFunction(expected =>
            document.activeElement?.closest("[data-work-item-id]")?.dataset.workItemId === expected,
            item.id.replaceAll("-", ""));
        check(await page.locator("[inert]").count() === 0, "Closing must restore the background.");
        return "PASS: desktop non-modal; mobile dialog, inert background, Tab wrapping, Escape and focus restoration.";
    } finally {
        await page.unroute("**/api/**", handler);
    }
}
