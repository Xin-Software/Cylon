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

export function configurePanel(panel, isModal = false) {
    if (panels.has(panel)) {
        panels.get(panel).update();
        return;
    }
    const media = matchMedia("(max-width: 767px)");
    const isolated = new Map();
    const restore = () => {
        for (const [element, inert] of isolated) element.inert = inert;
        isolated.clear();
    };
    const update = () => {
        restore();
        panel.setAttribute("role", !isModal && media.matches ? "dialog" : "complementary");
        if (!isModal && media.matches) {
            panel.setAttribute("aria-modal", "true");
            for (let branch = panel; branch.parentElement; branch = branch.parentElement) {
                for (const sibling of branch.parentElement.children) {
                    if (sibling !== branch) {
                        isolated.set(sibling, sibling.inert);
                        sibling.inert = true;
                    }
                }
                if (branch.parentElement === document.body) break;
            }
            if (!panel.contains(document.activeElement)) panel.focus();
        } else {
            panel.removeAttribute("aria-modal");
        }
    };
    const trapTab = event => {
        if (event.target.closest("[role='tab']") &&
            ["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) {
            event.preventDefault();
        }
        if (isModal || !media.matches || event.key !== "Tab") return;
        const controls = Array.from(panel.querySelectorAll(
            "button:not(:disabled), a[href], input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex]:not([tabindex='-1'])"))
            .filter(element => element.getAttribute("tabindex") !== "-1" &&
                element.getClientRects().length > 0 && !element.closest("[inert]"));
        const first = controls[0];
        const last = controls.at(-1);
        if (!first || document.activeElement === panel ||
            (!event.shiftKey && document.activeElement === last) ||
            (event.shiftKey && document.activeElement === first)) {
            event.preventDefault();
            (event.shiftKey ? last : first)?.focus();
            if (!first) panel.focus();
        }
    };
    media.addEventListener("change", update);
    panel.addEventListener("keydown", trapTab);
    panels.set(panel, {
        update,
        release() {
            restore();
            media.removeEventListener("change", update);
            panel.removeEventListener("keydown", trapTab);
        }
    });
    update();
}

export function releasePanel(panel) {
    panels.get(panel)?.release();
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
