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

    const items = ["ready", "done", "cancelled"].map((status, index) => ({
        id: `10000000-0000-4000-8000-${String(index + 1).padStart(12, "0")}`,
        parentId: null,
        title: `${status} interaction fixture`,
        description: `Complete description for ${status}`,
        version: 1,
        status,
        kind: "implementation",
        dependencies: [],
        verificationCriteria: [],
        createdAt: "2026-11-10T12:00:00Z",
        updatedAt: null,
        currentExecutionId: null,
        attemptCount: 0
    }));
    const handler = async (route) => {
        assert.equal(route.request().method(), "GET", "This test must not mutate repository records.");
        const path = new URL(route.request().url()).pathname;
        if (path === "/api/work-items") {
            await route.fulfill({
                json: { page: 1, pageSize: 100, totalCount: items.length,
                    unfilteredTotalCount: items.length, totalPages: 1, items }
            });
        } else if (path.endsWith("/executions") || path.endsWith("/reviews")) {
            await route.fulfill({ json: { items: [] } });
        } else {
            const item = items.find(value => path === `/api/work-items/${value.id}`);
            assert.ok(item, `Unexpected detail request: ${path}`);
            await route.fulfill({ headers: { ETag: '"1"' }, json: item });
        }
    };
    const section = status => page.locator(`button[aria-controls="work-items-${status}"]`);
    const expanded = async (status, expected) =>
        assert.equal(await section(status).getAttribute("aria-expanded"), String(expected), status);
    const expectDetails = async item => {
        const dialog = page.getByRole("dialog");
        await dialog.waitFor({ state: "visible" });
        await dialog.getByText(item.id, { exact: true }).waitFor();
        await dialog.getByRole("heading", { name: item.title, exact: true }).waitFor();
        await page.keyboard.press("Escape");
        await dialog.waitFor({ state: "detached" });
    };

    await page.route("**/api/work-items**", handler);
    try {
        await page.goto(`${origin.origin}/work-items`);
        await section("Done").waitFor();
        await expanded("Ready", true);
        await expanded("Done", false);
        await expanded("Cancelled", false);
        assert.equal(await page.locator(".work-item-card").count(), 1);

        await section("Done").press("Enter");
        await expanded("Done", true);
        await expanded("Ready", true);
        await expanded("Cancelled", false);
        await page.getByRole("button", { name: `Show details for ${items[1].title}`, exact: true }).press("Enter");
        await expectDetails(items[1]);

        await section("Done").press("Space");
        await expanded("Done", false);
        assert.equal(await page.locator("#work-items-Done .work-item-card").count(), 0);
        assert.equal(await section("Done").textContent().then(text => text.trim().replace(/\s+/g, " ")), "Done 1");

        await section("Cancelled").press("Space");
        await expanded("Cancelled", true);
        await expanded("Done", false);
        await page.getByRole("button", { name: `Show details for ${items[2].title}`, exact: true }).press("Space");
        await expectDetails(items[2]);

        await page.getByRole("button", { name: `Show details for ${items[0].title}`, exact: true }).click();
        await expectDetails(items[0]);
        return {
            result: "PASS",
            checks: [
                "Rendered section controls support Enter and Space and toggle independently.",
                "Collapsed section labels and counts remain visible.",
                "Enter, Space, and mouse activation open details with the selected title and full identifier."
            ]
        };
    } finally {
        await page.unroute("**/api/work-items**", handler);
    }
}
