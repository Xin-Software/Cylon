async (page) => {
    const origin = new URL(page.url()).origin;
    const alpha = "11111111-1111-1111-1111-111111111111";
    const beta = "22222222-2222-2222-2222-222222222222";
    const projects = [{ id: alpha, name: "Alpha", slug: "alpha" },
        { id: beta, name: "Beta", slug: "beta" }];
    const headers = [];
    let releaseRename;
    let signalRenameStarted;
    const renameRelease = new Promise(resolve => { releaseRename = resolve; });
    const renameStarted = new Promise(resolve => { signalRenameStarted = resolve; });
    await page.route("**/api/projects", route => route.fulfill({ json: { items: projects } }));
    await page.route("**/api/projects/*/name", async route => {
        const request = route.request();
        const id = request.url().split("/").at(-2);
        const { name, attribution } = request.postDataJSON();
        if (attribution.kind !== "human") throw new Error("Missing caller attribution.");
        const slug = name.toLowerCase().replaceAll(" ", "-");
        if (projects.some(project => project.id !== id && project.slug === slug))
            return route.fulfill({ status: 409, json: { code: "slug_conflict" } });
        if (name === "Delayed Name") {
            signalRenameStarted();
            await renameRelease;
        }
        const project = projects.find(project => project.id === id);
        Object.assign(project, { name, slug });
        return route.fulfill({ json: project });
    });
    await page.route("**/api/work-items?**", route => {
        headers.push(route.request().headers()["x-cylon-project"]);
        return route.fulfill({ json: { items: [], page: 1, pageSize: 100, totalCount: 0,
            unfilteredTotalCount: 0, totalPages: 0 } });
    });
    await page.route("**/api/plans?**", route => route.fulfill({ json: { items: [], page: 1,
        pageSize: 100, totalCount: 0, totalPages: 0 } }));
    await page.route("**/api/work-items/changes", route => route.fulfill({ status: 503 }));
    await page.goto(`${origin}/projects/alpha`);
    await page.getByRole("button", { name: "Rename Alpha" }).click();
    await page.getByLabel("Project name").fill("Beta");
    await page.getByRole("button", { name: "Save" }).click();
    await page.getByRole("alert").getByText("Another project already uses this URL.", { exact: false }).waitFor();
    if (!page.url().endsWith("/projects/alpha")) throw new Error("Collision changed the URL.");
    await page.getByLabel("Project name").fill("New Name");
    await page.getByRole("button", { name: "Save" }).click();
    await page.waitForURL(`${origin}/projects/new-name`);
    await page.getByRole("heading", { name: "New Name" }).waitFor();
    if (headers.some(id => id !== alpha)) throw new Error("Project ID changed.");
    await page.goto(`${origin}/projects/alpha`);
    await page.getByRole("heading", { name: "Project not found" }).waitFor();
    if (!page.url().endsWith("/projects/alpha")) throw new Error("Old URL redirected.");
    await page.goto(`${origin}/projects`);
    await page.getByRole("button", { name: "Rename Beta" }).click();
    await page.getByLabel("Project name").fill("Alpha");
    await page.getByRole("button", { name: "Save" }).click();
    await page.getByRole("link", { name: "Alpha", exact: true }).waitFor();
    if (projects.find(project => project.id === beta).slug !== "alpha") throw new Error("Old slug was not reused.");

    await page.getByRole("link", { name: "Alpha", exact: true }).click();
    await page.getByRole("button", { name: "Rename Alpha" }).click();
    await page.getByLabel("Project name").fill("Delayed Name");
    await page.getByRole("button", { name: "Save" }).click();
    await renameStarted;
    await page.getByRole("link", { name: "Projects", exact: true }).click();
    await page.getByRole("link", { name: "New Name", exact: true }).click();
    await page.getByRole("heading", { name: "New Name" }).waitFor();
    const response = page.waitForResponse(result => result.request().method() === "PUT"
        && result.url().endsWith("/api/projects/" + beta + "/name"));
    releaseRename();
    await response;
    await page.getByRole("link", { name: "Knowledge", exact: true }).click();
    await page.waitForURL(origin + "/projects/new-name/knowledge");
    await page.getByRole("heading", { name: "New Name" }).waitFor();
};
