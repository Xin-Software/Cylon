const subscriptions = new Map();
let nextSubscriptionId = 0;

export function subscribe(dotNetReference, debounceMilliseconds = 150) {
    const id = ++nextSubscriptionId;
    const source = new EventSource("/api/work-items/changes");
    const changedIds = new Set();
    let timer;
    let hasOpened = false;
    let reconnectPending = false;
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

    source.addEventListener("work-item-change", event => {
        try {
            const message = JSON.parse(event.data);
            if (typeof message.id === "string")
                changedIds.add(message.id);
            scheduleRefresh();
        } catch {
            return;
        }
    });
    source.addEventListener("work-item-reset", () => scheduleRefresh(true));
    source.addEventListener("open", () => {
        if (hasOpened && reconnectPending)
            scheduleRefresh(true);
        hasOpened = true;
        reconnectPending = false;
    });
    source.addEventListener("error", () => {
        if (hasOpened)
            reconnectPending = true;
    });

    subscriptions.set(id, { source, timer: () => timer });
    return id;
}

export function unsubscribe(id) {
    const subscription = subscriptions.get(id);
    if (!subscription)
        return;
    clearTimeout(subscription.timer());
    subscription.source.close();
    subscriptions.delete(id);
}
