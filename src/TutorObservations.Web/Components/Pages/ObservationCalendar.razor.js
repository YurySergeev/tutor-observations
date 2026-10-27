const restorers = new WeakMap();

export function open(dialog) {
    if (!dialog?.isConnected || dialog.open) return;

    const previousOverflow = document.body.style.overflow;
    const observer = new MutationObserver(() => {
        if (!dialog.isConnected) restore();
    });
    const restore = () => {
        document.body.style.overflow = previousOverflow;
        observer.disconnect();
        dialog.removeEventListener("close", restore);
        restorers.delete(dialog);
    };
    restorers.set(dialog, restore);
    dialog.addEventListener("close", restore, { once: true });
    observer.observe(document.body, { childList: true, subtree: true });
    document.body.style.overflow = "hidden";
    // Native modal behavior traps focus, makes the background inert, supports
    // Escape, and returns focus to the button that opened the dialog.
    dialog.showModal();
    const body = dialog.querySelector(".calendar-modal-body");
    if (body) body.scrollTop = 0;
}

export function close(dialog) {
    if (dialog?.open) dialog.close();
}

export function dispose(dialog) {
    close(dialog);
    restorers.get(dialog)?.();
}
