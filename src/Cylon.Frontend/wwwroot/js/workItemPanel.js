export function open(dialog) {
    dialog.addEventListener("cancel", event => event.preventDefault());
    dialog.showModal();
}

export function close(dialog) {
    if (dialog.open) {
        dialog.close();
    }
}

export function focusPanel(panel) {
    panel.focus();
}

export function focusTab(panel, tabId) {
    panel.querySelector(`#${tabId}`)?.focus();
}

const panels = new WeakMap();

export function configurePanel(panel) {
    if (panels.has(panel)) return;
    const handleKey = event => {
        if (event.target.closest("[role='tab']") &&
            ["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) {
            event.preventDefault();
        }
    };
    panel.addEventListener("keydown", handleKey);
    panels.set(panel, handleKey);
}

export function releasePanel(panel) {
    const handleKey = panels.get(panel);
    if (handleKey) panel.removeEventListener("keydown", handleKey);
    panels.delete(panel);
}

export function restoreWorkItemFocus(itemId) {
    requestAnimationFrame(() => {
        const normalizedItemId = itemId.replaceAll("-", "");
        const row = Array.from(document.querySelectorAll("[data-work-item-id]"))
            .find(element => element.dataset.workItemId === normalizedItemId);
        // Board and Flat List rows are containers; focus their details button instead.
        const target = row?.hasAttribute("tabindex") ? row
            : row?.querySelector("button[aria-label^='Show details']") ?? row;
        (target ?? document.querySelector(".work-item-tree-row[aria-selected='true']") ??
            document.querySelector(".work-items-content h1"))?.focus();
    });
}
