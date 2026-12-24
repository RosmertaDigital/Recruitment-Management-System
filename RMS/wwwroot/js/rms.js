// Behaviour shared by every page, wired through data- attributes. No framework and no inline scripts,
// so the Content-Security-Policy can stay at 'self'. Handlers are delegated: content loaded later just works.
(() => {
    'use strict';
    const $ = (selector, root = document) => root.querySelector(selector);
    const $$ = (selector, root = document) => [...root.querySelectorAll(selector)];
    const base = document.body.dataset.base;
    document.documentElement.classList.add('js');

    const icon = name => `<svg class="icon" aria-hidden="true"><use href="${base}lib/lucide/sprite.svg#${name}"></use></svg>`;

    // ---------------------------------------------------------------- requests and messages
    const request = async (url, options = {}) => {
        const response = await fetch(url, { ...options, headers: { 'X-Requested-With': 'XMLHttpRequest', ...options.headers } });
        // The session ended: reloading takes the user to sign-in and back here afterwards.
        if (response.status === 401) { location.reload(); return new Promise(() => { }); }
        return response;
    };
    const errorText = async response => {
        try { return (await response.json()).message; } catch { return 'Something went wrong. Try again.'; }
    };

    const toast = (message, kind = 'success') => {
        const item = document.createElement('div');
        item.className = 'toast-message' + (kind === 'error' ? ' is-error' : '');
        item.setAttribute('role', kind === 'error' ? 'alert' : 'status');
        item.innerHTML = `${icon(kind === 'error' ? 'circle-alert' : 'circle-check')}<span></span><button type="button" aria-label="Dismiss">${icon('x')}</button>`;
        $('span', item).textContent = message;
        $('button', item).addEventListener('click', () => item.remove());
        $('#toastArea').append(item);
        if (kind !== 'error') setTimeout(() => item.remove(), 5000);
    };
    const pending = $('#toastArea').dataset;
    if (pending.message) toast(pending.message, pending.kind);

    // ---------------------------------------------------------------- drawer forms
    const drawerElement = $('#drawer');
    const drawer = bootstrap.Offcanvas.getOrCreateInstance(drawerElement);
    const drawerBody = $('#drawerBody');
    let drawerRequest = 0;

    const showInDrawer = html => {
        drawerBody.innerHTML = html;
        const heading = $('[data-drawer-heading]', drawerBody);
        if (heading) $('#drawerTitle').textContent = heading.dataset.drawerHeading;
        prepare(drawerBody);
        ($('.input-validation-error', drawerBody) ?? $('[autofocus]', drawerBody))?.focus();
    };
    const openDrawer = async ({ drawer: url, drawerTitle = '', drawerSize }) => {
        const current = ++drawerRequest;
        $('#drawerTitle').textContent = drawerTitle;
        drawerElement.classList.toggle('is-wide', drawerSize === 'wide');
        drawerBody.innerHTML = $('#drawerSkeleton').innerHTML;
        drawer.show();
        const response = await request(url);
        if (current !== drawerRequest) return;
        if (response.ok) showInDrawer(await response.text());
        else { drawer.hide(); toast(await errorText(response), 'error'); }
    };
    const submitDrawer = async form => {
        const button = $('button:not([type=button])', form);
        button.disabled = true;
        try {
            const response = await request(form.action, { method: 'POST', body: new FormData(form) });
            const isForm = response.headers.get('Content-Type')?.includes('text/html');
            if (response.ok) {
                const { redirect } = await response.json();
                if (redirect) location.href = redirect; else location.reload();
                return;
            }
            if (isForm) showInDrawer(await response.text()); else toast(await errorText(response), 'error');
        } catch { toast('The server could not be reached. Check your connection and try again.', 'error'); }
        button.disabled = false;
    };

    // ---------------------------------------------------------------- confirmation
    const confirmModal = bootstrap.Modal.getOrCreateInstance($('#confirmDialog'));
    let isDirty = false; // The form on this page has unsaved changes.
    let confirmed = null;
    // The question can be on the form, or on one of its buttons when only that action needs it.
    const askFirst = (form, submitter) => {
        const { confirm, confirmTitle, confirmButton, confirmKind } = submitter?.dataset.confirm ? submitter.dataset : form.dataset;
        $('#confirmTitle').textContent = confirmTitle;
        $('#confirmText').textContent = confirm;
        const button = $('#confirmButton');
        button.textContent = confirmButton;
        button.className = `btn btn-${confirmKind ?? 'primary'}`;
        button.disabled = false;
        confirmed = { form, submitter, agreed: false };
        confirmModal.show();
    };
    $('#confirmButton').addEventListener('click', event => {
        event.target.disabled = true;
        isDirty = false;
        confirmed.agreed = true;
        confirmed.form.requestSubmit(confirmed.submitter); // Keeps the address of the button that was clicked.
    });
    const needsAnswer = (form, submitter) => (form.matches('[data-confirm]') || submitter?.dataset.confirm) && !(confirmed?.agreed && confirmed.form === form);

    // ---------------------------------------------------------------- unsaved changes
    addEventListener('beforeunload', event => { if (isDirty) event.preventDefault(); });

    // ---------------------------------------------------------------- delegated events
    document.addEventListener('submit', event => {
        const form = event.target;
        if (form.matches('[data-drawer-form]')) { event.preventDefault(); submitDrawer(form); }
        else if (needsAnswer(form, event.submitter)) { event.preventDefault(); askFirst(form, event.submitter); }
        else if (form.matches('[data-single-submit]')) { isDirty = false; $$('button:not([type=button])', form).forEach(b => b.disabled = true); }
        else if (form.matches('[data-auto-submit]')) $$('input, select', form).forEach(i => { if (!i.value) i.disabled = true; }); // Keeps the address short.
    });
    // Going back restores the page as it was left; make its forms usable again.
    addEventListener('pageshow', event => { if (event.persisted) $$('form :disabled').forEach(i => i.disabled = false); });

    // Autofill sends key events without getModifierState.
    document.addEventListener('keyup', event => {
        const hint = event.target.closest?.('.password-box') && $('[data-caps-lock]', event.target.form);
        if (hint && event.getModifierState) hint.textContent = event.getModifierState('CapsLock') ? 'Caps Lock is on.' : '';
    });

    document.addEventListener('click', async event => {
        const target = event.target.closest('[data-drawer], [data-sidebar-toggle], [data-password-toggle], [data-copy], [data-tree], [data-repeat-add], [data-repeat-remove]');
        if (!target) return;
        if (target.matches('[data-repeat-add], [data-repeat-remove]')) { changeRows(target); return; }
        if (target.matches('[data-drawer]')) openDrawer(target.dataset);
        else if (target.matches('[data-sidebar-toggle]')) toggleSidebar();
        else if (target.matches('[data-password-toggle]')) {
            const input = $('input', target.parentElement);
            const show = input.type === 'password';
            input.type = show ? 'text' : 'password';
            target.innerHTML = icon(show ? 'eye-off' : 'eye');
            target.setAttribute('aria-label', show ? 'Hide password' : 'Show password');
        }
        else if (target.matches('[data-copy]')) {
            const text = $(target.dataset.copy).textContent;
            try { await navigator.clipboard.writeText(text); toast('Copied.'); }
            catch { getSelection().selectAllChildren($(target.dataset.copy)); toast('Press Ctrl+C to copy the selected text.'); }
        }
        else if (target.matches('[data-tree]')) toggleBranch(target);
    });

    document.addEventListener('change', event => {
        const { target } = event;
        if (target.closest('[data-warn-unsaved]')) isDirty = true;
        const filters = target.closest('[data-auto-submit]');
        if (filters && target.type !== 'search') filters.requestSubmit();
        const row = target.closest('[data-permission-row]');
        if (row) {
            // Manage without View would be a permission nobody can use.
            const view = $('[data-permission=view]', row), manage = $('[data-permission=manage]', row);
            if (view && target === manage && manage.checked) view.checked = true;
            if (target === view && !view.checked && manage) manage.checked = false;
        }
        if (target.name?.startsWith('Access.')) refreshDepartments(target.form);
        if (target.form) refreshConditional(target.form);
        if (target.matches('[data-fill-from]')) fillFrom(target);
        if (target.form) $$('[data-load]', target.form).filter(box => box.dataset.loadWith === target.name).forEach(box => loadInto(box, target.value));
    });

    // <div data-load="address" data-load-with="Schedule.Date"> is filled again whenever that field changes.
    const loadInto = async (box, value) => {
        if (!value) { box.replaceChildren(); return; }
        const response = await request(`${box.dataset.load}&value=${encodeURIComponent(value)}`);
        if (response.ok) box.innerHTML = await response.text();
    };

    // <div data-show-when="Form.HiringType=Replacement"> shows only while that field has that value, or one of several: A|B.
    // In a repeated row the field is found in the same row, by the end of its name.
    const refreshConditional = root => $$('[data-show-when]', root).forEach(block => {
        const [name, value] = block.dataset.showWhen.split('=');
        const row = block.closest('[data-repeat-item]');
        const search = row ? `[name$=".${name}"]` : `[name="${name}"]`, root = row ?? block.closest('form');
        const field = $(`input${search}:checked`, root) ?? $(search, root);
        block.hidden = !value.split('|').includes(field.type === 'radio' && !field.checked ? '' : field.value);
    });

    // Copies a standard text into empty fields. Text that somebody typed is never replaced.
    const fillFrom = async select => {
        if (!select.value) return;
        const response = await request(`${select.dataset.fillFrom}&id=${encodeURIComponent(select.value)}`);
        if (!response.ok) { toast(await errorText(response), 'error'); return; }
        let isKept = false;
        for (const [name, value] of Object.entries(await response.json())) {
            const field = $(`[name="Form.${name}"]`, select.form);
            if (!value) continue;
            if (field.value.trim() && field.value !== field.dataset.filled) { isKept = true; continue; }
            field.value = value;
            field.dataset.filled = field.value;
        }
        if (isKept) toast('Your own text was kept. Clear a field and choose again to use the standard text.');
    };

    // Rows that can be added and removed. The server binds them through their hidden Index fields.
    const changeRows = button => {
        isDirty = true;
        if (button.matches('[data-repeat-remove]')) { button.closest('[data-repeat-item]').remove(); return; }
        const box = button.closest('[data-repeat]'), list = $('[data-repeat-list]', box);
        list.insertAdjacentHTML('beforeend', $('template', box).innerHTML.replaceAll('__key__', `n${Date.now()}`));
        refreshConditional(list.lastElementChild);
        $('input:not([type=hidden]), select', list.lastElementChild).focus();
    };

    const toggleSidebar = () => {
        if (matchMedia('(max-width: 991.98px)').matches) { document.body.classList.toggle('is-menu-open'); return; }
        const collapsed = document.body.classList.toggle('is-collapsed');
        document.cookie = `RMS.Sidebar=${collapsed ? 'collapsed' : 'open'};path=${base};max-age=31536000;samesite=lax`;
    };

    const toggleBranch = async button => {
        const item = button.closest('li');
        const open = button.getAttribute('aria-expanded') !== 'true';
        if (open && !$(':scope > .tree', item)) {
            button.disabled = true;
            const response = await request(button.dataset.tree);
            button.disabled = false;
            if (!response.ok) { toast(await errorText(response), 'error'); return; }
            item.insertAdjacentHTML('beforeend', await response.text());
        }
        $(':scope > .tree', item).hidden = !open;
        button.setAttribute('aria-expanded', open);
    };

    // Department limits apply to one company, so show only that company's departments.
    const refreshDepartments = form => {
        const all = $('[name="Access.AllDepartments"][type=checkbox]', form);
        const company = $('[name="Access.CompanyId"]', form).value;
        const isSpecific = company !== '' && company !== '0';
        if (!isSpecific) all.checked = true;
        all.disabled = !isSpecific;
        const list = $('.check-list', form);
        list.hidden = all.checked;
        let shown = 0;
        $$('label[data-company]', list).forEach(label => {
            const matches = label.dataset.company === company;
            label.hidden = !matches;
            if (matches) shown++; else $('input', label).checked = false;
        });
        $('[data-no-departments]', list).hidden = shown > 0;
    };

    // ---------------------------------------------------------------- board
    // Dropping a card only opens the form that its button on the application opens. The server decides
    // whether the move is possible, and nothing moves until that form is saved.
    const board = $('[data-board]');
    if (board) {
        let card = null;
        board.addEventListener('dragstart', event => {
            card = event.target.closest('[data-card]');
            if (!card) return;
            event.dataTransfer.effectAllowed = 'move';
            event.dataTransfer.setData('text/plain', card.dataset.name);
            card.classList.add('is-dragged');
        });
        const mark = column => $$('.board-column', board).forEach(c => c.classList.toggle('is-target', c === column));
        board.addEventListener('dragend', () => { card?.classList.remove('is-dragged'); mark(null); card = null; });
        board.addEventListener('dragover', event => {
            const column = event.target.closest('.board-column');
            if (!card || !column || column === card.closest('.board-column')) { mark(null); return; }
            event.preventDefault();
            mark(column);
        });
        board.addEventListener('drop', event => {
            const column = event.target.closest('.board-column');
            if (!card || !column) return;
            event.preventDefault();
            openDrawer({ drawer: `${card.dataset.card}&to=${column.dataset.stage}`, drawerTitle: card.dataset.name });
        });
    }

    // ---------------------------------------------------------------- type-ahead employee picker
    const debounce = (action, delay = 250) => { let timer; return (...args) => { clearTimeout(timer); timer = setTimeout(() => action(...args), delay); }; };

    const setupPicker = root => {
        const input = $('[role=combobox]', root), list = $('[role=listbox]', root), clear = $('.picker-clear', root);
        const hidden = $('input[type=hidden]', root);
        const label = $(`[data-picker-label="${hidden.name}"]`, root.closest('form'));
        let chosen = input.value, active = -1, latest = 0;

        const close = () => { list.hidden = true; active = -1; input.setAttribute('aria-expanded', 'false'); input.removeAttribute('aria-activedescendant'); };
        const choose = (id, name) => {
            hidden.value = id; input.value = chosen = name; clear.hidden = !id;
            if (label) label.value = name;
            hidden.dispatchEvent(new Event('change', { bubbles: true }));
            close();
        };
        const highlight = index => {
            const options = $$('[role=option]', list);
            if (!options.length) return;
            active = (index + options.length) % options.length;
            options.forEach((o, i) => o.setAttribute('aria-selected', i === active));
            options[active].scrollIntoView({ block: 'nearest' });
            input.setAttribute('aria-activedescendant', options[active].id);
        };
        const search = debounce(async () => {
            const current = ++latest, term = input.value.trim();
            if (!term) { close(); return; }
            const url = root.dataset.picker;
            const response = await request(`${url}${url.includes('?') ? '&' : '?'}q=${encodeURIComponent(term)}`);
            if (!response.ok || current !== latest) return;
            const people = await response.json();
            list.replaceChildren(...(people.length ? people.map((p, i) => {
                const option = document.createElement('li');
                option.id = `${list.id}_${i}`; option.setAttribute('role', 'option');
                const name = document.createElement('strong'), detail = document.createElement('span');
                name.textContent = p.name; detail.textContent = p.detail;
                option.append(name, detail);
                option.addEventListener('mousedown', e => { e.preventDefault(); choose(p.id, p.name); });
                return option;
            }) : [Object.assign(document.createElement('li'), { textContent: 'Nobody matches.' })]));
            list.hidden = false; input.setAttribute('aria-expanded', 'true');
        });

        input.addEventListener('input', search);
        input.addEventListener('keydown', event => {
            if (event.key === 'ArrowDown') { event.preventDefault(); highlight(active + 1); }
            else if (event.key === 'ArrowUp') { event.preventDefault(); highlight(active - 1); }
            else if (event.key === 'Enter' && !list.hidden) { event.preventDefault(); $$('[role=option]', list)[Math.max(active, 0)]?.dispatchEvent(new MouseEvent('mousedown')); }
            else if (event.key === 'Escape' && !list.hidden) { event.stopPropagation(); close(); }
        });
        // Typed text that was not picked is not a person: clear it, or go back to the last choice.
        input.addEventListener('blur', () => { latest++; if (!input.value.trim()) { if (hidden.value) choose('', ''); } else input.value = chosen; close(); });
        clear.addEventListener('click', () => { choose('', ''); input.focus(); });
    };

    // ---------------------------------------------------------------- per-content setup
    const prepare = root => {
        $$('[data-picker]', root).forEach(setupPicker);
        refreshConditional(root);
        const scope = $('[data-department-scope]', root);
        if (scope) refreshDepartments(scope.closest('form'));
        $$('.table-wrap .table', root).forEach(table => {
            const labels = $$('thead th', table).map(th => $('.visually-hidden', th) ? '' : th.textContent.trim());
            $$('tbody tr', table).forEach(tr => [...tr.children].forEach((cell, i) => { if (labels[i]) cell.dataset.label = labels[i]; }));
            table.classList.add('is-stacked');
        });
    };
    prepare(document);
    // A long form that came back with errors opens at the first one.
    const invalid = $('main .input-validation-error');
    if (invalid) { invalid.focus({ preventScroll: true }); invalid.scrollIntoView({ block: 'center', behavior: 'instant' }); }

    // ---------------------------------------------------------------- global search
    const searchForm = $('[data-global-search]');
    if (searchForm) {
        const input = $('input', searchForm), results = $('.search-results', searchForm);
        let latest = 0;
        const search = debounce(async () => {
            const current = ++latest, term = input.value.trim();
            if (term.length < 2) { results.hidden = true; return; }
            const response = await request(`${searchForm.action}?q=${encodeURIComponent(term)}`);
            if (!response.ok || current !== latest) return;
            results.innerHTML = await response.text();
            results.hidden = false;
        });
        input.addEventListener('input', search);
        input.addEventListener('focus', () => { if (results.innerHTML && input.value.trim().length > 1) results.hidden = false; });
        searchForm.addEventListener('focusout', event => { if (!searchForm.contains(event.relatedTarget)) results.hidden = true; });
        results.addEventListener('mousedown', event => { if (!event.target.closest('a')) event.preventDefault(); });
        searchForm.addEventListener('keydown', event => {
            const links = $$('a.result', results);
            if (event.key === 'Escape') { results.hidden = true; input.focus(); }
            else if ((event.key === 'ArrowDown' || event.key === 'ArrowUp') && links.length && !results.hidden) {
                event.preventDefault();
                const next = links.indexOf(document.activeElement) + (event.key === 'ArrowDown' ? 1 : -1);
                (links[next] ?? input).focus();
            }
        });
        document.addEventListener('keydown', event => {
            if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') { event.preventDefault(); input.focus(); input.select(); }
        });
    }

    // ---------------------------------------------------------------- notifications
    const bell = $('[data-notifications]');
    if (bell) {
        const url = `${base}Notifications`, list = $('[data-notification-list]'), badge = $('[data-unread]');
        const refresh = async () => {
            if (document.hidden) return;
            try {
                // The header tells the server this is not user activity, so an idle session still times out.
                const response = await request(`${url}?handler=Count`, { headers: { 'X-RMS-Background': '1' } });
                if (!response.ok) return;
                const { unread } = await response.json();
                badge.hidden = unread === 0;
                badge.textContent = unread > 99 ? '99+' : unread;
                bell.setAttribute('aria-label', unread ? `Notifications, ${unread} unread` : 'Notifications');
            } catch { /* Offline: the next poll tries again. */ }
        };
        bell.addEventListener('show.bs.dropdown', async () => {
            list.innerHTML = $('#drawerSkeleton').innerHTML;
            const response = await request(`${url}?handler=Recent`);
            list.innerHTML = response.ok ? await response.text() : '';
            list.insertAdjacentHTML('beforeend', `<a class="menu-foot" href="${url}">View all notifications</a>`);
        });
        refresh();
        setInterval(refresh, 60000);
    }
})();
