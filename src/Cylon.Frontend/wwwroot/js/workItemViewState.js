const storageKey = "cylon.work-items.expanded";

export function loadExpandedState() {
    return sessionStorage.getItem(storageKey);
}

export function saveExpandedState(serializedState) {
    sessionStorage.setItem(storageKey, serializedState);
}
