async (page) => {
    const requests = [];
    let revision = 0;
    let fail = false;
    const id = "0123456789abcdef0123456789abcdef";
    await page.route("**/api/telemetry/traces?**", async route => {
        const query = new URL(route.request().url()).searchParams;
        requests.push(Object.fromEntries(query));
        if (fail) {
            await route.fulfill({ status: 503, json: { title: "Telemetry storage is unavailable." } });
            return;
        }
        const cursor = query.get("cursor");
        const traceId = cursor ? "older" : revision ? "refreshed" : "newer";
        await route.fulfill({ json: { items: [{ traceId, latestStartTime: "1700000000000000000", matchingSpanCount: 2 }], nextCursor: cursor ? null : "next+/=" } });
    });
    let purgeFails = false;
    let purges = 0;
    await page.route("**/api/telemetry/traces", async route => {
        if (route.request().method() !== "DELETE") throw new Error("Unexpected request method.");
        purges++;
        await route.fulfill({ status: purgeFails ? 503 : 204 });
    });
    const spanRequests = [];
    await page.route("**/api/telemetry/traces/*/spans?**", async route => {
        const query = new URL(route.request().url()).searchParams;
        spanRequests.push(Object.fromEntries(query));
        const parent = query.get("cursor") || revision;
        const span = parent
            ? { spanId: "parent", name: "parent span" }
            : { spanId: "child", name: "child span", parentSpanId: "parent", attributes: [{ key: "unknown.custom", value: { stringValue: "visible" } }] };
        await route.fulfill({ json: { items: [{ traceId: "newer", spanId: span.spanId, startTime: "1", firstReceipt: 1,
            payload: { resource: { attributes: [{ key: "resource.custom" }] }, scopeSpans: [{ scope: { name: "scope.custom" }, spans: [span] }] } }],
            nextCursor: parent ? null : "next-span+/=" } });
    });
    await page.goto(new URL("/telemetry", page.url()).href);
    await page.getByRole("button", { name: "newer", exact: true }).click();
    await page.getByText("Missing parent: parent").waitFor();
    await page.getByRole("button", { name: "child span (child)" }).click();
    await page.getByText("unknown.custom", { exact: false }).waitFor();
    await page.getByText("resource.custom", { exact: false }).waitFor();
    await page.getByText("scope.custom", { exact: false }).waitFor();
    await page.getByRole("button", { name: "Load more spans" }).click();
    await page.getByText("parent span", { exact: false }).waitFor();
    if (spanRequests.at(-1).cursor !== "next-span+/=") throw new Error("Span cursor was not preserved.");
    if (await page.getByText("Missing parent: parent").count()) throw new Error("Parent remained missing after loading.");
    await page.getByRole("button", { name: "newer", exact: true }).click();
    await page.getByRole("button", { name: "Next", exact: true }).click();
    await page.getByText("older", { exact: true }).waitFor();
    if (requests.at(-1).cursor !== "next+/=") throw new Error("Next page cursor was not preserved.");
    await page.getByRole("button", { name: "Previous", exact: true }).click();
    await page.getByText("newer", { exact: true }).waitFor();
    await page.getByLabel("Trace ID").fill(id);
    await page.getByLabel("Start from (UTC)").fill("2024-01-01T00:00");
    await page.getByLabel("Start before (UTC)").fill("2024-01-02T00:00");
    await page.getByRole("button", { name: "Apply filters" }).click();
    await page.waitForFunction(() => !document.querySelector('button[type="submit"]').disabled);
    const filtered = requests.at(-1);
    if (filtered.traceId !== id || filtered.startFrom !== "1704067200000000000" || filtered.startBefore !== "1704153600000000000" || filtered.cursor)
        throw new Error("Filters did not reach the first page.");
    revision++;
    await page.getByRole("button", { name: "Refresh" }).click();
    await page.getByText("refreshed", { exact: true }).waitFor();
    if (requests.at(-1).traceId !== id || requests.at(-1).cursor) throw new Error("Refresh lost filters or retained a cursor.");
    await page.getByRole("button", { name: "Purge all traces" }).click();
    await page.getByText("Purge completed. Buffered traces may appear afterward.").waitFor();
    if (purges !== 1) throw new Error("Purge was not sent.");
    purgeFails = true;
    await page.getByRole("button", { name: "Purge all traces" }).click();
    await page.getByRole("alert").getByText("Purge failed. Check the telemetry storage service and retry.").waitFor();
    fail = true;
    await page.getByRole("button", { name: "Refresh" }).click();
    await page.getByRole("alert").getByText("Telemetry storage is unavailable. Use Refresh to retry.").waitFor();
    fail = false;
    await page.getByRole("button", { name: "Refresh" }).click();
    await page.getByText("refreshed", { exact: true }).waitFor();
};
