async (page) => {
    const origin = new URL(page.url());
    if (!["127.0.0.1", "localhost", "[::1]"].includes(origin.hostname)) {
        throw new Error("Navigate to a loopback application before running this test.");
    }

    const path = "/api/settings/model-routing";
    const initial = { low: "fast", medium: null, high: "old", veryHigh: null, strictModelEnforcement: false };
    let version = 1;
    let settings = initial;
    const writes = [];
    const handler = async route => {
        const request = route.request();
        if (request.method() === "PUT") {
            const { attribution, ...payload } = request.postDataJSON();
            writes.push({ ifMatch: request.headers()["if-match"], attribution, payload });
            settings = {
                ...payload,
                high: payload.high?.trim() || null
            };
            version++;
        } else if (request.method() !== "GET") {
            throw new Error("Unexpected settings operation.");
        }

        await route.fulfill({
            headers: { ETag: `"${version}"` },
            json: settings
        });
    };

    await page.route(`**${path}`, handler);
    try {
        await page.goto(`${origin.origin}/settings/model-routing`);
        const high = page.getByRole("textbox", { name: "High", exact: true });
        const strict = page.getByRole("checkbox", { name: "Strict model enforcement" });
        const save = page.getByRole("button", { name: "Save settings" });
        await high.waitFor();
        if (await high.inputValue() !== "old" || await strict.isChecked()) {
            throw new Error("Expected saved model and strict enforcement off.");
        }

        await high.fill("model/alias.v2");
        await strict.check();
        await save.click();
        await page.getByText("Settings saved.", { exact: true }).waitFor();

        await high.fill("");
        const cleared = page.waitForResponse(response => response.url().endsWith(path)
            && response.request().method() === "PUT");
        await save.click();
        await cleared;
        await page.getByText("Settings saved.", { exact: true }).waitFor();

        const expected = [
            {
                ifMatch: '"1"',
                attribution: { kind: "human" },
                payload: { ...initial, high: "model/alias.v2", strictModelEnforcement: true }
            },
            {
                ifMatch: '"2"',
                attribution: { kind: "human" },
                payload: { ...initial, high: "", strictModelEnforcement: true }
            }
        ];
        if (JSON.stringify(writes) !== JSON.stringify(expected) || await high.inputValue() !== "") {
            throw new Error("Save and clear must send the edited settings and current If-Match.");
        }
    } finally {
        await page.unroute(`**${path}`, handler);
    }
}
