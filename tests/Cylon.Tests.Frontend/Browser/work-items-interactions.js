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
    const plan = {
        id: planId,
        title: "Interaction plan",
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
    const items = ["ready", "done", "cancelled"].map((status, index) => ({
        id: `10000000-0000-4000-8000-${String(index + 1).padStart(12, "0")}`,
        parentId: null,
        planId: status === "cancelled" ? null : planId,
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
        } else if (path === "/api/work-items/changes") {
            await route.fulfill({ contentType: "text/event-stream", body: "" });
        } else {
            const item = items.find(value => path === `/api/work-items/${value.id}`);
            assert.ok(item, `Unexpected detail request: ${path}`);
            await route.fulfill({ headers: { ETag: '"1"' }, json: item });
        }
    };
    const planHandler = async (route) => {
        assert.equal(route.request().method(), "GET", "This test must not mutate repository records.");
        await route.fulfill({
            json: { page: 1, pageSize: 100, totalCount: 1, totalPages: 1, items: [plan] }
        });
    };
    const expectDetails = async item => {
        const panel = page.locator("#work-item-detail-panel");
        await panel.waitFor({ state: "visible" });
        await panel.getByText(item.id, { exact: true }).waitFor();
        await panel.getByRole("heading", { name: item.title, exact: true }).waitFor();
        await page.waitForFunction(() => document.activeElement?.id === "work-item-detail-panel");
        await page.keyboard.press("Escape");
        await panel.waitFor({ state: "detached" });
    };
    await page.route("**/api/work-items**", handler);
    await page.route("**/api/plans**", planHandler);
    try {
        await page.goto(`${origin.origin}/work-items?view=board&status=backlog&status=ready&status=inProgress&status=blocked&status=awaitingReview&status=rejected&status=done&status=cancelled&kind=implementation`);
        const explorer = page.getByRole("combobox", { name: "Explorer", exact: true });
        await explorer.waitFor();
        assert.equal(await explorer.inputValue(), "work-items");
        assert.equal(await page.title(), "Plans & Work Items | Cylon");
        assert.equal(await page.getByRole("heading", { name: "PLANS & WORK ITEMS", exact: true }).count(), 1);
        assert.equal(await page.getByRole("link", { name: "Plans & Work Items", exact: true }).count(), 1);
        assert.equal(await page.getByText("Explore · Decompose · Execute", { exact: true }).count(), 0);
        assert.equal(await page.getByRole("checkbox", { name: "Board", exact: true }).count(), 0);
        await page.getByRole("checkbox", { name: "Flat List", exact: true }).press("Enter");
        await page.getByRole("button", { name: `Show details for ${items[0].title}`, exact: true }).click();
        await expectDetails(items[0]);
        return {
            result: "PASS",
            checks: [
                "The page and navigation show Plans & Work Items without a subtitle.",
                "The removed Board URL opens the explorer and the selector omits Board.",
                "Flat List opens item details."
            ]
        };
    } finally {
        await page.unroute("**/api/work-items**", handler);
        await page.unroute("**/api/plans**", planHandler);
    }
}
