// Browser shims for running three.js without a DOM. Installed once by the native runtime (ThreeHost) before three.js
// is evaluated. `native` holds the host functions: log, now, setTimer, clearTimer, getContext, canvasWidth,
// canvasHeight, setCanvasSize.

const noop = () => {};

function formatArg(a) {
	if (typeof a === "string") {
		return a;
	}
	if (a instanceof Error) {
		return a.stack ? String(a.stack) : String(a);
	}
	if (a === undefined) {
		return "undefined";
	}
	if (typeof a === "object" && a !== null) {
		try {
			return JSON.stringify(a);
		} catch (e) {
			return String(a);
		}
	}
	return String(a);
}

function makeEventTarget(target) {
	target.addEventListener = noop;
	target.removeEventListener = noop;
	target.dispatchEvent = () => true;
	return target;
}

function makeStubElement(name) {
	const element = makeEventTarget({
		nodeName: String(name).toUpperCase(),
		tagName: String(name).toUpperCase(),
		style: {},
		width: 300,
		height: 150,
		setAttribute: noop,
		getContext: () => null,
	});
	return element;
}

class IronTextDecoder {
	constructor(label = "utf-8", options = {}) {
		const normalized = String(label).trim().toLowerCase();
		if (normalized !== "utf-8" && normalized !== "utf8" && normalized !== "unicode-1-1-utf-8") {
			throw new RangeError("TextDecoder: only utf-8 is supported (got '" + label + "')");
		}
		this.encoding = "utf-8";
		this.fatal = !!(options && options.fatal);
		this.ignoreBOM = !!(options && options.ignoreBOM);
	}

	decode(input) {
		if (input === undefined || input === null) {
			return "";
		}
		let bytes;
		if (input instanceof ArrayBuffer) {
			bytes = new Uint8Array(input);
		} else if (ArrayBuffer.isView(input)) {
			bytes = new Uint8Array(input.buffer, input.byteOffset, input.byteLength);
		} else {
			throw new TypeError("TextDecoder.decode: expected an ArrayBuffer or a view");
		}
		let i = 0;
		const n = bytes.length;
		if (!this.ignoreBOM && n >= 3 && bytes[0] === 0xef && bytes[1] === 0xbb && bytes[2] === 0xbf) {
			i = 3;
		}
		const units = [];
		let out = "";
		const flush = () => {
			out += String.fromCharCode.apply(null, units);
			units.length = 0;
		};
		const bad = () => {
			if (this.fatal) {
				throw new TypeError("TextDecoder.decode: invalid utf-8 sequence");
			}
			units.push(0xfffd);
		};
		while (i < n) {
			const b = bytes[i++];
			if (b < 0x80) {
				units.push(b);
			} else if (b >= 0xc2 && b < 0xe0 && i < n && (bytes[i] & 0xc0) === 0x80) {
				units.push(((b & 0x1f) << 6) | (bytes[i++] & 0x3f));
			} else if (b >= 0xe0 && b < 0xf0 && i + 1 < n && (bytes[i] & 0xc0) === 0x80 && (bytes[i + 1] & 0xc0) === 0x80) {
				const cp = ((b & 0x0f) << 12) | ((bytes[i] & 0x3f) << 6) | (bytes[i + 1] & 0x3f);
				i += 2;
				if (cp < 0x800 || (cp >= 0xd800 && cp < 0xe000)) {
					bad();
				} else {
					units.push(cp);
				}
			} else if (b >= 0xf0 && b < 0xf5 && i + 2 < n && (bytes[i] & 0xc0) === 0x80 && (bytes[i + 1] & 0xc0) === 0x80 && (bytes[i + 2] & 0xc0) === 0x80) {
				const cp = ((b & 0x07) << 18) | ((bytes[i] & 0x3f) << 12) | ((bytes[i + 1] & 0x3f) << 6) | (bytes[i + 2] & 0x3f);
				i += 3;
				if (cp < 0x10000 || cp > 0x10ffff) {
					bad();
				} else {
					const c = cp - 0x10000;
					units.push(0xd800 + (c >> 10), 0xdc00 + (c & 0x3ff));
				}
			} else {
				bad();
			}
			if (units.length >= 4096) {
				flush();
			}
		}
		flush();
		return out;
	}
}

