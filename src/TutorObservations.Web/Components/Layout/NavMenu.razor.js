const menus = new WeakMap();

function closeMobile(root) {
    root.classList.remove('mobile-open');
    root.querySelector('[data-nav-mobile-toggle]').setAttribute('aria-expanded', 'false');
}

export function attach(root) {
    if (!root || menus.has(root)) return;
    const controller = new AbortController();
    const options = { signal: controller.signal };
    const desktop = matchMedia('(min-width: 641px) and (hover: hover)');
    const groups = [...root.querySelectorAll('[data-nav-group]')];
    let active = null;

    function close(restoreFocus = false) {
        if (!active) return;
        const old = active;
        active = null;
        old.classList.remove('is-open');
        const panel = old.querySelector('.nav-flyout');
        panel.inert = true;
        panel.setAttribute('aria-hidden', 'true');
        old.querySelector('[data-nav-trigger]').setAttribute('aria-expanded', 'false');
        if (restoreFocus) old.querySelector('[data-nav-trigger]').focus({ preventScroll: true });
    }

    function open(group) {
        if (active === group) return;
        const moveFocus = active?.querySelector('.nav-flyout').contains(document.activeElement);
        close();
        active = group;
        group.classList.add('is-open');
        const panel = group.querySelector('.nav-flyout');
        panel.inert = false;
        panel.setAttribute('aria-hidden', 'false');
        const trigger = group.querySelector('[data-nav-trigger]');
        trigger.setAttribute('aria-expanded', 'true');
        if (moveFocus) trigger.focus({ preventScroll: true });
    }

    for (const group of groups) {
        const panel = group.querySelector('.nav-flyout');
        panel.inert = true;
        panel.setAttribute('aria-hidden', 'true');
    }
    root.classList.add('nav-enhanced');

    // Run before Blazor's link handling, including a link to the page already open.
    root.addEventListener('click', event => {
        if (event.target.closest('a, button[type="submit"]')) {
            closeMobile(root);
            queueMicrotask(() => close());
        }
    }, { ...options, capture: true });

    root.addEventListener('pointerover', event => {
        const trigger = event.target.closest('[data-nav-trigger]');
        if (desktop.matches && event.pointerType === 'mouse' && trigger)
            open(trigger.closest('[data-nav-group]'));
    }, options);

    root.addEventListener('pointerleave', () => {
        if (desktop.matches && !active?.querySelector('.nav-flyout').contains(document.activeElement)) close();
    }, options);

    root.addEventListener('click', event => {
        const mobileToggle = event.target.closest('[data-nav-mobile-toggle]');
        if (mobileToggle) {
            const isOpen = root.classList.toggle('mobile-open');
            mobileToggle.setAttribute('aria-expanded', String(isOpen));
            if (!isOpen) close();
            return;
        }
        const trigger = event.target.closest('[data-nav-trigger]');
        if (trigger) {
            const group = trigger.closest('[data-nav-group]');
            if (active === group && (!desktop.matches || event.detail === 0)) close();
            else open(group);
        } else if (event.target.closest('[data-nav-close]')) {
            close(true);
        } else if (event.target.closest('a, button[type="submit"]')) {
            close();
            closeMobile(root);
        }
    }, options);

    root.addEventListener('keydown', event => {
        const trigger = event.target.closest('[data-nav-trigger]');
        if (trigger && (event.key === 'ArrowRight' || event.key === 'ArrowDown')) {
            event.preventDefault();
            open(trigger.closest('[data-nav-group]'));
            (active.querySelector('.nav-flyout a, .nav-flyout button[type="submit"]')
                ?? active.querySelector('[data-nav-close]')).focus();
        } else if (event.key === 'Escape') {
            event.preventDefault();
            if (active) close(true);
            else {
                const toggle = root.querySelector('.navbar-toggler');
                closeMobile(root);
                toggle.focus();
            }
        }
    }, options);

    root.addEventListener('focusin', event => {
        const trigger = event.target.closest('[data-nav-trigger]');
        if (trigger && active && !active.contains(trigger)) close();
    }, options);
    root.addEventListener('focusout', () => queueMicrotask(() => {
        if (!root.contains(document.activeElement)) close();
    }), options);
    document.addEventListener('pointerdown', event => {
        if (!root.contains(event.target)) close();
    }, options);
    matchMedia('(min-width: 641px)').addEventListener('change', () => { close(); closeMobile(root); }, options);

    menus.set(root, { controller, close });
}

export function close(root) {
    menus.get(root)?.close();
    if (root) closeMobile(root);
}

export function dispose(root) {
    menus.get(root)?.controller.abort();
    menus.delete(root);
}
