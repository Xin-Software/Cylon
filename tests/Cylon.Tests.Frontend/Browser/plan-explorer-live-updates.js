async (page) => {
    const origin = new URL(page.url()).origin;
    if (!/^http:\/\/(127\.0\.0\.1|localhost|\[::1\])(?::\d+)?$/.test(origin))
        throw new Error("Navigate to the worktree's loopback application before running this test.");
    const id = "60000000-0000-4000-8000-000000000002";
    let plan = { id, title: "Original plan", body: "Original body", checklist: [], status: "draft", version: 1, revision: 1, agreedRevision: null, agreedBy: null, agreedAt: null, createdAt: "2026-01-01T00:00:00Z", updatedAt: null };
    let slowReset = false;
    let holdNextDetail = false;
    let releaseOldDetail;
    let detailHeld;
    const waitingForDetail = new Promise(resolve => detailHeld = resolve);
    await page.addInitScript(() => {
        const originalFetch = globalThis.fetch;
        globalThis.fetch = (input, options) => {
            if (String(input).includes("/api/work-items/changes")) {
                return Promise.resolve(new Response(new ReadableStream({ start(controller) {
                    globalThis.sendChange = (event, data) => controller.enqueue(new TextEncoder().encode(`event: ${event}\ndata: ${JSON.stringify(data)}\n\n`));
                    globalThis.closeChanges = () => controller.close();
                }}), { status: 200, headers: { "Content-Type": "text/event-stream" } }));
            }
            return originalFetch(input, options);
        };
    });
    await page.route("**/api/**", async route => {
        const path = new URL(route.request().url()).pathname;
        if (path === `/api/plans/${id}/title` && route.request().method() === "PUT") {
            plan = { ...plan, title: "Saved title", version: 5, revision: 5 };
            holdNextDetail = true;
            return route.fulfill({ json: { id } });
        }
        if (path === "/api/work-items") {
            if (slowReset) await new Promise(resolve => setTimeout(resolve, 500));
            return route.fulfill({ json: { page: 1, pageSize: 100, totalCount: 0, unfilteredTotalCount: 0, totalPages: 0, items: [] } });
        }
        if (path === "/api/plans") return route.fulfill({ json: { page: 1, pageSize: 100, totalCount: 1, totalPages: 1, items: [plan] } });
        if (path === `/api/plans/${id}`) {
            const result = plan;
            if (holdNextDetail) {
                holdNextDetail = false;
                await new Promise(resolve => { releaseOldDetail = resolve; detailHeld(); });
            }
            return route.fulfill({ json: result, headers: { ETag: `"${result.version}"` } });
        }
        throw new Error(`Unexpected API read: ${path}`);
    });
    await page.goto(`${origin}/work-items`);
    await page.getByLabel("Explorer", { exact: true }).selectOption("plans");
    await page.getByRole("button", { name: /Original plan/ }).click();
    await page.getByRole("button", { name: "Edit", exact: true }).click();
    const title = page.getByLabel("Title", { exact: true });
    await title.fill("Unsaved title");
    plan = { ...plan, title: "Updated plan", version: 2, revision: 2 };
    await page.evaluate(id => globalThis.sendChange("plan-change", { id, version: 2 }), id);
    await page.getByRole("button", { name: /Updated plan/ }).waitFor();
    if (await title.inputValue() !== "Unsaved title") throw new Error("Plan notification replaced the draft");
    plan = { ...plan, title: "Reset plan", version: 3, revision: 3 };
    slowReset = true;
    await page.evaluate(() => globalThis.sendChange("work-item-reset", {}));
    await page.getByRole("button", { name: /Reset plan/ }).waitFor();
    if (await title.inputValue() !== "Unsaved title") throw new Error("Reset replaced the draft");
    plan = { ...plan, title: "Reconnected plan", version: 4, revision: 4 };
    await page.evaluate(() => globalThis.closeChanges());
    await page.getByRole("button", { name: /Reconnected plan/ }).waitFor();
    if (await title.inputValue() !== "Unsaved title") throw new Error("Reconnect replaced the draft");
    await page.getByRole("button", { name: "Save title", exact: true }).click();
    await waitingForDetail;
    plan = { ...plan, title: "Newest plan", version: 6, revision: 6 };
    await page.evaluate(id => globalThis.sendChange("plan-change", { id, version: 6 }), id);
    await page.getByRole("button", { name: /Newest plan/ }).waitFor();
    releaseOldDetail();
    await page.getByText("Changes saved. The latest plan version is loaded.").waitFor();
    if (await page.getByRole("button", { name: /Newest plan/ }).count() !== 1)
        throw new Error("A delayed edit response replaced a newer plan notification");
    return "PASS: plan events, reconnect, reset, drafts, and concurrent edits";
}
