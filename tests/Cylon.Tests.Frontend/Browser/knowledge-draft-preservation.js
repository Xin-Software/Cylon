async (page) => {
    const project = "11111111-1111-1111-1111-111111111111";
    const first = "22222222-2222-2222-2222-222222222222";
    const second = "33333333-3333-3333-3333-333333333333";
    const documentId = "44444444-4444-4444-4444-444444444444";
    const requests = [];
    let releaseSave;
    const saveRelease = new Promise(resolve => { releaseSave = resolve; });
    let saveStarted;
    const saveStart = new Promise(resolve => { saveStarted = resolve; });
    await page.route("**/api/projects", route => route.fulfill({ json: { items: [{ id: project, name: "Example", slug: "example" }, { id: "55555555-5555-5555-5555-555555555555", name: "Other", slug: "other" }] } }));
    await page.route("**/api/workspaces", route => route.fulfill({ json: { items: [
        { id: first, branch: "main", lastSynchronizedAt: null },
        { id: second, branch: "feature", lastSynchronizedAt: "2026-11-27T12:00:00Z" }
    ] } }));
    await page.route("**/api/knowledge/**", async route => {
        const request = route.request();
        const headers = request.headers();
        requests.push({ path: request.url(), project: headers["x-cylon-project"], workspace: headers["x-cylon-workspace"], method: request.method(), body: request.postDataJSON() });
        if (request.method() === "PUT") { saveStarted(); await saveRelease; return route.fulfill({ status: 500, json: { title: "Save failed", code: "failed" } }); }
        if (request.url().includes("/relationships/query")) return route.fulfill({ json: { items: [], snapshot: 1, isComplete: true, continuationToken: null } });
        if (request.url().includes("/by-reference")) return route.fulfill({ json: {
            id: documentId, reference: "concept:test", kind: "concept", markdown: "Original", title: "Test concept",
            description: "Description", tags: [], sources: [], type: "Architecture", lifecycle: "stable", revision: 1,
            contentHash: "hash", createdAt: "2026-11-27T12:00:00Z", isComplete: true, firstLine: 1, lastLine: 1, indexingState: "indexed"
        } });
        return route.fulfill({ json: { items: [{ id: documentId, reference: "concept:test", kind: "concept", title: "Test concept", description: "Description", type: "Architecture", lifecycle: "stable", revision: 1, contentHash: "hash", indexingState: "indexed" }], snapshot: 1, continuationToken: null } });
    });
    await page.goto(new URL("/projects/example/knowledge", page.url()).href);
    const main = page.getByRole("button", { name: "main Last successful synchronization: Unknown" });
    await main.waitFor();
    if (requests.length) throw new Error("Knowledge loaded before workspace selection.");
    await page.getByLabel("Knowledge workspace").selectOption(first);
    await page.getByRole("link", { name: "Test concept" }).click();
    await page.getByRole("button", { name: "Edit content" }).click();
    await page.getByLabel("Edit document content").fill("Updated content");
    await page.getByRole("button", { name: "Save", exact: true }).click();
    await saveStart;
    if (await page.getByLabel("Edit document content").isEnabled()) throw new Error("The editor accepted input during a save.");
    await page.getByLabel("Knowledge workspace").selectOption(second);
    await page.getByRole("heading", { name: "Test concept" }).waitFor();
    await page.getByLabel("Knowledge workspace").selectOption(first);
    await page.getByRole("heading", { name: "Test concept" }).waitFor();
    releaseSave();
    await page.getByLabel("Edit document content").waitFor();
    await page.getByRole("alert").getByText("A save failed. Your draft is available.").waitFor();
    if (await page.getByLabel("Edit document content").inputValue() !== "Updated content") throw new Error("The failed save draft was lost.");
    await page.getByRole("link", { name: "All documents" }).click();
    await page.getByRole("link", { name: "Test concept" }).click();
    if (await page.getByLabel("Edit document content").inputValue() !== "Updated content") throw new Error("The document draft was lost.");
    await page.getByRole("link", { name: "Projects" }).click();
    await page.getByRole("link", { name: "Other", exact: true }).evaluate(link => { link.href += "/knowledge"; });
    await page.getByRole("link", { name: "Other", exact: true }).click();
    await page.getByLabel("Knowledge workspace").selectOption(first);
    await page.getByRole("link", { name: "Test concept" }).click();
    if (await page.getByLabel("Edit document content").count()) throw new Error("A different project received the draft.");
    await page.getByRole("link", { name: "Projects" }).click();
    await page.getByRole("link", { name: "Example", exact: true }).evaluate(link => { link.href += "/knowledge"; });
    await page.getByRole("link", { name: "Example", exact: true }).click();
    await page.getByLabel("Knowledge workspace").selectOption(first);
    await page.getByRole("link", { name: "Test concept" }).click();
    if (await page.getByLabel("Edit document content").inputValue() !== "Updated content") throw new Error("The project draft was lost.");
    let warned = false;
    page.once("dialog", async dialog => { warned = dialog.type() === "beforeunload"; await dialog.dismiss(); });
    try { await page.reload(); } catch { /* The browser cancels reload when the warning is dismissed. */ }
    if (!warned) throw new Error("The browser did not warn before discarding the draft.");
    if (await page.getByLabel("Edit document content").inputValue() !== "Updated content") throw new Error("The draft changed after canceling reload.");
};
