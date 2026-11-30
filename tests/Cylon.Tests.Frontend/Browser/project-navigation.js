async (page) => {
    const origin = new URL(page.url()).origin;
    const projectId = "11111111-1111-1111-1111-111111111111";
    const requests = [];
    await page.route("**/api/projects", route => route.fulfill({ json: { items: [
        { id: projectId, name: "Knowledge", slug: "knowledge" }
    ] } }));
    await page.route("**/api/work-items?**", route => {
        requests.push(route.request().headers()["x-cylon-project"]);
        return route.fulfill({ json: { items: [], page: 1, pageSize: 100, totalCount: 0,
            unfilteredTotalCount: 0, totalPages: 0 } });
    });
    await page.route("**/api/plans?**", route => route.fulfill({ json: { items: [], page: 1,
        pageSize: 100, totalCount: 0, totalPages: 0 } }));
    await page.route("**/api/work-items/changes", route => route.fulfill({ status: 503 }));
    await page.route("**/api/workspaces", route => route.fulfill({ json: { items: [] } }));
    for (const action of ["goto", "reload"]) {
        if (action === "goto") await page.goto(`${origin}/projects/knowledge`);
        else await page.reload();
        await page.getByRole("heading", { name: "PLANS & WORK ITEMS" }).waitFor();
    }
    if (requests.length < 2 || requests.some(id => id !== projectId))
        throw new Error("The project work requests did not use the selected project ID.");

    await page.getByRole("link", { name: "Knowledge", exact: true }).click();
    await page.getByLabel("Knowledge workspace").waitFor();
    await page.getByRole("link", { name: "Plans & Work Items", exact: true }).click();
    await page.getByRole("heading", { name: "PLANS & WORK ITEMS" }).waitFor();
};
