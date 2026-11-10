export function open(dialog) {
    dialog.addEventListener("cancel", event => event.preventDefault());
    dialog.showModal();
}

export function close(dialog) {
    if (dialog.open) {
        dialog.close();
    }
}
