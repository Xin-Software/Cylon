async (page) => {
    const origin = new URL(page.url());
    if (origin.hostname !== "127.0.0.1")
        throw new Error("Use a candidate loopback API with a disposable database.");

    const source = "concept:architecture/structured-ui";
    const target = "concept:architecture/linked-target";
    const isolated = "concept:architecture/isolated";
    const bodyText = "This text comes from the body field.";
    const catalog = new URL("/knowledge", origin);
    const sourceUrl = new URL(catalog);
    sourceUrl.searchParams.set("document", source);
    const listRoute = "**/api/knowledge/documents?**";
    const detailRoute = "**/api/knowledge/documents/by-reference?**";
    const relationshipRoute = "**/api/knowledge/relationships/query";
    const error = page.getByText("The API returned an invalid relationship response. Please retry.");
    const empty = page.getByText("No relationships are available.", { exact: true });
    const retry = page.getByRole("button", { name: "Retry relationships", exact: true });
    const back = page.getByRole("link", { name: "All documents", exact: true });
    const filter = page.getByRole("searchbox", { name: "Filter by reference" });
    const markdown = page.locator(".catalog-markdown");
    const documentHeading = page.locator(".document-heading h2");
    const open = reference => page.getByRole("row")
        .filter({ has: page.getByText(reference, { exact: true }) }).getByRole("link").click();
    const expectBody = async () => {
        await markdown.getByRole("heading", { name: "Body section", exact: true }).waitFor();
        await markdown.getByText(bodyText, { exact: true }).waitFor();
    };
    const expectDocument = async reference => {
        await page.waitForURL(url => url.searchParams.get("document") === reference);
        await page.locator(".document-heading").getByText(reference, { exact: true }).waitFor();
        await page.waitForFunction(() => document.activeElement?.matches(".document-heading h2"));
    };

    await page.goto(sourceUrl.href);
    await expectDocument(source);
    await documentHeading.getByText("Structured UI concept", { exact: true }).waitFor();
    for (const value of [
        "A browser fixture with structured fields and a graph edge.",
        "Architecture",
        "knowledge-ui, structured-data",
        "src/Cylon.Frontend/Pages/Knowledge.razor",
        "Knowledge page",
        "Citation detail-fields",
        "documents →"
    ]) {
        await page.getByText(value, { exact: true }).waitFor();
    }
    await expectBody();

    await page.getByRole("link", { name: target, exact: true }).focus();
    await page.keyboard.press("Enter");
    await expectDocument(target);
    await page.goBack();
    await expectDocument(source);
    await page.goForward();
    await expectDocument(target);
    await page.getByRole("link", { name: source, exact: true }).click();
    await expectDocument(source);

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
                throw new Error("An invalid response must keep the document visible and offer a retry.");
        } finally {
            await page.unroute(relationshipRoute, respond);
        }
        await retry.click();
        await page.getByRole("link", { name: target, exact: true }).waitFor();
        await error.waitFor({ state: "hidden" });
    }

    await back.click();
    await open(isolated);
    await empty.waitFor();
    if (await error.isVisible() || await retry.isVisible())
        throw new Error("A valid empty relationship response must clear the error and retry action.");

    let secondPage;
    const paginate = async route => {
        const url = new URL(route.request().url());
        if (url.searchParams.get("continuationToken") === "fixture-second-page") {
            await route.fulfill({ json: secondPage });
            return;
        }

        const response = await route.fetch();
        const list = await response.json();
        const matching = list.items.find(document => document.reference === source);
        if (!matching)
            throw new Error("The structured fixture must be in the first unfiltered API page.");
        secondPage = { items: [matching], snapshot: list.snapshot, continuationToken: null };
        await route.fulfill({ response, json: {
            ...list,
            items: list.items.filter(document => document.reference !== source),
            continuationToken: "fixture-second-page"
        } });
    };
    await page.route(listRoute, paginate);
    await back.click();
    await page.getByRole("row").filter({ hasText: target }).waitFor();
    await filter.fill("  ARCHITECTURE/STRUCTURED  ");
    await page.getByRole("row").filter({ hasText: source }).waitFor();
    if (await page.getByRole("row").filter({ hasText: target }).isVisible())
        throw new Error("The reference filter must hide unrelated documents.");

    const overrideMarkdown = async route => {
        const response = await route.fetch();
        const document = await response.json();
        await route.fulfill({ response, json: {
            ...document,
            markdown: document.markdown + "\n\n**Bold** with `code`.\n\n- List item\n\n"
                + "| Column |\n| --- |\n| Cell |\n\n"
                + "<img src=x alt=raw>\n\n[Unsafe](javascript:example)\n\n[Safe](https://example.com)"
        } });
    };
    await page.route(detailRoute, overrideMarkdown);
    await open(source);
    await expectBody();
    await markdown.locator("strong").getByText("Bold", { exact: true }).waitFor();
    await markdown.locator("code").getByText("code", { exact: true }).waitFor();
    await markdown.locator("li").getByText("List item", { exact: true }).waitFor();
    await markdown.getByRole("cell", { name: "Cell" }).waitFor();
    await markdown.getByText("<img src=x alt=raw>", { exact: true }).waitFor();
    if (await markdown.locator("img, a[href^='javascript:']").count() !== 0)
        throw new Error("The Markdown renderer must escape raw HTML and block unsafe links.");
    if (await markdown.getByRole("link", { name: "Safe", exact: true }).getAttribute("href") !== "https://example.com")
        throw new Error("The Markdown renderer must preserve HTTPS links.");

    await back.click();
    if (await filter.inputValue() !== "  ARCHITECTURE/STRUCTURED  ")
        throw new Error("Returning to the Catalog must preserve its filter.");
    await filter.clear();
    await page.getByRole("row").filter({ hasText: target }).waitFor();
    await page.unroute(detailRoute, overrideMarkdown);
    await page.unroute(listRoute, paginate);

    return "PASS: direct links, both relationship directions, history, structured fields, retries, cross-page filtering, and safe Markdown.";
}
