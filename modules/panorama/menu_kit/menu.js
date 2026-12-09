// Iron Engine menu kit. Copyright (c) 2026-present David Tatikashvili and Iron Engine contributors.
// MIT License, see LICENSE.txt of the Iron Engine distribution. Keep this notice when you copy or modify this file.
// Panorama menu kit: shared helpers (navigation, focus handling, confirm dialog, actions for the game).
//
// Every menu page includes this file. It talks to the game through one door: Menu.send(action, data) raises
// the "menu_action" event, which PanoramaGameMenu handles natively (play, quit, resume, main_menu, navigate,
// back, settings_get, settings_apply, ...) and re-emits as its action_requested signal.
// Elements can declare what they do instead of scripting it:
//
//   <button data-action="play">          sends the action on click
//   <button data-navigate="settings">    opens another menu (the game menu keeps the navigation stack)
//   <button data-confirm="Really?">      asks first, in the kit's confirm dialog
//   <h1 data-i18n="menu.title">Title</h1>   text translated with the project's translations when present
(function () {
	'use strict';

	const Menu = {
		state: {},
		send(action, data) {
			GameEvents.SendCustomGameEventToServer('menu_action', { action: String(action), data: data || {} });
		},
		navigate(menu) { Menu.send('navigate', { menu: String(menu) }); },
		back() { Menu.send('back'); },
		on(name, fn) { GameEvents.Subscribe(name, fn); },
	};
	window.Menu = Menu;

	// ---- state ----
	const stateListeners = [];
	Menu.onState = (fn) => {
		stateListeners.push(fn);
		if (Menu.state && Menu.state.menu !== undefined) fn(Menu.state);
	};
	Menu.on('menu_state', (state) => {
		Menu.state = state || {};
		for (const fn of stateListeners) fn(Menu.state);
	});

	// ---- text ----
	// Menu.t('menu.play', 'Play'): the translation of a key, or the fallback when the project has none.
	Menu.t = (key, fallback) => {
		const translated = $.Localize('#' + key);
		return translated === key || translated === '#' + key ? fallback : translated;
	};
	Menu.localize = (root) => {
		for (const el of (root || document).querySelectorAll('[data-i18n]')) {
			const key = el.getAttribute('data-i18n');
			if (key) el.textContent = Menu.t(key, el.textContent);
		}
	};

	// ---- focus ----
	// The element that gets the focus when a menu opens: the first enabled .menu-button or button.
	Menu.focusFirst = (root) => {
		const scope = root || document;
		const candidates = scope.querySelectorAll('.menu-button, button');
		for (const el of candidates) {
			if (!el.hidden && !el.disabled) { el.focus(); return el; }
		}
		return null;
	};

	// Pointing at a control focuses it, so the mouse and the keyboard/gamepad share one highlight.
	Menu.hoverFocus = (el) => {
		el.addEventListener('mouseover', () => { if (!el.disabled) el.focus(); });
	};

	// ---- declarative actions ----
	const parseData = (el) => {
		const raw = el.getAttribute('data-action-data');
		if (!raw) return {};
		try { return JSON.parse(raw); } catch (e) { return {}; }
	};
	const runElement = (el) => {
		const act = () => {
			const action = el.getAttribute('data-action');
			const navigate = el.getAttribute('data-navigate');
			if (action) Menu.send(action, parseData(el));
			else if (navigate) Menu.navigate(navigate);
		};
		const question = el.getAttribute('data-confirm');
		if (question) {
			Menu.confirm({
				title: el.getAttribute('data-confirm-title') || el.textContent,
				message: question,
				confirm: el.getAttribute('data-confirm-button') || el.textContent,
				danger: el.hasAttribute('data-danger'),
				onConfirm: act,
			});
		} else {
			act();
		}
	};
	Menu.bind = (root) => {
		for (const el of (root || document).querySelectorAll('[data-action], [data-navigate]')) {
			el.addEventListener('click', () => runElement(el));
		}
		for (const el of (root || document).querySelectorAll('button')) Menu.hoverFocus(el);
	};

	// Elements that need something from the game: data-requires="save" | "play" | "main".
	const requirements = {
		save: (s) => !!s.has_save,
		play: (s) => !!s.can_play,
		main: (s) => !!s.can_return_to_main,
	};
	Menu.onState((s) => {
		for (const el of document.querySelectorAll('[data-requires]')) {
			const test = requirements[el.getAttribute('data-requires')];
			if (test) el.hidden = !test(s);
		}
		for (const el of document.querySelectorAll('[data-title]')) el.textContent = s.title || el.textContent;
		for (const el of document.querySelectorAll('[data-version]')) el.textContent = s.version ? 'v' + s.version : '';
	});

	// ---- confirm dialog ----
	let dialog = null;
	const make = (tag, className, text) => {
		const el = document.createElement(tag);
		if (className) el.className = className;
		if (text !== undefined) el.textContent = text;
		return el;
	};
	Menu.confirm = (options) => {
		if (dialog) return;
		options = options || {};
		const previousFocus = document.activeElement;
		const screens = document.querySelectorAll('.screen');
		const overlay = make('div', 'dialog-overlay');
		const box = make('div', 'dialog');
		const title = make('h2', 'dialog-title', options.title || Menu.t('menu.confirm', 'Are you sure?'));
		const message = make('p', 'dialog-message', options.message || '');
		const row = make('div', 'dialog-buttons');
		const cancel = make('button', 'secondary', options.cancel || Menu.t('menu.cancel', 'Cancel'));
		cancel.id = 'dialog-cancel';
		const ok = make('button', options.danger ? 'danger' : 'primary', options.confirm || Menu.t('menu.confirm_button', 'Confirm'));
		ok.id = 'dialog-confirm';
		row.appendChild(cancel);
		row.appendChild(ok);
		box.appendChild(title);
		box.appendChild(message);
		box.appendChild(row);
		overlay.appendChild(box);
		document.body.appendChild(overlay);
		dialog = overlay;
		// The page behind the dialog takes no input while it is open.
		for (const s of screens) s.disabled = true;

		const close = (confirmed) => {
			if (!dialog) return;
			dialog = null;
			for (const s of screens) s.disabled = false;
			overlay.remove();
			if (previousFocus && previousFocus.isValid !== false) { try { previousFocus.focus(); } catch (e) { } }
			if (confirmed && typeof options.onConfirm === 'function') options.onConfirm();
			else if (!confirmed && typeof options.onCancel === 'function') options.onCancel();
		};
		cancel.addEventListener('click', () => close(false));
		ok.addEventListener('click', () => close(true));
		Menu.hoverFocus(cancel);
		Menu.hoverFocus(ok);
		// ui_cancel (Escape, the gamepad's B) closes the dialog.
		overlay.SetPanelEvent('oncancel', () => close(false));
		cancel.focus();
	};
	Menu.isDialogOpen = () => dialog !== null;

	// ---- toast ----
	let toastTimer = 0;
	Menu.toast = (text, seconds) => {
		let toast = document.getElementById('toast');
		if (!toast) {
			toast = make('div', 'toast');
			toast.id = 'toast';
			toast.appendChild(make('div', 'toast-text'));
			document.body.appendChild(toast);
		}
		toast.firstElementChild.textContent = text;
		toast.classList.add('visible');
		clearTimeout(toastTimer);
		toastTimer = setTimeout(() => toast.classList.remove('visible'), (seconds || 2.2) * 1000);
	};
	Menu.on('menu_error', (e) => { if (e && e.message) Menu.toast(e.message, 4); });

	// ---- keyboard and gamepad ----
	// Once a menu is open the first up/down/accept press focuses the first control, so every menu can be driven
	// without the mouse. (With a control focused, the engine's ui_up/ui_down/ui_left/ui_right/ui_accept/ui_cancel
	// handling does the rest; ui_cancel goes back or resumes natively.)
	document.addEventListener('keydown', (e) => {
		if (document.activeElement && document.activeElement !== document.body) return;
		if (e.key === 'ArrowDown' || e.key === 'ArrowUp' || e.key === 'Enter' || e.key === ' ' || e.key === 'Tab') {
			if (Menu.focusFirst()) e.preventDefault();
		}
	});

	// A menu that is shown again (a pause menu being opened) starts with a clean focus.
	Menu.on('menu_opened', () => { Menu.focusFirst(); });

	// Called at the end of every page script.
	Menu.start = () => {
		Menu.localize();
		Menu.bind();
		Menu.focusFirst();
		Menu.send('ready');
	};
})();
