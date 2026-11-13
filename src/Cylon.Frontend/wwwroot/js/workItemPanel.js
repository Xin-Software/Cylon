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

export function restoreWorkItemFocus(itemId) {
    requestAnimationFrame(() => {
        const normalizedItemId = itemId.replaceAll("-", "");
        const row = Array.from(document.querySelectorAll("[data-work-item-id]"))
            .find(element => element.dataset.workItemId === normalizedItemId);
        (row ?? document.querySelector(".work-item-tree-row[aria-selected='true']") ??
            document.querySelector(".work-items-content h1"))?.focus();
    });
}
