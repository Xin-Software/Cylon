const subscriptions = new Map();
let nextSubscriptionId = 0;

export function subscribe(dotNetReference, debounceMilliseconds = 150, projectId = null) {
    const id = ++nextSubscriptionId;
    const controller = new AbortController();
    const changedIds = new Set();
    const changedPlanIds = new Set();
    let timer;
    let planTimer;
    let reconnectTimer;
    let hasOpened = false;
    let pendingSelectedItemRefresh = false;

    const scheduleRefresh = (refreshSelectedItem = false) => {
        pendingSelectedItemRefresh ||= refreshSelectedItem;
        clearTimeout(timer);
        timer = setTimeout(() => {
            const ids = [...changedIds];
            const shouldRefreshSelectedItem = pendingSelectedItemRefresh;
            changedIds.clear();
            pendingSelectedItemRefresh = false;
            void dotNetReference.invokeMethodAsync("OnWorkItemChangesAsync", ids, shouldRefreshSelectedItem);
        }, debounceMilliseconds);
    };

    const dispatch = (name, data) => {
        if (name === "work-item-reset") {
            scheduleRefresh(true);
        } else if (name === "plan-change") {
            try {
                const message = JSON.parse(data);
                if (typeof message.id !== "string") return;
                changedPlanIds.add(message.id);
                clearTimeout(planTimer);
                planTimer = setTimeout(() => {
                    const ids = [...changedPlanIds];
                    changedPlanIds.clear();
                    void dotNetReference.invokeMethodAsync("OnPlanChangesAsync", ids);
                }, debounceMilliseconds);
            } catch { /* Ignore malformed events. */ }
        } else if (name === "work-item-change") {
            try {
                const message = JSON.parse(data);
                if (typeof message.id === "string") changedIds.add(message.id);
                scheduleRefresh();
            } catch { /* Ignore malformed events. */ }
        }
    };

    const connect = async () => {
        try {
            const headers = { Accept: "text/event-stream" };
            if (projectId) headers["X-Cylon-Project"] = projectId;
            const response = await fetch("/api/work-items/changes", { headers, signal: controller.signal });
            if (controller.signal.aborted) return;
            if (!response.ok || !response.body) throw new Error("Stream unavailable");
            if (hasOpened) scheduleRefresh(true);
            hasOpened = true;
            const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
            let buffer = "";
            while (!controller.signal.aborted) {
                const { value, done } = await reader.read();
                if (controller.signal.aborted) return;
                if (done) break;
                buffer += value;
                let match;
                while ((match = /\r?\n\r?\n/.exec(buffer))) {
                    const event = buffer.slice(0, match.index);
                    buffer = buffer.slice(match.index + match[0].length);
                    let name = "message";
                    const data = [];
                    for (const line of event.split(/\r?\n/)) {
                        if (line.startsWith("event:")) name = line.slice(6).trimStart();
                        if (line.startsWith("data:")) data.push(line.slice(5).trimStart());
                    }
                    dispatch(name, data.join("\n"));
                }
            }
        } catch (error) {
            if (controller.signal.aborted) return;
        }
        if (!controller.signal.aborted) reconnectTimer = setTimeout(connect, 1000);
    };

    subscriptions.set(id, { controller, clear: () => { clearTimeout(timer); clearTimeout(planTimer); clearTimeout(reconnectTimer); } });
    void connect();
    return id;
}

export function unsubscribe(id) {
    const subscription = subscriptions.get(id);
    if (!subscription) return;
    subscription.controller.abort();
    subscription.clear();
    subscriptions.delete(id);
}