class IronTextEncoder {
	constructor() {
		this.encoding = "utf-8";
	}

	encode(input = "") {
		const s = String(input);
		const out = [];
		for (let i = 0; i < s.length; i++) {
			let cp = s.charCodeAt(i);
			if (cp >= 0xd800 && cp < 0xdc00 && i + 1 < s.length) {
				const lo = s.charCodeAt(i + 1);
				if (lo >= 0xdc00 && lo < 0xe000) {
					cp = 0x10000 + ((cp - 0xd800) << 10) + (lo - 0xdc00);
					i++;
				}
			}
			if (cp >= 0xd800 && cp < 0xe000) {
				cp = 0xfffd;
			}
			if (cp < 0x80) {
				out.push(cp);
			} else if (cp < 0x800) {
				out.push(0xc0 | (cp >> 6), 0x80 | (cp & 0x3f));
			} else if (cp < 0x10000) {
				out.push(0xe0 | (cp >> 12), 0x80 | ((cp >> 6) & 0x3f), 0x80 | (cp & 0x3f));
			} else {
				out.push(0xf0 | (cp >> 18), 0x80 | ((cp >> 12) & 0x3f), 0x80 | ((cp >> 6) & 0x3f), 0x80 | (cp & 0x3f));
			}
		}
		return new Uint8Array(out);
	}
}

// Installs the shims on globalThis and returns the fake canvas.
export function install(native) {
	const g = globalThis;

	g.self = g;
	g.window = g;

	const logger = (level) => (...args) => native.log(level, args.map(formatArg).join(" "));
	g.console = {
		log: logger(0),
		info: logger(0),
		debug: logger(0),
		trace: logger(0),
		warn: logger(1),
		error: logger(2),
		assert: (condition, ...args) => {
			if (!condition) {
				native.log(2, "Assertion failed: " + args.map(formatArg).join(" "));
			}
		},
		time: noop,
		timeEnd: noop,
		group: noop,
		groupEnd: noop,
	};

	g.performance = { now: () => native.now(), timeOrigin: 0 };

	// There is no display loop: the engine decides when to render.
	g.requestAnimationFrame = () => 0;
	g.cancelAnimationFrame = noop;

	g.setTimeout = (fn, ms, ...args) => native.setTimer(args.length ? () => fn(...args) : fn, +ms || 0, false);
	g.setInterval = (fn, ms, ...args) => native.setTimer(args.length ? () => fn(...args) : fn, +ms || 0, true);
	g.clearTimeout = (id) => native.clearTimer(id);
	g.clearInterval = (id) => native.clearTimer(id);
	if (typeof g.queueMicrotask !== "function") {
		g.queueMicrotask = (fn) => {
			Promise.resolve().then(fn);
		};
	}

	g.TextDecoder = IronTextDecoder;
	g.TextEncoder = IronTextEncoder;

	// The fake HTMLCanvasElement. width/height are backed by the native canvas size so that drawingBufferWidth,
	// canvas.width and ThreeRuntime::set_canvas_size() always agree.
	const canvas = makeEventTarget({
		nodeName: "CANVAS",
		tagName: "CANVAS",
		style: {},
		setAttribute: noop,
		getContext(type) {
			return type === "webgl2" ? native.getContext(canvas) : null;
		},
		getBoundingClientRect() {
			const w = native.canvasWidth();
			const h = native.canvasHeight();
			return { x: 0, y: 0, left: 0, top: 0, right: w, bottom: h, width: w, height: h };
		},
	});
	Object.defineProperties(canvas, {
		width: {
			get: () => native.canvasWidth(),
			set: (v) => native.setCanvasSize(v | 0, native.canvasHeight()),
			enumerable: true,
		},
		height: {
			get: () => native.canvasHeight(),
			set: (v) => native.setCanvasSize(native.canvasWidth(), v | 0),
			enumerable: true,
		},
		clientWidth: { get: () => native.canvasWidth() },
		clientHeight: { get: () => native.canvasHeight() },
	});

	g.document = makeEventTarget({
		hidden: false,
		createElement: (name) => makeStubElement(name),
		createElementNS: (ns, name) => makeStubElement(name),
	});

	return canvas;
}
