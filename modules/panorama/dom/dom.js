// Iron Engine Panorama module. Copyright (c) 2026-present David Tatikashvili and Iron Engine contributors.
// MIT License, see LICENSE.txt of the Iron Engine distribution. Keep this notice when you copy or modify this file.
// Panorama DOM layer: document, element APIs, DOM events and timers for HTML layouts.
// Evaluated once per JS context of an HTML layout, after the Panorama prelude, with the native bridge N.
// Elements are the Panorama panel objects themselves (so `$()` and the DOM refer to the same objects).
(function (N) {
	'use strict';
	const g = globalThis;
	const P = N.panelProto;
	const $ = g.$;
	const body = N.contextPanel();
	const DETACHED_ID = '__dom_detached';

	const kebab = (s) => String(s).replace(/[A-Z]/g, (m) => '-' + m.toLowerCase());
	const camel = (s) => String(s).replace(/-([a-z])/g, (m, c) => c.toUpperCase());
	const isElement = (o) => o != null && typeof o === 'object' && typeof o.IsValid === 'function' && typeof o.GetParent === 'function';
	const own = (obj, key) => Object.prototype.hasOwnProperty.call(obj, key);
	const rethrowLater = (e) => { throw e; };

	// ---- per-object state (listeners and native hooks) ----
	const states = new WeakMap();
	const stateOf = (o) => {
		let s = states.get(o);
		if (!s) {
			s = { listeners: Object.create(null), hooks: Object.create(null), committed: undefined, fragment: false };
			states.set(o, s);
		}
		return s;
	};

	// ---- events ----
	class Event {
		constructor(type, init) {
			init = init || {};
			this.type = String(type);
			this.bubbles = !!init.bubbles;
			this.cancelable = init.cancelable !== false;
			this.defaultPrevented = false;
			this.target = null;
			this.currentTarget = null;
			this.timeStamp = Date.now();
			this.isTrusted = false;
			this._stop = false;
			this._stopImmediate = false;
		}
		preventDefault() { if (this.cancelable) this.defaultPrevented = true; }
		stopPropagation() { this._stop = true; }
		stopImmediatePropagation() { this._stop = true; this._stopImmediate = true; }
		composedPath() { return []; }
	}
	class CustomEvent extends Event {
		constructor(type, init) { super(type, init); this.detail = init && init.detail !== undefined ? init.detail : null; }
	}
	class UIEvent extends Event {
		constructor(type, init) { super(type, init); this.detail = init && init.detail !== undefined ? init.detail : 0; }
	}
	class MouseEvent extends UIEvent {
		constructor(type, init) {
			super(type, init);
			init = init || {};
			this.button = init.button || 0;
			this.buttons = init.buttons || 0;
			this.clientX = init.clientX || 0;
			this.clientY = init.clientY || 0;
			this.shiftKey = !!init.shiftKey;
			this.ctrlKey = !!init.ctrlKey;
			this.altKey = !!init.altKey;
			this.metaKey = !!init.metaKey;
		}
	}
	class KeyboardEvent extends UIEvent {
		constructor(type, init) {
			super(type, init);
			init = init || {};
			this.key = init.key === undefined ? '' : String(init.key);
			this.code = init.code === undefined ? '' : String(init.code);
			this.keyCode = init.keyCode || 0;
			this.which = this.keyCode;
			this.repeat = !!init.repeat;
			this.shiftKey = !!init.shiftKey;
			this.ctrlKey = !!init.ctrlKey;
			this.altKey = !!init.altKey;
			this.metaKey = !!init.metaKey;
			this.location = 0;
		}
	}
	class InputEvent extends UIEvent {
		constructor(type, init) { super(type, init); this.data = init && init.data !== undefined ? init.data : null; }
	}
	class FocusEvent extends UIEvent {}
	Object.assign(g, { Event, CustomEvent, UIEvent, MouseEvent, KeyboardEvent, InputEvent, FocusEvent });

	// Runs the listeners of one node. The first error is rethrown after every listener has run.
	const callListeners = (node, ev) => {
		const list = stateOf(node).listeners[ev.type];
		if (!list || list.length === 0) return;
		ev.currentTarget = node;
		let error = null;
		for (const l of list.slice()) {
			if (l.removed) continue;
			if (l.once) removeListener(node, ev.type, l.fn);
			try {
				if (typeof l.fn === 'function') l.fn.call(node, ev);
				else if (l.fn && typeof l.fn.handleEvent === 'function') l.fn.handleEvent(ev);
			} catch (e) {
				if (error === null) error = e;
			}
			if (ev._stopImmediate) break;
		}
		ev.currentTarget = null;
		if (error !== null) rethrowLater(error);
	};

	const parentOf = (node) => {
		if (node === g) return null;
		if (node === document) return g;
		if (isElement(node)) {
			if (node === body) return document;
			const p = node.GetParent();
			return p;
		}
		return null;
	};

	// Full dispatch: the target, then its ancestors, the document and the window when the event bubbles.
	const dispatchEvent = (target, ev) => {
		ev.target = target;
		let error = null;
		for (let n = target; n; n = parentOf(n)) {
			try { callListeners(n, ev); } catch (e) { if (error === null) error = e; }
			if (ev._stop || (!ev.bubbles && n === target)) break;
		}
		if (error !== null) rethrowLater(error);
		return !ev.defaultPrevented;
	};

	// ---- native hooks: the engine events behind each DOM event type ----
	const suppress = { count: 0 };
	const quietly = (fn) => { suppress.count++; try { return fn(); } finally { suppress.count--; } };

	const eventNames = (el, type) => {
		const t = el.paneltype;
		switch (type) {
			case 'input':
				if (t === 'Slider' || t === 'ProgressBar') return ['onvaluechanged'];
				if (t === 'TextEntry') return ['ontextentrychange'];
				if (t === 'ToggleButton' || t === 'RadioButton') return ['onselect', 'ondeselect'];
				if (t === 'DropDown') return ['oninputsubmit'];
				return [];
			case 'change':
				if (t === 'Slider' || t === 'ProgressBar') return ['onvaluechanged'];
				if (t === 'TextEntry') return ['oninputsubmit', 'onblur'];
				if (t === 'ToggleButton' || t === 'RadioButton') return ['onselect', 'ondeselect'];
				if (t === 'DropDown') return ['oninputsubmit'];
				return [];
			case 'mouseover': case 'mouseenter': return ['onmouseover'];
			case 'mouseout': case 'mouseleave': return ['onmouseout'];
			case 'focus': return ['onfocus'];
			case 'blur': return ['onblur'];
			case 'dblclick': return ['ondblclick'];
			case 'contextmenu': return ['oncontextmenu'];
		}
		return null;
	};

	const sourceOf = (el, uid) => {
		let target = null;
		const t = N.pointerTarget();
		if (t) {
			for (let n = t; n; n = n.GetParent()) { if (n === el) { target = t; break; } }
		}
		if (!target && uid) target = N.panelByUid(uid);
		return target || el;
	};

	const hook = (el, type) => {
		const s = stateOf(el);
		if (s.hooks[type]) return;
		s.hooks[type] = true;
		// Listeners of the body are followed by those of the document and the window (the end of the bubbling path).
		const callChain = (ev) => {
			callListeners(el, ev);
			if (el === body) {
				if (!ev._stop) callListeners(document, ev);
				if (!ev._stop) callListeners(g, ev);
			}
		};
		if (type === 'click') {
			$.RegisterEventHandler('Activated', el, (id, uid) => {
				const ev = new MouseEvent('click', { bubbles: true, buttons: 0 });
				ev.target = sourceOf(el, uid);
				callChain(ev);
				return ev._stop;
			});
			return;
		}
		if (type === 'keydown' || type === 'keyup') {
			$.RegisterEventHandler(type === 'keydown' ? 'KeyDown' : 'KeyUp', el, (key, code, keycode, shift, ctrl, alt, meta, repeat, physical) => {
				const ev = new KeyboardEvent(type, { key, code, keyCode: keycode, shiftKey: shift, ctrlKey: ctrl, altKey: alt, metaKey: meta, repeat, bubbles: true });
				ev.godotKeycode = keycode;
				ev.godotPhysicalKeycode = physical;
				ev.target = N.focused() || body;
				callChain(ev);
				return ev.defaultPrevented || ev._stop;
			});
			return;
		}
		const names = eventNames(el, type);
		if (!names) return;
		const bubbling = type === 'input' || type === 'change';
		for (const name of names) {
			el.SetPanelEvent(name, () => {
				if (suppress.count > 0) return;
				if (type === 'change' && el.paneltype === 'TextEntry') {
					if (el.text === s.committed) return;
					s.committed = el.text;
				}
				const ctor = type === 'input' ? InputEvent : (type === 'focus' || type === 'blur' ? FocusEvent : (type.startsWith('mouse') ? MouseEvent : Event));
				const ev = new ctor(type, { bubbles: bubbling });
				ev.isTrusted = true;
				dispatchEvent(el, ev);
			});
		}
	};

	const addListener = (node, type, fn, options) => {
		if (typeof fn !== 'function' && !(fn && typeof fn.handleEvent === 'function')) return;
		type = String(type);
		const s = stateOf(node);
		const list = s.listeners[type] || (s.listeners[type] = []);
		for (const l of list) { if (l.fn === fn) return; }
		const once = !!(options && typeof options === 'object' && options.once);
		list.push({ fn, once, removed: false });
		if (isElement(node)) hook(node, type);
	};
	function removeListener(node, type, fn) {
		const list = stateOf(node).listeners[String(type)];
		if (!list) return;
		for (let i = 0; i < list.length; i++) {
			if (list[i].fn === fn) { list[i].removed = true; list.splice(i, 1); return; }
		}
	}

	// ---- document / window events that are not engine events ----
	const lifecycleTypes = new Set(['DOMContentLoaded', 'load', 'readystatechange', 'visibilitychange', 'resize', 'beforeunload', 'unload', 'pagehide', 'pageshow', 'focus', 'blur']);
	const docState = { ready: false };
	const nodeAddListener = (node, type, fn, options) => {
		if (node === document || node === g) {
			addListener(node === g ? g : document, type, fn, options);
			// Key and click listeners of the document follow the engine's event path through the body.
			if (type === 'keydown' || type === 'keyup' || type === 'click') hook(body, type);
			return;
		}
		addListener(node, type, fn, options);
	};
	const nodeRemoveListener = (node, type, fn) => {
		if (node === document || node === g) {
			removeListener(node === g ? g : document, type, fn);
			return;
		}
		removeListener(node, type, fn);
	};

	// ---- element properties ----
	const def = (name, desc) => Object.defineProperty(P, name, Object.assign({ configurable: true, enumerable: false }, desc));
	const nativeDesc = (name) => Object.getOwnPropertyDescriptor(P, name);
	const nativeId = nativeDesc('id');
	const nativeText = nativeDesc('text');
	const nativeValue = nativeDesc('value');
	const nativeEnabled = nativeDesc('enabled');
	const nativeVisible = nativeDesc('visible');
	const nativeChecked = nativeDesc('checked');
	const nativeMin = nativeDesc('min');
	const nativeMax = nativeDesc('max');

	const typeOf = (el) => el.paneltype;
	const isLabelLike = (el) => { const t = typeOf(el); return t === 'Label' || t === 'TextButton'; };
	const inDetached = (el) => { for (let n = el; n; n = n.GetParent()) { if (n.id === DETACHED_ID) return true; } return false; };
	// Options of a drop-down live in its (internal) menu.
	function childrenOfDropDown(dd) {
		const out = [];
		for (const c of dd.Children()) { for (const o of c.Children()) out.push(o); }
		return out;
	}
	const childrenOf = (el) => (typeOf(el) === 'DropDown' ? childrenOfDropDown(el) : el.__children());

	let detached = null;
	const holder = () => {
		if (!detached || !detached.IsValid()) detached = N.createElement('div', body, { id: DETACHED_ID, hidden: '' });
		return detached;
	};

	const textContentOf = (el) => {
		if (isLabelLike(el) || typeOf(el) === 'TextEntry') return el.text;
		let out = '';
		for (const c of childrenOf(el)) out += textContentOf(c);
		return out;
	};
	const setTextContent = (el, v) => {
		v = v == null ? '' : String(v);
		if (isLabelLike(el)) { quietly(() => { nativeText.set.call(el, v); }); return; }
		if (typeOf(el) === 'TextEntry') { nativeText.set.call(el, v); return; }
		for (const c of childrenOf(el)) c.__remove();
		if (v !== '') {
			const label = N.createElement('span', el, {});
			nativeText.set.call(label, v);
		}
	};
	const escapeHtml = (s) => String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
	const serialize = (el) => {
		const tag = el.htmltag;
		if (tag === '#text') return escapeHtml(el.text);
		let attrs = '';
		const a = el.__attrs();
		for (const k of ['id', 'class', 'type', 'value', 'href', 'src', 'name']) {
			if (own(a, k) && a[k] !== '') attrs += ' ' + k + '="' + String(a[k]).replace(/"/g, '&quot;') + '"';
		}
		let inner;
		if (isLabelLike(el)) inner = escapeHtml(el.text);
		else inner = childrenOf(el).map(serialize).join('');
		if (tag === 'img' || tag === 'input' || tag === 'br' || tag === 'hr') return '<' + tag + attrs + '>';
		return '<' + tag + attrs + '>' + inner + '</' + tag + '>';
	};

	def('tagName', { get() { return this.htmltag.toUpperCase(); } });
	def('nodeName', { get() { return this.htmltag.toUpperCase(); } });
	def('localName', { get() { return this.htmltag; } });
	def('nodeType', { get() { return 1; } });
	def('id', { get() { return nativeId.get.call(this); }, set(v) { this.__setAttr('id', String(v)); } });
	def('className', { get() { return this.__classes().join(' '); }, set(v) { this.setAttribute('class', v); } });
	def('textContent', { get() { return textContentOf(this); }, set(v) { setTextContent(this, v); } });
	def('innerText', { get() { return textContentOf(this); }, set(v) { setTextContent(this, v); } });
	def('innerHTML', {
		get() { return isLabelLike(this) ? escapeHtml(this.text) : childrenOf(this).map(serialize).join(''); },
		set(v) {
			v = v == null ? '' : String(v);
			if (isLabelLike(this) || typeOf(this) === 'TextEntry') { setTextContent(this, v.replace(/<[^>]*>/g, '')); return; }
			this.__setInnerHTML(v);
		},
	});
	def('outerHTML', { get() { return serialize(this); } });
	def('value', {
		get() {
			switch (typeOf(this)) {
				case 'Slider': case 'ProgressBar': return nativeValue.get.call(this);
				case 'TextEntry': return this.text;
				case 'DropDown': { const o = this.GetSelected(); return o ? (o.GetAttributeString('value', o.id)) : ''; }
				default: { const v = this.GetAttributeString('value', null); return v === null ? (typeOf(this) === 'ToggleButton' || typeOf(this) === 'RadioButton' ? 'on' : '') : v; }
			}
		},
		set(v) {
			switch (typeOf(this)) {
				case 'Slider': case 'ProgressBar': quietly(() => { nativeValue.set.call(this, Number(v)); }); break;
				case 'TextEntry': nativeText.set.call(this, v == null ? '' : String(v)); break;
				case 'DropDown': {
					const wanted = String(v);
					for (const o of childrenOfDropDown(this)) {
						if (o.GetAttributeString('value', o.id) === wanted || o.id === wanted) { quietly(() => { this.SetSelected(o.id); }); break; }
					}
					break;
				}
				default: this.SetAttributeString('value', String(v));
			}
		},
	});
	def('valueAsNumber', { get() { return Number(this.value); }, set(v) { this.value = v; } });
	def('checked', { get() { return nativeChecked.get.call(this); }, set(v) { nativeChecked.set.call(this, !!v); } });
	def('disabled', { get() { return !nativeEnabled.get.call(this); }, set(v) { nativeEnabled.set.call(this, !v); } });
	def('hidden', { get() { return !nativeVisible.get.call(this); }, set(v) { nativeVisible.set.call(this, !v); } });
	for (const name of ['href', 'name', 'type', 'title', 'placeholder', 'alt', 'target', 'rel', 'lang']) {
		def(name, { get() { const v = this.GetAttributeString(name, null); return v === null ? '' : v; }, set(v) { this.setAttribute(name, v); } });
	}
	def('src', { get() { const v = this.GetAttributeString('src', null); return v === null ? '' : v; }, set(v) { this.SetAttributeString('src', String(v)); if (typeOf(this) === 'Image') this.SetImage(String(v)); } });
	def('step', { get() { const v = this.GetAttributeString('increment', null); return v === null ? '' : v; }, set(v) { this.SetAttributeString('increment', String(v)); } });
	def('maxLength', { get() { return Number(this.GetAttributeString('maxchars', '0')); }, set(v) { this.setAttribute('maxlength', v); } });
	def('tabIndex', { get() { return Number(this.GetAttributeString('tabindex', '-1')); }, set(v) { this.setAttribute('tabindex', v); } });
	def('ownerDocument', { get() { return document; } });
	def('isConnected', { get() { return !inDetached(this); } });
	def('parentElement', { get() { return this === body ? null : this.GetParent(); } });
	def('parentNode', { get() { return this === body ? document : this.GetParent(); } });
	def('children', { get() { return childrenOf(this); } });
	def('childNodes', { get() { return childrenOf(this); } });
	def('childElementCount', { get() { return childrenOf(this).length; } });
	def('firstElementChild', { get() { const c = childrenOf(this); return c.length ? c[0] : null; } });
	def('lastElementChild', { get() { const c = childrenOf(this); return c.length ? c[c.length - 1] : null; } });
	def('firstChild', { get() { return this.firstElementChild; } });
	def('lastChild', { get() { return this.lastElementChild; } });
	const sibling = (el, delta) => {
		const p = el.GetParent();
		if (!p || el === body) return null;
		const c = childrenOf(p);
		const i = c.indexOf(el);
		return i < 0 ? null : (c[i + delta] || null);
	};
	def('nextElementSibling', { get() { return sibling(this, 1); } });
	def('previousElementSibling', { get() { return sibling(this, -1); } });
	def('nextSibling', { get() { return sibling(this, 1); } });
	def('previousSibling', { get() { return sibling(this, -1); } });
	const absolutePosition = (el) => {
		let x = 0, y = 0;
		for (let n = el; n; n = n.GetParent()) { x += n.actualxoffset - (n === el ? 0 : n.scrolloffset_x * -1); y += n.actualyoffset - (n === el ? 0 : n.scrolloffset_y * -1); }
		return { x, y };
	};
	def('offsetWidth', { get() { return this.actuallayoutwidth; } });
	def('offsetHeight', { get() { return this.actuallayoutheight; } });
	def('offsetLeft', { get() { return this.actualxoffset; } });
	def('offsetTop', { get() { return this.actualyoffset; } });
	def('clientWidth', { get() { return this.actuallayoutwidth; } });
	def('clientHeight', { get() { return this.actuallayoutheight; } });
	def('scrollWidth', { get() { return this.contentwidth; } });
	def('scrollHeight', { get() { return this.contentheight; } });
	def('scrollTop', { get() { return -this.scrolloffset_y; }, set(v) { if (Number(v) <= 0) this.ScrollToTop(); } });
	def('scrollLeft', { get() { return -this.scrolloffset_x; }, set(v) { } });

	// classList
	const classLists = new WeakMap();
	def('classList', {
		get() {
			let list = classLists.get(this);
			if (!list) {
				const el = this;
				list = {
					add(...names) { for (const n of names) for (const c of String(n).split(/\s+/)) if (c) el.AddClass(c); },
					remove(...names) { for (const n of names) for (const c of String(n).split(/\s+/)) if (c) el.RemoveClass(c); },
					toggle(name, force) {
						const has = el.BHasClass(String(name));
						const want = force === undefined ? !has : !!force;
						if (want) el.AddClass(String(name)); else el.RemoveClass(String(name));
						return want;
					},
					contains(name) { return el.BHasClass(String(name)); },
					replace(a, b) { if (!el.BHasClass(String(a))) return false; el.RemoveClass(String(a)); el.AddClass(String(b)); return true; },
					item(i) { const c = el.__classes(); return i < c.length ? c[i] : null; },
					get length() { return el.__classes().length; },
					get value() { return el.__classes().join(' '); },
					toString() { return el.__classes().join(' '); },
					forEach(fn) { el.__classes().forEach(fn); },
					[Symbol.iterator]() { return el.__classes()[Symbol.iterator](); },
				};
				classLists.set(this, list);
			}
			return list;
		},
	});

	// dataset: data-* attributes
	const datasets = new WeakMap();
	def('dataset', {
		get() {
			let proxy = datasets.get(this);
			if (!proxy) {
				const el = this;
				proxy = new Proxy({}, {
					get(t, k) {
						if (typeof k !== 'string') return undefined;
						const v = el.GetAttributeString('data-' + kebab(k), null);
						return v === null ? undefined : v;
					},
					set(t, k, v) { el.SetAttributeString('data-' + kebab(k), String(v)); return true; },
					has(t, k) { return typeof k === 'string' && el.GetAttributeString('data-' + kebab(k), null) !== null; },
					deleteProperty(t, k) { el.SetAttributeString('data-' + kebab(k), ''); return true; },
					ownKeys() { return Object.keys(el.__attrs()).filter((a) => a.startsWith('data-') && el.__attrs()[a] !== '').map((a) => camel(a.substring(5))); },
					getOwnPropertyDescriptor(t, k) {
						if (typeof k !== 'string') return undefined;
						const v = el.GetAttributeString('data-' + kebab(k), null);
						return v === null ? undefined : { value: v, enumerable: true, configurable: true, writable: true };
					},
				});
				datasets.set(this, proxy);
			}
			return proxy;
		},
	});

	// style: inline style with setProperty/getPropertyValue/removeProperty and camelCase properties
	const styles = new WeakMap();
	def('style', {
		configurable: true,
		get() {
			let proxy = styles.get(this);
			if (!proxy) {
				const el = this;
				const api = {
					setProperty(name, value) { el.__setStyle(String(name), value == null ? '' : String(value)); },
					getPropertyValue(name) { const v = el.__getStyle(String(name)); return v == null ? '' : v; },
					removeProperty(name) { const old = el.__getStyle(String(name)); el.__setStyle(String(name), ''); return old == null ? '' : old; },
				};
				proxy = new Proxy({}, {
					set(t, k, v) {
						if (typeof k !== 'string') return true;
						if (k === 'cssText') {
							for (const decl of String(v).split(';')) {
								const i = decl.indexOf(':');
								if (i > 0) el.__setStyle(decl.substring(0, i).trim(), decl.substring(i + 1).trim());
							}
							return true;
						}
						el.__setStyle(k, v == null ? '' : String(v));
						return true;
					},
					get(t, k) {
						if (typeof k !== 'string') return undefined;
						if (own(api, k)) return api[k];
						if (k === 'cssText') return '';
						const v = el.__getStyle(k);
						return v == null ? '' : v;
					},
				});
				styles.set(this, proxy);
			}
			return proxy;
		},
		set(v) { this.style.cssText = v; },
	});

	// ---- element methods ----
	const defm = (name, fn) => Object.defineProperty(P, name, { value: fn, configurable: true, enumerable: false, writable: true });
	const specialAttr = {
		hidden: (el, v) => { el.hidden = true; },
		disabled: (el, v) => { el.disabled = true; },
		checked: (el, v) => { el.checked = true; },
	};
	defm('getAttribute', function (name) {
		name = String(name).toLowerCase();
		switch (name) {
			case 'id': return this.id === '' ? null : this.id;
			case 'class': { const c = this.__classes().join(' '); return c === '' ? null : c; }
			case 'hidden': return this.hidden ? '' : null;
			case 'disabled': return this.disabled ? '' : null;
			case 'checked': return this.checked ? '' : null;
			case 'value': return typeOf(this) === 'Slider' || typeOf(this) === 'TextEntry' || typeOf(this) === 'DropDown' ? String(this.value) : this.GetAttributeString('value', null);
			case 'style': return null;
		}
		return this.GetAttributeString(name, null);
	});
	defm('hasAttribute', function (name) { return this.getAttribute(name) !== null; });
	defm('getAttributeNames', function () { return Object.keys(this.__attrs()); });
	defm('setAttribute', function (name, value) {
		name = String(name).toLowerCase();
		value = String(value);
		switch (name) {
			case 'hidden': this.hidden = true; return;
			case 'disabled': this.disabled = true; return;
			case 'checked': this.checked = true; return;
			case 'class': for (const c of this.__classes()) this.RemoveClass(c); for (const c of value.split(/\s+/)) if (c) this.AddClass(c); return;
			case 'value': this.value = value; this.SetAttributeString('value', value); return;
			case 'style': for (const decl of value.split(';')) { const i = decl.indexOf(':'); if (i > 0) this.__setStyle(decl.substring(0, i).trim(), decl.substring(i + 1).trim()); } return;
			case 'src': this.src = value; return;
			case 'id': this.__setAttr('id', value); return;
		}
		this.__setAttr(name, value);
	});
	defm('removeAttribute', function (name) {
		name = String(name).toLowerCase();
		switch (name) {
			case 'hidden': this.hidden = false; return;
			case 'disabled': this.disabled = false; return;
			case 'checked': this.checked = false; return;
			case 'class': for (const c of this.__classes()) this.RemoveClass(c); return;
		}
		this.SetAttributeString(name, '');
	});
	defm('toggleAttribute', function (name, force) {
		const has = this.hasAttribute(name);
		const want = force === undefined ? !has : !!force;
		if (want) this.setAttribute(name, ''); else this.removeAttribute(name);
		return want;
	});
	defm('matches', function (selector) { return this.__matches(String(selector)); });
	defm('closest', function (selector) {
		for (let n = this; n && n !== document; n = n.GetParent()) { if (n.__matches(String(selector))) return n; }
		return null;
	});
	defm('contains', function (other) { for (let n = other; n; n = n.GetParent()) { if (n === this) return true; } return false; });
	defm('querySelector', function (selector) { return this.__query(String(selector), false); });
	defm('querySelectorAll', function (selector) { return this.__query(String(selector), true); });
	defm('getElementsByClassName', function (names) {
		const wanted = String(names).split(/\s+/).filter(Boolean);
		return this.__query('.' + wanted.join('.'), true);
	});
	defm('getElementsByTagName', function (tag) { return tag === '*' ? this.__query('*', true) : this.__query(String(tag).toLowerCase(), true); });
	defm('hasChildNodes', function () { return childrenOf(this).length > 0; });
	defm('focus', function () { this.SetFocus(); });
	defm('blur', function () { if (N.focused() === this) $.DispatchEvent('DropInputFocus'); });
	defm('click', function () { if (!this.disabled) $.DispatchEvent('Activated', this); });
	defm('scrollIntoView', function () { });
	defm('scrollTo', function (x, y) { if (typeof x === 'object') y = x.top; if (!y) this.ScrollToTop(); });
	defm('getBoundingClientRect', function () {
		const pos = absolutePosition(this);
		const w = this.actuallayoutwidth, h = this.actuallayoutheight;
		return { x: pos.x, y: pos.y, left: pos.x, top: pos.y, right: pos.x + w, bottom: pos.y + h, width: w, height: h };
	});
	defm('addEventListener', function (type, fn, options) { nodeAddListener(this, String(type), fn, options); });
	defm('removeEventListener', function (type, fn) { nodeRemoveListener(this, String(type), fn); });
	defm('dispatchEvent', function (ev) { return dispatchEvent(this, ev); });
	defm('getComputedStyle', function () { return getComputedStyle(this); });

	// tree editing
	const moveToEnd = (parent, child) => {
		const kids = childrenOf(parent);
		const last = kids[kids.length - 1];
		if (child.GetParent() !== parent) {
			if (typeOf(parent) === 'DropDown') parent.AddOption(child); else child.SetParent(parent);
		} else if (last && last !== child) {
			parent.MoveChildAfter(child, last);
		}
	};
	const adoptFragment = (parent, node, before) => {
		if (stateOf(node).fragment) {
			for (const c of childrenOf(node)) { before ? insertBefore(parent, c, before) : moveToEnd(parent, c); }
			node.__remove();
			return true;
		}
		return false;
	};
	function insertBefore(parent, node, ref) {
		if (ref == null) { moveToEnd(parent, node); return node; }
		if (node.GetParent() !== parent) node.SetParent(parent);
		parent.MoveChildBefore(node, ref);
		return node;
	}
	const toNode = (x) => {
		if (isElement(x)) return x;
		const span = N.createElement('span', holder(), {});
		nativeText.set.call(span, String(x));
		return span;
	};
	defm('appendChild', function (child) {
		if (!isElement(child)) throw new TypeError('appendChild: not an element');
		if (!adoptFragment(this, child, null)) moveToEnd(this, child);
		return child;
	});
	defm('append', function (...nodes) { for (const n of nodes) { const c = toNode(n); if (!adoptFragment(this, c, null)) moveToEnd(this, c); } });
	defm('prepend', function (...nodes) {
		const first = childrenOf(this)[0] || null;
		for (const n of nodes) { const c = toNode(n); if (!adoptFragment(this, c, first)) insertBefore(this, c, first); }
	});
	defm('insertBefore', function (node, ref) {
		if (!isElement(node)) throw new TypeError('insertBefore: not an element');
		if (!adoptFragment(this, node, ref)) insertBefore(this, node, ref);
		return node;
	});
	defm('before', function (...nodes) { const p = this.GetParent(); if (p) for (const n of nodes) insertBefore(p, toNode(n), this); });
	defm('after', function (...nodes) {
		const p = this.GetParent();
		if (!p) return;
		let ref = sibling(this, 1);
		for (const n of nodes) insertBefore(p, toNode(n), ref);
	});
	defm('removeChild', function (child) {
		if (!isElement(child) || child.GetParent() !== this) throw new Error('removeChild: the node is not a child of this node');
		child.__remove();
		return child;
	});
	defm('replaceChild', function (node, old) {
		const next = sibling(old, 1);
		old.__remove();
		insertBefore(this, node, next);
		return old;
	});
	defm('replaceChildren', function (...nodes) {
		for (const c of childrenOf(this)) { if (!nodes.includes(c)) c.__remove(); }
		for (const n of nodes) moveToEnd(this, toNode(n));
	});
	defm('remove', function () { if (this !== body) this.__remove(); });
	defm('cloneNode', function (deep) {
		const attrs = Object.assign({}, this.__attrs());
		const copy = N.createElement(this.htmltag, holder(), attrs);
		for (const c of this.__classes()) copy.AddClass(c);
		if (isLabelLike(this)) nativeText.set.call(copy, this.text);
		if (deep) for (const c of childrenOf(this)) c.cloneNode(true).SetParent(copy);
		return copy;
	});

	// ---- document ----
	const findById = (id) => {
		id = String(id);
		if (id === '' || id === DETACHED_ID) return null;
		if (body.id === id) return body;
		for (const c of childrenOf(body)) {
			const found = c.id === id ? c : c.FindChildTraverse(id);
			if (found && !inDetached(found)) return found;
		}
		return null;
	};
	const queryAll = (selector) => {
		const all = body.__query(String(selector), true);
		return body.__matches(String(selector)) ? [body].concat(all) : all;
	};
	const document = {
		nodeType: 9,
		nodeName: '#document',
		readyState: 'loading',
		title: '',
		characterSet: 'UTF-8',
		documentElement: body,
		body,
		head: null,
		defaultView: g,
		getElementById: findById,
		querySelector(selector) { const r = queryAll(selector); return r.length ? r[0] : null; },
		querySelectorAll: queryAll,
		getElementsByClassName(names) { return queryAll('.' + String(names).split(/\s+/).filter(Boolean).join('.')); },
		getElementsByTagName(tag) { return queryAll(tag === '*' ? '*' : String(tag).toLowerCase()); },
		createElement(tag, options) {
			tag = String(tag).toLowerCase();
			const attrs = {};
			if (options && typeof options === 'object') {
				if (options.type) attrs.type = String(options.type);
				if (options.is) attrs.is = String(options.is);
			}
			return N.createElement(tag, holder(), attrs);
		},
		createTextNode(text) { const el = N.createElement('span', holder(), {}); nativeText.set.call(el, String(text)); return el; },
		createDocumentFragment() { const el = N.createElement('div', holder(), {}); stateOf(el).fragment = true; return el; },
		get activeElement() { return N.focused() || body; },
		hasFocus() { return true; },
		addEventListener(type, fn, options) { nodeAddListener(document, String(type), fn, options); },
		removeEventListener(type, fn) { nodeRemoveListener(document, String(type), fn); },
		dispatchEvent(ev) { return dispatchEvent(document, ev); },
		contains(el) { return body.contains(el); },
	};
	g.document = document;
	g.window = g;
	g.self = g;
	g.addEventListener = (type, fn, options) => nodeAddListener(g, String(type), fn, options);
	g.removeEventListener = (type, fn) => nodeRemoveListener(g, String(type), fn);
	g.dispatchEvent = (ev) => dispatchEvent(g, ev);

	g.__panorama_dom_ready = () => {
		if (docState.ready) return;
		docState.ready = true;
		// <label for="id"> activates its control.
		for (const label of queryAll('label[for]')) {
			label.addEventListener('click', () => {
				const target = findById(label.getAttribute('for'));
				if (target && target !== label) target.click();
			});
		}
		document.readyState = 'interactive';
		const run = (node, type) => { try { dispatchEvent(node, new Event(type, { bubbles: false })); } catch (e) { rethrowLater(e); } };
		run(document, 'readystatechange');
		run(document, 'DOMContentLoaded');
		document.readyState = 'complete';
		run(document, 'readystatechange');
		run(g, 'load');
		if (typeof g.onload === 'function') g.onload(new Event('load'));
	};

	g.getComputedStyle = (el) => {
		const values = el.__computedStyle();
		return new Proxy({}, {
			get(t, k) {
				if (typeof k !== 'string') return undefined;
				if (k === 'getPropertyValue') return (name) => { const v = values[String(name)]; return v === undefined ? '' : v; };
				const v = values[kebab(k)];
				return v === undefined ? '' : v;
			},
		});
	};

	// ---- timers, driven by the view's process ----
	const timers = new Map();
	let nextTimer = 1;
	g.setTimeout = (fn, ms, ...args) => {
		const id = nextTimer++;
		const run = typeof fn === 'function' ? () => { timers.delete(id); fn(...args); } : () => { timers.delete(id); };
		timers.set(id, $.Schedule(Math.max(0, Number(ms) || 0) / 1000, run));
		return id;
	};
	g.clearTimeout = (id) => { const h = timers.get(id); if (h !== undefined) { $.CancelScheduled(h); timers.delete(id); } };
	g.setInterval = (fn, ms, ...args) => {
		const id = nextTimer++;
		const delay = Math.max(0.001, (Number(ms) || 0) / 1000);
		const tick = () => {
			if (!timers.has(id)) return;
			timers.set(id, $.Schedule(delay, tick));
			if (typeof fn === 'function') fn(...args);
		};
		timers.set(id, $.Schedule(delay, tick));
		return id;
	};
	g.clearInterval = g.clearTimeout;
	g.requestAnimationFrame = (fn) => {
		const id = nextTimer++;
		timers.set(id, $.Schedule(0, () => { timers.delete(id); fn(g.performance.now()); }));
		return id;
	};
	g.cancelAnimationFrame = g.clearTimeout;
	g.queueMicrotask = (fn) => { Promise.resolve().then(fn); };
	const started = Date.now();
	g.performance = { now: () => Date.now() - started, timeOrigin: started };

	// ---- console, navigator ----
	const join = (args) => args.map((a) => (typeof a === 'object' && a !== null && !(a instanceof Error)) ? (() => { try { return JSON.stringify(a); } catch (e) { return String(a); } })() : String(a)).join(' ');
	g.console = {
		log: (...a) => $.Msg(...a),
		info: (...a) => $.Msg(...a),
		debug: (...a) => $.Msg(...a),
		warn: (...a) => $.Warning(...a),
		error: (...a) => $.Warning(join(a)),
		assert: (c, ...a) => { if (!c) $.Warning('Assertion failed: ' + join(a)); },
		trace: () => { },
		table: (...a) => $.Msg(...a),
		group: () => { }, groupEnd: () => { }, time: () => { }, timeEnd: () => { },
	};
	g.navigator = { language: $.Language(), languages: [$.Language()], userAgent: 'Iron Engine Panorama', platform: 'Iron' };
})
