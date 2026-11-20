export function open(id, name) {
    const dialog = document.getElementById('delete-user-dialog');
    if (!dialog || dialog.open) return;
    dialog.querySelector('[data-delete-user-id]').value = id;
    dialog.querySelector('[data-delete-user-name]').textContent = name;
    dialog.showModal();
}
