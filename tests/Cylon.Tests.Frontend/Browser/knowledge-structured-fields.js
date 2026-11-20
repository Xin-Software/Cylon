async (page) => {
    const origin = new URL(page.url());
    if (origin.hostname !== "127.0.0.1")
        throw new Error("Use a candidate loopback API with a disposable database.");

    const source = "concept:architecture/structured-ui";
    const target = "concept:architecture/linked-target";
    const body = "# Body section\n\nThis text comes from the body field.";
    const relationshipRoute = "**/api/knowledge/relationships/query";
    const error = page.getByText("The API returned an invalid relationship response. Please retry.");
    const empty = page.getByText("No relationships are available.", { exact: true });
    const retry = page.getByRole("button", { name: "Retry relationships", exact: true });
    const back = page.getByRole("button", { name: "Back to documents", exact: true });
    const bodyText = page.locator(".knowledge-markdown");
    const open = reference => page.getByRole("button", { name: reference, exact: true }).click();
    const expectBody = async () => {
        await bodyText.waitFor();
        if (await bodyText.textContent() !== body)
            throw new Error("The displayed Markdown must contain only the body.");
    };

    await page.goto(`${origin.origin}/`);
    await page.getByRole("link", { name: "Knowledge", exact: true }).click();
    await open(source);
    for (const [label, value] of [
        ["Title", "Structured UI concept"],
        ["Description", "A browser fixture with structured fields and a graph edge."],
        ["Type", "Architecture"],
        ["Tags", "knowledge-ui, structured-data"],
        ["Sources", /src\/Cylon\.Frontend\/Pages\/Knowledge\.razor.*Knowledge page.*Citation detail-fields/],
        ["Relationships", `${source} — documents → ${target}`]
    ]) {
        await page.getByRole("heading", { name: label, exact: true }).waitFor();
        await page.getByText(value, { exact: true }).waitFor();
    }
    await expectBody();

    for (const invalidBody of ["{", "null", "", '{"items":null}']) {
        await back.click();
        const respond = route => route.fulfill({ contentType: "application/json", body: invalidBody });
        await page.route(relationshipRoute, respond);
        try {
            await open(source);
            await error.waitFor();
            await retry.waitFor();
            await expectBody();
            if (await empty.isVisible())
                throw new Error("An invalid response must not show a successful empty state.");
        } finally {
            await page.unroute(relationshipRoute, respond);
        }
        await retry.click();
        await page.getByText(`${source} — documents → ${target}`, { exact: true }).waitFor();
        await error.waitFor({ state: "hidden" });
    }

    await back.click();
    await open("concept:architecture/isolated");
    await empty.waitFor();
    if (await error.isVisible() || await retry.isVisible())
        throw new Error("A valid empty relationship response must not show an error.");

    return "PASS: structured fields, body only, four invalid responses, retry, and real empty results.";
}
