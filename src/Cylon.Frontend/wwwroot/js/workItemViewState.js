const storageKey = "cylon.work-items.expanded";

export function loadExpandedState() {
    return sessionStorage.getItem(storageKey);
}

export function saveExpandedState(serializedState) {
    sessionStorage.setItem(storageKey, serializedState);
}

export function focusTreeRow(rowId) {
    requestAnimationFrame(() => document.getElementById(rowId)?.focus());
}

const isRendered = element => !!element && element.getClientRects().length > 0;

// Moves focus only when the focused element left the layout, so wide layouts keep their focus.
export function focusStage(selectors) {
    const active = document.activeElement;
    if (active && active !== document.body && isRendered(active)) return;
    const target = selectors.map(selector => document.querySelector(selector)).find(isRendered);
    target?.focus();
}
