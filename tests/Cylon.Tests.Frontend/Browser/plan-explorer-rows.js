async (page) => {
    const assert = {
        ok(value, message) { if (!value) throw new Error(message); },
        equal(actual, expected, message) {
            if (actual !== expected) throw new Error(`${message}: expected ${expected}, got ${actual}`);
        }
    };
    const origin = new URL(page.url());
    assert.ok(["127.0.0.1", "localhost", "[::1]"].includes(origin.hostname), "Use a loopback application.");
    const planId = "20000000-0000-4000-8000-000000000001";
    const itemId = "50000000-0000-4000-8000-000000000001";
    const timestamp = "2026-11-10T12:00:00Z";
    const plan = { id: planId, title: "A long plan title that needs to fit within the explorer panel", body: "", checklist: [], status: "draft", version: 1, revision: 1, agreedRevision: null, agreedBy: null, agreedAt: null, createdAt: timestamp, updatedAt: null };
    const item = { id: itemId, parentId: null, planId, title: "Work item", description: "", version: 1, status: "ready", kind: "implementation", dependencies: [], verificationCriteria: [], createdAt: timestamp, updatedAt: null, currentExecutionId: null, attemptCount: 0 };
    await page.route("**/api/**", async route => {
        const path = new URL(route.request().url()).pathname;
        if (path === "/api/work-items") await route.fulfill({ json: { page: 1, pageSize: 100, totalCount: 1, unfilteredTotalCount: 1, totalPages: 1, items: [item] } });
        else if (path === "/api/plans") await route.fulfill({ json: { page: 1, pageSize: 100, totalCount: 1, totalPages: 1, items: [plan] } });
        else if (path === `/api/plans/${planId}`) await route.fulfill({ headers: { ETag: '"1"' }, json: plan });
        else if (path.endsWith("/changes")) await route.fulfill({ status: 204 });
        else throw new Error(`Unexpected request: ${path}`);
    });
    try {
        for (const width of [1280, 390]) {
            await page.setViewportSize({ width, height: 900 });
            await page.goto(`${origin.origin}/work-items`);
            const workRow = page.locator(".work-item-tree-row").first();
            await workRow.waitFor();
            const workStyle = await workRow.locator("td").evaluate(el => {
                const s = getComputedStyle(el);
                return { fontSize: s.fontSize, padding: s.padding, border: s.borderBottomWidth, height: el.getBoundingClientRect().height };
            });
            await page.getByRole("combobox", { name: "Explorer" }).selectOption("plans");
            const planRow = page.getByRole("button", { name: /A long plan title/ });
            await planRow.waitFor();
            const planStyle = await planRow.evaluate(el => {
                const s = getComputedStyle(el);
                return { fontSize: s.fontSize, padding: s.padding, border: s.borderBottomWidth, height: el.getBoundingClientRect().height,
                    fits: el.scrollWidth <= el.clientWidth };
            });
            assert.equal(planStyle.fontSize, workStyle.fontSize, `Font size at ${width}px`);
            assert.equal(planStyle.padding, workStyle.padding, `Padding at ${width}px`);
            assert.equal(planStyle.border, workStyle.border, `Row border at ${width}px`);
            assert.equal(planStyle.height, workStyle.height, `Row height at ${width}px`);
            assert.ok(planStyle.fits, `Plan row must fit at ${width}px`);
            await page.getByRole("combobox", { name: "Explorer" }).focus();
            await page.keyboard.press("Tab");
            assert.ok(await planRow.evaluate(el => document.activeElement === el), `Plan row must be keyboard reachable at ${width}px`);
            const focus = await planRow.evaluate(el => ({ style: getComputedStyle(el).outlineStyle, width: getComputedStyle(el).outlineWidth }));
            assert.ok(focus.style !== "none" && parseFloat(focus.width) > 0, `Plan row needs visible focus at ${width}px`);
            await page.keyboard.press("Enter");
            await page.getByRole("heading", { name: plan.title, exact: true }).waitFor();
            if (width >= 768) {
                assert.equal(await planRow.getAttribute("aria-current"), "true", "The open plan must remain selected");
            }
        }
        return { result: "PASS" };
    } finally {
        await page.unroute("**/api/**");
    }
}
