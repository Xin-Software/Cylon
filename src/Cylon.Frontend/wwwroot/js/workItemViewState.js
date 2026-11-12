const storageKey = "cylon.work-items.expanded";

export function loadExpandedState() {
    try {
        return sessionStorage.getItem(storageKey);
    } catch {
        return null;
    }
}

export function saveExpandedState(serializedState) {
    try {
        sessionStorage.setItem(storageKey, serializedState);
    } catch {
    }
}
