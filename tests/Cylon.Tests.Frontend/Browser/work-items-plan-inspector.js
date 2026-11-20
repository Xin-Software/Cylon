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
        await page.getByRole("treegrid", { name: "Plan inspector fixture plan work item hierarchy" }).waitFor();
        await page.getByRole("button", { name: "Open plan Plan inspector fixture", exact: true }).click();

        const inspector = page.getByRole("complementary", { name: "Plan editor" });
        await inspector.getByRole("heading", { name: "PLAN CONTENT", exact: true }).waitFor();
        assert.equal(planDetailReads, 1, "Plan selection must load its authoritative detail.");
        await inspector.getByRole("textbox", { name: "Title", exact: true })
            .fill("Updated plan inspector fixture");
        await inspector.getByRole("button", { name: "Save title", exact: true }).click();
        await inspector.getByRole("heading", { name: "Updated plan inspector fixture", exact: true }).waitFor();
        await inspector.getByRole("status").getByText(/Changes saved/).waitFor();
        assert.equal(planDetailReads, 2, "A successful edit must reload authoritative plan detail.");
        assert.equal(mutations.length, 1, "The browser must send one controlled mock edit.");

        return {
            result: "PASS",
            planDetailReads,
            controlledMutations: mutations.length,
            checks: [
                "Selecting a plan loads the plan inspector using a mocked GET.",
                "The title editor sends its conditional write only to the controlled fixture.",
                "The plan editor reloads the updated revision after the mocked write.",
                "No browser request reaches a shared repository write endpoint."
            ]
        };
    } finally {
        await page.unroute("**/api/**", handler);
    }
}
