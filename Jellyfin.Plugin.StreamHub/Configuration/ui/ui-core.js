// src/theme.ts
var e = [
	"app",
	"ha",
	"jellyfin",
	"infra",
	"nexscore",
	"switchcraft"
], t = [
	"default",
	"indigo-emerald",
	"navy-cyan",
	"fintech",
	"media",
	"infra"
], n = {
	app: "default",
	ha: "navy-cyan",
	jellyfin: "media",
	infra: "infra",
	nexscore: "fintech",
	switchcraft: "indigo-emerald"
};
function r(e) {
	return n[e] ?? "default";
}
var i = "faserf-theme", a = "faserf-oled", o = "data-faserf-eco", s = "data-faserf-brand", c = "data-faserf-theme", l = "data-faserf-oled", u = [
	"faserf_addon_theme",
	"faserf_theme",
	"faserf-theme-pref",
	"theme"
];
function d(e) {
	if (!e) return null;
	let t = e.trim().toLowerCase();
	return t === "auto" ? { theme: "auto" } : t === "light" ? {
		theme: "light",
		oled: !1
	} : t === "dark" ? { theme: "dark" } : t === "glass" ? {
		theme: "dark",
		oled: !1
	} : t === "minimal" ? {
		theme: "light",
		oled: !1
	} : t === "oled" ? {
		theme: "dark",
		oled: !0
	} : null;
}
function f(e) {
	try {
		return globalThis.localStorage?.getItem(e) ?? null;
	} catch {
		return null;
	}
}
function p(e, t) {
	try {
		globalThis.localStorage?.setItem(e, t);
	} catch {}
}
function m(e) {
	let t = e.trim().toLowerCase();
	if (!t) return null;
	let n = /^#([0-9a-f]{3}|[0-9a-f]{6})$/i.exec(t);
	if (n) {
		let e = n[1], t = e.length === 3 ? e.split("").map((e) => e + e).join("") : e, r = Number.parseInt(t.slice(0, 2), 16) / 255, i = Number.parseInt(t.slice(2, 4), 16) / 255, a = Number.parseInt(t.slice(4, 6), 16) / 255;
		return .2126 * r + .7152 * i + .0722 * a;
	}
	let r = /^rgba?\(\s*(\d+(?:\.\d+)?)\s*,\s*(\d+(?:\.\d+)?)\s*,\s*(\d+(?:\.\d+)?)/.exec(t);
	if (r) {
		let e = Number(r[1]) / 255, t = Number(r[2]) / 255, n = Number(r[3]) / 255;
		return .2126 * e + .7152 * t + .0722 * n;
	}
	let i = /^oklch\(\s*([\d.]+)(%?)\s+([\d.]+)\s+([\d.]+)/.exec(t);
	if (i) {
		let e = i[2] === "%" ? Number(i[1]) / 100 : Number(i[1]);
		return Math.max(0, Math.min(1, e * e));
	}
	let a = /^hsla?\(\s*[\d.]+(?:deg|rad|turn|grad)?[\s,]+([\d.]+)%[\s,]+([\d.]+)%/.exec(t);
	if (a) {
		let e = Number(a[2]) / 100;
		return Math.max(0, Math.min(1, e));
	}
	return null;
}
function h(e, t) {
	if (typeof e?.themes?.darkMode == "boolean") return e.themes.darkMode;
	let n = t ?? globalThis.document?.documentElement;
	if (n && typeof globalThis.getComputedStyle == "function") {
		let e = m(globalThis.getComputedStyle(n).getPropertyValue("--primary-background-color"));
		if (e !== null) return e < .5;
	}
	return null;
}
function g(e, t, n) {
	if (e === "light") return "light";
	if (e === "dark") return "dark";
	let r = h(t, n);
	return r === null ? typeof globalThis.matchMedia == "function" && globalThis.matchMedia("(prefers-color-scheme: light)").matches ? "light" : "dark" : r ? "dark" : "light";
}
function _(e = globalThis.document?.documentElement ?? null) {
	let t = f(i), n = f(a), r = d(t);
	if (r) {
		let e = n === "1" || n !== "0" && !!r.oled;
		return t !== r.theme && p(i, r.theme), n === null && r.oled !== void 0 && p(a, e ? "1" : "0"), {
			theme: r.theme,
			oled: e
		};
	}
	for (let e of u) {
		let t = d(f(e));
		if (t) {
			let e = !!t.oled;
			return p(i, t.theme), p(a, e ? "1" : "0"), {
				theme: t.theme,
				oled: e
			};
		}
	}
	let o = d(e?.getAttribute("data-faserf-theme"));
	if (o) {
		let e = !!o.oled;
		return p(i, o.theme), p(a, e ? "1" : "0"), {
			theme: o.theme,
			oled: e
		};
	}
	return {
		theme: "auto",
		oled: n === "1"
	};
}
function ee(e) {
	try {
		globalThis.localStorage?.removeItem(e);
	} catch {}
}
function te(e = []) {
	let t = d(f(i)), n = [...u, ...e], r = t?.theme ?? null;
	for (let e of n) {
		if (e === "faserf-theme" || e === "faserf-oled") continue;
		let n = f(e);
		if (n === null) continue;
		let o = d(n);
		!t && o && r === null && (p(i, o.theme), o.oled !== void 0 && p(a, o.oled ? "1" : "0"), r = o.theme), ee(e);
	}
	return r;
}
function v(e, t, n) {
	let r = n?.root ?? globalThis.document?.documentElement ?? null, u = g(e, n?.hass, r), d = u === "dark" && t;
	return n?.persist !== !1 && (p(i, e), p(a, t ? "1" : "0")), r && (r.setAttribute(c, e), r.style.colorScheme = u, d ? r.setAttribute(l, "") : r.removeAttribute(l), n?.eco && r.setAttribute(o, n.eco), n?.brand && r.setAttribute(s, n.brand), r.dispatchEvent(new CustomEvent("faserf:theme-change", {
		bubbles: !0,
		detail: {
			theme: e,
			oled: t,
			resolved: u
		}
	}))), {
		theme: e,
		oled: t,
		resolved: u
	};
}
function ne(e, t, n) {
	let { oled: r } = _(t);
	return v(e, r, {
		root: t,
		hass: n,
		persist: !0
	});
}
function re(e, t, n) {
	let { theme: r } = _(t);
	return v(r, e, {
		root: t,
		hass: n,
		persist: !0
	});
}
function y(e, t = globalThis.document?.documentElement ?? null) {
	t && t.setAttribute(o, e);
}
function ie(e, t = globalThis.document?.documentElement ?? null) {
	t && t.setAttribute(s, e);
}
function ae(e, t) {
	if (typeof globalThis.matchMedia != "function") return () => void 0;
	let n = globalThis.matchMedia("(prefers-color-scheme: light)"), r = () => {
		let n = _(t?.root);
		n.theme === "auto" && e(v("auto", n.oled, {
			root: t?.root,
			hass: t?.hass,
			persist: !1
		}));
	};
	return n.addEventListener?.("change", r), () => n.removeEventListener?.("change", r);
}
function oe(e) {
	e?.migrateLegacy !== !1 && te();
	let t = _(e?.root);
	return v(f("faserf-theme") === null ? e?.defaultTheme ?? t.theme : t.theme, t.oled, {
		root: e?.root,
		eco: e?.eco,
		brand: e?.brand,
		hass: e?.hass,
		persist: !1
	});
}
// src/format.ts
var se = "—";
function ce(e) {
	if (e && typeof e == "string") try {
		return Intl.getCanonicalLocales(e.replace("_", "-"))[0];
	} catch {}
}
function le(e) {
	if (typeof e == "string") return ce(e) ?? le();
	let t = e ?? {}, n = t.hass ?? (t.locale && typeof t.locale == "object" ? t : void 0), r = [
		typeof t.locale == "string" ? t.locale : void 0,
		n?.locale && typeof n.locale == "object" ? n.locale.language : void 0,
		n?.language ?? (typeof t.language == "string" ? t.language : void 0),
		typeof document < "u" ? document.documentElement?.lang : void 0,
		typeof navigator < "u" ? navigator.language : void 0
	];
	for (let e of r) {
		let t = ce(e);
		if (t) return t;
	}
	return "en";
}
function ue(e) {
	return e == null ? !0 : typeof e == "string" ? e.trim() === "" : typeof e == "number" ? !Number.isFinite(e) : e instanceof Date && Number.isNaN(e.getTime());
}
function de(e) {
	if (typeof e == "number") return Number.isFinite(e) ? e : null;
	if (typeof e == "bigint") return Number(e);
	if (typeof e == "string" && e.trim() !== "") {
		let t = Number(e);
		return Number.isFinite(t) ? t : null;
	}
	return null;
}
function et(e) {
	if (e == null || e === "") return null;
	let t = e instanceof Date ? e : new Date(e);
	return Number.isNaN(t.getTime()) ? null : t;
}
function tt(e) {
	let { locale: t, hass: n, fallback: r, ...i } = e ?? {};
	return {
		locale: le({
			locale: t,
			hass: n
		}),
		fallback: r ?? "—",
		intl: i
	};
}
function b(e, t) {
	let { locale: n, fallback: r, intl: i } = tt(t), a = de(e);
	if (a === null) return r;
	try {
		return new Intl.NumberFormat(n, {
			maximumFractionDigits: 2,
			...i
		}).format(a);
	} catch {
		return String(a);
	}
}
function nt(e, t) {
	return b(e, {
		style: "percent",
		maximumFractionDigits: 1,
		...t
	});
}
function rt(e, t = "EUR", n) {
	return b(e, {
		style: "currency",
		currency: t,
		maximumFractionDigits: 2,
		...n
	});
}
function it(e, t = "EUR", n) {
	return b(e, {
		style: "currency",
		currency: t,
		notation: "compact",
		maximumFractionDigits: 1,
		...n
	});
}
function at(e = "en", t, n = /* @__PURE__ */ new Date()) {
	let r = n.getHours(), i = le(e).toLowerCase().startsWith("de"), a;
	a = i ? r < 5 ? "Gute Nacht" : r < 12 ? "Guten Morgen" : r < 18 ? "Guten Tag" : "Guten Abend" : r < 5 ? "Good night" : r < 12 ? "Good morning" : r < 18 ? "Good afternoon" : "Good evening";
	let o = (t ?? "").trim();
	return o ? `${a}, ${o}` : a;
}
function ot(e, t) {
	let { locale: n, fallback: r, intl: i } = tt(t), a = et(e);
	if (!a) return r;
	let o = Object.keys(i).some((e) => e !== "timeZone" && e !== "hour12");
	try {
		return new Intl.DateTimeFormat(n, o ? i : {
			dateStyle: "medium",
			...i
		}).format(a);
	} catch {
		return a.toISOString();
	}
}
function st(e, t) {
	return ot(e, {
		dateStyle: "medium",
		timeStyle: "short",
		...t
	});
}
var ct = [
	["year", 31536e3],
	["month", 2592e3],
	["week", 604800],
	["day", 86400],
	["hour", 3600],
	["minute", 60],
	["second", 1]
];
function lt(e, t) {
	let { locale: n, fallback: r } = tt(t), i = et(e), a = et(t?.now ?? Date.now());
	if (!i || !a) return r;
	let o = Math.round((i.getTime() - a.getTime()) / 1e3), s = Math.abs(o), [c, l] = ct.find(([, e]) => s >= e) ?? ["second", 1];
	try {
		return new Intl.RelativeTimeFormat(n, {
			numeric: t?.numeric ?? "auto",
			style: t?.style ?? "long"
		}).format(Math.round(o / l), c);
	} catch {
		return st(i, {
			locale: n,
			fallback: r
		});
	}
}
function ut(e, t) {
	let { locale: n, fallback: r } = tt(t), i = de(e);
	if (i === null || i < 0) return r;
	let a = t?.binary ? 1024 : 1e3, o = t?.binary ? [
		"B",
		"KiB",
		"MiB",
		"GiB",
		"TiB",
		"PiB"
	] : [
		"B",
		"kB",
		"MB",
		"GB",
		"TB",
		"PB"
	], s = 0, c = i;
	for (; c >= a && s < o.length - 1;) c /= a, s += 1;
	return `${new Intl.NumberFormat(n, { maximumFractionDigits: s === 0 ? 0 : t?.maximumFractionDigits ?? 1 }).format(c)} ${o[s]}`;
}
var dt = [
	["day", 864e5],
	["hour", 36e5],
	["minute", 6e4],
	["second", 1e3]
];
function en(e, t) {
	let { locale: n, fallback: r } = tt(t), i = de(e);
	if (i === null || i < 0) return r;
	let a = t?.unit === "s" ? 1e3 : t?.unit === "min" ? 6e4 : 1, o = Math.round(i * a), s = t?.style ?? "narrow";
	if (o < 1e3) return new Intl.NumberFormat(n, {
		style: "unit",
		unit: "millisecond",
		unitDisplay: s
	}).format(o);
	let c = [];
	for (let [e, r] of dt) {
		if (c.length >= (t?.maxParts ?? 2)) break;
		let i = Math.floor(o / r);
		(i > 0 || c.length > 0 && e !== "second") && (i > 0 && c.push(new Intl.NumberFormat(n, {
			style: "unit",
			unit: e,
			unitDisplay: s
		}).format(i)), o -= i * r);
	}
	return c.length ? c.join(" ") : r;
}
function x(e, t) {
	let n = t?.fallback ?? "—";
	if (ue(e)) return n;
	if (typeof e == "string") {
		let t = e.trim();
		return t === "undefined" || t === "null" || t === "NaN" || t === "Invalid Date" || t === "[object Object]" ? n : e;
	}
	if (typeof e == "number" || typeof e == "bigint") return b(e, t);
	if (typeof e == "boolean") return e ? "✓" : "✗";
	if (e instanceof Date) return st(e, t);
	if (Array.isArray(e)) {
		let r = e.map((e) => x(e, {
			...t,
			fallback: ""
		})).filter(Boolean);
		return r.length ? r.join(", ") : n;
	}
	if (typeof e == "object") {
		let r = e;
		for (let e of [
			"label",
			"name",
			"title",
			"value",
			"state"
		]) if (e in r && !ue(r[e]) && typeof r[e] != "object") return x(r[e], t);
		let i = e.toString;
		if (i && i !== Object.prototype.toString) {
			let t = String(e);
			return t && t !== "[object Object]" ? t : n;
		}
		return n;
	}
	return n;
}
function tn(e, t = "Unexpected error") {
	if (ue(e)) return t;
	if (typeof e == "string") return e;
	if (e instanceof Error) return e.message || e.name || t;
	if (typeof e == "object") {
		let t = e;
		for (let e of [
			"message",
			"error",
			"detail",
			"statusText",
			"reason"
		]) {
			let n = t[e];
			if (typeof n == "string" && n.trim()) return n;
			if (n && typeof n == "object") {
				let e = tn(n, "");
				if (e) return e;
			}
		}
		if (typeof t.status == "number") return `HTTP ${t.status}`;
	}
	return x(e, { fallback: t });
}
// ../node_modules/@lit/reactive-element/css-tag.js
var nn = globalThis, rn = nn.ShadowRoot && (nn.ShadyCSS === void 0 || nn.ShadyCSS.nativeShadow) && "adoptedStyleSheets" in Document.prototype && "replace" in CSSStyleSheet.prototype, an = Symbol(), on = /* @__PURE__ */ new WeakMap(), sn = class {
	constructor(e, t, n) {
		if (this._$cssResult$ = !0, n !== an) throw Error("CSSResult is not constructable. Use `unsafeCSS` or `css` instead.");
		this.cssText = e, this.t = t;
	}
	get styleSheet() {
		let e = this.o, t = this.t;
		if (rn && e === void 0) {
			let n = t !== void 0 && t.length === 1;
			n && (e = on.get(t)), e === void 0 && ((this.o = e = new CSSStyleSheet()).replaceSync(this.cssText), n && on.set(t, e));
		}
		return e;
	}
	toString() {
		return this.cssText;
	}
}, cn = (e) => new sn(typeof e == "string" ? e : e + "", void 0, an), S = (e, ...t) => new sn(e.length === 1 ? e[0] : t.reduce((t, n, r) => t + ((e) => {
	if (!0 === e._$cssResult$) return e.cssText;
	if (typeof e == "number") return e;
	throw Error("Value passed to 'css' function must be a 'css' function result: " + e + ". Use 'unsafeCSS' to pass non-literal values, but take care to ensure page security.");
})(n) + e[r + 1], e[0]), e, an), ln = (e, t) => {
	if (rn) e.adoptedStyleSheets = t.map((e) => e instanceof CSSStyleSheet ? e : e.styleSheet);
	else for (let n of t) {
		let t = document.createElement("style"), r = nn.litNonce;
		r !== void 0 && t.setAttribute("nonce", r), t.textContent = n.cssText, e.appendChild(t);
	}
}, un = rn ? (e) => e : (e) => e instanceof CSSStyleSheet ? ((e) => {
	let t = "";
	for (let n of e.cssRules) t += n.cssText;
	return cn(t);
})(e) : e, { is: dn, defineProperty: er, getOwnPropertyDescriptor: tr, getOwnPropertyNames: nr, getOwnPropertySymbols: rr, getPrototypeOf: ir } = Object, ar = globalThis, or = ar.trustedTypes, sr = or ? or.emptyScript : "", cr = ar.reactiveElementPolyfillSupport, lr = (e, t) => e, ur = {
	toAttribute(e, t) {
		switch (t) {
			case Boolean:
				e = e ? sr : null;
				break;
			case Object:
			case Array: e = e == null ? e : JSON.stringify(e);
		}
		return e;
	},
	fromAttribute(e, t) {
		let n = e;
		switch (t) {
			case Boolean:
				n = e !== null;
				break;
			case Number:
				n = e === null ? null : Number(e);
				break;
			case Object:
			case Array: try {
				n = JSON.parse(e);
			} catch {
				n = null;
			}
		}
		return n;
	}
}, dr = (e, t) => !dn(e, t), ei = {
	attribute: !0,
	type: String,
	converter: ur,
	reflect: !1,
	useDefault: !1,
	hasChanged: dr
};
Symbol.metadata ??= Symbol("metadata"), ar.litPropertyMetadata ??= /* @__PURE__ */ new WeakMap();
var C = class extends HTMLElement {
	static addInitializer(e) {
		this._$Ei(), (this.l ??= []).push(e);
	}
	static get observedAttributes() {
		return this.finalize(), this._$Eh && [...this._$Eh.keys()];
	}
	static createProperty(e, t = ei) {
		if (t.state && (t.attribute = !1), this._$Ei(), this.prototype.hasOwnProperty(e) && ((t = Object.create(t)).wrapped = !0), this.elementProperties.set(e, t), !t.noAccessor) {
			let n = Symbol(), r = this.getPropertyDescriptor(e, n, t);
			r !== void 0 && er(this.prototype, e, r);
		}
	}
	static getPropertyDescriptor(e, t, n) {
		let { get: r, set: i } = tr(this.prototype, e) ?? {
			get() {
				return this[t];
			},
			set(e) {
				this[t] = e;
			}
		};
		return {
			get: r,
			set(t) {
				let a = r?.call(this);
				i?.call(this, t), this.requestUpdate(e, a, n);
			},
			configurable: !0,
			enumerable: !0
		};
	}
	static getPropertyOptions(e) {
		return this.elementProperties.get(e) ?? ei;
	}
	static _$Ei() {
		if (this.hasOwnProperty(lr("elementProperties"))) return;
		let e = ir(this);
		e.finalize(), e.l !== void 0 && (this.l = [...e.l]), this.elementProperties = new Map(e.elementProperties);
	}
	static finalize() {
		if (this.hasOwnProperty(lr("finalized"))) return;
		if (this.finalized = !0, this._$Ei(), this.hasOwnProperty(lr("properties"))) {
			let e = this.properties, t = [...nr(e), ...rr(e)];
			for (let n of t) this.createProperty(n, e[n]);
		}
		let e = this[Symbol.metadata];
		if (e !== null) {
			let t = litPropertyMetadata.get(e);
			if (t !== void 0) for (let [e, n] of t) this.elementProperties.set(e, n);
		}
		this._$Eh = /* @__PURE__ */ new Map();
		for (let [e, t] of this.elementProperties) {
			let n = this._$Eu(e, t);
			n !== void 0 && this._$Eh.set(n, e);
		}
		this.elementStyles = this.finalizeStyles(this.styles);
	}
	static finalizeStyles(e) {
		let t = [];
		if (Array.isArray(e)) {
			let n = new Set(e.flat(1 / 0).reverse());
			for (let e of n) t.unshift(un(e));
		} else e !== void 0 && t.push(un(e));
		return t;
	}
	static _$Eu(e, t) {
		let n = t.attribute;
		return !1 === n ? void 0 : typeof n == "string" ? n : typeof e == "string" ? e.toLowerCase() : void 0;
	}
	constructor() {
		super(), this._$Ep = void 0, this.isUpdatePending = !1, this.hasUpdated = !1, this._$Em = null, this._$Ev();
	}
	_$Ev() {
		this._$ES = new Promise((e) => this.enableUpdating = e), this._$AL = /* @__PURE__ */ new Map(), this._$E_(), this.requestUpdate(), this.constructor.l?.forEach((e) => e(this));
	}
	addController(e) {
		(this._$EO ??= /* @__PURE__ */ new Set()).add(e), this.renderRoot !== void 0 && this.isConnected && e.hostConnected?.();
	}
	removeController(e) {
		this._$EO?.delete(e);
	}
	_$E_() {
		let e = /* @__PURE__ */ new Map(), t = this.constructor.elementProperties;
		for (let n of t.keys()) this.hasOwnProperty(n) && (e.set(n, this[n]), delete this[n]);
		e.size > 0 && (this._$Ep = e);
	}
	createRenderRoot() {
		let e = this.shadowRoot ?? this.attachShadow(this.constructor.shadowRootOptions);
		return ln(e, this.constructor.elementStyles), e;
	}
	connectedCallback() {
		this.renderRoot ??= this.createRenderRoot(), this.enableUpdating(!0), this._$EO?.forEach((e) => e.hostConnected?.());
	}
	enableUpdating(e) {}
	disconnectedCallback() {
		this._$EO?.forEach((e) => e.hostDisconnected?.());
	}
	attributeChangedCallback(e, t, n) {
		this._$AK(e, n);
	}
	_$ET(e, t) {
		let n = this.constructor.elementProperties.get(e), r = this.constructor._$Eu(e, n);
		if (r !== void 0 && !0 === n.reflect) {
			let i = (n.converter?.toAttribute === void 0 ? ur : n.converter).toAttribute(t, n.type);
			this._$Em = e, i == null ? this.removeAttribute(r) : this.setAttribute(r, i), this._$Em = null;
		}
	}
	_$AK(e, t) {
		let n = this.constructor, r = n._$Eh.get(e);
		if (r !== void 0 && this._$Em !== r) {
			let e = n.getPropertyOptions(r), i = typeof e.converter == "function" ? { fromAttribute: e.converter } : e.converter?.fromAttribute === void 0 ? ur : e.converter;
			this._$Em = r;
			let a = i.fromAttribute(t, e.type);
			this[r] = a ?? this._$Ej?.get(r) ?? a, this._$Em = null;
		}
	}
	requestUpdate(e, t, n, r = !1, i) {
		if (e !== void 0) {
			let a = this.constructor;
			if (!1 === r && (i = this[e]), n ??= a.getPropertyOptions(e), !((n.hasChanged ?? dr)(i, t) || n.useDefault && n.reflect && i === this._$Ej?.get(e) && !this.hasAttribute(a._$Eu(e, n)))) return;
			this.C(e, t, n);
		}
		!1 === this.isUpdatePending && (this._$ES = this._$EP());
	}
	C(e, t, { useDefault: n, reflect: r, wrapped: i }, a) {
		n && !(this._$Ej ??= /* @__PURE__ */ new Map()).has(e) && (this._$Ej.set(e, a ?? t ?? this[e]), !0 !== i || a !== void 0) || (this._$AL.has(e) || (this.hasUpdated || n || (t = void 0), this._$AL.set(e, t)), !0 === r && this._$Em !== e && (this._$Eq ??= /* @__PURE__ */ new Set()).add(e));
	}
	async _$EP() {
		this.isUpdatePending = !0;
		try {
			await this._$ES;
		} catch (e) {
			Promise.reject(e);
		}
		let e = this.scheduleUpdate();
		return e != null && await e, !this.isUpdatePending;
	}
	scheduleUpdate() {
		return this.performUpdate();
	}
	performUpdate() {
		if (!this.isUpdatePending) return;
		if (!this.hasUpdated) {
			if (this.renderRoot ??= this.createRenderRoot(), this._$Ep) {
				for (let [e, t] of this._$Ep) this[e] = t;
				this._$Ep = void 0;
			}
			let e = this.constructor.elementProperties;
			if (e.size > 0) for (let [t, n] of e) {
				let { wrapped: e } = n, r = this[t];
				!0 !== e || this._$AL.has(t) || r === void 0 || this.C(t, void 0, n, r);
			}
		}
		let e = !1, t = this._$AL;
		try {
			(e = this.shouldUpdate(t)) ? (this.willUpdate(t), this._$EO?.forEach((e) => e.hostUpdate?.()), this.update(t)) : this._$EM();
		} catch (t) {
			throw e = !1, this._$EM(), t;
		}
		e && this._$AE(t);
	}
	willUpdate(e) {}
	_$AE(e) {
		this._$EO?.forEach((e) => e.hostUpdated?.()), this.hasUpdated || (this.hasUpdated = !0, this.firstUpdated(e)), this.updated(e);
	}
	_$EM() {
		this._$AL = /* @__PURE__ */ new Map(), this.isUpdatePending = !1;
	}
	get updateComplete() {
		return this.getUpdateComplete();
	}
	getUpdateComplete() {
		return this._$ES;
	}
	shouldUpdate(e) {
		return !0;
	}
	update(e) {
		this._$Eq &&= this._$Eq.forEach((e) => this._$ET(e, this[e])), this._$EM();
	}
	updated(e) {}
	firstUpdated(e) {}
};
C.elementStyles = [], C.shadowRootOptions = { mode: "open" }, C[lr("elementProperties")] = /* @__PURE__ */ new Map(), C[lr("finalized")] = /* @__PURE__ */ new Map(), cr?.({ ReactiveElement: C }), (ar.reactiveElementVersions ??= []).push("2.1.2");
// ../node_modules/lit-html/lit-html.js
var ti = globalThis, ni = (e) => e, ri = ti.trustedTypes, ii = ri ? ri.createPolicy("lit-html", { createHTML: (e) => e }) : void 0, ai = "$lit$", w = `lit$${Math.random().toFixed(9).slice(2)}$`, oi = "?" + w, si = `<${oi}>`, T = document, ci = () => T.createComment(""), li = (e) => e === null || typeof e != "object" && typeof e != "function", ui = Array.isArray, di = (e) => ui(e) || typeof e?.[Symbol.iterator] == "function", ea = "[ 	\n\f\r]", E = /<(?:(!--|\/[^a-zA-Z])|(\/?[a-zA-Z][^>\s]*)|(\/?$))/g, ta = /-->/g, na = />/g, D = RegExp(`>|${ea}(?:([^\\s"'>=/]+)(${ea}*=${ea}*(?:[^ 	
\r"'\`<>=]|("|')|))|$)`, "g"), ra = /'/g, ia = /"/g, aa = /^(?:script|style|textarea|title)$/i, oa = (e) => (t, ...n) => ({
	_$litType$: e,
	strings: t,
	values: n
}), O = oa(1), k = oa(2), A = Symbol.for("lit-noChange"), j = Symbol.for("lit-nothing"), sa = /* @__PURE__ */ new WeakMap(), M = T.createTreeWalker(T, 129);
function ca(e, t) {
	if (!ui(e) || !e.hasOwnProperty("raw")) throw Error("invalid template strings array");
	return ii === void 0 ? t : ii.createHTML(t);
}
var la = (e, t) => {
	let n = e.length - 1, r = [], i, a = t === 2 ? "<svg>" : t === 3 ? "<math>" : "", o = E;
	for (let t = 0; t < n; t++) {
		let n = e[t], s, c, l = -1, u = 0;
		for (; u < n.length && (o.lastIndex = u, (c = o.exec(n)) !== null);) u = o.lastIndex, o === E ? c[1] === "!--" ? o = ta : c[1] === void 0 ? c[2] === void 0 ? c[3] !== void 0 && (o = D) : (aa.test(c[2]) && (i = RegExp("</" + c[2], "g")), o = D) : o = na : o === D ? c[0] === ">" ? (o = i ?? E, l = -1) : c[1] === void 0 ? l = -2 : (l = o.lastIndex - c[2].length, s = c[1], o = c[3] === void 0 ? D : c[3] === "\"" ? ia : ra) : o === ia || o === ra ? o = D : o === ta || o === na ? o = E : (o = D, i = void 0);
		let d = o === D && e[t + 1].startsWith("/>") ? " " : "";
		a += o === E ? n + si : l >= 0 ? (r.push(s), n.slice(0, l) + ai + n.slice(l) + w + d) : n + w + (l === -2 ? t : d);
	}
	return [ca(e, a + (e[n] || "<?>") + (t === 2 ? "</svg>" : t === 3 ? "</math>" : "")), r];
}, ua = class e {
	constructor({ strings: t, _$litType$: n }, r) {
		let i;
		this.parts = [];
		let a = 0, o = 0, s = t.length - 1, c = this.parts, [l, u] = la(t, n);
		if (this.el = e.createElement(l, r), M.currentNode = this.el.content, n === 2 || n === 3) {
			let e = this.el.content.firstChild;
			e.replaceWith(...e.childNodes);
		}
		for (; (i = M.nextNode()) !== null && c.length < s;) {
			if (i.nodeType === 1) {
				if (i.hasAttributes()) for (let e of i.getAttributeNames()) if (e.endsWith(ai)) {
					let t = u[o++], n = i.getAttribute(e).split(w), r = /([.?@])?(.*)/.exec(t);
					c.push({
						type: 1,
						index: a,
						name: r[2],
						strings: n,
						ctor: r[1] === "." ? no : r[1] === "?" ? ro : r[1] === "@" ? io : to
					}), i.removeAttribute(e);
				} else e.startsWith(w) && (c.push({
					type: 6,
					index: a
				}), i.removeAttribute(e));
				if (aa.test(i.tagName)) {
					let e = i.textContent.split(w), t = e.length - 1;
					if (t > 0) {
						i.textContent = ri ? ri.emptyScript : "";
						for (let n = 0; n < t; n++) i.append(e[n], ci()), M.nextNode(), c.push({
							type: 2,
							index: ++a
						});
						i.append(e[t], ci());
					}
				}
			} else if (i.nodeType === 8) {
				if (i.data === oi) c.push({
					type: 2,
					index: a
				});
				else {
					let e = -1;
					for (; (e = i.data.indexOf(w, e + 1)) !== -1;) c.push({
						type: 7,
						index: a
					}), e += w.length - 1;
				}
			}
			a++;
		}
	}
	static createElement(e, t) {
		let n = T.createElement("template");
		return n.innerHTML = e, n;
	}
};
function N(e, t, n = e, r) {
	if (t === A) return t;
	let i = r === void 0 ? n._$Cl : n._$Co?.[r], a = li(t) ? void 0 : t._$litDirective$;
	return i?.constructor !== a && (i?._$AO?.(!1), a === void 0 ? i = void 0 : (i = new a(e))._$AT(e, n, r), r === void 0 ? n._$Cl = i : (n._$Co ??= [])[r] = i), i !== void 0 && (t = N(e, i._$AS(e, t.values), i, r)), t;
}
var da = class {
	constructor(e, t) {
		this._$AV = [], this._$AN = void 0, this._$AD = e, this._$AM = t;
	}
	get parentNode() {
		return this._$AM.parentNode;
	}
	get _$AU() {
		return this._$AM._$AU;
	}
	u(e) {
		let { el: { content: t }, parts: n } = this._$AD, r = (e?.creationScope ?? T).importNode(t, !0);
		M.currentNode = r;
		let i = M.nextNode(), a = 0, o = 0, s = n[0];
		for (; s !== void 0;) {
			if (a === s.index) {
				let t;
				s.type === 2 ? t = new eo(i, i.nextSibling, this, e) : s.type === 1 ? t = new s.ctor(i, s.name, s.strings, this, e) : s.type === 6 && (t = new ao(i, this, e)), this._$AV.push(t), s = n[++o];
			}
			a !== s?.index && (i = M.nextNode(), a++);
		}
		return M.currentNode = T, r;
	}
	p(e) {
		let t = 0;
		for (let n of this._$AV) n !== void 0 && (n.strings === void 0 ? n._$AI(e[t]) : (n._$AI(e, n, t), t += n.strings.length - 2)), t++;
	}
}, eo = class e {
	get _$AU() {
		return this._$AM?._$AU ?? this._$Cv;
	}
	constructor(e, t, n, r) {
		this.type = 2, this._$AH = j, this._$AN = void 0, this._$AA = e, this._$AB = t, this._$AM = n, this.options = r, this._$Cv = r?.isConnected ?? !0;
	}
	get parentNode() {
		let e = this._$AA.parentNode, t = this._$AM;
		return t !== void 0 && e?.nodeType === 11 && (e = t.parentNode), e;
	}
	get startNode() {
		return this._$AA;
	}
	get endNode() {
		return this._$AB;
	}
	_$AI(e, t = this) {
		e = N(this, e, t), li(e) ? e === j || e == null || e === "" ? (this._$AH !== j && this._$AR(), this._$AH = j) : e !== this._$AH && e !== A && this._(e) : e._$litType$ === void 0 ? e.nodeType === void 0 ? di(e) ? this.k(e) : this._(e) : this.T(e) : this.$(e);
	}
	O(e) {
		return this._$AA.parentNode.insertBefore(e, this._$AB);
	}
	T(e) {
		this._$AH !== e && (this._$AR(), this._$AH = this.O(e));
	}
	_(e) {
		this._$AH !== j && li(this._$AH) ? this._$AA.nextSibling.data = e : this.T(T.createTextNode(e)), this._$AH = e;
	}
	$(e) {
		let { values: t, _$litType$: n } = e, r = typeof n == "number" ? this._$AC(e) : (n.el === void 0 && (n.el = ua.createElement(ca(n.h, n.h[0]), this.options)), n);
		if (this._$AH?._$AD === r) this._$AH.p(t);
		else {
			let e = new da(r, this), n = e.u(this.options);
			e.p(t), this.T(n), this._$AH = e;
		}
	}
	_$AC(e) {
		let t = sa.get(e.strings);
		return t === void 0 && sa.set(e.strings, t = new ua(e)), t;
	}
	k(t) {
		ui(this._$AH) || (this._$AH = [], this._$AR());
		let n = this._$AH, r, i = 0;
		for (let a of t) i === n.length ? n.push(r = new e(this.O(ci()), this.O(ci()), this, this.options)) : r = n[i], r._$AI(a), i++;
		i < n.length && (this._$AR(r && r._$AB.nextSibling, i), n.length = i);
	}
	_$AR(e = this._$AA.nextSibling, t) {
		for (this._$AP?.(!1, !0, t); e !== this._$AB;) {
			let t = ni(e).nextSibling;
			ni(e).remove(), e = t;
		}
	}
	setConnected(e) {
		this._$AM === void 0 && (this._$Cv = e, this._$AP?.(e));
	}
}, to = class {
	get tagName() {
		return this.element.tagName;
	}
	get _$AU() {
		return this._$AM._$AU;
	}
	constructor(e, t, n, r, i) {
		this.type = 1, this._$AH = j, this._$AN = void 0, this.element = e, this.name = t, this._$AM = r, this.options = i, n.length > 2 || n[0] !== "" || n[1] !== "" ? (this._$AH = Array(n.length - 1).fill(/* @__PURE__ */ new String()), this.strings = n) : this._$AH = j;
	}
	_$AI(e, t = this, n, r) {
		let i = this.strings, a = !1;
		if (i === void 0) e = N(this, e, t, 0), (a = !li(e) || e !== this._$AH && e !== A) && (this._$AH = e);
		else {
			let r = e, o, s;
			for (e = i[0], o = 0; o < i.length - 1; o++) (s = N(this, r[n + o], t, o)) === A && (s = this._$AH[o]), a ||= !li(s) || s !== this._$AH[o], s === j ? e = j : e !== j && (e += (s ?? "") + i[o + 1]), this._$AH[o] = s;
		}
		a && !r && this.j(e);
	}
	j(e) {
		e === j ? this.element.removeAttribute(this.name) : this.element.setAttribute(this.name, e ?? "");
	}
}, no = class extends to {
	constructor() {
		super(...arguments), this.type = 3;
	}
	j(e) {
		this.element[this.name] = e === j ? void 0 : e;
	}
}, ro = class extends to {
	constructor() {
		super(...arguments), this.type = 4;
	}
	j(e) {
		this.element.toggleAttribute(this.name, !!e && e !== j);
	}
}, io = class extends to {
	constructor(e, t, n, r, i) {
		super(e, t, n, r, i), this.type = 5;
	}
	_$AI(e, t = this) {
		if ((e = N(this, e, t, 0) ?? j) === A) return;
		let n = this._$AH, r = e === j && n !== j || e.capture !== n.capture || e.once !== n.once || e.passive !== n.passive, i = e !== j && (n === j || r);
		r && this.element.removeEventListener(this.name, this, n), i && this.element.addEventListener(this.name, this, e), this._$AH = e;
	}
	handleEvent(e) {
		typeof this._$AH == "function" ? this._$AH.call(this.options?.host ?? this.element, e) : this._$AH.handleEvent(e);
	}
}, ao = class {
	constructor(e, t, n) {
		this.element = e, this.type = 6, this._$AN = void 0, this._$AM = t, this.options = n;
	}
	get _$AU() {
		return this._$AM._$AU;
	}
	_$AI(e) {
		N(this, e);
	}
};
(0, ti.litHtmlPolyfillSupport)?.(ua, eo), (ti.litHtmlVersions ??= []).push("3.3.3");
var oo = (e, t, n) => {
	let r = n?.renderBefore ?? t, i = r._$litPart$;
	if (i === void 0) {
		let e = n?.renderBefore ?? null;
		r._$litPart$ = i = new eo(t.insertBefore(ci(), e), e, void 0, n ?? {});
	}
	return i._$AI(e), i;
}, so = globalThis, P = class extends C {
	constructor() {
		super(...arguments), this.renderOptions = { host: this }, this._$Do = void 0;
	}
	createRenderRoot() {
		let e = super.createRenderRoot();
		return this.renderOptions.renderBefore ??= e.firstChild, e;
	}
	update(e) {
		let t = this.render();
		this.hasUpdated || (this.renderOptions.isConnected = this.isConnected), super.update(e), this._$Do = oo(t, this.renderRoot, this.renderOptions);
	}
	connectedCallback() {
		super.connectedCallback(), this._$Do?.setConnected(!0);
	}
	disconnectedCallback() {
		super.disconnectedCallback(), this._$Do?.setConnected(!1);
	}
	render() {
		return A;
	}
};
P._$litElement$ = !0, P.finalized = !0, so.litElementHydrateSupport?.({ LitElement: P }), (0, so.litElementPolyfillSupport)?.({ LitElement: P }), (so.litElementVersions ??= []).push("4.2.2");
// ../node_modules/@lit/reactive-element/decorators/property.js
var co = {
	attribute: !0,
	type: String,
	converter: ur,
	reflect: !1,
	hasChanged: dr
}, lo = (e = co, t, n) => {
	let { kind: r, metadata: i } = n, a = globalThis.litPropertyMetadata.get(i);
	if (a === void 0 && globalThis.litPropertyMetadata.set(i, a = /* @__PURE__ */ new Map()), r === "setter" && ((e = Object.create(e)).wrapped = !0), a.set(n.name, e), r === "accessor") {
		let { name: r } = n;
		return {
			set(n) {
				let i = t.get.call(this);
				t.set.call(this, n), this.requestUpdate(r, i, e, !0, n);
			},
			init(t) {
				return t !== void 0 && this.C(r, void 0, e, t), t;
			}
		};
	}
	if (r === "setter") {
		let { name: r } = n;
		return function(n) {
			let i = this[r];
			t.call(this, n), this.requestUpdate(r, i, e, !0, n);
		};
	}
	throw Error("Unsupported decorator location: " + r);
};
function F(e) {
	return (t, n) => typeof n == "object" ? lo(e, t, n) : ((e, t, n) => {
		let r = t.hasOwnProperty(n);
		return t.constructor.createProperty(n, e), r ? Object.getOwnPropertyDescriptor(t, n) : void 0;
	})(e, t, n);
}
// ../node_modules/@lit/reactive-element/decorators/state.js
function uo(e) {
	return F({
		...e,
		state: !0,
		attribute: !1
	});
}
// ../node_modules/@lit/reactive-element/decorators/base.js
var es = (e, t, n) => (n.configurable = !0, n.enumerable = !0, Reflect.decorate && typeof t != "object" && Object.defineProperty(e, t, n), n);
// \0@oxc-project+runtime@0.163.0/helpers/esm/decorate.js
function I(e, t, n, r) {
	var i = arguments.length, a = i < 3 ? t : r === null ? r = Object.getOwnPropertyDescriptor(t, n) : r, o;
	if (typeof Reflect == "object" && typeof Reflect.decorate == "function") a = Reflect.decorate(e, t, n, r);
	else for (var s = e.length - 1; s >= 0; s--) (o = e[s]) && (a = (i < 3 ? o(a) : i > 3 ? o(t, n, a) : o(t, n)) || a);
	return i > 3 && a && Object.defineProperty(t, n, a), a;
}
// src/components/states.ts
var ts = class extends P {
	constructor(...e) {
		super(...e), this.heading = "No data available", this.description = "", this.actionLabel = "";
	}
	static {
		this.styles = S`
    :host {
      display: block;
    }
    .wrap {
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      text-align: center;
      gap: var(--faserf-space-xs, 0.5rem);
      padding: var(--faserf-space-2xl, 2.5rem) var(--faserf-space-md, 1rem);
      border: 1px dashed var(--faserf-border, rgba(127, 127, 127, 0.28));
      border-radius: var(--faserf-radius-lg, 18px);
      background: var(--faserf-surface, transparent);
      color: var(--faserf-text-muted, #94a3b8);
    }
    h3 {
      margin: 0;
      font-size: var(--faserf-text-base, 1rem);
      font-weight: 600;
      color: var(--faserf-text, #f3f6fb);
    }
    p {
      margin: 0;
      max-width: 44ch;
      font-size: var(--faserf-text-sm, 0.875rem);
    }
    button {
      margin-top: var(--faserf-space-xs, 0.5rem);
      appearance: none;
      border: 1px solid transparent;
      border-radius: var(--faserf-radius-full, 999px);
      min-height: var(--faserf-tap-min, 44px);
      padding: 0 var(--faserf-space-lg, 1.25rem);
      background: var(--faserf-accent, oklch(0.58 0.17 265));
      color: var(--faserf-on-accent, #ffffff);
      font: inherit;
      font-size: var(--faserf-text-sm, 0.875rem);
      font-weight: 600;
      cursor: pointer;
    }
    button:focus-visible {
      outline: 2px solid var(--faserf-focus-ring, var(--faserf-accent));
      outline-offset: 2px;
    }
  `;
	}
	render() {
		return O`
      <div class="wrap" role="status" data-faserf-empty>
        <h3>${this.heading}</h3>
        ${this.description ? O`<p>${this.description}</p>` : null}
        <slot></slot>
        ${this.actionLabel ? O`
              <button
                type="button"
                @click=${() => this.dispatchEvent(new CustomEvent("action", {
			bubbles: !0,
			composed: !0
		}))}
              >
                ${this.actionLabel}
              </button>
            ` : null}
      </div>
    `;
	}
};
I([F({ type: String })], ts.prototype, "heading", void 0), I([F({ type: String })], ts.prototype, "description", void 0), I([F({
	type: String,
	attribute: "action-label"
})], ts.prototype, "actionLabel", void 0);
var L = class extends P {
	constructor(...e) {
		super(...e), this.heading = "Something went wrong", this.message = "", this.retryLabel = "Retry", this.hideRetry = !1;
	}
	static {
		this.styles = S`
    :host {
      display: block;
    }
    .wrap {
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      text-align: center;
      gap: var(--faserf-space-xs, 0.5rem);
      padding: var(--faserf-space-xl, 2rem) var(--faserf-space-md, 1rem);
      border: 1px solid color-mix(in oklch, var(--faserf-err, #ef4444) 40%, transparent);
      border-radius: var(--faserf-radius-lg, 18px);
      background: var(--faserf-err-soft, rgba(239, 68, 68, 0.08));
      color: var(--faserf-text, #f3f6fb);
    }
    h3 {
      margin: 0;
      font-size: var(--faserf-text-base, 1rem);
      font-weight: 700;
      color: var(--faserf-err, #ef4444);
    }
    p {
      margin: 0;
      max-width: 48ch;
      font-size: var(--faserf-text-sm, 0.875rem);
      color: var(--faserf-text-muted, #94a3b8);
    }
    button {
      margin-top: var(--faserf-space-xs, 0.5rem);
      appearance: none;
      border: 1px solid var(--faserf-border-strong, rgba(127, 127, 127, 0.35));
      border-radius: var(--faserf-radius-full, 999px);
      min-height: var(--faserf-tap-min, 44px);
      padding: 0 var(--faserf-space-lg, 1.25rem);
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.16));
      color: var(--faserf-text, #f3f6fb);
      font: inherit;
      font-size: var(--faserf-text-sm, 0.875rem);
      font-weight: 600;
      cursor: pointer;
    }
    button:focus-visible {
      outline: 2px solid var(--faserf-focus-ring, var(--faserf-accent));
      outline-offset: 2px;
    }
  `;
	}
	_onRetry() {
		this.dispatchEvent(new CustomEvent("retry", {
			bubbles: !0,
			composed: !0
		})), this.dispatchEvent(new CustomEvent("faserf-retry", {
			bubbles: !0,
			composed: !0
		}));
	}
	render() {
		return O`
      <div class="wrap" role="alert" data-faserf-error>
        <h3>${this.heading}</h3>
        ${this.message ? O`<p>${this.message}</p>` : null}
        <slot></slot>
        ${this.hideRetry ? null : O`<button type="button" data-retry-btn @click=${this._onRetry}>${this.retryLabel}</button>`}
      </div>
    `;
	}
};
I([F({ type: String })], L.prototype, "heading", void 0), I([F({ type: String })], L.prototype, "message", void 0), I([F({
	type: String,
	attribute: "retry-label"
})], L.prototype, "retryLabel", void 0), I([F({
	type: Boolean,
	attribute: "hide-retry"
})], L.prototype, "hideRetry", void 0);
var R = class extends P {
	constructor(...e) {
		super(...e), this.count = 3, this.height = "1.25rem", this.label = "Loading…";
	}
	static {
		this.styles = S`
    :host {
      display: block;
    }
    .stack {
      display: flex;
      flex-direction: column;
      gap: var(--faserf-space-xs, 0.5rem);
    }
    .bar {
      position: relative;
      overflow: hidden;
      border-radius: var(--faserf-radius-sm, 10px);
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.14));
      height: var(--skeleton-height, 1.25rem);
    }
    .bar::after {
      content: "";
      position: absolute;
      inset: 0;
      background: linear-gradient(
        90deg,
        transparent 0%,
        color-mix(in oklch, var(--faserf-text, #ffffff) 12%, transparent) 50%,
        transparent 100%
      );
      animation: shimmer 1.35s var(--faserf-ease-standard, ease) infinite;
    }
    @keyframes shimmer {
      from {
        transform: translate3d(-100%, 0, 0);
      }
      to {
        transform: translate3d(100%, 0, 0);
      }
    }
    @media (prefers-reduced-motion: reduce) {
      .bar::after {
        animation: none;
      }
    }
  `;
	}
	render() {
		let e = Array.from({ length: Math.max(1, this.count) });
		return O`
      <div class="stack" role="status" aria-busy="true" aria-label=${this.label} data-faserf-skeleton>
        ${e.map(() => O`<div class="bar" style=${`--skeleton-height:${this.height}`}></div>`)}
      </div>
    `;
	}
};
I([F({ type: Number })], R.prototype, "count", void 0), I([F({ type: String })], R.prototype, "height", void 0), I([F({ type: String })], R.prototype, "label", void 0), customElements.get("faserf-empty-state") || customElements.define("faserf-empty-state", ts), customElements.get("faserf-error-state") || customElements.define("faserf-error-state", L), customElements.get("faserf-skeleton") || customElements.define("faserf-skeleton", R);
// src/view-state.ts
function ns(e) {
	if (!e || typeof e != "object") return !1;
	let t = e.status;
	return t === "loading" || t === "empty" || t === "error" || t === "data";
}
function rs(e) {
	return ue(e) ? !0 : Array.isArray(e) ? e.length === 0 : e instanceof Map || e instanceof Set ? e.size === 0 : typeof e == "object" && Object.getPrototypeOf(e) === Object.prototype && Object.keys(e).length === 0;
}
function is(e) {
	if (ns(e)) return e.status === "error" ? {
		...e,
		message: e.message || tn(e.error)
	} : e;
	if (e.loading) return { status: "loading" };
	if (e.error !== null && e.error !== void 0 && e.error !== "") return {
		status: "error",
		error: e.error,
		message: tn(e.error),
		heading: e.errorHeading,
		retryLabel: e.retryLabel
	};
	let t = e.data;
	return t == null || (e.isEmpty ? e.isEmpty(t) : rs(t)) ? {
		status: "empty",
		heading: e.emptyHeading,
		description: e.emptyDescription,
		actionLabel: e.emptyActionLabel
	} : {
		status: "data",
		data: t
	};
}
function as(e, t) {
	let n = is(e);
	switch (n.status) {
		case "loading": return t.loading();
		case "error": return t.error(n.message, n);
		case "empty": return t.empty(n);
		case "data": return t.data(n.data);
	}
}
function os(e, t) {
	return as(e, {
		loading: () => O`
      <faserf-skeleton
        .count=${t.skeletonCount ?? 3}
        .height=${t.skeletonHeight ?? "1.25rem"}
        .label=${t.skeletonLabel ?? "Loading…"}
      ></faserf-skeleton>
    `,
		error: (e, n) => O`
      <faserf-error-state
        .heading=${n.heading ?? t.errorHeading ?? "Something went wrong"}
        .message=${e}
        .retryLabel=${n.retryLabel ?? t.retryLabel ?? "Retry"}
        ?hide-retry=${!t.onRetry}
        @retry=${() => t.onRetry?.()}
      ></faserf-error-state>
    `,
		empty: (e) => O`
      <faserf-empty-state
        .heading=${e.heading ?? t.emptyHeading ?? "No data available"}
        .description=${e.description ?? t.emptyDescription ?? ""}
        .actionLabel=${e.actionLabel ?? t.emptyActionLabel ?? ""}
        @action=${() => t.onEmptyAction?.()}
      ></faserf-empty-state>
    `,
		data: (e) => t.renderData(e)
	});
}
// src/logger.ts
var z = {
	debug: 10,
	info: 20,
	warning: 30,
	error: 40,
	critical: 50,
	silent: 100
}, ss = 4e3, cs = 8e3, ls = [
	[/(\bBearer\s+)([A-Za-z0-9._~+/=-]{8,})/gi, "$1[REDACTED_TOKEN]"],
	[/((?:Authorization|X-Api-Key|X-Auth-Token|Cookie)\s*[:=]\s*(?:(?:Bearer|Basic|Token)\s+)?)([^\s;"']+)/gi, "$1[REDACTED_TOKEN]"],
	[/\b([a-zA-Z][a-zA-Z0-9+.-]*:\/\/)([^:@/\s]+):([^@/\s]+)@/g, "$1[REDACTED_CRED]@"],
	[/((?:password|passwd|pwd|secret|token|api[_-]?key|access_token|refresh_token|client_secret)\s*[:=]\s*['"]?)([^\s'",;}\]]+)/gi, "$1[REDACTED_SECRET]"],
	[/\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b/g, "[REDACTED_EMAIL]"]
];
function us(e) {
	let t = e;
	for (let [e, n] of ls) t = t.replace(e, n);
	return t;
}
function ds(e) {
	try {
		let t = typeof window < "u" ? window.location.origin : "http://localhost", n = new URL(e, t);
		for (let e of Array.from(n.searchParams.keys())) /(token|key|secret|password|auth|sig|session|cookie)/i.test(e) && n.searchParams.set(e, "[REDACTED]");
		return n.toString();
	} catch {
		return us(e);
	}
}
function ec(e = {}) {
	let t = e.source ?? "ui", n = e.level ?? "info", r = e.forwardLevel ?? "warning", i = Math.max(10, e.maxEntries ?? 250), a = Math.max(1, e.batchMaxSize ?? 20), o = Math.max(250, e.flushIntervalMs ?? 2e3), s = Math.max(1, e.rateLimitEvents ?? 30), c = Math.max(1e3, e.rateLimitWindowMs ?? 6e4), l = e.console !== !1, u = e.endpoint, d = e.fetchFn ?? (typeof fetch == "function" ? fetch.bind(globalThis) : void 0), f = [], p = [], m = [], h = /* @__PURE__ */ new Set(), g = null, _ = !1, ee = !1, te = () => {
		let e = f.slice();
		for (let t of h) t(e);
	}, v = () => {
		let e = Date.now();
		for (; m.length > 0 && e - m[0] > c;) m.shift();
		return m.length >= s ? !1 : (m.push(e), !0);
	}, ne = () => {
		g === null && !ee && u && p.length !== 0 && (g = setTimeout(() => {
			g = null, re(!1);
		}, o));
	}, re = async (t = !1) => {
		if (!u || _ || p.length === 0) return;
		let n = p.splice(0, a), r = JSON.stringify({ events: n });
		if (t && typeof navigator < "u" && typeof navigator.sendBeacon == "function") try {
			let e = new Blob([r], { type: "application/json" });
			navigator.sendBeacon(u, e);
			return;
		} catch {}
		if (d) {
			_ = !0;
			try {
				let t = {
					"Content-Type": "application/json",
					...e.getHeaders?.() ?? {}
				};
				await d(u, {
					method: "POST",
					headers: t,
					body: r,
					keepalive: !0
				});
			} catch {} finally {
				_ = !1, p.length > 0 && !ee && ne();
			}
		}
	}, y = (e, a, o = {}) => {
		let s = z[e];
		if (s < z[n] && s < z[r]) return;
		let c = us(String(a ?? "")).slice(0, ss), d = o.stack ? us(String(o.stack)).slice(0, cs) : void 0, m = {
			id: `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 8)}`,
			ts: (/* @__PURE__ */ new Date()).toISOString(),
			level: e,
			origin: "frontend",
			source: us(o.source ?? t).slice(0, 120),
			message: c,
			...d ? { stack: d } : {},
			...o.trace_id ? { trace_id: o.trace_id.slice(0, 64) } : {},
			...o.error_type ? { error_type: o.error_type.slice(0, 120) } : {},
			...o.component ? { component: o.component.slice(0, 120) } : {}
		};
		if (s >= z[n]) {
			if (f.push(m), f.length > i && f.splice(0, f.length - i), l && typeof console < "u") {
				let t = `[${m.level.toUpperCase()}] [${m.source}]`;
				e === "error" || e === "critical" ? console.error(t, m.message) : e === "warning" ? console.warn(t, m.message) : e === "debug" ? console.debug(t, m.message) : console.info(t, m.message);
			}
			te();
		}
		u && s >= z[r] && v() && (p.push(m), e === "critical" || e === "error" ? re(!1) : ne());
	}, ie = () => {
		re(!0);
	};
	return typeof window < "u" && window.addEventListener("pagehide", ie), {
		debug: (e, t) => y("debug", e, t),
		info: (e, t) => y("info", e, t),
		warning: (e, t) => y("warning", e, t),
		error: (e, t) => y("error", e, t),
		critical: (e, t) => y("critical", e, t),
		setLevel: (e) => {
			n = e;
		},
		setForwardLevel: (e) => {
			r = e;
		},
		getEntries: () => f.slice(),
		subscribe: (e) => (h.add(e), () => {
			h.delete(e);
		}),
		clear: () => {
			f.length = 0, te();
		},
		flush: re,
		dispose: () => {
			ee = !0, g !== null && (clearTimeout(g), g = null), typeof window < "u" && window.removeEventListener("pagehide", ie), h.clear();
		}
	};
}
function tc(e, t = {}) {
	if (typeof window > "u") return () => void 0;
	let n = (t) => {
		let n = t.error;
		e.error(t.message || n?.message || "Uncaught window error", {
			source: "window.onerror",
			error_type: n?.name ?? "Error",
			stack: n?.stack ?? (t.filename ? `${t.filename}:${t.lineno}:${t.colno}` : void 0)
		});
	}, r = (t) => {
		let n = t.reason, r = n instanceof Error ? n.message : String(n ?? "Unhandled promise rejection");
		e.error(r, {
			source: "unhandledrejection",
			error_type: n instanceof Error ? n.name : "UnhandledRejection",
			stack: n instanceof Error ? n.stack : void 0
		});
	};
	window.addEventListener("error", n), window.addEventListener("unhandledrejection", r);
	let i = null;
	if (t.interceptFetch && typeof window.fetch == "function") {
		let n = window.fetch.bind(window), r = t.ignoreUrlSubstring ?? "/logs/client";
		window.fetch = async (t, i) => {
			let a = typeof t == "string" ? t : t instanceof URL ? t.toString() : t.url;
			if (a.includes(r)) return n(t, i);
			try {
				let r = await n(t, i);
				return r.status >= 500 && e.warning(`HTTP ${r.status} ${ds(a)}`, {
					source: "fetch",
					trace_id: r.headers.get("X-Request-ID") ?? void 0
				}), r;
			} catch (t) {
				throw e.error(`Network error fetching ${ds(a)}: ${t instanceof Error ? t.message : String(t)}`, {
					source: "fetch",
					error_type: t instanceof Error ? t.name : "NetworkError"
				}), t;
			}
		}, i = () => {
			window.fetch = n;
		};
	}
	return () => {
		window.removeEventListener("error", n), window.removeEventListener("unhandledrejection", r), i?.();
	};
}
// src/palette-extractor.ts
var nc = "#fa233b", B = {
	dominant: "#fa233b",
	vibrant: "#ff375f",
	muted: "#3b1420",
	onDominant: "#f8fafc",
	onVibrant: "#f8fafc",
	background: "#12060a",
	oklch: {
		dominant: {
			l: .61,
			c: .23,
			h: 18
		},
		vibrant: {
			l: .66,
			c: .23,
			h: 14
		},
		muted: {
			l: .23,
			c: .07,
			h: 12
		}
	}
}, rc = 48, V = /* @__PURE__ */ new Map();
function H(e) {
	let t = e / 255;
	return t <= .04045 ? t / 12.92 : ((t + .055) / 1.055) ** 2.4;
}
function ic(e, t, n) {
	let r = H(e), i = H(t), a = H(n), o = Math.cbrt(.4122214708 * r + .5363325363 * i + .0514459929 * a), s = Math.cbrt(.2119034982 * r + .6806995451 * i + .1073969566 * a), c = Math.cbrt(.0883024619 * r + .2817188376 * i + .6299787005 * a), l = .2104542553 * o + .793617785 * s - .0040720468 * c, u = 1.9779984951 * o - 2.428592205 * s + .4505937099 * c, d = .0259040371 * o + .7827717662 * s - .808675766 * c, f = Math.sqrt(u * u + d * d), p = (Math.atan2(d, u) * 180 / Math.PI + 360) % 360;
	return {
		l: Number(l.toFixed(3)),
		c: Number(f.toFixed(3)),
		h: Number(p.toFixed(1))
	};
}
function ac(e, t, n) {
	let r = (e) => Math.max(0, Math.min(255, Math.round(e)));
	return `#${r(e).toString(16).padStart(2, "0")}${r(t).toString(16).padStart(2, "0")}${r(n).toString(16).padStart(2, "0")}`;
}
function oc(e, t, n) {
	return .2126 * H(e) + .7152 * H(t) + .0722 * H(n);
}
function sc(e, t, n) {
	let r = oc(e, t, n);
	return 1.05 / (r + .05) >= (r + .05) / .055 ? "#f8fafc" : "#090a0d";
}
function cc(e, t) {
	if (V.has(e) && V.delete(e), V.set(e, t), V.size > rc) {
		let e = V.keys().next().value;
		e !== void 0 && V.delete(e);
	}
	return t;
}
function lc(e, t) {
	if (t && V.has(t)) return cc(t, V.get(t));
	let n = /* @__PURE__ */ new Map();
	for (let t = 0; t < e.length; t += 16) {
		if ((e[t + 3] ?? 255) < 180) continue;
		let r = e[t] ?? 0, i = e[t + 1] ?? 0, a = e[t + 2] ?? 0, o = Math.max(r, i, a), s = o === 0 ? 0 : (o - Math.min(r, i, a)) / o, c = r >> 5 << 6 | i >> 5 << 3 | a >> 5, l = n.get(c) ?? {
			r: 0,
			g: 0,
			b: 0,
			count: 0,
			satSum: 0
		};
		l.r += r, l.g += i, l.b += a, l.count += 1, l.satSum += s, n.set(c, l);
	}
	if (n.size === 0) return B;
	let r = [...n.values()].sort((e, t) => t.count - e.count)[0], i = r.r / r.count, a = r.g / r.count, o = r.b / r.count, s = [...n.values()].sort((e, t) => t.satSum / t.count * Math.log2(t.count + 1) - e.satSum / e.count * Math.log2(e.count + 1))[0] ?? r, c = s.r / s.count, l = s.g / s.count, u = s.b / s.count, d = i * .35, f = a * .35, p = o * .35, m = {
		dominant: ac(i, a, o),
		vibrant: ac(c, l, u),
		muted: ac(d, f, p),
		onDominant: sc(i, a, o),
		onVibrant: sc(c, l, u),
		background: ac(i * .14, a * .14, o * .18),
		oklch: {
			dominant: ic(i, a, o),
			vibrant: ic(c, l, u),
			muted: ic(d, f, p)
		}
	};
	return t ? cc(t, m) : m;
}
async function uc(e) {
	return e ? V.has(e) ? cc(e, V.get(e)) : typeof document > "u" || typeof Image > "u" ? B : new Promise((t) => {
		let n = new Image();
		n.crossOrigin = "anonymous", n.onload = () => {
			try {
				let r = document.createElement("canvas");
				r.width = 32, r.height = 32;
				let i = r.getContext("2d");
				if (!i) {
					t(B);
					return;
				}
				i.drawImage(n, 0, 0, 32, 32);
				let { data: a } = i.getImageData(0, 0, 32, 32);
				t(lc(a, e));
			} catch {
				t(B);
			}
		}, n.onerror = () => t(B), n.src = e;
	}) : B;
}
var dc = uc;
function el() {
	V.clear();
}
// src/ambient-ribbon.ts
function tl(e) {
	let t = e.trim().replace("#", "");
	return t.length === 6 ? [
		Number.parseInt(t.slice(0, 2), 16) || 0,
		Number.parseInt(t.slice(2, 4), 16) || 0,
		Number.parseInt(t.slice(4, 6), 16) || 0
	] : [
		59,
		130,
		246
	];
}
function nl(e, t, n) {
	let r = Math.max(0, Math.min(1, n));
	if (!t.startsWith("#") || !e.startsWith("#")) return r < .5 ? e : t;
	let i = tl(e), a = tl(t);
	return `rgb(${Math.round(i[0] + (a[0] - i[0]) * r)}, ${Math.round(i[1] + (a[1] - i[1]) * r)}, ${Math.round(i[2] + (a[2] - i[2]) * r)})`;
}
function rl(e, t, n) {
	return !t || n <= 0 ? e : n >= 1 ? t : [
		nl(e[0], t[0], n),
		nl(e[1], t[1], n),
		nl(e[2], t[2], n)
	];
}
var il = class {
	constructor(e, t) {
		this.rafId = null, this.phase = 0, this.canvas = e, this.ctx = e.getContext("2d"), this.opts = {
			fromColors: t.fromColors,
			toColors: t.toColors ?? t.fromColors,
			crossfadeProgress: t.crossfadeProgress ?? 0,
			resolutionScale: t.resolutionScale ?? .35,
			speed: t.speed ?? .008,
			paused: t.paused ?? !1
		}, this.resize();
	}
	update(e) {
		Object.assign(this.opts, e), e.resolutionScale !== void 0 && this.resize(), this.opts.paused && this.renderFrame();
	}
	resize() {
		let e = Math.max(.15, Math.min(1, this.opts.resolutionScale)), t = Math.max(64, Math.floor((this.canvas.clientWidth || 640) * e)), n = Math.max(64, Math.floor((this.canvas.clientHeight || 360) * e));
		(this.canvas.width !== t || this.canvas.height !== n) && (this.canvas.width = t, this.canvas.height = n);
	}
	renderFrame() {
		let e = this.ctx;
		if (!e) return;
		let { width: t, height: n } = this.canvas, [r, i, a] = rl(this.opts.fromColors, this.opts.toColors, this.opts.crossfadeProgress);
		e.clearRect(0, 0, t, n);
		let o = (r, i, a, o, s) => {
			let c = e.createRadialGradient(r, i, 0, r, i, a);
			c.addColorStop(0, o), c.addColorStop(1, "rgba(0,0,0,0)"), e.globalAlpha = s, e.fillStyle = c, e.fillRect(0, 0, t, n);
		};
		o(t * (.28 + Math.sin(this.phase) * .14), n * (.3 + Math.cos(this.phase * .8) * .14), Math.max(t, n) * .65, r, .34), o(t * (.72 + Math.cos(this.phase * .9) * .12), n * (.45 + Math.sin(this.phase * .7) * .15), Math.max(t, n) * .6, i, .28), o(t * (.5 + Math.sin(this.phase * .5) * .18), n * (.8 + Math.cos(this.phase * .6) * .1), Math.max(t, n) * .55, a, .24), e.globalAlpha = 1;
	}
	start() {
		if (this.rafId !== null || this.opts.paused) {
			this.renderFrame();
			return;
		}
		let e = () => {
			this.phase += this.opts.speed, this.renderFrame(), this.rafId = requestAnimationFrame(e);
		};
		this.rafId = requestAnimationFrame(e);
	}
	stop() {
		this.rafId !== null && (cancelAnimationFrame(this.rafId), this.rafId = null);
	}
}, al = 3, ol = /* @__PURE__ */ new Set([
	6,
	7,
	8,
	9,
	16,
	17,
	18,
	19
]), sl = /* @__PURE__ */ new Set([
	"camera_alert",
	"live_appliance",
	"weather_warning",
	"fleet_critical"
]);
function cl(e, t = !0) {
	if (!t) return e;
	let n = (e.topic ?? "").toLowerCase();
	if (!(n === "comms" || n === "messaging" || n === "chat" || e.badge.toLowerCase().includes("chat"))) return e;
	let r = Math.max(1, e.occurrence_count ?? 1), i = e.privacy_redacted_summary?.trim() || (r === 1 ? "1 new message" : `${r} new messages`);
	return {
		...e,
		subtitle: i
	};
}
function ll(e) {
	return e.triage_tier === "urgent" || e.triage_tier === "critical" || sl.has(e.kind) && e.triage_tier !== "silent";
}
function ul(e, t) {
	return Math.max(5, Math.min(300, e)) * 1e3 * (t && ll(t) ? 2 : 1);
}
function dl(e, t, n) {
	let r = e.triage_tier === "critical" ? 100 : e.triage_tier === "urgent" ? 85 : e.triage_tier === "normal" ? 55 : e.triage_tier === "ambient" || e.triage_tier === "digest" ? 35 : 15;
	switch (e.kind) {
		case "camera_alert":
			r += 40;
			break;
		case "fleet_critical":
			r += 35;
			break;
		case "weather_warning":
			r += 30;
			break;
		case "live_appliance":
			r += 28;
			break;
		case "commute":
			r += ol.has(n) ? 25 : 6;
			break;
		case "calendar":
			r += 14;
			break;
		case "ai_briefing":
			r += 12;
			break;
		case "media_pick":
			r += 8;
			break;
		case "news":
			r += 4;
			break;
		default: r += 10;
	}
	if (e.created_at_ms && (e.kind === "news" || e.kind === "ai_briefing" || e.kind === "media_pick" || e.kind === "notification")) {
		let n = Math.max(0, (t - e.created_at_ms) / 36e5);
		r -= Math.min(22, n * 1.8);
	}
	return r;
}
function eu(e, t) {
	switch (e.kind) {
		case "notification":
		case "camera_alert": return t.show_notifications ?? !0;
		case "live_appliance": return t.show_appliances ?? !0;
		case "ai_briefing": return t.show_ai_briefing ?? !0;
		case "commute": return t.show_transit ?? !0;
		case "calendar": return t.show_calendar ?? !0;
		case "news": return t.show_news ?? !0;
		case "media_pick": return t.show_media_picks ?? !0;
		case "weather_warning": return !0;
		case "fleet_critical": return e.triage_tier === "critical";
	}
}
function tu(e) {
	let t = e.toggles ?? {}, n = e.nowMs ?? Date.now(), r = e.localHour ?? new Date(n).getHours(), i = t.living_room_chat_privacy ?? !0, a = /* @__PURE__ */ new Set(), o = e.items.map((e) => cl(e, i)).filter((e) => !!e.title?.trim() && eu(e, t)).filter((e) => {
		let t = `${e.kind}:${e.title.trim().toLowerCase()}`;
		return !a.has(t) && (a.add(t), !0);
	}).map((e) => ({
		item: {
			...e,
			dwell_multiplier: ll(e) ? 2 : 1
		},
		score: dl(e, n, r)
	})).sort((e, t) => t.score - e.score).map((e) => e.item), s = o.find((e) => ll(e)) ?? null, c = s ? o.filter((e) => e.id !== s.id) : o, l = c.length > 0 ? ((e.rotationIndex ?? 0) % c.length + c.length) % c.length : 0, u = s ?? c[l] ?? null, d = s && c.length > 0 ? c[l] : null, f = [];
	for (let t of e.statusPills ?? []) {
		let e = t.trim();
		e && !f.includes(e) && f.push(e);
	}
	let p = (e.fleetPill ?? "").trim();
	return (t.show_fleet_pill ?? !0) && p && !f.includes(p) && f.push(p), {
		primary_card: u,
		secondary_card: d,
		rotating_items: c,
		all_items: o,
		status_pills: f.slice(0, 3),
		has_pinned_alert: !!s
	};
}
// src/spoiler-veil.ts
var nu = class {
	constructor(e, t = {}) {
		this.particles = [], this.rafId = null, this.idleTimer = null, this.veiled = !0, this.rippleAlpha = 0, this.canvas = e, this.ctx = e.getContext("2d"), this.autoReveilMs = t.autoReveilMs ?? 15e3, this.color = t.color ?? "rgba(180, 198, 224, 0.78)", this.onStateChange = t.onStateChange;
		let n = t.particleCount ?? 72, r = Math.max(120, e.clientWidth || 240), i = Math.max(28, e.clientHeight || 36);
		e.width = r, e.height = i, this.particles = Array.from({ length: n }, () => ({
			x: Math.random() * r,
			y: Math.random() * i,
			vx: (Math.random() - .5) * .65,
			vy: (Math.random() - .5) * .35,
			r: .9 + Math.random() * 1.4,
			alpha: .35 + Math.random() * .55
		})), this.handleWindowBlur = () => this.veil(), typeof window < "u" && window.addEventListener("blur", this.handleWindowBlur);
	}
	isVeiled() {
		return this.veiled;
	}
	reveal() {
		this.veiled && (this.veiled = !1, this.rippleAlpha = 1, this.onStateChange?.(!1), this.scheduleReveil());
	}
	veil() {
		this.idleTimer !== null && (clearTimeout(this.idleTimer), this.idleTimer = null), this.veiled || (this.veiled = !0, this.rippleAlpha = 0, this.onStateChange?.(!0));
	}
	scheduleReveil() {
		this.idleTimer !== null && clearTimeout(this.idleTimer), this.autoReveilMs > 0 && (this.idleTimer = setTimeout(() => this.veil(), this.autoReveilMs));
	}
	start() {
		if (this.rafId !== null || !this.ctx) return;
		let e = () => {
			let t = this.ctx;
			if (!t) return;
			let { width: n, height: r } = this.canvas;
			if (t.clearRect(0, 0, n, r), this.veiled || this.rippleAlpha > .02) {
				this.veiled || (this.rippleAlpha *= .86);
				let e = this.veiled ? 1 : this.rippleAlpha;
				t.fillStyle = this.color;
				for (let i of this.particles) i.x += i.vx * (this.veiled ? 1 : 3.2), i.y += i.vy * (this.veiled ? 1 : 2.6), i.x < 0 && (i.x = n), i.x > n && (i.x = 0), i.y < 0 && (i.y = r), i.y > r && (i.y = 0), t.globalAlpha = i.alpha * e, t.beginPath(), t.arc(i.x, i.y, i.r, 0, Math.PI * 2), t.fill();
				t.globalAlpha = 1;
			}
			this.rafId = requestAnimationFrame(e);
		};
		this.rafId = requestAnimationFrame(e);
	}
	destroy() {
		this.rafId !== null && cancelAnimationFrame(this.rafId), this.rafId = null, this.idleTimer !== null && clearTimeout(this.idleTimer), this.idleTimer = null, typeof window < "u" && window.removeEventListener("blur", this.handleWindowBlur);
	}
}, ru = "11.1.0", iu = {
	light: {
		bg: "oklch(0.985 0 0)",
		surface: "oklch(1 0 0)",
		"surface-2": "oklch(0.967 0.002 286)",
		"surface-3": "oklch(0.920 0.004 286)",
		overlay: "oklch(0.141 0.005 286 / 0.48)",
		text: "oklch(0.141 0.005 286)",
		"text-muted": "oklch(0.442 0.015 286)",
		"text-subtle": "oklch(0.505 0.014 286)",
		border: "oklch(0.141 0.005 286 / 0.08)",
		"border-strong": "oklch(0.141 0.005 286 / 0.46)",
		ok: "oklch(0.46 0.14 150)",
		"ok-soft": "oklch(0.46 0.14 150 / 0.12)",
		"on-ok": "oklch(0.99 0 0)",
		warn: "oklch(0.52 0.15 70)",
		"warn-soft": "oklch(0.52 0.15 70 / 0.12)",
		"on-warn": "oklch(0.99 0 0)",
		err: "oklch(0.50 0.19 25)",
		"err-soft": "oklch(0.50 0.19 25 / 0.12)",
		"on-err": "oklch(0.99 0 0)",
		info: "oklch(0.48 0.15 245)",
		"info-soft": "oklch(0.48 0.15 245 / 0.12)",
		"on-info": "oklch(0.99 0 0)",
		success: "oklch(0.46 0.14 150)",
		warning: "oklch(0.52 0.15 70)",
		danger: "oklch(0.50 0.19 25)",
		"glass-bg": "oklch(1 0 0 / 0.80)",
		"glass-elevated": "oklch(1 0 0 / 0.94)",
		"glass-surface-1": "oklch(0.99 0.004 250 / 0.62)",
		"glass-surface-2": "oklch(1 0 0 / 0.78)",
		"glass-surface-3": "oklch(1 0 0 / 0.92)",
		"glass-border": "oklch(0.205 0.025 258 / 0.11)",
		"glass-border-strong": "oklch(0.205 0.025 258 / 0.20)",
		"glass-highlight": "oklch(1 0 0 / 0.80)",
		"glass-specular": "oklch(1 0 0 / 0.92)"
	},
	dark: {
		bg: "oklch(0.141 0.005 286)",
		surface: "oklch(0.178 0.006 286)",
		"surface-2": "oklch(0.210 0.006 286)",
		"surface-3": "oklch(0.256 0.008 286)",
		overlay: "oklch(0 0 0 / 0.72)",
		text: "oklch(0.985 0 0)",
		"text-muted": "oklch(0.712 0.012 286)",
		"text-subtle": "oklch(0.640 0.012 286)",
		border: "oklch(1 0 0 / 0.08)",
		"border-strong": "oklch(1 0 0 / 0.38)",
		ok: "oklch(0.72 0.16 150)",
		"ok-soft": "oklch(0.72 0.16 150 / 0.16)",
		"on-ok": "oklch(0.12 0.015 150)",
		warn: "oklch(0.79 0.16 75)",
		"warn-soft": "oklch(0.79 0.16 75 / 0.16)",
		"on-warn": "oklch(0.14 0.02 75)",
		err: "oklch(0.68 0.19 25)",
		"err-soft": "oklch(0.68 0.19 25 / 0.16)",
		"on-err": "oklch(0.12 0.02 25)",
		info: "oklch(0.72 0.14 240)",
		"info-soft": "oklch(0.72 0.14 240 / 0.16)",
		"on-info": "oklch(0.12 0.02 240)",
		success: "oklch(0.72 0.16 150)",
		warning: "oklch(0.79 0.16 75)",
		danger: "oklch(0.68 0.19 25)",
		"glass-bg": "oklch(0.19 0.018 255 / 0.74)",
		"glass-elevated": "oklch(0.22 0.020 255 / 0.88)",
		"glass-surface-1": "oklch(1 0 0 / 0.045)",
		"glass-surface-2": "oklch(1 0 0 / 0.075)",
		"glass-surface-3": "oklch(0.19 0.018 255 / 0.82)",
		"glass-border": "oklch(1 0 0 / 0.11)",
		"glass-border-strong": "oklch(1 0 0 / 0.18)",
		"glass-highlight": "oklch(1 0 0 / 0.09)",
		"glass-specular": "oklch(1 0 0 / 0.22)"
	},
	oled: {
		bg: "oklch(0 0 0)",
		surface: "oklch(0.115 0.008 265)",
		"surface-2": "oklch(0.16 0.010 265)",
		"surface-3": "oklch(0.21 0.012 265)",
		overlay: "oklch(0 0 0 / 0.78)",
		text: "oklch(0.975 0.005 250)",
		"text-muted": "oklch(0.73 0.020 255)",
		"text-subtle": "oklch(0.60 0.018 255)",
		border: "oklch(1 0 0 / 0.13)",
		"border-strong": "oklch(0.55 0.020 255)",
		ok: "oklch(0.72 0.16 150)",
		"ok-soft": "oklch(0.72 0.16 150 / 0.16)",
		"on-ok": "oklch(0.12 0.015 150)",
		warn: "oklch(0.79 0.16 75)",
		"warn-soft": "oklch(0.79 0.16 75 / 0.16)",
		"on-warn": "oklch(0.14 0.02 75)",
		err: "oklch(0.68 0.19 25)",
		"err-soft": "oklch(0.68 0.19 25 / 0.16)",
		"on-err": "oklch(0.12 0.02 25)",
		info: "oklch(0.72 0.14 240)",
		"info-soft": "oklch(0.72 0.14 240 / 0.16)",
		"on-info": "oklch(0.12 0.02 240)",
		success: "oklch(0.72 0.16 150)",
		warning: "oklch(0.79 0.16 75)",
		danger: "oklch(0.68 0.19 25)",
		"glass-bg": "oklch(0.115 0.008 265 / 0.84)",
		"glass-elevated": "oklch(0.16 0.010 265 / 0.92)",
		"glass-surface-1": "oklch(1 0 0 / 0.035)",
		"glass-surface-2": "oklch(1 0 0 / 0.06)",
		"glass-surface-3": "oklch(0.09 0.006 265 / 0.90)",
		"glass-border": "oklch(1 0 0 / 0.13)",
		"glass-border-strong": "oklch(1 0 0 / 0.22)",
		"glass-highlight": "oklch(1 0 0 / 0.10)",
		"glass-specular": "oklch(1 0 0 / 0.26)"
	}
}, au = {
	app: {
		l: .58,
		c: .17,
		h: 265,
		accent: "oklch(0.58 0.17 265)",
		onAccent: "oklch(0.08 0.01 265)",
		accentTextLight: "oklch(0.42 0.17 265)",
		accentTextDark: "oklch(0.76 0.13 265)",
		focusRingLight: "oklch(0.46 0.17 265)",
		focusRingDark: "oklch(0.72 0.15 265)"
	},
	ha: {
		l: .6,
		c: .15,
		h: 240,
		accent: "oklch(0.60 0.15 240)",
		onAccent: "oklch(0.08 0.01 240)",
		accentTextLight: "oklch(0.44 0.15 240)",
		accentTextDark: "oklch(0.76 0.13 240)",
		focusRingLight: "oklch(0.48 0.15 240)",
		focusRingDark: "oklch(0.72 0.14 240)"
	},
	jellyfin: {
		l: .55,
		c: .2,
		h: 300,
		accent: "oklch(0.55 0.20 300)",
		onAccent: "oklch(0.99 0.005 300)",
		accentTextLight: "oklch(0.42 0.19 300)",
		accentTextDark: "oklch(0.76 0.15 300)",
		focusRingLight: "oklch(0.46 0.19 300)",
		focusRingDark: "oklch(0.72 0.16 300)"
	},
	infra: {
		l: .6,
		c: .11,
		h: 190,
		accent: "oklch(0.60 0.11 190)",
		onAccent: "oklch(0.08 0.01 190)",
		accentTextLight: "oklch(0.44 0.11 190)",
		accentTextDark: "oklch(0.78 0.11 190)",
		focusRingLight: "oklch(0.48 0.11 190)",
		focusRingDark: "oklch(0.72 0.11 190)"
	},
	nexscore: {
		l: .62,
		c: .17,
		h: 150,
		accent: "oklch(0.62 0.17 150)",
		onAccent: "oklch(0.08 0.01 150)",
		accentTextLight: "oklch(0.43 0.15 150)",
		accentTextDark: "oklch(0.78 0.15 150)",
		focusRingLight: "oklch(0.48 0.15 150)",
		focusRingDark: "oklch(0.74 0.15 150)"
	},
	switchcraft: {
		l: .6,
		c: .18,
		h: 30,
		accent: "oklch(0.60 0.18 30)",
		onAccent: "oklch(0.08 0.01 30)",
		accentTextLight: "oklch(0.44 0.16 30)",
		accentTextDark: "oklch(0.76 0.15 30)",
		focusRingLight: "oklch(0.48 0.16 30)",
		focusRingDark: "oklch(0.72 0.15 30)"
	}
}, ou = {
	"indigo-emerald": {
		l: .56,
		c: .205,
		h: 277,
		accent: "oklch(0.56 0.205 277)",
		onAccent: "oklch(0.99 0.005 277)",
		accentTextLight: "oklch(0.45 0.20 277)",
		accentTextDark: "oklch(0.76 0.14 277)",
		focusRingLight: "oklch(0.50 0.20 277)",
		focusRingDark: "oklch(0.72 0.16 277)",
		secondary: "oklch(0.696 0.149 162)",
		secondarySoft: "oklch(0.696 0.149 162 / 0.14)"
	},
	"navy-cyan": {
		l: .78,
		c: .155,
		h: 215,
		accent: "oklch(0.78 0.155 215)",
		onAccent: "oklch(0.14 0.03 255)",
		accentTextLight: "oklch(0.46 0.14 220)",
		accentTextDark: "oklch(0.80 0.14 215)",
		focusRingLight: "oklch(0.50 0.14 220)",
		focusRingDark: "oklch(0.76 0.14 215)",
		secondary: "oklch(0.50 0.21 305)",
		secondarySoft: "oklch(0.50 0.21 305 / 0.16)",
		darkSurfaces: {
			bg: "oklch(0.16 0.055 268)",
			surface: "oklch(0.21 0.06 268)",
			"surface-2": "oklch(0.26 0.065 268)",
			"surface-3": "oklch(0.31 0.07 268)"
		}
	},
	fintech: {
		l: .62,
		c: .17,
		h: 155,
		accent: "oklch(0.62 0.17 155)",
		onAccent: "oklch(0.10 0.02 155)",
		accentTextLight: "oklch(0.43 0.15 155)",
		accentTextDark: "oklch(0.78 0.14 155)",
		focusRingLight: "oklch(0.48 0.15 155)",
		focusRingDark: "oklch(0.74 0.14 155)",
		secondary: "oklch(0.60 0.15 240)"
	},
	media: {
		l: .55,
		c: .2,
		h: 300,
		accent: "oklch(0.55 0.20 300)",
		onAccent: "oklch(0.99 0.005 300)",
		accentTextLight: "oklch(0.42 0.19 300)",
		accentTextDark: "oklch(0.76 0.15 300)",
		focusRingLight: "oklch(0.46 0.19 300)",
		focusRingDark: "oklch(0.72 0.16 300)",
		secondary: "oklch(0.60 0.15 240)"
	},
	infra: {
		l: .6,
		c: .11,
		h: 190,
		accent: "oklch(0.60 0.11 190)",
		onAccent: "oklch(0.08 0.01 190)",
		accentTextLight: "oklch(0.44 0.11 190)",
		accentTextDark: "oklch(0.78 0.11 190)",
		focusRingLight: "oklch(0.48 0.11 190)",
		focusRingDark: "oklch(0.72 0.11 190)",
		secondary: "oklch(0.62 0.17 150)"
	},
	coral: {
		l: .6,
		c: .21,
		h: 15,
		accent: "oklch(0.60 0.21 15)",
		onAccent: "oklch(0.08 0.01 15)",
		accentTextLight: "oklch(0.45 0.19 15)",
		accentTextDark: "oklch(0.76 0.15 15)",
		focusRingLight: "oklch(0.48 0.19 15)",
		focusRingDark: "oklch(0.72 0.16 15)",
		secondary: "oklch(0.62 0.15 245)"
	}
}, su = {
	mesh1: "oklch(0.62 0.22 18 / 0.30)",
	mesh2: "oklch(0.55 0.20 310 / 0.24)",
	mesh3: "oklch(0.60 0.16 245 / 0.20)"
}, cu = {
	ULTRA_LENS: {
		scale: .33,
		thinDp: 56,
		largeDp: 200,
		blurMin: 3.5,
		blurMax: 14,
		tintAlphaMin: .42,
		tintAlphaMax: .6,
		rimDp: .75,
		rimAlpha: .9,
		pressBulge: .35
	},
	FROST_BLUR: {
		downscaleLarge: 4,
		downscaleMedium: 2,
		downscaleLow: 2
	},
	TV_TONAL_GLASS: {
		washPx: 128,
		washAlpha: .32,
		scrimAlpha: .6
	},
	OLED_ZERO_BLUR: {
		surface: "#000000",
		governorMs: 18
	},
	tier3Agsl: {
		alias: "ULTRA_LENS",
		blur: "14px",
		saturate: "180%",
		alphaMin: .42,
		alphaMax: .6,
		resolutionScale: .33,
		rimDp: .75,
		rimAlpha: .9,
		pressBulge: .35
	},
	tier2Blur: {
		alias: "FROST_BLUR",
		blur: "28px",
		saturate: "170%",
		downscaleLarge: 4,
		downscaleMedium: 2,
		downscaleLow: 2
	},
	tier1TranslucentGradient: {
		alias: "TV_TONAL_GLASS",
		blur: "0px",
		washPx: 128,
		washAlpha: .32,
		scrimAlpha: .6
	},
	tier0OledPure: {
		alias: "OLED_ZERO_BLUR",
		blur: "0px",
		surface: "#000000",
		governorMs: 18
	}
}, lu = {
	xs: 120,
	fast: 160,
	s: 180,
	base: 240,
	m: 260,
	morph: 320,
	previewFade: 220,
	slow: 360,
	l: 420
}, uu = {
	standard: [
		.2,
		0,
		0,
		1
	],
	emphasized: [
		.22,
		1,
		.36,
		1
	],
	spring: [
		.34,
		1.56,
		.64,
		1
	],
	"spring-snappy": [
		.2,
		1.15,
		.3,
		1
	],
	"spring-fluid": [
		.22,
		1,
		.36,
		1
	],
	"spring-bouncy": [
		.34,
		1.56,
		.64,
		1
	],
	nonlinear: [
		.8,
		0,
		.2,
		1
	],
	menu: [
		.2,
		.8,
		.2,
		1
	]
}, du = {
	standard: "cubic-bezier(0.2, 0, 0, 1)",
	emphasized: "cubic-bezier(0.22, 1, 0.36, 1)",
	spring: "cubic-bezier(0.34, 1.56, 0.64, 1)",
	"spring-snappy": "cubic-bezier(0.2, 1.15, 0.3, 1)",
	"spring-fluid": "cubic-bezier(0.22, 1, 0.36, 1)",
	"spring-bouncy": "cubic-bezier(0.34, 1.56, 0.64, 1)",
	nonlinear: "cubic-bezier(0.8, 0, 0.2, 1)",
	menu: "cubic-bezier(0.2, 0.8, 0.2, 1)"
}, ed = {
	snappy: {
		cssVar: "--faserf-spring-snappy",
		linear: "linear(0, 0.0085 1.7%, 0.0318 3.3%, 0.1101 6.7%, 0.5267 19.2%, 0.7155 25.8%, 0.8516 32.5%, 0.9387 39.2%, 0.9921 46.7%, 1.0096 51.7%, 1.0177 56.7%, 1.019 65.8%, 1)",
		durationMs: 356
	},
	fluid: {
		cssVar: "--faserf-spring-fluid",
		linear: "linear(0, 0.0194 2.5%, 0.0901 5.8%, 0.5185 19.2%, 0.6956 25.8%, 0.8229 32.5%, 0.9062 39.2%, 0.9407 43.3%, 0.965 47.5%, 0.9841 52.5%, 0.9967 58.3%, 1.005 71.7%, 1)",
		durationMs: 468
	},
	bouncy: {
		cssVar: "--faserf-spring-bouncy",
		linear: "linear(0, 0.0279 2.5%, 0.1319 5.8%, 0.6487 16.7%, 0.8779 22.5%, 1.0082 27.5%, 1.08 32.5%, 1.104 36.7%, 1.1031 41.7%, 1.0181 60%, 0.993 70%, 0.9889 80%, 1)",
		durationMs: 484
	},
	playerSheet: {
		cssVar: "--faserf-spring-player-sheet",
		linear: "linear(0, 0.0209 2.5%, 0.0726 5%, 0.4553 17.5%, 0.627 24.2%, 0.7536 30.8%, 0.85 38.3%, 0.8937 43.3%, 0.9252 48.3%, 0.9509 54.2%, 0.968 60%, 0.9896 75%, 1)",
		durationMs: 630
	},
	tabPill: {
		cssVar: "--faserf-spring-tab-pill",
		linear: "linear(0, 0.0076 1.7%, 0.0285 3.3%, 0.1005 6.7%, 0.5608 20.8%, 0.7464 27.5%, 0.8811 34.2%, 0.9673 40.8%, 0.995 44.2%, 1.0183 48.3%, 1.0316 52.5%, 1.038 57.5%, 1.0356 65%, 1)",
		durationMs: 426
	},
	spatialSnappy: {
		cssVar: "--faserf-spring-spatial-snappy",
		linear: "linear(0, 0.0034 0.8%, 0.0284 2.5%, 0.1332 5.8%, 0.6399 16.7%, 0.8329 21.7%, 0.9672 26.7%, 1.0452 31.7%, 1.0756 35.8%, 1.0831 40.8%, 1.0718 45.8%, 1.0183 60%, 0.9998 68.3%, 0.993 80%, 1)",
		durationMs: 380
	},
	spatialStandard: {
		cssVar: "--faserf-spring-spatial-standard",
		linear: "linear(0, 0.0085 1.7%, 0.0317 3.3%, 0.1099 6.7%, 0.526 19.2%, 0.7148 25.8%, 0.851 32.5%, 0.9383 39.2%, 0.9919 46.7%, 1.0095 51.7%, 1.0177 56.7%, 1.0191 65.8%, 1)",
		durationMs: 416
	},
	spatialGentle: {
		cssVar: "--faserf-spring-spatial-gentle",
		linear: "linear(0, 0.0186 2.5%, 0.0863 5.8%, 0.4997 19.2%, 0.6738 25.8%, 0.8013 32.5%, 0.8873 39.2%, 0.9241 43.3%, 0.9552 48.3%, 0.9756 53.3%, 0.99 59.2%, 1.0022 73.3%, 1)",
		durationMs: 508
	},
	pressScale: {
		cssVar: "--faserf-spring-press-scale",
		linear: "linear(0, 0.0052 0.8%, 0.0436 2.5%, 0.1547 5%, 0.694 13.3%, 0.9213 17.5%, 1.0727 21.7%, 1.1113 23.3%, 1.1478 25.8%, 1.1623 28.3%, 1.1555 31.7%, 1.1294 35%, 1.0187 45.8%, 0.9917 50%, 0.9773 54.2%, 0.9747 60.8%, 1.003 81.7%, 1)",
		durationMs: 322
	},
	transportPress: {
		cssVar: "--faserf-spring-transport-press",
		linear: "linear(0, 0.0034 0.8%, 0.0282 2.5%, 0.1329 5.8%, 0.6454 16.7%, 0.8425 21.7%, 0.9796 26.7%, 1.0587 31.7%, 1.0884 35.8%, 1.0945 40%, 1.0826 45%, 1.018 60%, 0.9977 68.3%, 0.991 79.2%, 1)",
		durationMs: 378
	},
	nextKick: {
		cssVar: "--faserf-spring-next-kick",
		linear: "linear(0, 0.0052 0.8%, 0.043 2.5%, 0.1522 5%, 0.6793 13.3%, 0.9017 17.5%, 1.0515 21.7%, 1.1285 25.8%, 1.1474 29.2%, 1.1395 32.5%, 1.0177 46.7%, 0.9943 50.8%, 0.9818 55%, 0.979 61.7%, 1.0023 83.3%, 1)",
		durationMs: 534
	},
	glyphSwap: {
		cssVar: "--faserf-spring-glyph-swap",
		linear: "linear(0, 0.0049 0.8%, 0.0411 2.5%, 0.1453 5%, 0.6958 14.2%, 0.8991 18.3%, 1.035 22.5%, 1.106 26.7%, 1.1255 30%, 1.1215 33.3%, 1.0178 48.3%, 0.9987 52.5%, 0.9867 57.5%, 0.9846 64.2%, 1.0011 85.8%, 1)",
		durationMs: 608
	},
	pauseShrink: {
		cssVar: "--faserf-spring-pause-shrink",
		linear: "linear(0, 0.008 1.7%, 0.0301 3.3%, 0.1052 6.7%, 0.5437 20%, 0.7307 26.7%, 0.866 33.3%, 0.9525 40%, 0.9807 43.3%, 1.0047 47.5%, 1.019 51.7%, 1.027 56.7%, 1.0268 65%, 1)",
		durationMs: 556
	},
	navRepulsion: {
		cssVar: "--faserf-spring-nav-repulsion",
		linear: "linear(0, 0.0415 1.7%, 0.1519 3.3%, 1.0837 12.5%, 1.2326 15%, 1.3018 17.5%, 1.3081 19.2%, 1.2885 20.8%, 0.9827 30.8%, 0.9331 33.3%, 0.9139 35%, 0.9052 36.7%, 0.9137 40%, 1.0026 49.2%, 1.019 51.7%, 1.029 55%, 1.0256 59.2%, 1.0001 67.5%, 0.9917 72.5%, 1.0025 90.8%, 1)",
		durationMs: 1036
	},
	containerMorph: {
		cssVar: "--faserf-spring-container-morph",
		linear: "linear(0, 0.0194 2.5%, 0.0905 5.8%, 0.5291 19.2%, 0.712 25.8%, 0.8289 31.7%, 0.9177 38.3%, 0.9537 42.5%, 0.9783 46.7%, 0.9965 51.7%, 1.0062 56.7%, 1.0109 68.3%, 1)",
		durationMs: 452
	},
	focusGlide: {
		cssVar: "--faserf-spring-focus-glide",
		linear: "linear(0, 0.0085 1.7%, 0.0318 3.3%, 0.1101 6.7%, 0.5267 19.2%, 0.7155 25.8%, 0.8516 32.5%, 0.9387 39.2%, 0.9921 46.7%, 1.0096 51.7%, 1.0177 56.7%, 1.019 65.8%, 1)",
		durationMs: 356
	},
	dragSettle: {
		cssVar: "--faserf-spring-drag-settle",
		linear: "linear(0, 0.0079 1.7%, 0.0297 3.3%, 0.1042 6.7%, 0.5689 20.8%, 0.7513 27.5%, 0.8682 33.3%, 0.9559 40%, 0.9844 43.3%, 1.0086 47.5%, 1.0229 51.7%, 1.0305 56.7%, 1.0294 65%, 1)",
		durationMs: 364
	},
	predictiveBack: {
		cssVar: "--faserf-spring-predictive-back",
		linear: "linear(0, 0.0071 1.7%, 0.0264 3.3%, 0.0911 6.7%, 0.485 20.8%, 0.6612 28.3%, 0.7783 35%, 0.87 42.5%, 0.9059 46.7%, 0.9379 51.7%, 0.9635 57.5%, 0.98 63.3%, 0.9976 77.5%, 1)",
		durationMs: 362
	}
}, td = {
	playerSheet: {
		type: "spring",
		stiffness: 195,
		damping: 27.93,
		dampingRatio: 1,
		mass: 1,
		durationMs: 630,
		linear: "linear(0, 0.0209 2.5%, 0.0726 5%, 0.4553 17.5%, 0.627 24.2%, 0.7536 30.8%, 0.85 38.3%, 0.8937 43.3%, 0.9252 48.3%, 0.9509 54.2%, 0.968 60%, 0.9896 75%, 1)",
		visibilityThreshold: .5,
		flingVelocityPx: 1e3,
		backdropScale: .92
	},
	tabPill: {
		type: "spring",
		stiffness: 320,
		damping: 25.76,
		dampingRatio: .72,
		mass: 1,
		durationMs: 426,
		linear: "linear(0, 0.0076 1.7%, 0.0285 3.3%, 0.1005 6.7%, 0.5608 20.8%, 0.7464 27.5%, 0.8811 34.2%, 0.9673 40.8%, 0.995 44.2%, 1.0183 48.3%, 1.0316 52.5%, 1.038 57.5%, 1.0356 65%, 1)"
	},
	spatialSnappy: {
		type: "spring",
		stiffness: 700,
		damping: 32.81,
		dampingRatio: .62,
		mass: 1,
		durationMs: 380,
		linear: "linear(0, 0.0034 0.8%, 0.0284 2.5%, 0.1332 5.8%, 0.6399 16.7%, 0.8329 21.7%, 0.9672 26.7%, 1.0452 31.7%, 1.0756 35.8%, 1.0831 40.8%, 1.0718 45.8%, 1.0183 60%, 0.9998 68.3%, 0.993 80%, 1)"
	},
	spatialStandard: {
		type: "spring",
		stiffness: 380,
		damping: 30.41,
		dampingRatio: .78,
		mass: 1,
		durationMs: 416,
		linear: "linear(0, 0.0085 1.7%, 0.0317 3.3%, 0.1099 6.7%, 0.526 19.2%, 0.7148 25.8%, 0.851 32.5%, 0.9383 39.2%, 0.9919 46.7%, 1.0095 51.7%, 1.0177 56.7%, 1.0191 65.8%, 1)"
	},
	spatialGentle: {
		type: "spring",
		stiffness: 260,
		damping: 28.38,
		dampingRatio: .88,
		mass: 1,
		durationMs: 508,
		linear: "linear(0, 0.0186 2.5%, 0.0863 5.8%, 0.4997 19.2%, 0.6738 25.8%, 0.8013 32.5%, 0.8873 39.2%, 0.9241 43.3%, 0.9552 48.3%, 0.9756 53.3%, 0.99 59.2%, 1.0022 73.3%, 1)"
	},
	pressScale: {
		type: "spring",
		stiffness: 1500,
		damping: 38.73,
		dampingRatio: .5,
		mass: 1,
		durationMs: 322,
		linear: "linear(0, 0.0052 0.8%, 0.0436 2.5%, 0.1547 5%, 0.694 13.3%, 0.9213 17.5%, 1.0727 21.7%, 1.1113 23.3%, 1.1478 25.8%, 1.1623 28.3%, 1.1555 31.7%, 1.1294 35%, 1.0187 45.8%, 0.9917 50%, 0.9773 54.2%, 0.9747 60.8%, 1.003 81.7%, 1)",
		target: .9
	},
	transportPress: {
		type: "spring",
		stiffness: 700,
		damping: 31.75,
		dampingRatio: .6,
		mass: 1,
		durationMs: 378,
		linear: "linear(0, 0.0034 0.8%, 0.0282 2.5%, 0.1329 5.8%, 0.6454 16.7%, 0.8425 21.7%, 0.9796 26.7%, 1.0587 31.7%, 1.0884 35.8%, 1.0945 40%, 1.0826 45%, 1.018 60%, 0.9977 68.3%, 0.991 79.2%, 1)",
		target: .85
	},
	nextKick: {
		type: "spring",
		stiffness: 540,
		damping: 24.17,
		dampingRatio: .52,
		mass: 1,
		durationMs: 534,
		linear: "linear(0, 0.0052 0.8%, 0.043 2.5%, 0.1522 5%, 0.6793 13.3%, 0.9017 17.5%, 1.0515 21.7%, 1.1285 25.8%, 1.1474 29.2%, 1.1395 32.5%, 1.0177 46.7%, 0.9943 50.8%, 0.9818 55%, 0.979 61.7%, 1.0023 83.3%, 1)",
		popScale: 1.1,
		kickDp: 6.5
	},
	glyphSwap: {
		type: "spring",
		stiffness: 400,
		damping: 22,
		dampingRatio: .55,
		mass: 1,
		durationMs: 608,
		linear: "linear(0, 0.0049 0.8%, 0.0411 2.5%, 0.1453 5%, 0.6958 14.2%, 0.8991 18.3%, 1.035 22.5%, 1.106 26.7%, 1.1255 30%, 1.1215 33.3%, 1.0178 48.3%, 0.9987 52.5%, 0.9867 57.5%, 0.9846 64.2%, 1.0011 85.8%, 1)",
		enterScale: .6
	},
	pauseShrink: {
		type: "spring",
		stiffness: 200,
		damping: 21.21,
		dampingRatio: .75,
		mass: 1,
		durationMs: 556,
		linear: "linear(0, 0.008 1.7%, 0.0301 3.3%, 0.1052 6.7%, 0.5437 20%, 0.7307 26.7%, 0.866 33.3%, 0.9525 40%, 0.9807 43.3%, 1.0047 47.5%, 1.019 51.7%, 1.027 56.7%, 1.0268 65%, 1)",
		target: .86
	},
	navRepulsion: {
		type: "spring",
		stiffness: 300,
		damping: 12.12,
		dampingRatio: .35,
		mass: 1,
		durationMs: 1036,
		linear: "linear(0, 0.0415 1.7%, 0.1519 3.3%, 1.0837 12.5%, 1.2326 15%, 1.3018 17.5%, 1.3081 19.2%, 1.2885 20.8%, 0.9827 30.8%, 0.9331 33.3%, 0.9139 35%, 0.9052 36.7%, 0.9137 40%, 1.0026 49.2%, 1.019 51.7%, 1.029 55%, 1.0256 59.2%, 1.0001 67.5%, 0.9917 72.5%, 1.0025 90.8%, 1)",
		longPressScale: 1.019
	},
	containerMorph: {
		type: "spring",
		stiffness: 340,
		damping: 30.24,
		dampingRatio: .82,
		mass: 1,
		durationMs: 452,
		linear: "linear(0, 0.0194 2.5%, 0.0905 5.8%, 0.5291 19.2%, 0.712 25.8%, 0.8289 31.7%, 0.9177 38.3%, 0.9537 42.5%, 0.9783 46.7%, 0.9965 51.7%, 1.0062 56.7%, 1.0109 68.3%, 1)"
	},
	focusGlide: {
		type: "spring",
		stiffness: 520,
		damping: 35.57,
		dampingRatio: .78,
		mass: 1,
		durationMs: 356,
		linear: "linear(0, 0.0085 1.7%, 0.0318 3.3%, 0.1101 6.7%, 0.5267 19.2%, 0.7155 25.8%, 0.8516 32.5%, 0.9387 39.2%, 0.9921 46.7%, 1.0096 51.7%, 1.0177 56.7%, 1.019 65.8%, 1)"
	},
	dragSettle: {
		type: "spring",
		stiffness: 460,
		damping: 31.74,
		dampingRatio: .74,
		mass: 1,
		durationMs: 364,
		linear: "linear(0, 0.0079 1.7%, 0.0297 3.3%, 0.1042 6.7%, 0.5689 20.8%, 0.7513 27.5%, 0.8682 33.3%, 0.9559 40%, 0.9844 43.3%, 1.0086 47.5%, 1.0229 51.7%, 1.0305 56.7%, 1.0294 65%, 1)"
	},
	predictiveBack: {
		type: "spring",
		stiffness: 420,
		damping: 36.89,
		dampingRatio: .9,
		mass: 1,
		durationMs: 362,
		linear: "linear(0, 0.0071 1.7%, 0.0264 3.3%, 0.0911 6.7%, 0.485 20.8%, 0.6612 28.3%, 0.7783 35%, 0.87 42.5%, 0.9059 46.7%, 0.9379 51.7%, 0.9635 57.5%, 0.98 63.3%, 0.9976 77.5%, 1)"
	}
}, nd = {
	scale: 1.06,
	ringWidthPx: 2,
	glowAlpha: .28
}, rd = {
	minContrast: 4.5,
	scrimTop: .32,
	scrimMid: .4,
	scrimBottom: .76,
	tonalSurfaceAlpha: .18
}, id = {
	perspectivePx: 1200,
	swayDurationMs: 24e3,
	driftDurationMs: 34e3,
	dimFlatThreshold: .55,
	dimRampStart: .85,
	rimAlphaDark: .14,
	rimAlphaLight: .45,
	subtle: {
		parallaxPhoneDp: 4,
		parallaxTvBgPx: 10,
		swayDeg: 1.5,
		coverTiltDeg: 2.5,
		focusTiltDeg: 1.8,
		shadowAlphaKey: .34,
		shadowAlphaAmbient: .2,
		elevationDp: 10
	},
	cinema: {
		parallaxPhoneDp: 6,
		parallaxTvBgPx: 18,
		swayDeg: 2.4,
		coverTiltDeg: 4.5,
		focusTiltDeg: 2.5,
		shadowAlphaKey: .46,
		shadowAlphaAmbient: .28,
		elevationDp: 16
	}
}, ad = {
	xs: 120,
	fast: 160,
	s: 180,
	base: 240,
	m: 260,
	slow: 360,
	l: 420
}, od = {
	standard: [
		.2,
		0,
		0,
		1
	],
	emphasized: [
		.22,
		1,
		.36,
		1
	],
	spring: [
		.34,
		1.56,
		.64,
		1
	],
	nonlinear: [
		.8,
		0,
		.2,
		1
	],
	menu: [
		.2,
		.8,
		.2,
		1
	]
};
function sd(e, t, n = 1) {
	return Number((2 * e * Math.sqrt(t * n)).toFixed(2));
}
var cd = {
	snappy: {
		type: "spring",
		stiffness: 520,
		damping: sd(.78, 520),
		mass: 1
	},
	fluid: {
		type: "spring",
		stiffness: 320,
		damping: sd(.86, 320),
		mass: 1
	},
	bouncy: {
		type: "spring",
		stiffness: 420,
		damping: sd(.58, 420),
		mass: 1
	}
}, ld = {
	scale: 1.06,
	ringWidthPx: 2,
	glowAlpha: .28
}, ud = {
	minContrast: 4.5,
	scrimTop: .32,
	scrimMid: .4,
	scrimBottom: .76,
	tonalSurfaceAlpha: .18
};
function dd(e = "base", t = "emphasized") {
	return {
		type: "tween",
		duration: ad[e] / 1e3,
		ease: od[t]
	};
}
function ef() {
	return typeof globalThis.matchMedia == "function" && globalThis.matchMedia("(prefers-reduced-motion: reduce)").matches;
}
function tf(e) {
	let t = globalThis.document;
	if (!t || typeof t.startViewTransition != "function" || ef()) try {
		let t = e();
		return t instanceof Promise ? t.then(() => void 0) : Promise.resolve();
	} catch (e) {
		return Promise.reject(e);
	}
	try {
		let n = t.startViewTransition(() => e());
		return Promise.resolve(n?.finished ?? n?.updateCallbackDone).then(() => void 0, () => void 0);
	} catch {
		let t = e();
		return t instanceof Promise ? t.then(() => void 0) : Promise.resolve();
	}
}
function nf(e, t, n = .55) {
	let r = Math.max(1, t);
	return e * r * n / (r + n * Math.abs(e));
}
function rf(e, t = .998) {
	let n = Math.max(.5, Math.min(.9999, t));
	return e / 1e3 * n / (1 - n);
}
// src/spatial-depth.ts
function af(e) {
	let t = typeof e == "string" ? e.trim().toLowerCase() : "";
	return t === "off" || t === "none" || t === "false" || t === "0" ? "off" : t === "cinema" || t === "cinematic" || t === "high" || t === "strong" ? "cinema" : "subtle";
}
function of(e) {
	if (e.mode === "off" || e.isOled || e.reducedMotion || e.isNightClock || e.deepPowerSave) return 0;
	let { dimFlatThreshold: t, dimRampStart: n } = id, r = Math.max(0, Math.min(1, e.dimFactor ?? 1));
	if (r <= t) return 0;
	if (r >= n) return 1;
	let i = Math.max(.01, n - t);
	return Math.max(0, Math.min(1, (r - t) / i));
}
function sf(e, t = typeof document < "u" ? document.documentElement : null) {
	return t && (t.dataset.spatialDepth = e), e;
}
// src/redactor.ts
var cf = [
	{
		name: "private_key",
		pattern: "-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\\s\\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----",
		replacement: "[REDACTED_PRIVATE_KEY]",
		ignore_case: !1
	},
	{
		name: "github_token",
		pattern: "\\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9_]{20,255}\\b|\\bgithub_pat_[A-Za-z0-9_]{20,255}\\b",
		replacement: "[REDACTED_TOKEN]",
		ignore_case: !1
	},
	{
		name: "jwt",
		pattern: "\\beyJ[A-Za-z0-9_-]{8,}\\.eyJ[A-Za-z0-9_-]{8,}\\.[A-Za-z0-9_-]{8,}\\b",
		replacement: "[REDACTED_TOKEN]",
		ignore_case: !1
	},
	{
		name: "known_api_token",
		pattern: "\\b(?:sk-[A-Za-z0-9_-]{20,}|xox[baprs]-[A-Za-z0-9-]{10,}|AKIA[0-9A-Z]{16}|\\d{8,10}:[A-Za-z0-9_-]{35})\\b",
		replacement: "[REDACTED_TOKEN]",
		ignore_case: !1
	},
	{
		name: "auth_header",
		pattern: "((?:Authorization|X-Api-Key|X-Auth-Token|Cookie|Set-Cookie)\\s*[:=]\\s*(?:(?:Bearer|Basic|Token)\\s+)?)([^\\s;\"']+)",
		replacement: "$1[REDACTED_TOKEN]",
		ignore_case: !0
	},
	{
		name: "bearer_inline",
		pattern: "(\\bBearer\\s+)([A-Za-z0-9._~+/=-]{8,})",
		replacement: "$1[REDACTED_TOKEN]",
		ignore_case: !0
	},
	{
		name: "url_credentials",
		pattern: "\\b([a-zA-Z][a-zA-Z0-9+.-]*://)([^:@/\\s]+):([^@/\\s]+)@",
		replacement: "$1[REDACTED_CRED]@",
		ignore_case: !1
	},
	{
		name: "kv_secret",
		pattern: "((?:password|passwd|pwd|secret|token|api[_-]?key|access_token|refresh_token|client_secret|pin|passphrase|session_id|session_token|cookie)\\s*[:=]\\s*['\"]?)([^\\s'\",;}\\]]+)",
		replacement: "$1[REDACTED_SECRET]",
		ignore_case: !0
	},
	{
		name: "private_domain",
		pattern: "\\b[a-zA-Z0-9](?:[a-zA-Z0-9-]*[a-zA-Z0-9])?(?:\\.[a-zA-Z0-9-]+)*\\.(?:tailnet\\.[a-zA-Z0-9.-]+|ts\\.net|local|lan|home\\.arpa|internal|fritz\\.box)\\b",
		replacement: "[REDACTED_HOST]",
		ignore_case: !0
	},
	{
		name: "email",
		pattern: "\\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\\.[A-Za-z]{2,}\\b",
		replacement: "[REDACTED_EMAIL]",
		ignore_case: !1
	},
	{
		name: "ipv4",
		pattern: "\\b(?:(?:25[0-5]|2[0-4]\\d|1?\\d?\\d)\\.){3}(?:25[0-5]|2[0-4]\\d|1?\\d?\\d)\\b",
		replacement: "[REDACTED_IP]",
		ignore_case: !1
	},
	{
		name: "mac",
		pattern: "\\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\\b",
		replacement: "[REDACTED_MAC]",
		ignore_case: !1
	},
	{
		name: "uuid",
		pattern: "\\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\\b",
		replacement: "[REDACTED_UUID]",
		ignore_case: !1
	},
	{
		name: "unix_user_path",
		pattern: "(?:/home|/Users)/[^/\\s]+",
		replacement: "/home/[REDACTED_USER]",
		ignore_case: !1
	},
	{
		name: "win_user_path",
		pattern: "C:\\\\Users\\\\[^\\\\\\s]+",
		replacement: "C:\\Users\\[REDACTED_USER]",
		ignore_case: !0
	}
], lf = cf.map((e) => [new RegExp(e.pattern, e.ignore_case ? "gi" : "g"), e.replacement]);
function uf(e) {
	let t = String(e ?? "");
	for (let [e, n] of lf) e.lastIndex = 0, t = t.replace(e, n);
	return t;
}
function df(e, t, n, r = []) {
	let i = e.replace(/^\/+|\/+$/g, ""), a = new URLSearchParams();
	return t.trim() && a.set("title", uf(t.trim())), n.trim() && a.set("body", uf(n.trim()).slice(0, 6e3)), r.length > 0 && a.set("labels", r.join(",")), `https://github.com/${i}/issues/new?${a.toString()}`;
}
// src/media-connector.ts
var ep = {
	is_playing: !1,
	position_ms: 0,
	duration_ms: 0,
	volume: 1,
	shuffle: !1,
	repeat: "off",
	track: null,
	user_queue: [],
	active_cast_target: null,
	active_device_id: null,
	devices: [],
	rev: 0
};
function tp(e, t = 1e3, n = 3e4, r = .2, i = Math.random) {
	let a = Math.min(n, t * 2 ** Math.max(0, Math.floor(e)));
	if (r <= 0) return a;
	let o = a * r, s = (i() * 2 - 1) * o;
	return Math.max(100, Math.round(a + s));
}
function np(e, t) {
	if (t.type === "snapshot") {
		let n = t.rev ?? t.state.rev ?? e.rev;
		return {
			...ep,
			...t.state,
			user_queue: Array.isArray(t.state.user_queue) ? t.state.user_queue : [],
			devices: Array.isArray(t.state.devices) ? t.state.devices : [],
			rev: n
		};
	}
	if (t.type === "state") {
		let n = t.rev ?? t.state.rev ?? e.rev + 1;
		return t.rev !== void 0 && t.rev < e.rev ? e : {
			...e,
			...t.state,
			user_queue: Array.isArray(t.state.user_queue) ? t.state.user_queue : e.user_queue,
			devices: Array.isArray(t.state.devices) ? t.state.devices : e.devices,
			rev: n
		};
	}
	return e;
}
var rp = class {
	constructor(e) {
		this.baseUrl = e.baseUrl.replace(/\/+$/, ""), this.token = e.token ?? "", this.fetchImpl = e.fetchImpl ?? globalThis.fetch.bind(globalThis);
	}
	headers() {
		let e = { "Content-Type": "application/json" };
		return this.token && (e.Authorization = `Bearer ${this.token}`), e;
	}
	async getJson(e) {
		let t = await this.fetchImpl(`${this.baseUrl}${e}`, {
			headers: this.headers(),
			credentials: "include"
		});
		if (!t.ok) throw Error(`HTTP ${t.status} for ${e}`);
		return await t.json();
	}
	async postJson(e, t) {
		let n = await this.fetchImpl(`${this.baseUrl}${e}`, {
			method: "POST",
			headers: this.headers(),
			credentials: "include",
			body: JSON.stringify(t)
		});
		if (!n.ok) throw Error(`HTTP ${n.status} for ${e}`);
		return await n.json();
	}
	getPlaybackState() {
		return this.getJson("/api/v1/playback/state");
	}
	sendPlaybackCommand(e) {
		return this.postJson("/api/v1/playback/command", e);
	}
	buildWebSocketUrl(e = "/api/ws/playback") {
		let t = (this.baseUrl || (typeof location < "u" ? location.origin : "http://localhost")).replace(/^http/i, "ws"), n = e.includes("?") ? "&" : "?";
		return this.token ? `${t}${e}${n}token=${encodeURIComponent(this.token)}` : `${t}${e}`;
	}
}, ip = class {
	constructor(e) {
		this.ws = null, this.state = ep, this.phase = "idle", this.attempt = 0, this.reconnectTimer = null, this.closedManually = !1, this.reqCounter = 0, this.pending = /* @__PURE__ */ new Map(), this.opts = {
			commandTimeoutMs: 6e3,
			baseBackoffMs: 1e3,
			maxBackoffMs: 3e4,
			...e
		};
	}
	get currentState() {
		return this.state;
	}
	get currentPhase() {
		return this.phase;
	}
	setPhase(e) {
		this.phase = e, this.opts.onPhase?.(e, this.attempt);
	}
	connect() {
		if (this.ws && (this.ws.readyState === 0 || this.ws.readyState === 1)) return;
		this.closedManually = !1, this.setPhase(this.attempt > 0 ? "reconnecting" : "connecting");
		let e = (this.opts.webSocketFactory ?? ((e) => new WebSocket(e)))(this.opts.url);
		this.ws = e, e.onopen = () => {
			this.attempt = 0, this.setPhase("connected");
		}, e.onmessage = (t) => {
			let n;
			try {
				n = JSON.parse(String(t.data));
			} catch {
				return;
			}
			if (n.type === "ping") e.readyState === 1 && e.send(JSON.stringify({ type: "pong" }));
			else if (n.type === "ack") {
				let e = this.pending.get(n.request_id);
				e && (clearTimeout(e.timer), this.pending.delete(n.request_id), e.resolve(n));
			} else this.state = np(this.state, n), this.opts.onState?.(this.state);
		}, e.onclose = () => {
			this.ws = null, this.rejectAllPending(/* @__PURE__ */ Error("WebSocket closed")), this.closedManually ? this.setPhase("closed") : this.scheduleReconnect();
		}, e.onerror = () => {
			e.close();
		};
	}
	scheduleReconnect() {
		if (this.reconnectTimer !== null) return;
		let e = tp(this.attempt, this.opts.baseBackoffMs, this.opts.maxBackoffMs);
		this.attempt += 1, this.setPhase("reconnecting"), this.reconnectTimer = setTimeout(() => {
			this.reconnectTimer = null, this.closedManually || this.connect();
		}, e);
	}
	rejectAllPending(e) {
		for (let [t, n] of this.pending) clearTimeout(n.timer), n.reject(e), this.pending.delete(t);
	}
	sendCommand(e) {
		if (!this.ws || this.ws.readyState !== 1) return Promise.reject(/* @__PURE__ */ Error("Playback socket is not connected"));
		let t = `req_${++this.reqCounter}_${Date.now()}`;
		return new Promise((n, r) => {
			let i = setTimeout(() => {
				this.pending.delete(t), r(/* @__PURE__ */ Error(`Command timeout (${t})`));
			}, this.opts.commandTimeoutMs);
			this.pending.set(t, {
				resolve: n,
				reject: r,
				timer: i
			}), this.ws.send(JSON.stringify({
				type: "command",
				request_id: t,
				...e
			}));
		});
	}
	sendReport(e) {
		this.ws && this.ws.readyState === 1 && this.ws.send(JSON.stringify({
			type: "report",
			...e
		}));
	}
	close() {
		this.closedManually = !0, this.reconnectTimer !== null && (clearTimeout(this.reconnectTimer), this.reconnectTimer = null), this.rejectAllPending(/* @__PURE__ */ Error("Socket closed manually")), this.ws?.close(), this.ws = null, this.setPhase("closed");
	}
};
// src/form-validation.ts
function ap() {
	let e = !1;
	return {
		get busy() {
			return e;
		},
		async run(t, n) {
			if (e) return;
			e = !0;
			let r = n?.disabled ?? !1;
			n && (n.disabled = !0, n.setAttribute("aria-busy", "true"));
			try {
				return await t();
			} finally {
				e = !1, n && (n.disabled = r, n.removeAttribute("aria-busy"));
			}
		}
	};
}
function op(e, t) {
	let n = e.dataset.error;
	if (!n) return;
	let r = (e.getAttribute("aria-describedby") || "").split(/\s+/).filter((e) => e && e !== n);
	t && r.push(n), r.length ? e.setAttribute("aria-describedby", r.join(" ")) : e.removeAttribute("aria-describedby");
}
function sp(e) {
	let t = e.cloneNode(!0);
	return t.querySelectorAll("[aria-hidden=\"true\"]").forEach((e) => e.remove()), (t.textContent || "").replace(/\s+/g, " ").trim();
}
function cp(e = document) {
	let t = typeof CSS < "u" && typeof CSS.supports == "function" && CSS.supports("selector(:user-invalid)"), n = /* @__PURE__ */ new WeakMap(), r = /* @__PURE__ */ new WeakSet(), i = /* @__PURE__ */ new WeakSet(), a = /* @__PURE__ */ new WeakSet(), o = null, s, c = null, l = () => {
		if (typeof document > "u" || !document.body) return null;
		if (!o) {
			let e = document.querySelector("[data-faserf-form-announcer]");
			e ? o = e : (o = document.createElement("div"), o.setAttribute("aria-live", "polite"), o.setAttribute("data-faserf-form-announcer", ""), o.className = "faserf-visually-hidden", document.body.append(o));
		}
		return o;
	}, u = (e) => {
		let t = e.dataset.error;
		if (!t || typeof document > "u") return;
		let n = document.getElementById(t), r = l();
		if (!n || !r) return;
		let i = e.labels?.[0], a = i ? `${sp(i)}: ` : "";
		s && clearTimeout(s), r.textContent = "", c = e, s = setTimeout(() => {
			r.textContent = `${a}${sp(n)}`;
		}, 400);
	}, d = (e) => !!(e && e.matches?.("input, select, textarea")), f = (e, l = !1) => {
		if (!d(e)) return;
		let f = !1;
		if (t) {
			try {
				f = e.matches(":user-invalid");
			} catch {
				f = !1;
			}
			!f && a.has(e) && (f = !e.validity.valid);
		} else {
			let t = n.get(e);
			f = !!(t?.interacted && t?.blurred && !e.validity.valid), e.classList.toggle("user-invalid-fallback", f), e.classList.toggle("user-valid-fallback", !!(t?.interacted && t?.blurred && e.validity.valid));
		}
		f ? (l && !i.has(e) && (u(e), i.add(e)), e.setAttribute("aria-invalid", "true"), op(e, !0), r.add(e)) : (r.has(e) || e.getAttribute("aria-invalid") !== "true") && (e.setAttribute("aria-invalid", "false"), op(e, !1), r.delete(e), i.delete(e), c === e && o && (s && clearTimeout(s), o.textContent = ""));
	};
	e.querySelectorAll("input, select, textarea").forEach((e) => f(e));
	let p = (e) => {
		if (d(e.target)) {
			let t = n.get(e.target) ?? {
				interacted: !1,
				blurred: !1
			};
			t.blurred = !0, n.set(e.target, t), f(e.target, !0);
		}
	}, m = (e) => {
		if (d(e.target)) {
			let t = n.get(e.target) ?? {
				interacted: !1,
				blurred: !1
			};
			t.interacted = !0, n.set(e.target, t), a.has(e.target) && e.target.validity.valid && a.delete(e.target), e.target.hasAttribute("aria-invalid") && f(e.target);
		}
	}, h = (e) => {
		if (d(e.target)) {
			let t = n.get(e.target) ?? {
				interacted: !1,
				blurred: !1
			};
			t.interacted = !0, t.blurred = !0, n.set(e.target, t), f(e.target, !0);
		}
	}, g = (e) => {
		d(e.target) && (n.set(e.target, {
			interacted: !0,
			blurred: !0
		}), a.add(e.target), i.add(e.target), f(e.target));
	}, _ = (e) => {
		let t = e.target;
		t?.elements && setTimeout(() => {
			for (let e of Array.from(t.elements)) n.delete(e), a.delete(e), f(e);
		});
	};
	return e.addEventListener("blur", p, !0), e.addEventListener("input", m), e.addEventListener("change", h, !0), e.addEventListener("invalid", g, !0), e.addEventListener("reset", _, !0), () => {
		s && clearTimeout(s), e.removeEventListener("blur", p, !0), e.removeEventListener("input", m), e.removeEventListener("change", h, !0), e.removeEventListener("invalid", g, !0), e.removeEventListener("reset", _, !0);
	};
}
// src/settings-pillars.ts
var lp = [
	"media_cinema",
	"music_player",
	"video_hub",
	"streaming_hub",
	"hermes_agents",
	"remote_cast_handoff",
	"automations_messaging",
	"plugins_extensions"
], up = [
	{
		id: "warm_felt_marimba",
		label: "Warm Felt Marimba"
	},
	{
		id: "pentatonic_raindrop_glass",
		label: "Pentatonic Raindrop Glass"
	},
	{
		id: "velvet_air_zen_chime",
		label: "Velvet Air Zen Chime"
	}
], dp = {
	enabled: !1,
	profile: "warm_felt_marimba",
	volumePct: 65
};
function em(e = "web_pwa") {
	let t = [];
	return e === "android_tv" || e === "android_phone" ? t.push({
		id: "os_settings",
		label: "Android Settings",
		iconKey: "android_settings",
		order: 0
	}) : e === "windows_desktop" && t.push({
		id: "os_settings",
		label: "Windows Settings",
		iconKey: "android_settings",
		order: 0
	}), t.push({
		id: "launcher_settings",
		label: "Launcher Settings",
		iconKey: "launcher",
		order: 1
	}, {
		id: "in_app_settings",
		label: "In-App Settings",
		iconKey: "apps",
		order: 2,
		modules: lp
	}, {
		id: "updates",
		label: "Updates",
		iconKey: "updates",
		order: 3,
		defaultHiddenInLauncher: !0
	}, {
		id: "about",
		label: "About",
		iconKey: "about",
		order: 4
	}), t;
}
var tm = em("web_pwa"), nm = [
	"layout",
	"settings",
	"services",
	"plugins",
	"wallpaper"
], rm = /* @__PURE__ */ new Set(/* @__PURE__ */ "pin.pinsalt.pinhash.token.apikey.api_key.password.secret.clientsecret.client_secret.devicesecret.device_secret.oauth.cookie.authorization.credential.credentials.hatoken.ha_token.mediahubtoken.media_hub_token.hermestoken.hermes_token.jellyfinapikey.jellyfin_api_key.seerrapikey.seerr_api_key.mqttpassword.mqtt_password.omnirouteapikey.omniroute_api_key.paperlesstoken.paperless_token".split(".")), im = [
	"token",
	"apikey",
	"api_key",
	"password",
	"secret",
	"pinsalt",
	"pinhash",
	"oauth",
	"oauthjson"
];
function am(e) {
	let t = e.trim().toLowerCase();
	return rm.has(t) ? !0 : t.endsWith("enabled") || t.endsWith("url") || t.endsWith("host") ? !1 : im.some((e) => t.endsWith(e));
}
function om(e) {
	if (typeof e != "string") return !1;
	let t = e.trim();
	return t.startsWith("${") && t.endsWith("}");
}
function sm(e) {
	let t = {}, n = (e, r) => {
		if (Array.isArray(e)) return e.map((e, t) => n(e, `${r}[${t}]`));
		if (e && typeof e == "object") {
			let i = {};
			for (let [a, o] of Object.entries(e)) {
				let e = r ? `${r}.${a}` : a;
				am(a) ? o != null && String(o).trim() !== "" && !om(o) && (t[e] = o) : i[a] = n(o, e);
			}
			return i;
		}
		return e;
	};
	return {
		clean: n(e, ""),
		secrets: t
	};
}
function cm(e) {
	return sm(e).clean;
}
function lm(e) {
	return e == null ? "null" : Array.isArray(e) ? `[${e.map((e) => lm(e)).join(",")}]` : typeof e == "object" ? `{${Object.keys(e).sort().map((t) => `${JSON.stringify(t)}:${lm(e[t])}`).join(",")}}` : JSON.stringify(e);
}
async function um(e, t, n = []) {
	let r = `${e}|${lm(t)}|${[...new Set(n.map((e) => e.toLowerCase()))].sort().join(",")}`, i = new TextEncoder().encode(r);
	return function(e) {
		return Array.from(new Uint8Array(e)).map((e) => e.toString(16).padStart(2, "0")).join("");
	}(await globalThis.crypto.subtle.digest("SHA-256", i));
}
function dm(e) {
	let t = "";
	for (let n = 0; n < e.length; n += 1) t += String.fromCharCode(e[n]);
	return btoa(t);
}
function eh(e) {
	let t = atob(e), n = new Uint8Array(t.length);
	for (let e = 0; e < t.length; e += 1) n[e] = t.charCodeAt(e);
	return n;
}
async function th(e, t, n) {
	let r = await globalThis.crypto.subtle.importKey("raw", new TextEncoder().encode(e), "PBKDF2", !1, ["deriveKey"]);
	return globalThis.crypto.subtle.deriveKey({
		name: "PBKDF2",
		salt: t,
		iterations: n,
		hash: "SHA-256"
	}, r, {
		name: "AES-GCM",
		length: 256
	}, !1, ["encrypt", "decrypt"]);
}
async function nh(e, t, n = 21e4) {
	if (t.length < 6) throw Error("Passphrase must be at least 6 characters");
	let r = globalThis.crypto.getRandomValues(/* @__PURE__ */ new Uint8Array(16)), i = globalThis.crypto.getRandomValues(/* @__PURE__ */ new Uint8Array(12)), a = await th(t, r, n), o = new TextEncoder().encode(JSON.stringify(e)), s = await globalThis.crypto.subtle.encrypt({
		name: "AES-GCM",
		iv: i
	}, a, o);
	return {
		alg: "AES-256-GCM",
		kdf: "PBKDF2-HMAC-SHA256",
		iterations: n,
		saltB64: dm(r),
		ivB64: dm(i),
		ciphertextB64: dm(new Uint8Array(s))
	};
}
async function rh(e, t) {
	let n = eh(e.saltB64), r = eh(e.ivB64), i = eh(e.ciphertextB64), a = await th(t, n, e.iterations), o = await globalThis.crypto.subtle.decrypt({
		name: "AES-GCM",
		iv: r
	}, a, i);
	return JSON.parse(new TextDecoder().decode(o));
}
async function ih(e) {
	let { clean: t, secrets: n } = sm(e.sections), r = [...new Set((e.assets ?? []).map((e) => e.toLowerCase()))].sort(), i = await um(e.platform, t, r), a = {
		meta: {
			format: "faserf.launcher.config",
			schemaVersion: 2,
			exportedAtEpochMs: Date.now(),
			appVersion: e.appVersion,
			deviceId: e.deviceId.replace(/[^a-zA-Z0-9._-]/g, "_").slice(0, 64) || "web_local",
			deviceName: e.deviceName,
			platform: e.platform,
			contentSha256: i,
			redactedSecrets: !0,
			includedSections: e.includedSections ?? [...nm]
		},
		sections: t,
		assets: r,
		notices: e.notices ?? []
	};
	return e.passphrase && Object.keys(n).length > 0 && (a.secretsEnc = await nh(n, e.passphrase)), a;
}
function ah(e, t) {
	let n = new Set(t);
	if (nm.every((e) => n.has(e))) return structuredClone(e.sections);
	let r = {};
	if (e.sections.web) {
		let t = {};
		if (n.has("settings")) for (let n of [
			"theme",
			"spatialDepth",
			"language",
			"activePreset",
			"hideUnavailableFeatures",
			"autoBackupEnabled"
		]) n in e.sections.web && (t[n] = e.sections.web[n]);
		n.has("layout") && "pinnedNavRoutes" in e.sections.web && (t.pinnedNavRoutes = e.sections.web.pinnedNavRoutes), n.has("services") && ("featureOverrides" in e.sections.web && (t.featureOverrides = e.sections.web.featureOverrides), "haExclusions" in e.sections.web && (t.haExclusions = e.sections.web.haExclusions)), Object.keys(t).length > 0 && (r.web = t);
	}
	if (n.has("services") && e.sections.common?.ecosystem && (r.common = {
		...r.common ?? {},
		ecosystem: e.sections.common.ecosystem
	}), n.has("settings") && e.sections.common) for (let t of [
		"materialYou",
		"tuning",
		"locale"
	]) t in e.sections.common && (r.common = {
		...r.common ?? {},
		[t]: e.sections.common[t]
	});
	return n.has("wallpaper") && e.sections.common?.wallpaper && (r.common = {
		...r.common ?? {},
		wallpaper: e.sections.common.wallpaper
	}), n.has("plugins") && e.sections.plugins && (r.plugins = e.sections.plugins), r;
}
function oh(e, t) {
	let n = 0;
	for (let [r, i] of Object.entries(t)) {
		let t = e[r];
		i && typeof i == "object" && !Array.isArray(i) && t && typeof t == "object" && !Array.isArray(t) ? n += oh(t, i) : lm(i) !== lm(t) && (n += 1);
	}
	return n;
}
function sh(e, t) {
	let n = nm.flatMap((n) => {
		let r = ah(e, [n]);
		if (Object.keys(r).length === 0) return [];
		let i = oh(t ? ah(t, [n]) : {}, r);
		return [{
			section: n,
			label: `${n} (${i} changed)`,
			changedKeys: i
		}];
	});
	return {
		platform: e.meta.platform,
		incomingDeviceId: e.meta.deviceId,
		incomingAppVersion: e.meta.appVersion,
		hasEncryptedSecrets: !!e.secretsEnc,
		sectionSummaries: n,
		notices: e.notices ?? []
	};
}
function ch(e, t) {
	let n = new Blob([JSON.stringify(e, null, 2)], { type: "application/json;charset=utf-8" }), r = URL.createObjectURL(n), i = document.createElement("a");
	i.href = r, i.download = t ?? `launcher-config-${e.meta.platform}-${e.meta.deviceId}.json`, document.body.appendChild(i), i.click(), i.remove(), URL.revokeObjectURL(r);
}
function lh(e) {
	let t = JSON.parse(e);
	if (!t || t.meta?.format !== "faserf.launcher.config" || t.meta?.schemaVersion !== 2) throw Error("Unsupported launcher config format (expected faserf.launcher.config v2)");
	if (!t.sections || typeof t.sections != "object") throw Error("Launcher config missing sections object");
	return {
		meta: t.meta,
		sections: t.sections,
		secretsEnc: t.secretsEnc,
		secrets: t.secrets,
		assets: Array.isArray(t.assets) ? t.assets : [],
		notices: Array.isArray(t.notices) ? t.notices : []
	};
}
var uh = 864e5, dh = class {
	constructor(e, t, n, r, i = () => Date.now()) {
		this.deviceId = e, this.buildDoc = t, this.uploadDoc = n, this.isEnabled = r, this.now = i, this.timerId = null, this.storageKey = `faserf_autobackup_${e}`;
	}
	getState() {
		try {
			let e = globalThis.localStorage?.getItem(this.storageKey);
			if (!e) return {
				lastBackupAt: 0,
				lastSha256: ""
			};
			let t = JSON.parse(e);
			return {
				lastBackupAt: Number(t.lastBackupAt) || 0,
				lastSha256: typeof t.lastSha256 == "string" ? t.lastSha256 : ""
			};
		} catch {
			return {
				lastBackupAt: 0,
				lastSha256: ""
			};
		}
	}
	saveState(e) {
		try {
			globalThis.localStorage?.setItem(this.storageKey, JSON.stringify(e));
		} catch {}
	}
	async runIfDue(e = !1) {
		if (!e && !this.isEnabled()) return {
			ran: !1,
			skipped: "disabled"
		};
		let t = this.getState(), n = this.now();
		if (!e && t.lastBackupAt > 0 && n - t.lastBackupAt < uh) return {
			ran: !1,
			skipped: "not_due"
		};
		let r = await this.buildDoc();
		return !e && t.lastSha256 && t.lastSha256 === r.meta.contentSha256 ? (this.saveState({
			lastBackupAt: n,
			lastSha256: r.meta.contentSha256
		}), {
			ran: !1,
			skipped: "unchanged",
			sha256: r.meta.contentSha256
		}) : (await this.uploadDoc(r), this.saveState({
			lastBackupAt: n,
			lastSha256: r.meta.contentSha256
		}), {
			ran: !0,
			sha256: r.meta.contentSha256
		});
	}
	start() {
		this.stop(), this.runIfDue(!1), this.timerId = setInterval(() => {
			this.runIfDue(!1);
		}, 36e5);
	}
	stop() {
		this.timerId !== null && (clearInterval(this.timerId), this.timerId = null);
	}
}, eg = {
	connected: {
		label: "Connected",
		icon: "●",
		tone: "ok"
	},
	degraded: {
		label: "Degraded",
		icon: "◐",
		tone: "warn"
	},
	auth_required: {
		label: "Auth Required",
		icon: "!",
		tone: "err"
	},
	discovering: {
		label: "Discovering…",
		icon: "○",
		tone: "info"
	},
	unconfigured: {
		label: "Not Linked",
		icon: "○",
		tone: "muted"
	}
}, U = class extends P {
	constructor(...e) {
		super(...e), this.service = "", this.label = "", this.status = "unconfigured", this.href = "", this.actionLabel = "";
	}
	static {
		this.styles = S`
    :host {
      display: inline-block;
      max-width: 100%;
    }
    .badge {
      display: inline-flex;
      align-items: center;
      gap: var(--faserf-space-xs, 0.5rem);
      max-width: 100%;
      padding: 0.35rem 0.75rem;
      border-radius: var(--faserf-radius-full, 999px);
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.28));
      background: var(--faserf-surface, rgba(25, 32, 46, 0.92));
      color: var(--faserf-text, #f3f6fb);
      font-size: var(--faserf-text-xs, 0.78rem);
      line-height: 1.25;
      vertical-align: middle;
    }
    .badge.ok {
      border-color: color-mix(in oklch, var(--faserf-ok, #22c55e) 42%, transparent);
      background: var(--faserf-ok-soft, rgba(34, 197, 94, 0.12));
    }
    .badge.warn {
      border-color: color-mix(in oklch, var(--faserf-warn, #f59e0b) 45%, transparent);
      background: var(--faserf-warn-soft, rgba(245, 158, 11, 0.12));
    }
    .badge.err {
      border-color: color-mix(in oklch, var(--faserf-err, #ef4444) 48%, transparent);
      background: var(--faserf-err-soft, rgba(239, 68, 68, 0.12));
    }
    .badge.info {
      border-color: color-mix(in oklch, var(--faserf-info, #38bdf8) 45%, transparent);
      background: var(--faserf-info-soft, rgba(56, 189, 248, 0.12));
    }
    .dot {
      font-size: 0.7rem;
      font-weight: 800;
      flex: 0 0 auto;
    }
    .ok .dot {
      color: var(--faserf-ok, #22c55e);
    }
    .warn .dot {
      color: var(--faserf-warn, #f59e0b);
    }
    .err .dot {
      color: var(--faserf-err, #ef4444);
    }
    .info .dot {
      color: var(--faserf-info, #38bdf8);
    }
    .muted .dot {
      color: var(--faserf-text-muted, #94a3b8);
    }
    .label {
      font-weight: 600;
      white-space: nowrap;
      overflow: hidden;
      text-overflow: ellipsis;
    }
    .meta {
      color: var(--faserf-text-muted, #94a3b8);
      font-variant-numeric: tabular-nums;
      white-space: nowrap;
    }
    .action,
    a.link {
      appearance: none;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      min-height: var(--faserf-tap-min, 44px);
      min-width: var(--faserf-tap-min, 44px);
      margin-block: -0.35rem;
      margin-inline-end: -0.5rem;
      padding: 0 0.7rem;
      border: 1px solid var(--faserf-border-strong, rgba(127, 127, 127, 0.35));
      border-radius: var(--faserf-radius-full, 999px);
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.16));
      color: var(--faserf-text, #f3f6fb);
      font: inherit;
      font-size: var(--faserf-text-xs, 0.76rem);
      font-weight: 600;
      text-decoration: none;
      cursor: pointer;
      white-space: nowrap;
    }
    .action:hover,
    a.link:hover {
      border-color: var(--faserf-accent, oklch(0.58 0.17 265));
    }
    .action:focus-visible,
    a.link:focus-visible {
      outline: 2px solid var(--faserf-focus-ring, var(--faserf-accent));
      outline-offset: 2px;
    }
  `;
	}
	_emit(e) {
		this.dispatchEvent(new CustomEvent(e, {
			bubbles: !0,
			composed: !0,
			detail: {
				service: this.service,
				status: this.status,
				href: this.href
			}
		}));
	}
	render() {
		let e = eg[this.status] ?? eg.unconfigured, t = this.label || this.service || "Service", n = typeof this.latencyMs == "number" && Number.isFinite(this.latencyMs) && this.latencyMs >= 0, r = this.status === "auth_required" ? "Re-auth" : this.status === "unconfigured" ? "Connect" : this.href ? "Open" : "", i = this.actionLabel || r, a = this.status === "auth_required" ? "reauth" : "connect";
		return O`
      <span
        class=${`badge ${e.tone}`}
        role="status"
        data-faserf-connector=${this.service || t}
        data-status=${this.status}
      >
        <span class="dot" aria-hidden="true">${e.icon}</span>
        <span class="label">${t}</span>
        <span class="meta">${e.label}${n ? ` · ${Math.round(this.latencyMs)}ms` : ""}</span>
        ${i && this.href && this.status === "connected" ? O`<a class="link" href=${this.href}>${i}</a>` : i ? O`
                <button type="button" class="action" @click=${() => this._emit(a)}>
                  ${i}
                </button>
              ` : null}
      </span>
    `;
	}
};
I([F({ type: String })], U.prototype, "service", void 0), I([F({ type: String })], U.prototype, "label", void 0), I([F({ type: String })], U.prototype, "status", void 0), I([F({
	type: Number,
	attribute: "latency-ms"
})], U.prototype, "latencyMs", void 0), I([F({ type: String })], U.prototype, "href", void 0), I([F({
	type: String,
	attribute: "action-label"
})], U.prototype, "actionLabel", void 0), customElements.get("faserf-connector-badge") || customElements.define("faserf-connector-badge", U);
// src/components/peer-onboarding.ts
var W = class extends P {
	constructor(...e) {
		super(...e), this.peers = [], this.scanning = !1, this.heading = "Connected FaserF Services", this.description = "Auto-discovered peers on your network via MQTT/mDNS.", this.allowManual = !0, this._manualUrl = "", this._manualError = "";
	}
	static {
		this.styles = S`
    :host {
      display: block;
    }
    .panel {
      display: flex;
      flex-direction: column;
      gap: var(--faserf-space-md, 1rem);
      padding: var(--faserf-space-lg, 1.25rem);
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.28));
      border-radius: var(--faserf-radius-lg, 18px);
      background: var(--faserf-surface, #141923);
      color: var(--faserf-text, #f3f6fb);
    }
    .head {
      display: flex;
      align-items: flex-start;
      justify-content: space-between;
      gap: var(--faserf-space-sm, 0.75rem);
      flex-wrap: wrap;
    }
    h3 {
      margin: 0;
      font-size: var(--faserf-text-base, 1rem);
      font-weight: 700;
    }
    .sub {
      margin: 0.25rem 0 0;
      font-size: var(--faserf-text-xs, 0.8rem);
      color: var(--faserf-text-muted, #94a3b8);
    }
    .peer-list {
      display: flex;
      flex-direction: column;
      gap: var(--faserf-space-sm, 0.75rem);
    }
    .peer {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: var(--faserf-space-sm, 0.75rem);
      flex-wrap: wrap;
      padding: 0.85rem 1rem;
      border-radius: var(--faserf-radius-md, 14px);
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.24));
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.08));
    }
    .peer-info {
      display: flex;
      flex-direction: column;
      gap: 0.35rem;
      min-width: 0;
      flex: 1 1 200px;
    }
    .peer-url {
      font-size: var(--faserf-text-xs, 0.76rem);
      color: var(--faserf-text-muted, #94a3b8);
      font-family: var(--faserf-font-mono, ui-monospace, monospace);
      word-break: break-all;
    }
    .chips {
      display: flex;
      flex-wrap: wrap;
      gap: 0.3rem;
    }
    .chip {
      padding: 0.15rem 0.5rem;
      border-radius: var(--faserf-radius-full, 999px);
      background: var(--faserf-surface-3, rgba(127, 127, 127, 0.18));
      font-size: 0.72rem;
      color: var(--faserf-text-muted, #cbd5e1);
    }
    .empty {
      padding: 1.25rem;
      text-align: center;
      border: 1px dashed var(--faserf-border, rgba(127, 127, 127, 0.28));
      border-radius: var(--faserf-radius-md, 14px);
      color: var(--faserf-text-muted, #94a3b8);
      font-size: var(--faserf-text-sm, 0.875rem);
    }
    form.manual {
      display: flex;
      gap: var(--faserf-space-xs, 0.5rem);
      flex-wrap: wrap;
      align-items: flex-start;
      padding-top: var(--faserf-space-xs, 0.5rem);
      border-top: 1px dashed var(--faserf-border, rgba(127, 127, 127, 0.24));
    }
    input[type="url"] {
      flex: 1 1 220px;
      min-height: var(--faserf-tap-min, 44px);
      padding: 0 0.85rem;
      border-radius: var(--faserf-radius-md, 12px);
      border: 1px solid var(--faserf-border-strong, rgba(127, 127, 127, 0.35));
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.08));
      color: var(--faserf-text, #f3f6fb);
      font: inherit;
      font-size: var(--faserf-text-sm, 0.875rem);
    }
    input[type="url"]:user-invalid {
      border-color: var(--faserf-err, #ef4444);
    }
    button {
      appearance: none;
      min-height: var(--faserf-tap-min, 44px);
      padding: 0 1rem;
      border-radius: var(--faserf-radius-full, 999px);
      border: 1px solid var(--faserf-border-strong, rgba(127, 127, 127, 0.35));
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.16));
      color: var(--faserf-text, #f3f6fb);
      font: inherit;
      font-size: var(--faserf-text-sm, 0.85rem);
      font-weight: 600;
      cursor: pointer;
    }
    button.primary {
      border-color: transparent;
      background: var(--faserf-accent, oklch(0.58 0.17 265));
      color: var(--faserf-on-accent, #ffffff);
    }
    button:focus-visible,
    input:focus-visible {
      outline: 2px solid var(--faserf-focus-ring, var(--faserf-accent));
      outline-offset: 2px;
    }
    .err-msg {
      width: 100%;
      margin: 0;
      font-size: var(--faserf-text-xs, 0.78rem);
      color: var(--faserf-err, #ef4444);
    }
  `;
	}
	_onManualSubmit(e) {
		e.preventDefault();
		let t = this._manualUrl.trim();
		try {
			let e = new URL(t);
			if (e.protocol !== "http:" && e.protocol !== "https:") throw Error("URL must start with http:// or https://");
			this._manualError = "", this.dispatchEvent(new CustomEvent("manual-connect", {
				bubbles: !0,
				composed: !0,
				detail: { base_url: e.origin + e.pathname.replace(/\/$/, "") }
			})), this._manualUrl = "";
		} catch {
			this._manualError = "Enter a valid URL starting with http:// or https://";
		}
	}
	render() {
		return O`
      <section class="panel" aria-label=${this.heading} data-faserf-peer-onboarding>
        <div class="head">
          <div>
            <h3>${this.heading}</h3>
            <p class="sub">${this.description}</p>
          </div>
          <button
            type="button"
            @click=${() => this.dispatchEvent(new CustomEvent("refresh", {
			bubbles: !0,
			composed: !0
		}))}
          >
            ${this.scanning ? "Scanning…" : "Scan Again"}
          </button>
        </div>

        ${this.scanning && !this.peers.length ? O`<faserf-skeleton count="2" height="3.5rem" label="Scanning for peer services"></faserf-skeleton>` : this.peers.length ? O`
                <div class="peer-list">
                  ${this.peers.map((e) => O`
                      <article class="peer" data-peer=${e.service}>
                        <div class="peer-info">
                          <faserf-connector-badge
                            service=${e.service}
                            label=${`${e.service} (${e.instance_id})`}
                            status=${e.status ?? "unconfigured"}
                            .latencyMs=${e.latency_ms}
                            href=${e.base_url}
                            @connect=${() => this.dispatchEvent(new CustomEvent("pair", {
			bubbles: !0,
			composed: !0,
			detail: e
		}))}
                            @reauth=${() => this.dispatchEvent(new CustomEvent("reauth", {
			bubbles: !0,
			composed: !0,
			detail: e
		}))}
                          ></faserf-connector-badge>
                          <span class="peer-url">${e.base_url} · v${e.version}</span>
                          ${e.capabilities.length ? O`
                                <div class="chips">
                                  ${e.capabilities.map((e) => O`<span class="chip">${e.replace(/_/g, " ")}</span>`)}
                                </div>
                              ` : null}
                        </div>
                      </article>
                    `)}
                </div>
              ` : O`<div class="empty">No peers discovered yet. Start a peer service or add a URL manually below.</div>`}
        ${this.allowManual ? O`
              <form class="manual" novalidate @submit=${this._onManualSubmit}>
                <input
                  type="url"
                  required
                  placeholder="https://service.local:8080"
                  aria-label="Manual service URL"
                  .value=${this._manualUrl}
                  @input=${(e) => {
			this._manualUrl = e.target.value, this._manualError &&= "";
		}}
                />
                <button type="submit" class="primary">Add URL</button>
                ${this._manualError ? O`<p class="err-msg" role="alert">${this._manualError}</p>` : null}
              </form>
            ` : null}
      </section>
    `;
	}
};
I([F({ type: Array })], W.prototype, "peers", void 0), I([F({ type: Boolean })], W.prototype, "scanning", void 0), I([F({ type: String })], W.prototype, "heading", void 0), I([F({ type: String })], W.prototype, "description", void 0), I([F({
	type: Boolean,
	attribute: "allow-manual"
})], W.prototype, "allowManual", void 0), I([uo()], W.prototype, "_manualUrl", void 0), I([uo()], W.prototype, "_manualError", void 0), customElements.get("faserf-peer-onboarding") || customElements.define("faserf-peer-onboarding", W);
// src/components/app-shell.ts
var G = class extends P {
	constructor(...e) {
		super(...e), this.heading = "", this.subtitle = "", this.hasNav = !1, this.headingLevel = 1;
	}
	static {
		this.styles = S`
    :host {
      display: flex;
      flex-direction: column;
      min-height: 100dvh;
      background: var(--faserf-bg, #0b0f17);
      color: var(--faserf-text, #f3f6fb);
    }
    header {
      position: sticky;
      top: 0;
      z-index: var(--faserf-z-sticky, 30);
      min-height: var(--faserf-nav-height, 3.75rem);
      padding: env(safe-area-inset-top, 0px) var(--faserf-space-md, 1rem) 0;
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: var(--faserf-space-sm, 0.75rem);
      background: var(--faserf-glass-elevated, var(--faserf-surface, rgba(16, 22, 32, 0.85)));
      border-bottom: 1px solid var(--faserf-glass-border, var(--faserf-border, rgba(127, 127, 127, 0.22)));
      backdrop-filter: var(--faserf-nav-blur, blur(20px) saturate(160%));
      -webkit-backdrop-filter: var(--faserf-nav-blur, blur(20px) saturate(160%));
    }
    .skip-link {
      position: absolute;
      inset-inline-start: 0.75rem;
      inset-block-start: -100%;
      z-index: var(--faserf-z-toast, 100);
      padding: 0.6rem 1rem;
      border-radius: var(--faserf-radius-md, 12px);
      background: var(--faserf-accent, oklch(0.58 0.17 265));
      color: var(--faserf-on-accent, #ffffff);
      font-weight: 600;
      text-decoration: none;
    }
    .skip-link:focus {
      inset-block-start: 0.75rem;
      outline: 2px solid var(--faserf-focus-ring, var(--faserf-accent));
      outline-offset: 2px;
    }
    @media (prefers-reduced-motion: reduce) {
      header {
        backdrop-filter: none;
        -webkit-backdrop-filter: none;
        background: var(--faserf-surface, #101620);
      }
    }
    .brand {
      display: flex;
      align-items: center;
      gap: var(--faserf-space-xs, 0.5rem);
      min-width: 0;
    }
    .titles {
      display: flex;
      flex-direction: column;
      min-width: 0;
    }
    .title {
      margin: 0;
      font-size: var(--faserf-text-base, 1rem);
      font-weight: 700;
      white-space: nowrap;
      overflow: hidden;
      text-overflow: ellipsis;
    }
    .subtitle {
      margin: 0;
      font-size: var(--faserf-text-xs, 0.75rem);
      color: var(--faserf-text-muted, #94a3b8);
      white-space: nowrap;
      overflow: hidden;
      text-overflow: ellipsis;
    }
    .layout {
      flex: 1;
      display: grid;
      grid-template-columns: minmax(0, 1fr);
      width: 100%;
      max-width: var(--faserf-container-max, 1200px);
      margin: 0 auto;
    }
    @media (min-width: 641px) {
      .layout.has-nav {
        grid-template-columns: 14rem minmax(0, 1fr);
      }
      .dock {
        display: none;
      }
    }
    aside {
      display: none;
      padding: var(--faserf-space-md, 1rem);
      border-inline-end: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.22));
    }
    @media (min-width: 641px) {
      .layout.has-nav aside {
        display: block;
      }
    }
    main {
      padding: var(--faserf-space-md, 1rem);
      padding-bottom: calc(5.5rem + env(safe-area-inset-bottom, 0px));
      min-width: 0;
    }
    @media (min-width: 641px) {
      main {
        padding: var(--faserf-space-lg, 1.5rem);
      }
    }
    .dock {
      position: fixed;
      inset-inline: var(--faserf-space-sm, 0.75rem);
      bottom: max(var(--faserf-space-sm, 0.75rem), env(safe-area-inset-bottom, 0px));
      z-index: var(--faserf-z-sticky, 40);
      display: flex;
      justify-content: center;
      pointer-events: none;
    }
    .dock ::slotted(*) {
      pointer-events: auto;
    }
  `;
	}
	_renderHeading() {
		if (!this.heading) return null;
		switch (this.headingLevel) {
			case 2: return O`<h2 class="title">${this.heading}</h2>`;
			case 3: return O`<h3 class="title">${this.heading}</h3>`;
			case 4: return O`<h4 class="title">${this.heading}</h4>`;
			case 5: return O`<h5 class="title">${this.heading}</h5>`;
			case 6: return O`<h6 class="title">${this.heading}</h6>`;
			default: return O`<h1 class="title">${this.heading}</h1>`;
		}
	}
	render() {
		return O`
      <a class="skip-link" href="#main-content">Skip to content</a>
      <header>
        <div class="brand">
          <slot name="brand"></slot>
          ${this.heading || this.subtitle ? O`
                <div class="titles">
                  ${this._renderHeading()}
                  ${this.subtitle ? O`<p class="subtitle">${this.subtitle}</p>` : null}
                </div>
              ` : null}
        </div>
        <div class="actions"><slot name="actions"></slot></div>
      </header>
      <div class=${`layout ${this.hasNav ? "has-nav" : ""}`}>
        <aside aria-label="Sidebar navigation"><slot name="nav"></slot></aside>
        <main id="main-content">
          <slot name="banners"></slot>
          <slot></slot>
          <slot name="footer"></slot>
        </main>
      </div>
      <div class="dock"><slot name="dock"></slot></div>
    `;
	}
};
I([F({ type: String })], G.prototype, "heading", void 0), I([F({ type: String })], G.prototype, "subtitle", void 0), I([F({
	type: Boolean,
	attribute: "has-nav"
})], G.prototype, "hasNav", void 0), I([F({
	type: Number,
	attribute: "heading-level"
})], G.prototype, "headingLevel", void 0), customElements.get("faserf-app-shell") || customElements.define("faserf-app-shell", G);
// src/components/footer.ts
var tg = "https://github.com/FaserF", ng = "https://github.com/FaserF/repo-template", rg = "AI Transparency: Artificial intelligence assists in developing, reviewing, and maintaining FaserF open-source repositories under human oversight.", K = class extends P {
	constructor(...e) {
		super(...e), this.repoUrl = ng, this.profileUrl = tg, this.sponsorUrl = "", this.attributionUrl = ng, this.attributionLabel = "FaserF/repo-template", this.showAiNotice = !0, this.aiNotice = rg;
	}
	static {
		this.styles = S`
    :host {
      display: block;
      margin-top: var(--faserf-space-xl, 2rem);
    }
    footer {
      border-top: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.22));
      padding: var(--faserf-space-lg, 1.5rem) var(--faserf-space-md, 1rem) calc(var(--faserf-space-lg, 1.5rem) + env(safe-area-inset-bottom, 0px));
      color: var(--faserf-text-muted, #94a3b8);
      font-size: var(--faserf-text-xs, 0.8rem);
      text-align: center;
    }
    .links {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: center;
      gap: var(--faserf-space-xs, 0.5rem) var(--faserf-space-md, 1rem);
    }
    a {
      color: var(--faserf-text-muted, #94a3b8);
      text-decoration: none;
      min-height: var(--faserf-tap-min, 44px);
      display: inline-flex;
      align-items: center;
      padding-inline: var(--faserf-space-2xs, 0.25rem);
      border-radius: var(--faserf-radius-sm, 8px);
    }
    a:hover {
      color: var(--faserf-accent-text, var(--faserf-accent, oklch(0.58 0.17 265)));
      text-decoration: underline;
    }
    a:focus-visible {
      outline: 2px solid var(--faserf-focus-ring, var(--faserf-accent));
      outline-offset: 2px;
    }
    .sponsor {
      color: var(--faserf-accent-text, var(--faserf-accent, oklch(0.58 0.17 265)));
      font-weight: 600;
    }
    .ai {
      margin: var(--faserf-space-sm, 0.75rem) auto 0;
      max-width: 60ch;
      line-height: 1.5;
      color: var(--faserf-text-subtle, #94a3b8);
    }
    .extra {
      margin-bottom: var(--faserf-space-sm, 0.75rem);
    }
  `;
	}
	render() {
		return O`
      <footer data-faserf-footer>
        <div class="extra"><slot></slot></div>
        <div class="links">
          <a href=${this.repoUrl} target="_blank" rel="noopener noreferrer" data-faserf-footer-repo>
            GitHub Repository ↗
          </a>
          <a href=${this.profileUrl} target="_blank" rel="noopener noreferrer" data-faserf-footer-profile>
            @FaserF ↗
          </a>
          ${this.sponsorUrl ? O`<a href=${this.sponsorUrl} target="_blank" rel="noopener noreferrer" data-faserf-footer-sponsor class="sponsor">♥ Support / Donate</a>` : null}
          <a href=${this.attributionUrl} target="_blank" rel="noopener noreferrer" data-faserf-footer-attribution>
            ${this.attributionLabel}
          </a>
        </div>
        ${this.showAiNotice ? O`<p class="ai" data-faserf-ai-notice>${this.aiNotice}</p>` : null}
      </footer>
    `;
	}
};
I([F({
	type: String,
	attribute: "repo-url"
})], K.prototype, "repoUrl", void 0), I([F({
	type: String,
	attribute: "profile-url"
})], K.prototype, "profileUrl", void 0), I([F({
	type: String,
	attribute: "sponsor-url"
})], K.prototype, "sponsorUrl", void 0), I([F({
	type: String,
	attribute: "attribution-url"
})], K.prototype, "attributionUrl", void 0), I([F({
	type: String,
	attribute: "attribution-label"
})], K.prototype, "attributionLabel", void 0), I([F({
	type: Boolean,
	attribute: "show-ai-notice"
})], K.prototype, "showAiNotice", void 0), I([F({
	type: String,
	attribute: "ai-notice"
})], K.prototype, "aiNotice", void 0), customElements.get("faserf-footer") || customElements.define("faserf-footer", K);
// src/components/theme-switch.ts
var ig = cn(ed.tabPill.linear), ag = cn(`${ed.tabPill.durationMs}ms`), og = class extends P {
	constructor(...e) {
		super(...e), this.theme = "auto", this.oled = !1, this.hideOled = !1, this._onExternalChange = (e) => {
			let t = e.detail;
			t && (this.theme = t.theme, this.oled = t.oled);
		};
	}
	static {
		this.styles = S`
    :host {
      display: inline-flex;
      align-items: center;
      gap: var(--faserf-space-xs, 0.5rem);
      flex-wrap: wrap;
    }
    .group {
      position: relative;
      display: inline-flex;
      align-items: center;
      padding: 3px;
      border-radius: var(--faserf-radius-full, 999px);
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.25));
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.1));
      gap: 2px;
      isolation: isolate;
    }
    .thumb {
      position: absolute;
      top: 3px;
      bottom: 3px;
      left: 0;
      z-index: 0;
      border-radius: var(--faserf-radius-full, 999px);
      background: var(--faserf-accent, oklch(0.58 0.17 265));
      pointer-events: none;
      opacity: 0;
      transform: translate3d(var(--thumb-x, 3px), 0, 0);
      width: var(--thumb-w, 0px);
      transition:
        transform var(--faserf-spring-tab-pill-dur, ${ag}) var(--faserf-spring-tab-pill, ${ig}),
        width var(--faserf-spring-tab-pill-dur, ${ag}) var(--faserf-spring-tab-pill, ${ig}),
        opacity var(--faserf-duration-fast, 140ms) var(--faserf-ease-standard, ease);
    }
    .group[data-thumb-ready="true"] .thumb {
      opacity: 1;
    }
    button {
      position: relative;
      z-index: 1;
      appearance: none;
      border: 1px solid transparent;
      background: transparent;
      color: var(--faserf-text-muted, oklch(0.712 0.012 286));
      font: inherit;
      font-size: var(--faserf-text-xs, 0.78rem);
      font-weight: 600;
      min-height: var(--faserf-tap-min, 44px);
      min-width: var(--faserf-tap-min, 44px);
      padding: 0 var(--faserf-space-sm, 0.75rem);
      border-radius: var(--faserf-radius-full, 999px);
      cursor: pointer;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      gap: 6px;
      transition:
        color var(--faserf-duration-fast, 140ms) var(--faserf-ease-standard, ease),
        border-color var(--faserf-duration-fast, 140ms) var(--faserf-ease-standard, ease),
        transform var(--faserf-duration-xs, 120ms) var(--faserf-ease-emphasized, ease-out);
    }
    button:hover:not(:disabled) {
      color: var(--faserf-text, oklch(0.985 0 0));
    }
    button:active:not(:disabled) {
      transform: scale(0.97);
    }
    button[aria-pressed="true"],
    button[aria-checked="true"] {
      color: var(--faserf-on-accent, oklch(0.99 0 0));
    }
    .group:not([data-thumb-ready="true"]) button[aria-checked="true"],
    .oled[aria-pressed="true"] {
      background: var(--faserf-accent, oklch(0.58 0.17 265));
    }
    button:focus-visible {
      outline: 2px solid var(--faserf-focus-ring, var(--faserf-accent, oklch(0.58 0.17 265)));
      outline-offset: 2px;
    }
    .oled {
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.25));
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.1));
    }
    .oled:disabled {
      opacity: 0.45;
      cursor: not-allowed;
    }
    @media (prefers-reduced-motion: reduce) {
      .thumb,
      button {
        transition: none;
      }
      button:active:not(:disabled) {
        transform: none;
      }
    }
  `;
	}
	connectedCallback() {
		super.connectedCallback();
		let e = _();
		this.theme = e.theme, this.oled = e.oled, v(this.theme, this.oled, { persist: !1 }), this._unwatch = ae((e) => {
			this.theme = e.theme, this.oled = e.oled;
		}), globalThis.document?.documentElement?.addEventListener("faserf:theme-change", this._onExternalChange);
	}
	disconnectedCallback() {
		super.disconnectedCallback(), this._unwatch?.(), globalThis.document?.documentElement?.removeEventListener("faserf:theme-change", this._onExternalChange);
	}
	updated() {
		this._syncThumb();
	}
	_syncThumb() {
		let e = this.renderRoot.querySelector(".group"), t = e?.querySelector("[role=\"radio\"][aria-checked=\"true\"]");
		if (!e || !t) return;
		let n = t.offsetWidth;
		n > 0 && (e.style.setProperty("--thumb-x", `${t.offsetLeft}px`), e.style.setProperty("--thumb-w", `${n}px`), e.dataset.thumbReady = "true");
	}
	_selectTheme(e) {
		tf(() => {
			this.theme = e;
			let t = v(e, this.oled, { persist: !0 });
			this.dispatchEvent(new CustomEvent("change", {
				bubbles: !0,
				composed: !0,
				detail: t
			}));
		});
	}
	_toggleOled() {
		tf(() => {
			this.oled = !this.oled;
			let e = v(this.theme, this.oled, { persist: !0 });
			this.dispatchEvent(new CustomEvent("change", {
				bubbles: !0,
				composed: !0,
				detail: e
			}));
		});
	}
	_onRadioKeyDown(e, t) {
		let n = [
			"auto",
			"light",
			"dark"
		], r = -1;
		if (e.key === "ArrowRight" || e.key === "ArrowDown") r = (t + 1) % n.length;
		else if (e.key === "ArrowLeft" || e.key === "ArrowUp") r = (t - 1 + n.length) % n.length;
		else if (e.key === "Home") r = 0;
		else if (e.key === "End") r = n.length - 1;
		else return;
		e.preventDefault();
		let i = n[r];
		this._selectTheme(i), this.renderRoot.querySelectorAll("[role=\"radio\"]")[r]?.focus();
	}
	render() {
		let e = [
			{
				id: "auto",
				label: "Auto"
			},
			{
				id: "light",
				label: "Light"
			},
			{
				id: "dark",
				label: "Dark"
			}
		], t = this.theme === "light";
		return O`
      <div class="group" role="radiogroup" aria-label="Color theme">
        <span class="thumb" aria-hidden="true"></span>
        ${e.map((e, t) => O`
            <button
              type="button"
              role="radio"
              data-faserf-theme-option=${e.id}
              aria-checked=${String(this.theme === e.id)}
              tabindex=${this.theme === e.id ? 0 : -1}
              @click=${() => this._selectTheme(e.id)}
              @keydown=${(e) => this._onRadioKeyDown(e, t)}
            >
              ${e.label}
            </button>
          `)}
      </div>
      ${this.hideOled ? null : O`
            <button
              type="button"
              class="oled"
              data-oled-toggle
              aria-pressed=${String(this.oled && !t)}
              ?disabled=${t}
              @click=${this._toggleOled}
            >
              OLED
            </button>
          `}
    `;
	}
};
I([F({ type: String })], og.prototype, "theme", void 0), I([F({ type: Boolean })], og.prototype, "oled", void 0), I([F({
	type: Boolean,
	attribute: "hide-oled"
})], og.prototype, "hideOled", void 0), customElements.get("faserf-theme-switch") || customElements.define("faserf-theme-switch", og);
// src/components/about-sheet.ts
var q = class extends P {
	constructor(...e) {
		super(...e), this.open = !1, this.heading = "About", this.version = "", this.license = "MIT", this.githubRepo = "", this.credits = [], this._lastFocus = null;
	}
	static {
		this.styles = S`
    dialog {
      padding: 0;
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.25));
      border-radius: var(--faserf-radius-xl, 24px);
      background: var(--faserf-surface, #141923);
      color: var(--faserf-text, #f3f6fb);
      box-shadow: var(--faserf-shadow-4, 0 24px 64px rgba(0, 0, 0, 0.45));
      width: min(34rem, calc(100vw - 2rem));
      max-height: min(86dvh, 42rem);
      overflow: hidden;
      opacity: 1;
      transform: translate3d(0, 0, 0) scale(1);
      transition:
        opacity var(--faserf-duration-base, 220ms) var(--faserf-ease-emphasized, cubic-bezier(0.22, 1, 0.36, 1)),
        transform var(--faserf-duration-base, 220ms) var(--faserf-ease-emphasized, cubic-bezier(0.22, 1, 0.36, 1)),
        overlay var(--faserf-duration-base, 220ms) allow-discrete,
        display var(--faserf-duration-base, 220ms) allow-discrete;
    }
    @starting-style {
      dialog[open] {
        opacity: 0;
        transform: translate3d(0, 14px, 0) scale(0.97);
      }
      dialog[open]::backdrop {
        opacity: 0;
      }
    }
    dialog::backdrop {
      background: var(--faserf-overlay, rgba(0, 0, 0, 0.6));
      backdrop-filter: blur(8px);
      -webkit-backdrop-filter: blur(8px);
      opacity: 1;
      transition:
        opacity var(--faserf-duration-base, 220ms) ease,
        overlay var(--faserf-duration-base, 220ms) allow-discrete,
        display var(--faserf-duration-base, 220ms) allow-discrete;
    }
    @media (prefers-reduced-motion: reduce) {
      dialog,
      dialog::backdrop {
        transition: none;
        transform: none;
      }
      dialog::backdrop {
        backdrop-filter: none;
        -webkit-backdrop-filter: none;
      }
    }
    .panel {
      display: flex;
      flex-direction: column;
      max-height: min(86dvh, 42rem);
    }
    header {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: var(--faserf-space-sm, 0.75rem);
      padding: var(--faserf-space-md, 1rem) var(--faserf-space-lg, 1.5rem);
      border-bottom: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.22));
    }
    h2 {
      margin: 0;
      font-size: var(--faserf-text-lg, 1.125rem);
      font-weight: 700;
    }
    .meta {
      margin: 2px 0 0;
      font-size: var(--faserf-text-xs, 0.8rem);
      color: var(--faserf-text-muted, #94a3b8);
    }
    .close {
      appearance: none;
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.25));
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.12));
      color: var(--faserf-text, #f3f6fb);
      min-width: var(--faserf-tap-min, 44px);
      min-height: var(--faserf-tap-min, 44px);
      border-radius: var(--faserf-radius-full, 999px);
      cursor: pointer;
      font: inherit;
      font-weight: 600;
    }
    .close:focus-visible,
    .action:focus-visible {
      outline: 2px solid var(--faserf-focus-ring, var(--faserf-accent));
      outline-offset: 2px;
    }
    .body {
      padding: var(--faserf-space-lg, 1.5rem);
      overflow-y: auto;
      overscroll-behavior: contain;
      display: flex;
      flex-direction: column;
      gap: var(--faserf-space-md, 1rem);
    }
    .actions {
      display: flex;
      flex-wrap: wrap;
      gap: var(--faserf-space-xs, 0.5rem);
    }
    .action {
      min-height: var(--faserf-tap-min, 44px);
      padding: 0 var(--faserf-space-md, 1rem);
      border-radius: var(--faserf-radius-full, 999px);
      display: inline-flex;
      align-items: center;
      text-decoration: none;
      font-size: var(--faserf-text-sm, 0.875rem);
      font-weight: 600;
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.25));
      color: var(--faserf-text, #f3f6fb);
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.12));
    }
    .action.primary {
      background: var(--faserf-accent, oklch(0.58 0.17 265));
      color: var(--faserf-on-accent, #ffffff);
      border-color: transparent;
    }
    .credits {
      display: flex;
      flex-wrap: wrap;
      gap: var(--faserf-space-2xs, 0.35rem);
    }
    .chip {
      padding: 4px 10px;
      border-radius: var(--faserf-radius-full, 999px);
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.12));
      font-size: var(--faserf-text-xs, 0.78rem);
    }
  `;
	}
	_getDeepActiveElement() {
		let e = globalThis.document?.activeElement ?? null;
		for (; e && "shadowRoot" in e && e.shadowRoot?.activeElement;) e = e.shadowRoot.activeElement;
		return e;
	}
	updated(e) {
		if (!e.has("open")) return;
		let t = this._dialog;
		t && (this.open ? (this._lastFocus = this._getDeepActiveElement(), t.open || (typeof t.showModal == "function" ? t.showModal() : t.setAttribute("open", ""))) : t.open && (typeof t.close == "function" ? t.close() : t.removeAttribute("open"), this._lastFocus?.focus?.(), this._lastFocus = null));
	}
	_requestClose() {
		this.open && (this.open = !1, this.dispatchEvent(new CustomEvent("close", {
			bubbles: !0,
			composed: !0
		})));
	}
	_onBackdropClick(e) {
		e.target === this._dialog && this._requestClose();
	}
	render() {
		let e = this.githubRepo ? `https://github.com/${this.githubRepo}` : "", t = e ? `${e}/issues/new/choose` : "";
		return O`
      <dialog
        aria-labelledby="about-sheet-title"
        @cancel=${(e) => {
			e.preventDefault(), this._requestClose();
		}}
        @click=${this._onBackdropClick}
      >
        <div class="panel">
          <header>
            <div>
              <h2 id="about-sheet-title">${this.heading}</h2>
              <p class="meta">
                ${this.version ? `v${this.version} · ` : ""}${this.license}
              </p>
            </div>
            <button type="button" class="close" aria-label="Close dialog" @click=${this._requestClose}>
              ✕
            </button>
          </header>
          <div class="body">
            <div class="actions">
              ${e ? O`<a class="action" href=${e} target="_blank" rel="noopener noreferrer">GitHub Repo ↗</a>` : null}
              ${t ? O`<a class="action primary" href=${t} target="_blank" rel="noopener noreferrer">Report Issue ↗</a>` : null}
            </div>
            ${this.credits.length > 0 ? O`
                  <div class="credits">
                    ${this.credits.map((e) => O`<span class="chip">${e}</span>`)}
                  </div>
                ` : null}
            <slot></slot>
          </div>
        </div>
      </dialog>
    `;
	}
};
I([F({
	type: Boolean,
	reflect: !0
})], q.prototype, "open", void 0), I([F({ type: String })], q.prototype, "heading", void 0), I([F({ type: String })], q.prototype, "version", void 0), I([F({ type: String })], q.prototype, "license", void 0), I([F({
	type: String,
	attribute: "github-repo"
})], q.prototype, "githubRepo", void 0), I([F({ type: Array })], q.prototype, "credits", void 0), I([function(e, t) {
	return (t, n, r) => {
		let i = (t) => t.renderRoot?.querySelector(e) ?? null;
		return es(t, n, { get() {
			return i(this);
		} });
	};
}("dialog")], q.prototype, "_dialog", void 0), customElements.get("faserf-about-sheet") || customElements.define("faserf-about-sheet", q);
// src/components/status-banner.ts
var J = class extends P {
	constructor(...e) {
		super(...e), this.mode = "hidden", this.message = "", this.autoListen = !0, this._updateCallback = null, this._onNeedRefresh = (e) => {
			let t = e.detail;
			this._updateCallback = typeof t?.updateSW == "function" ? t.updateSW : null, this.mode = "update", this.message = t?.message ?? "A new version is available.";
		}, this._onOfflineReady = (e) => {
			let t = e.detail;
			this.mode = "offline-ready", this.message = t?.message ?? "App is ready to work offline.";
		}, this._onOffline = () => {
			this.mode = "offline", this.message = "You are offline. Changes will sync when reconnected.";
		}, this._onOnline = () => {
			this.mode === "offline" && (this.mode = "hidden");
		};
	}
	static {
		this.styles = S`
    :host {
      display: block;
    }
    .banner {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: var(--faserf-space-sm, 0.75rem);
      padding: var(--faserf-space-sm, 0.75rem) var(--faserf-space-md, 1rem);
      border-radius: var(--faserf-radius-md, 14px);
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.25));
      background: var(--faserf-surface-2, #18202c);
      color: var(--faserf-text, #f3f6fb);
      box-shadow: var(--faserf-shadow-2, 0 8px 28px rgba(0, 0, 0, 0.2));
      font-size: var(--faserf-text-sm, 0.875rem);
    }
    .banner.warn {
      border-color: color-mix(in oklch, var(--faserf-warn, #f59e0b) 45%, transparent);
      background: var(--faserf-warn-soft, rgba(245, 158, 11, 0.12));
    }
    .banner.ok {
      border-color: color-mix(in oklch, var(--faserf-ok, #22c55e) 45%, transparent);
      background: var(--faserf-ok-soft, rgba(34, 197, 94, 0.12));
    }
    .banner.info {
      border-color: color-mix(in oklch, var(--faserf-info, var(--faserf-accent)) 45%, transparent);
      background: var(--faserf-info-soft, var(--faserf-accent-soft));
    }
    .actions {
      display: flex;
      align-items: center;
      gap: var(--faserf-space-xs, 0.5rem);
    }
    button {
      appearance: none;
      min-height: var(--faserf-tap-min, 44px);
      padding: 0 var(--faserf-space-md, 1rem);
      border-radius: var(--faserf-radius-full, 999px);
      border: 1px solid var(--faserf-border-strong, rgba(127, 127, 127, 0.35));
      background: var(--faserf-surface, transparent);
      color: var(--faserf-text, #f3f6fb);
      font: inherit;
      font-size: var(--faserf-text-xs, 0.8rem);
      font-weight: 600;
      cursor: pointer;
    }
    button.primary {
      background: var(--faserf-accent, oklch(0.58 0.17 265));
      color: var(--faserf-on-accent, #ffffff);
      border-color: transparent;
    }
    button:focus-visible {
      outline: 2px solid var(--faserf-focus-ring, var(--faserf-accent));
      outline-offset: 2px;
    }
  `;
	}
	connectedCallback() {
		super.connectedCallback(), this.autoListen && globalThis.window !== void 0 && (globalThis.window.addEventListener("faserf:sw-need-refresh", this._onNeedRefresh), globalThis.window.addEventListener("faserf:sw-offline-ready", this._onOfflineReady), globalThis.window.addEventListener("offline", this._onOffline), globalThis.window.addEventListener("online", this._onOnline), globalThis.navigator !== void 0 && globalThis.navigator.onLine === !1 && this.mode === "hidden" && this._onOffline());
	}
	disconnectedCallback() {
		super.disconnectedCallback(), globalThis.window !== void 0 && (globalThis.window.removeEventListener("faserf:sw-need-refresh", this._onNeedRefresh), globalThis.window.removeEventListener("faserf:sw-offline-ready", this._onOfflineReady), globalThis.window.removeEventListener("offline", this._onOffline), globalThis.window.removeEventListener("online", this._onOnline));
	}
	_onReload() {
		this._updateCallback ? this._updateCallback() : globalThis.location?.reload(), this.dispatchEvent(new CustomEvent("reload", {
			bubbles: !0,
			composed: !0
		}));
	}
	_onDismiss() {
		this.mode = "hidden", this.dispatchEvent(new CustomEvent("dismiss", {
			bubbles: !0,
			composed: !0
		}));
	}
	render() {
		if (this.mode === "hidden") return null;
		let e = this.mode === "offline" ? "warn" : this.mode === "offline-ready" ? "ok" : "info", t = this.message || (this.mode === "offline" ? "You are currently offline." : this.mode === "update" ? "A new version is available." : "App is ready to work offline.");
		return O`
      <div class=${`banner ${e}`} role="status" aria-live="polite" data-faserf-status-banner=${this.mode}>
        <span>${t}</span>
        <div class="actions">
          ${this.mode === "update" ? O`<button type="button" class="primary" @click=${this._onReload}>Reload</button>` : null}
          <button type="button" aria-label="Dismiss status message" @click=${this._onDismiss}>Dismiss</button>
        </div>
      </div>
    `;
	}
};
I([F({ type: String })], J.prototype, "mode", void 0), I([F({ type: String })], J.prototype, "message", void 0), I([F({
	type: Boolean,
	attribute: "auto-listen"
})], J.prototype, "autoListen", void 0), I([uo()], J.prototype, "_updateCallback", void 0), customElements.get("faserf-status-banner") || customElements.define("faserf-status-banner", J);
// src/components/toast.ts
var Y = class extends P {
	constructor(...e) {
		super(...e), this.open = !1, this.message = "", this.tone = "info", this.actionLabel = "";
	}
	static {
		this.styles = S`
    :host {
      display: block;
    }
    .toast {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: var(--faserf-space-sm, 0.75rem);
      padding: var(--faserf-space-xs, 0.5rem) var(--faserf-space-md, 1rem);
      border-radius: var(--faserf-radius-full, 999px);
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.25));
      background: var(--faserf-surface-2, #18202c);
      color: var(--faserf-text, #f3f6fb);
      box-shadow: var(--faserf-shadow-3, 0 18px 44px rgba(0, 0, 0, 0.35));
      font-size: var(--faserf-text-sm, 0.875rem);
    }
    .toast.ok {
      border-color: color-mix(in oklch, var(--faserf-ok, #22c55e) 50%, transparent);
    }
    .toast.warn {
      border-color: color-mix(in oklch, var(--faserf-warn, #f59e0b) 50%, transparent);
    }
    .toast.err {
      border-color: color-mix(in oklch, var(--faserf-err, #ef4444) 50%, transparent);
    }
    .actions {
      display: flex;
      align-items: center;
      gap: var(--faserf-space-2xs, 0.25rem);
    }
    button {
      appearance: none;
      border: none;
      background: transparent;
      color: var(--faserf-text, #f3f6fb);
      min-width: var(--faserf-tap-min, 44px);
      min-height: var(--faserf-tap-min, 44px);
      padding-inline: var(--faserf-space-xs, 0.5rem);
      border-radius: var(--faserf-radius-full, 999px);
      cursor: pointer;
      font: inherit;
      font-weight: 600;
    }
    button:hover {
      background: var(--faserf-surface-3, rgba(127, 127, 127, 0.14));
    }
    button:focus-visible {
      outline: 2px solid var(--faserf-focus-ring, var(--faserf-accent));
      outline-offset: 2px;
    }
  `;
	}
	render() {
		return !this.open || !this.message ? null : O`
      <div class=${`toast ${this.tone}`} role="status" aria-live="polite" data-faserf-toast>
        <span>${this.message}</span>
        <div class="actions">
          ${this.actionLabel ? O`
                <button
                  type="button"
                  @click=${() => this.dispatchEvent(new CustomEvent("action", {
			bubbles: !0,
			composed: !0
		}))}
                >
                  ${this.actionLabel}
                </button>
              ` : null}
          <button
            type="button"
            aria-label="Dismiss notification"
            @click=${() => {
			this.open = !1, this.dispatchEvent(new CustomEvent("dismiss", {
				bubbles: !0,
				composed: !0
			}));
		}}
          >
            ✕
          </button>
        </div>
      </div>
    `;
	}
};
I([F({
	type: Boolean,
	reflect: !0
})], Y.prototype, "open", void 0), I([F({ type: String })], Y.prototype, "message", void 0), I([F({ type: String })], Y.prototype, "tone", void 0), I([F({
	type: String,
	attribute: "action-label"
})], Y.prototype, "actionLabel", void 0), customElements.get("faserf-toast") || customElements.define("faserf-toast", Y);
// src/components/faserf-live-card.ts
var X = class extends P {
	constructor(...e) {
		super(...e), this.open = !0, this.variant = "card", this.tone = "info", this.heading = "", this.message = "", this.badge = "", this.occurrenceCount = 1, this.progress = null, this.eta = "", this.details = "", this.expanded = !1, this.checklist = [], this.silent = !1, this.actions = [], this.undoLabel = "", this.dismissible = !0;
	}
	static {
		this.styles = S`
    :host {
      display: block;
      container-type: inline-size;
    }
    .shell {
      display: flex;
      flex-direction: column;
      gap: var(--faserf-space-xs, 0.5rem);
      padding: var(--faserf-space-md, 1rem) var(--faserf-space-lg, 1.25rem);
      border-radius: var(--faserf-radius-lg, 18px);
      border: 1px solid var(--faserf-glass-border, var(--faserf-border, rgba(127, 127, 127, 0.22)));
      background: var(--faserf-glass-bg, var(--faserf-surface, #18202c));
      color: var(--faserf-text, #f3f6fb);
      box-shadow: var(--faserf-shadow-2, 0 8px 28px rgba(0, 0, 0, 0.24));
      font-family: var(--faserf-font-sans, system-ui, sans-serif);
    }
    :host([variant="toast"]) .shell {
      padding: var(--faserf-space-xs, 0.5rem) var(--faserf-space-md, 1rem);
      border-radius: var(--faserf-radius-xl, 24px);
    }
    .shell.ok { border-color: color-mix(in oklch, var(--faserf-ok, #22c55e) 50%, transparent); }
    .shell.warn { border-color: color-mix(in oklch, var(--faserf-warn, #f59e0b) 50%, transparent); }
    .shell.err { border-color: color-mix(in oklch, var(--faserf-err, #ef4444) 55%, transparent); }
    .top, .pills, .progress-meta, .actions {
      display: flex;
      align-items: center;
      gap: var(--faserf-space-2xs, 0.25rem);
      flex-wrap: wrap;
    }
    .top, .progress-meta { justify-content: space-between; }
    .pill {
      display: inline-flex;
      align-items: center;
      padding: 2px var(--faserf-space-xs, 0.5rem);
      border-radius: var(--faserf-radius-full, 999px);
      font-size: var(--faserf-text-xs, 0.75rem);
      font-weight: 600;
      background: var(--faserf-accent-soft, rgba(99, 102, 241, 0.16));
      color: var(--faserf-accent-text, var(--faserf-text, #f3f6fb));
    }
    .pill.count {
      font-family: var(--faserf-font-mono, monospace);
      background: var(--faserf-warn-soft, rgba(245, 158, 11, 0.16));
      color: var(--faserf-warn, #f59e0b);
    }
    .pill.silent {
      background: var(--faserf-surface-3, rgba(127, 127, 127, 0.18));
      color: var(--faserf-text-muted, #94a3b8);
    }
    h3 { margin: 0; font-size: var(--faserf-text-base, 0.95rem); font-weight: 700; }
    .msg { margin: 0; font-size: var(--faserf-text-sm, 0.875rem); color: var(--faserf-text-muted, #cbd5e1); }
    .track {
      width: 100%;
      height: 6px;
      border-radius: var(--faserf-radius-full, 999px);
      background: var(--faserf-surface-3, rgba(127, 127, 127, 0.22));
      overflow: hidden;
    }
    .fill {
      height: 100%;
      border-radius: inherit;
      background: var(--faserf-accent, oklch(0.58 0.17 265));
      transition: width 180ms ease;
    }
    .eta { font-family: var(--faserf-font-mono, monospace); font-size: var(--faserf-text-xs, 0.75rem); color: var(--faserf-text-muted, #94a3b8); }
    .details-box {
      padding: var(--faserf-space-xs, 0.5rem);
      border-radius: var(--faserf-radius-md, 12px);
      background: var(--faserf-surface-2, rgba(15, 23, 42, 0.5));
      font-size: var(--faserf-text-xs, 0.78rem);
      color: var(--faserf-text-muted, #94a3b8);
      white-space: pre-wrap;
    }
    .checklist { list-style: none; margin: 0; padding: 0; display: grid; gap: 4px; }
    .checklist label { display: flex; align-items: center; gap: var(--faserf-space-xs, 0.5rem); font-size: var(--faserf-text-sm, 0.85rem); cursor: pointer; }
    button {
      appearance: none;
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.25));
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.12));
      color: var(--faserf-text, #f3f6fb);
      min-height: var(--faserf-tap-min, 44px);
      min-width: var(--faserf-tap-min, 44px);
      padding-inline: var(--faserf-space-sm, 0.75rem);
      border-radius: var(--faserf-radius-full, 999px);
      cursor: pointer;
      font: inherit;
      font-size: var(--faserf-text-xs, 0.78rem);
      font-weight: 600;
    }
    button.primary { background: var(--faserf-accent, oklch(0.58 0.17 265)); color: var(--faserf-on-accent, #0b1220); border-color: transparent; }
    button.danger { background: var(--faserf-err-soft, rgba(239, 68, 68, 0.16)); color: var(--faserf-err, #ef4444); }
    button.link { border: none; background: transparent; min-height: 32px; padding-inline: var(--faserf-space-2xs, 0.25rem); color: var(--faserf-accent-text, #38bdf8); }
    button:focus-visible { outline: 2px solid var(--faserf-focus-ring, var(--faserf-accent)); outline-offset: 2px; }
  `;
	}
	emit(e, t) {
		this.dispatchEvent(new CustomEvent(e, {
			detail: t,
			bubbles: !0,
			composed: !0
		}));
	}
	render() {
		if (!this.open) return j;
		let e = this.progress !== null && Number.isFinite(this.progress) ? Math.min(100, Math.max(0, this.progress)) : null, t = this.silent ? "off" : this.tone === "err" ? "assertive" : "polite";
		return O`
      <section class=${`shell ${this.tone}`} role=${this.silent ? "region" : "status"} aria-live=${t} data-faserf-live-card>
        <div class="top">
          <div class="pills">
            ${this.badge ? O`<span class="pill" data-live-badge>${this.badge}</span>` : j}
            ${this.occurrenceCount > 1 ? O`<span class="pill count" data-occurrence-count>×${this.occurrenceCount}</span>` : j}
            ${this.silent ? O`<span class="pill silent" data-silent-indicator>Silent</span>` : j}
            ${this.heading ? O`<h3>${this.heading}</h3>` : j}
          </div>
          ${this.dismissible ? O`<button type="button" class="link" aria-label="Dismiss notification" data-dismiss-btn @click=${() => {
			this.open = !1, this.emit("dismiss");
		}}>✕</button>` : j}
        </div>
        ${this.message ? O`<p class="msg">${this.message}</p>` : j}
        ${e !== null || this.eta ? O`
              <div class="progress-wrap">
                <div class="progress-meta">
                  ${e === null ? j : O`<span class="eta">${Math.round(e)}%</span>`}
                  ${this.eta ? O`<span class="eta" data-live-eta>${this.eta}</span>` : j}
                </div>
                ${e === null ? j : O`<div class="track" role="progressbar" aria-valuemin="0" aria-valuemax="100" aria-valuenow=${Math.round(e)}><div class="fill" style=${`width:${e}%`}></div></div>`}
              </div>
            ` : j}
        ${this.checklist.length > 0 ? O`
              <ul class="checklist" data-live-checklist>
                ${this.checklist.map((e) => O`
                  <li>
                    <label>
                      <input type="checkbox" .checked=${e.checked} @change=${(t) => this.emit("checklist-toggle", {
			id: e.id,
			checked: t.target.checked
		})} />
                      <span>${e.label}</span>
                    </label>
                  </li>
                `)}
              </ul>
            ` : j}
        ${this.details ? O`
              <div>
                <button type="button" class="link" aria-expanded=${String(this.expanded)} data-details-toggle @click=${() => {
			this.expanded = !this.expanded, this.emit("details-toggle", { expanded: this.expanded });
		}}>
                  ${this.expanded ? "Hide details" : "Show details"}
                </button>
                ${this.expanded ? O`<div class="details-box" data-details-panel>${this.details}</div>` : j}
              </div>
            ` : j}
        ${this.actions.length > 0 || this.undoLabel ? O`
              <div class="actions">
                ${this.undoLabel ? O`<button type="button" data-undo-btn @click=${() => this.emit("undo")}>${this.undoLabel}</button>` : j}
                ${this.actions.map((e) => O`
                  <button type="button" class=${e.tone ?? ""} data-action-id=${e.id} @click=${() => this.emit("live-action", { actionId: e.id })}>${e.label}</button>
                `)}
              </div>
            ` : j}
      </section>
    `;
	}
};
I([F({
	type: Boolean,
	reflect: !0
})], X.prototype, "open", void 0), I([F({
	type: String,
	reflect: !0
})], X.prototype, "variant", void 0), I([F({
	type: String,
	reflect: !0
})], X.prototype, "tone", void 0), I([F({ type: String })], X.prototype, "heading", void 0), I([F({ type: String })], X.prototype, "message", void 0), I([F({ type: String })], X.prototype, "badge", void 0), I([F({
	type: Number,
	attribute: "occurrence-count"
})], X.prototype, "occurrenceCount", void 0), I([F({ type: Number })], X.prototype, "progress", void 0), I([F({ type: String })], X.prototype, "eta", void 0), I([F({ type: String })], X.prototype, "details", void 0), I([F({ type: Boolean })], X.prototype, "expanded", void 0), I([F({ attribute: !1 })], X.prototype, "checklist", void 0), I([F({
	type: Boolean,
	reflect: !0
})], X.prototype, "silent", void 0), I([F({ attribute: !1 })], X.prototype, "actions", void 0), I([F({
	type: String,
	attribute: "undo-label"
})], X.prototype, "undoLabel", void 0), I([F({ type: Boolean })], X.prototype, "dismissible", void 0), customElements.get("faserf-live-card") || customElements.define("faserf-live-card", X);
// src/components/card.ts
var sg = class extends P {
	constructor(...e) {
		super(...e), this.heading = "", this.subtitle = "", this.interactive = !1;
	}
	static {
		this.styles = S`
    :host {
      display: block;
      container-type: inline-size;
    }
    article {
      display: flex;
      flex-direction: column;
      gap: var(--faserf-space-sm, 0.75rem);
      padding: var(--faserf-space-lg, 1.25rem);
      border-radius: var(--faserf-radius-lg, 18px);
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.22));
      background: var(--faserf-surface, rgba(20, 25, 35, 0.8));
      box-shadow: var(--faserf-shadow-1, 0 4px 16px rgba(0, 0, 0, 0.12));
      color: var(--faserf-text, #f3f6fb);
    }
    :host([interactive]) article:hover {
      border-color: var(--faserf-accent, oklch(0.58 0.17 265));
      box-shadow: var(--faserf-shadow-2, 0 8px 28px rgba(0, 0, 0, 0.2));
    }
    header {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: var(--faserf-space-xs, 0.5rem);
    }
    h3 {
      margin: 0;
      font-size: var(--faserf-text-lg, 1.05rem);
      font-weight: 700;
    }
    .sub {
      margin: 2px 0 0;
      font-size: var(--faserf-text-xs, 0.82rem);
      color: var(--faserf-text-muted, #94a3b8);
    }
    .footer:empty {
      display: none;
    }
  `;
	}
	render() {
		return O`
      <article data-faserf-card>
        ${this.heading || this.subtitle ? O`
              <header>
                <div>
                  ${this.heading ? O`<h3>${this.heading}</h3>` : null}
                  ${this.subtitle ? O`<p class="sub">${this.subtitle}</p>` : null}
                </div>
                <slot name="actions"></slot>
              </header>
            ` : null}
        <div class="body"><slot></slot></div>
        <div class="footer"><slot name="footer"></slot></div>
      </article>
    `;
	}
};
I([F({ type: String })], sg.prototype, "heading", void 0), I([F({ type: String })], sg.prototype, "subtitle", void 0), I([F({
	type: Boolean,
	reflect: !0
})], sg.prototype, "interactive", void 0), customElements.get("faserf-card") || customElements.define("faserf-card", sg);
// src/components/stat.ts
var Z = class extends P {
	constructor(...e) {
		super(...e), this.label = "", this.value = "", this.delta = "", this.trend = "neutral", this.subtitle = "";
	}
	static {
		this.styles = S`
    :host {
      display: block;
    }
    .stat {
      display: flex;
      flex-direction: column;
      gap: var(--faserf-space-2xs, 0.25rem);
      padding: var(--faserf-space-md, 1rem);
      border-radius: var(--faserf-radius-md, 14px);
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.22));
      background: var(--faserf-surface, rgba(20, 25, 35, 0.8));
    }
    .label {
      font-size: var(--faserf-text-xs, 0.78rem);
      font-weight: 600;
      text-transform: uppercase;
      letter-spacing: 0.04em;
      color: var(--faserf-text-muted, #94a3b8);
    }
    .value {
      font-size: var(--faserf-text-3xl, clamp(1.5rem, 3vw, 2.1rem));
      font-weight: 800;
      letter-spacing: -0.025em;
      font-variant-numeric: tabular-nums;
      color: var(--faserf-text, #f3f6fb);
    }
    .meta {
      display: flex;
      align-items: center;
      gap: var(--faserf-space-xs, 0.5rem);
      font-size: var(--faserf-text-xs, 0.8rem);
      color: var(--faserf-text-muted, #94a3b8);
    }
    .delta {
      font-weight: 700;
      padding: 2px 8px;
      border-radius: var(--faserf-radius-full, 999px);
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.14));
    }
    .delta.ok {
      color: var(--faserf-ok, #22c55e);
      background: var(--faserf-ok-soft, rgba(34, 197, 94, 0.14));
    }
    .delta.warn {
      color: var(--faserf-warn, #f59e0b);
      background: var(--faserf-warn-soft, rgba(245, 158, 11, 0.14));
    }
    .delta.err {
      color: var(--faserf-err, #ef4444);
      background: var(--faserf-err-soft, rgba(239, 68, 68, 0.14));
    }
  `;
	}
	render() {
		return O`
      <div class="stat" data-faserf-stat>
        <div class="label">${this.label}</div>
        <div class="value">${x(this.value)}</div>
        ${this.delta || this.subtitle ? O`
              <div class="meta">
                ${this.delta ? O`<span class=${`delta ${this.trend}`}>${this.delta}</span>` : null}
                ${this.subtitle ? O`<span>${this.subtitle}</span>` : null}
              </div>
            ` : null}
      </div>
    `;
	}
};
I([F({ type: String })], Z.prototype, "label", void 0), I([F({ type: String })], Z.prototype, "value", void 0), I([F({ type: String })], Z.prototype, "delta", void 0), I([F({ type: String })], Z.prototype, "trend", void 0), I([F({ type: String })], Z.prototype, "subtitle", void 0), customElements.get("faserf-stat") || customElements.define("faserf-stat", Z);
// src/components/data-table.ts
var Q = class extends P {
	constructor(...e) {
		super(...e), this.columns = [], this.rows = [], this.loading = !1, this.error = "", this.emptyTitle = "No records found", this.emptyDescription = "", this.caption = "";
	}
	static {
		this.styles = S`
    :host {
      display: block;
      container-type: inline-size;
    }
    .table-wrap {
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.22));
      border-radius: var(--faserf-radius-lg, 18px);
      background: var(--faserf-surface, rgba(20, 25, 35, 0.8));
      overflow-x: auto;
    }
    table {
      width: 100%;
      border-collapse: collapse;
      font-size: var(--faserf-text-sm, 0.875rem);
    }
    th,
    td {
      padding: var(--faserf-space-sm, 0.75rem) var(--faserf-space-md, 1rem);
      border-bottom: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.16));
      text-align: start;
      font-variant-numeric: tabular-nums;
    }
    .align-left {
      text-align: start;
    }
    .align-right {
      text-align: end;
    }
    .align-center {
      text-align: center;
    }
    th {
      font-size: var(--faserf-text-xs, 0.75rem);
      font-weight: 700;
      text-transform: uppercase;
      letter-spacing: 0.04em;
      color: var(--faserf-text-muted, #94a3b8);
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.06));
    }
    tr:last-child td {
      border-bottom: none;
    }
    @container (max-width: 34rem) {
      table,
      thead,
      tbody,
      tr,
      td {
        display: block;
        width: 100%;
        box-sizing: border-box;
      }
      thead {
        display: none;
      }
      tr {
        border-bottom: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.22));
        padding: var(--faserf-space-xs, 0.5rem) var(--faserf-space-sm, 0.75rem);
      }
      td,
      td.align-left,
      td.align-right,
      td.align-center {
        display: flex;
        justify-content: space-between;
        gap: var(--faserf-space-sm, 0.75rem);
        border-bottom: none;
        padding: 4px 0;
        text-align: end;
      }
      td::before {
        content: attr(data-label);
        font-weight: 600;
        color: var(--faserf-text-muted, #94a3b8);
        text-align: start;
      }
    }
  `;
	}
	render() {
		return this.loading ? O`<faserf-skeleton count="4" height="2.25rem"></faserf-skeleton>` : this.error ? O`
        <faserf-error-state
          heading="Failed to load data"
          .message=${tn(this.error)}
          @retry=${(e) => {
			e.stopPropagation(), this.dispatchEvent(new CustomEvent("retry", {
				bubbles: !0,
				composed: !0
			}));
		}}
        ></faserf-error-state>
      ` : this.rows.length ? O`
      <div class="table-wrap" data-faserf-data-table>
        <table role="table">
          ${this.caption ? O`<caption>${this.caption}</caption>` : null}
          <thead role="rowgroup">
            <tr role="row">
              ${this.columns.map((e) => O`<th scope="col" role="columnheader" class=${`align-${e.align ?? "left"}`}>${e.label}</th>`)}
            </tr>
          </thead>
          <tbody role="rowgroup">
            ${this.rows.map((e) => O`
                <tr role="row">
                  ${this.columns.map((t) => O`
                      <td role="cell" data-label=${t.label} class=${`align-${t.align ?? "left"}`}>
                        ${x(e[t.key])}
                      </td>
                    `)}
                </tr>
              `)}
          </tbody>
        </table>
      </div>
    ` : O`
        <faserf-empty-state
          .heading=${this.emptyTitle}
          .description=${this.emptyDescription}
        ></faserf-empty-state>
      `;
	}
};
I([F({ type: Array })], Q.prototype, "columns", void 0), I([F({ type: Array })], Q.prototype, "rows", void 0), I([F({ type: Boolean })], Q.prototype, "loading", void 0), I([F({ type: String })], Q.prototype, "error", void 0), I([F({
	type: String,
	attribute: "empty-title"
})], Q.prototype, "emptyTitle", void 0), I([F({
	type: String,
	attribute: "empty-description"
})], Q.prototype, "emptyDescription", void 0), I([F({ type: String })], Q.prototype, "caption", void 0), customElements.get("faserf-data-table") || customElements.define("faserf-data-table", Q);
// src/components/charts.ts
var $ = [
	"var(--faserf-accent)",
	"var(--faserf-ok)",
	"var(--faserf-info)",
	"var(--faserf-warn)",
	"var(--faserf-err)",
	"var(--faserf-accent-300)"
];
function cg(e, t = 64, n = 22, r = 2) {
	let i = e.filter((e) => typeof e == "number" && Number.isFinite(e));
	if (i.length < 2) return "";
	let a = Math.min(...i), o = Math.max(...i) - a || 1, s = Math.max(1, n - r * 2);
	return i.map((e, c) => {
		let l = c / (i.length - 1) * t, u = n - r - (e - a) / o * s;
		return `${l.toFixed(1)},${u.toFixed(1)}`;
	}).join(" ");
}
function lg(e) {
	let t = e.length;
	if (t < 2) return "";
	if (t === 2) return `M ${e[0].x.toFixed(1)},${e[0].y.toFixed(1)} L ${e[1].x.toFixed(1)},${e[1].y.toFixed(1)}`;
	let n = Array(t - 1), r = Array(t - 1);
	for (let i = 0; i < t - 1; i++) n[i] = e[i + 1].x - e[i].x, r[i] = n[i] === 0 ? 0 : (e[i + 1].y - e[i].y) / n[i];
	let i = Array(t);
	i[0] = r[0], i[t - 1] = r[t - 2];
	for (let e = 1; e < t - 1; e++) r[e - 1] * r[e] <= 0 ? i[e] = 0 : i[e] = (r[e - 1] + r[e]) / 2;
	for (let e = 0; e < t - 1; e++) {
		if (Math.abs(r[e]) < 1e-12) {
			i[e] = 0, i[e + 1] = 0;
			continue;
		}
		let t = i[e] / r[e], n = i[e + 1] / r[e], a = t * t + n * n;
		if (a > 9) {
			let o = 3 / Math.sqrt(a);
			i[e] = o * t * r[e], i[e + 1] = o * n * r[e];
		}
	}
	let a = `M ${e[0].x.toFixed(1)},${e[0].y.toFixed(1)}`;
	for (let r = 0; r < t - 1; r++) {
		let t = n[r] / 3, o = e[r].x + t, s = e[r].y + i[r] * t, c = e[r + 1].x - t, l = e[r + 1].y - i[r + 1] * t;
		a += ` C ${o.toFixed(1)},${s.toFixed(1)} ${c.toFixed(1)},${l.toFixed(1)} ${e[r + 1].x.toFixed(1)},${e[r + 1].y.toFixed(1)}`;
	}
	return a;
}
function ug(e, t = {}) {
	let n = t.width ?? 64, r = t.height ?? 22, i = cg(e, n, r);
	if (!i) return null;
	let a = t.color ?? "var(--faserf-accent)";
	return O`
    <svg
      role="img"
      aria-label=${t.label ?? "Trend sparkline"}
      viewBox="0 0 ${n} ${r}"
      preserveAspectRatio="none"
      style="width:${n}px;height:${r}px;overflow:visible;flex-shrink:0;"
    >
      <polyline
        fill="none"
        stroke=${a}
        stroke-width="1.8"
        stroke-linecap="round"
        stroke-linejoin="round"
        points=${i}
      />
    </svg>
  `;
}
function dg(e, t = {}) {
	let n = e.filter((e) => typeof e.value == "number" && Number.isFinite(e.value));
	if (n.length < 2) return O`<faserf-empty-state heading=${t.emptyHeading ?? "Not enough data points yet"}></faserf-empty-state>`;
	let r = t.width ?? 720, i = t.height ?? 190, a = r - 56 - 12, o = n.map((e) => e.value), s = Math.min(...o), c = Math.max(...o), l = c - s || 1, u = t.color ?? "var(--faserf-accent)", d = t.gradientId ?? "faserf-area-grad", f = t.formatValue ?? ((e) => b(e)), p = n.map((e, t) => ({
		x: 56 + t / (n.length - 1) * a,
		y: i - (e.value - s) / l * (i - 32) - 16,
		p: e
	})), m = lg(p), h = `${m} L ${p[p.length - 1].x.toFixed(1)},${i - 16} L 56,${i - 16} Z`, g = p[t.activeIndex != null && t.activeIndex >= 0 && t.activeIndex < p.length ? t.activeIndex : p.length - 1];
	return O`
    <div style="width:100%;min-width:0;">
      <div style="display:flex;flex-wrap:wrap;gap:10px;align-items:baseline;margin-bottom:8px;font-size:var(--faserf-text-sm,0.875rem);">
        ${g.p.label ? O`<strong>${g.p.label}</strong>` : null}
        <span class="faserf-num" style="font-weight:700;color:${u};">${f(g.p.value)}</span>
        ${g.p.sub ? O`<span style="color:var(--faserf-text-muted);font-size:var(--faserf-text-xs,0.75rem);">${g.p.sub}</span>` : null}
      </div>
      ${k`
        <svg
          role="img"
          aria-label=${t.title ?? "Area time series chart"}
          viewBox="0 0 ${r} ${i}"
          style="width:100%;height:${i}px;display:block;touch-action:pan-y;"
          @pointermove=${(e) => {
		if (!t.onHover) return;
		let n = e.currentTarget.getBoundingClientRect();
		if (!n.width) return;
		let i = (e.clientX - n.left) / n.width * r, o = Math.max(0, Math.min(1, (i - 56) / a));
		t.onHover(Math.round(o * (p.length - 1)));
	}}
          @mouseleave=${() => t.onHover?.(null)}
        >
          <defs>
            <linearGradient id=${d} x1="0" y1="0" x2="0" y2="1">
              <stop offset="0%" stop-color=${u} stop-opacity="0.32" />
              <stop offset="70%" stop-color=${u} stop-opacity="0.08" />
              <stop offset="100%" stop-color=${u} stop-opacity="0" />
            </linearGradient>
          </defs>
          ${[
		{
			y: 16,
			val: c
		},
		{
			y: i / 2,
			val: (c + s) / 2
		},
		{
			y: i - 16,
			val: s
		}
	].map((e) => k`
              <line x1=${56} y1=${e.y} x2=${r - 12} y2=${e.y} stroke="var(--faserf-border)" stroke-dasharray="4 4" />
              <text x=${48} y=${e.y + 4} text-anchor="end" fill="var(--faserf-text-muted)" font-size="11" style="font-variant-numeric:tabular-nums;">${f(e.val)}</text>
            `)}
          <path d=${h} fill="url(#${d})" />
          <path d=${m} fill="none" stroke=${u} stroke-width="2.5" stroke-linejoin="round" stroke-linecap="round" />
          <line x1=${g.x} y1=${16} x2=${g.x} y2=${i - 16} stroke=${u} stroke-opacity="0.45" stroke-dasharray="3 3" />
          <circle cx=${g.x} cy=${g.y} r="7" fill=${u} fill-opacity="0.18" />
          <circle cx=${g.x} cy=${g.y} r="4" fill=${u} stroke="var(--faserf-surface)" stroke-width="2" />
        </svg>
      `}
      <div style="display:flex;justify-content:space-between;font-size:var(--faserf-text-xs,0.75rem);color:var(--faserf-text-muted);margin-top:4px;padding-left:${56}px;">
        <span>${x(n[0].label ?? n[0].x)}</span>
        <span>${x(n[Math.floor(n.length / 2)].label ?? n[Math.floor(n.length / 2)].x)}</span>
        <span>${x(n[n.length - 1].label ?? n[n.length - 1].x)}</span>
      </div>
    </div>
  `;
}
function e_(e, t = {}) {
	let n = e.filter((e) => typeof e.value == "number" && Number.isFinite(e.value) && e.value > 0), r = n.reduce((e, t) => e + t.value, 0);
	if (r <= 0) return O`<faserf-empty-state heading=${t.emptyHeading ?? "No allocation data yet"}></faserf-empty-state>`;
	let i = t.size ?? 164, a = i / 2, o = i / 2, s = Math.max(24, i * .35), c = 2 * Math.PI * s, l = t.formatValue ?? ((e) => b(e)), u = t.selectedIndex ?? null, d = u !== null && u >= 0 && u < n.length ? n[u] : null, f = d ? d.label : t.centerLabel ?? "Total", p = d ? `${l(d.value)} (${(d.value / r * 100).toFixed(1)}%)` : t.centerValue ?? l(r), m = 0;
	return O`
    <div style="display:flex;flex-wrap:wrap;gap:16px;align-items:center;">
      ${k`
        <svg
          role="img"
          aria-label=${t.title ?? "Distribution chart"}
          width=${i}
          height=${i}
          viewBox="0 0 ${i} ${i}"
          style="flex-shrink:0;cursor:${t.onSelect ? "pointer" : "default"};"
          @click=${() => t.onSelect?.(null)}
        >
          <circle cx=${a} cy=${o} r=${s} fill="none" stroke="var(--faserf-surface-2)" stroke-width="18" />
          ${n.map((e, n) => {
		let i = e.value / r * c, l = m;
		m += i;
		let d = u === n, f = u !== null && !d, p = e.color ?? $[n % $.length];
		return k`
              <circle
                cx=${a}
                cy=${o}
                r=${s}
                fill="none"
                stroke=${p}
                stroke-width=${d ? 22 : 18}
                opacity=${f ? .42 : 1}
                stroke-dasharray="${i.toFixed(2)} ${(c - i).toFixed(2)}"
                stroke-dashoffset=${(-l).toFixed(2)}
                transform="rotate(-90 ${a} ${o})"
                style="transition:stroke-width 160ms ease, opacity 160ms ease;"
                @click=${(e) => {
			e.stopPropagation(), t.onSelect?.(d ? null : n);
		}}
              />
            `;
	})}
          <text x=${a} y=${o - 6} text-anchor="middle" fill="var(--faserf-text-muted)" font-size="11">${f.slice(0, 18)}</text>
          <text x=${a} y=${o + 14} text-anchor="middle" fill="var(--faserf-text)" font-size="13" font-weight="700" style="font-variant-numeric:tabular-nums;">${p}</text>
        </svg>
      `}
      <div style="display:flex;flex-direction:column;gap:6px;flex:1 1 180px;min-width:0;">
        ${n.map((e, n) => {
		let i = u === n, a = e.color ?? $[n % $.length], o = (e.value / r * 100).toFixed(1);
		return O`
            <button
              type="button"
              style="display:flex;justify-content:space-between;align-items:center;gap:8px;min-height:var(--faserf-tap-min,44px);padding:6px 10px;border-radius:var(--faserf-radius-sm,10px);border:1px solid ${i ? "var(--faserf-accent)" : "var(--faserf-border)"};background:${i ? "var(--faserf-accent-soft)" : "var(--faserf-surface-2)"};color:var(--faserf-text);font:inherit;font-size:var(--faserf-text-sm,0.875rem);cursor:pointer;text-align:left;"
              @click=${() => t.onSelect?.(i ? null : n)}
            >
              <span style="display:inline-flex;align-items:center;gap:8px;min-width:0;">
                <span style="width:10px;height:10px;border-radius:999px;background:${a};flex-shrink:0;"></span>
                <span style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${e.label}</span>
              </span>
              <span class="faserf-num" style="white-space:nowrap;font-weight:600;">
                ${l(e.value)} <span style="color:var(--faserf-text-muted);font-weight:400;">(${o}%)</span>
              </span>
            </button>
          `;
	})}
      </div>
    </div>
  `;
}
function t_(e, t = {}) {
	if (!e.length) return O`<faserf-empty-state heading=${t.emptyHeading ?? "No breakdown data available"}></faserf-empty-state>`;
	let n = e.slice(0, t.maxItems ?? 12), r = Math.max(...n.map((e) => Math.max(0, e.pct ?? e.value)), 1);
	return O`
    <div style="display:flex;flex-direction:column;gap:10px;">
      ${n.map((e) => {
		let n = Math.min(100, Math.max(0, (e.pct ?? e.value) / r * 100)), i = e.color ?? t.defaultColor ?? "var(--faserf-accent)", a = e.displayValue ?? b(e.value), o = e.pct === void 0 ? null : `${e.pct.toFixed(1)}%`;
		return O`
          <div
            role=${t.onSelect ? "button" : "presentation"}
            tabindex=${t.onSelect ? "0" : "-1"}
            style="display:flex;flex-direction:column;gap:4px;cursor:${t.onSelect ? "pointer" : "default"};"
            @click=${() => t.onSelect?.(e.label)}
            @keydown=${(n) => {
			t.onSelect && (n.key === "Enter" || n.key === " ") && (n.preventDefault(), t.onSelect(e.label));
		}}
          >
            <div style="display:flex;justify-content:space-between;gap:8px;font-size:var(--faserf-text-sm,0.875rem);">
              <span>${e.label}</span>
              <span class="faserf-num">
                <strong>${a}</strong>
                ${o ? O` <span style="color:var(--faserf-text-muted);">· ${o}</span>` : null}
              </span>
            </div>
            <div style="height:8px;border-radius:999px;background:var(--faserf-surface-2);overflow:hidden;">
              <div style="height:100%;width:${n.toFixed(1)}%;border-radius:999px;background:${i};transition:width 240ms var(--faserf-ease-emphasized);"></div>
            </div>
          </div>
        `;
	})}
    </div>
  `;
}
// src/components/charts-advanced.ts
function n_(e) {
	let t = e.labels.length, n = e.series.filter((e) => e.values.some((e) => typeof e == "number" && Number.isFinite(e)));
	if (t < 2 || !n.length) return O`<faserf-empty-state heading=${e.emptyHeading ?? "Not enough data points yet"}></faserf-empty-state>`;
	let r = e.width ?? 720, i = e.height ?? 200, a = r - 56 - 12, o = [];
	for (let e of n) for (let t of e.values) typeof t == "number" && Number.isFinite(t) && o.push(t);
	e.zeroBaseline && o.push(0);
	let s = Math.min(...o), c = Math.max(...o), l = c - s || 1, u = e.formatValue ?? ((e) => b(e)), d = (e) => 56 + e / Math.max(1, t - 1) * a, f = (e) => i - (e - s) / l * (i - 32) - 16, p = e.activeIndex != null && e.activeIndex >= 0 && e.activeIndex < t ? e.activeIndex : t - 1;
	return O`
    <div style="width:100%;min-width:0;">
      <div style="display:flex;flex-wrap:wrap;gap:12px;align-items:baseline;margin-bottom:8px;font-size:var(--faserf-text-sm,0.875rem);">
        <strong>${e.labels[p]}</strong>
        ${n.map((e, t) => {
		let n = e.values[p], r = e.color ?? $[t % $.length];
		return O`<span class="faserf-num" style="display:inline-flex;align-items:center;gap:5px;">
            <span style="width:8px;height:8px;border-radius:999px;background:${r};"></span>
            <span style="color:var(--faserf-text-muted);">${e.label}:</span>
            <strong style="color:${r};">${typeof n == "number" && Number.isFinite(n) ? u(n) : "—"}</strong>
          </span>`;
	})}
      </div>
      ${k`
        <svg role="img" aria-label=${e.title ?? "Multi-series time chart"} viewBox="0 0 ${r} ${i}"
          style="width:100%;height:${i}px;display:block;touch-action:pan-y;"
          @pointermove=${(n) => {
		if (!e.onHover) return;
		let i = n.currentTarget.getBoundingClientRect();
		if (!i.width) return;
		let o = (n.clientX - i.left) / i.width * r;
		e.onHover(Math.round(Math.max(0, Math.min(1, (o - 56) / a)) * (t - 1)));
	}} @mouseleave=${() => e.onHover?.(null)}>
          ${[
		c,
		(c + s) / 2,
		s
	].map((e) => k`
            <line x1=${56} y1=${f(e)} x2=${r - 12} y2=${f(e)} stroke="var(--faserf-border)" stroke-dasharray="4 4" />
            <text x=${48} y=${f(e) + 4} text-anchor="end" fill="var(--faserf-text-muted)" font-size="11" style="font-variant-numeric:tabular-nums;">${u(e)}</text>
          `)}
          ${e.zeroBaseline && s < 0 && c > 0 ? k`
            <line x1=${56} y1=${f(0)} x2=${r - 12} y2=${f(0)} stroke="var(--faserf-text-muted)" stroke-opacity="0.7" stroke-dasharray="6 4" />
          ` : j}
          ${n.map((t, n) => {
		let r = t.color ?? $[n % $.length], a = t.values.map((e, t) => typeof e == "number" && Number.isFinite(e) ? {
			x: d(t),
			y: f(e)
		} : null).filter((e) => e !== null);
		if (a.length < 2) return j;
		let o = lg(a), s = `${o} L ${a[a.length - 1].x.toFixed(1)},${e.zeroBaseline ? f(0).toFixed(1) : (i - 16).toFixed(1)} L ${a[0].x.toFixed(1)},${e.zeroBaseline ? f(0).toFixed(1) : (i - 16).toFixed(1)} Z`;
		return k`
              ${t.area ? k`<path d=${s} fill=${r} fill-opacity="0.14" />` : j}
              <path d=${o} fill="none" stroke=${r} stroke-width="2.2" stroke-dasharray=${t.dashed ? "5 4" : "none"} stroke-linejoin="round" stroke-linecap="round" />
            `;
	})}
          <line x1=${d(p)} y1=${16} x2=${d(p)} y2=${i - 16} stroke="var(--faserf-accent)" stroke-opacity="0.4" stroke-dasharray="3 3" />
        </svg>
      `}
      <div style="display:flex;justify-content:space-between;font-size:var(--faserf-text-xs,0.75rem);color:var(--faserf-text-muted);margin-top:4px;padding-left:${56}px;">
        <span>${e.labels[0]}</span>
        <span>${e.labels[Math.floor(t / 2)]}</span>
        <span>${e.labels[t - 1]}</span>
      </div>
    </div>
  `;
}
function r_(e, t = {}) {
	if (!e.length) return O`<faserf-empty-state heading=${t.emptyHeading ?? "No monthly data yet"}></faserf-empty-state>`;
	let n = t.height ?? 160, r = Math.max(...e.flatMap((e) => [Math.max(0, e.primary), Math.max(0, e.secondary)]), 1), i = t.primaryColor ?? "var(--faserf-ok)", a = t.secondaryColor ?? "var(--faserf-err)", o = t.formatValue ?? ((e) => b(e)), s = t.activeIndex != null && t.activeIndex >= 0 && t.activeIndex < e.length ? t.activeIndex : e.length - 1, c = e[s];
	return O`
    <div style="width:100%;min-width:0;">
      <div style="display:flex;flex-wrap:wrap;gap:12px;align-items:baseline;margin-bottom:8px;font-size:var(--faserf-text-sm,0.875rem);">
        <strong>${c.label}</strong>
        <span class="faserf-num" style="color:${i};">${t.primaryLabel ?? "In"}: <strong>${o(c.primary)}</strong></span>
        <span class="faserf-num" style="color:${a};">${t.secondaryLabel ?? "Out"}: <strong>${o(c.secondary)}</strong></span>
        ${c.note ? O`<span style="color:var(--faserf-text-muted);font-size:var(--faserf-text-xs,0.75rem);">${c.note}</span>` : j}
      </div>
      <div style="display:flex;align-items:flex-end;gap:10px;overflow-x:auto;padding:4px 2px 6px;height:${n + 24}px;">
        ${e.map((e, c) => {
		let l = Math.max(2, Math.round(Math.max(0, e.primary) / r * n)), u = Math.max(2, Math.round(Math.max(0, e.secondary) / r * n)), d = c === s;
		return O`
            <button type="button" @click=${() => t.onSelect?.(c)}
              aria-label="${e.label}: ${o(e.primary)} / ${o(e.secondary)}"
              style="flex:1 0 38px;display:flex;flex-direction:column;align-items:center;gap:4px;background:${d ? "var(--faserf-surface-2)" : "transparent"};border:none;border-radius:8px;padding:4px;cursor:pointer;color:inherit;">
              <div style="display:flex;align-items:flex-end;gap:3px;height:${n}px;">
                <span style="width:10px;height:${l}px;border-radius:4px 4px 0 0;background:${i};"></span>
                <span style="width:10px;height:${u}px;border-radius:4px 4px 0 0;background:${a};"></span>
              </div>
              <span style="font-size:0.7rem;color:var(--faserf-text-muted);white-space:nowrap;">${e.label}</span>
            </button>
          `;
	})}
      </div>
    </div>
  `;
}
function i_(e, t = {}) {
	if (!e.length) return O`<faserf-empty-state heading=${t.emptyHeading ?? "No monthly breakdown yet"}></faserf-empty-state>`;
	let n = t.height ?? 140, r = e.map((e) => e.segments.reduce((e, t) => e + Math.max(0, t.value), 0)), i = Math.max(...r, 1), a = t.formatValue ?? ((e) => b(e));
	return O`
    <div style="display:flex;align-items:flex-end;gap:8px;overflow-x:auto;padding:4px 2px 6px;height:${n + 36}px;">
      ${e.map((e, t) => {
		let o = r[t], s = Math.max(o > 0 ? 4 : 0, Math.round(o / i * n));
		return O`
          <div style="flex:1 0 30px;display:flex;flex-direction:column;align-items:center;gap:4px;" title="${e.label}: ${a(o)}">
            <span class="faserf-num" style="font-size:0.68rem;color:var(--faserf-text-muted);">${o > 0 ? a(o) : ""}</span>
            <div style="width:18px;height:${s}px;display:flex;flex-direction:column-reverse;border-radius:4px 4px 0 0;overflow:hidden;background:var(--faserf-surface-2);">
              ${e.segments.map((e, t) => {
			let n = o > 0 ? Math.max(0, e.value) / o * 100 : 0, r = e.color ?? $[t % $.length];
			return O`<span style="display:block;width:100%;height:${n.toFixed(1)}%;background:${r};" title="${e.label}: ${a(e.value)}"></span>`;
		})}
            </div>
            <span style="font-size:0.7rem;color:var(--faserf-text-muted);white-space:nowrap;">${e.label}</span>
          </div>
        `;
	})}
    </div>
  `;
}
export { nm as ALL_CONFIG_SECTIONS, il as AmbientRibbonEngine, dh as AutoBackup24hController, $ as CHART_PALETTE, nc as DEFAULT_MEDIA_ACCENT, dp as DEFAULT_SOUNDSCAPE_CONFIG, ud as FASERF_ARTWORK_TOKENS, t as FASERF_BRANDS, s as FASERF_BRAND_ATTR, ou as FASERF_BRAND_PRESETS, iu as FASERF_COLORS, ad as FASERF_DURATIONS_MS, lu as FASERF_DURATION_MS, od as FASERF_EASINGS, uu as FASERF_EASING_BEZIER, du as FASERF_EASING_CSS, e as FASERF_ECOS, au as FASERF_ECO_ACCENTS, o as FASERF_ECO_ATTR, n as FASERF_ECO_DEFAULT_BRAND, ld as FASERF_FOCUS_TOKENS, rd as FASERF_GENERATED_ARTWORK_TOKENS, nd as FASERF_GENERATED_FOCUS_TOKENS, id as FASERF_GENERATED_SPATIAL_DEPTH_TOKENS, cu as FASERF_GLASS_TIERS, su as FASERF_MESH_COLORS, se as FASERF_MISSING, l as FASERF_OLED_ATTR, a as FASERF_OLED_STORAGE_KEY, td as FASERF_PHYSICS_SPRINGS, cf as FASERF_REDACTOR_RULES, cd as FASERF_SPRINGS, ed as FASERF_SPRING_LINEAR, c as FASERF_THEME_ATTR, i as FASERF_THEME_STORAGE_KEY, ru as FASERF_TOKENS_VERSION, q as FaserfAboutSheet, G as FaserfAppShell, sg as FaserfCard, U as FaserfConnectorBadge, Q as FaserfDataTable, ts as FaserfEmptyState, L as FaserfErrorState, K as FaserfFooter, X as FaserfLiveCard, W as FaserfPeerOnboarding, R as FaserfSkeleton, Z as FaserfStat, J as FaserfStatusBanner, og as FaserfThemeSwitch, Y as FaserfToast, ep as INITIAL_PLAYBACK_STATE, lp as IN_APP_SETTINGS_MODULES, al as MAX_AMBIENT_STATUS_PILLS, rp as MediaHubClient, ip as PlaybackSocket, up as SOUNDSCAPE_PROFILES, nu as SpoilerVeilEngine, tm as WEB_PWA_SETTINGS_PILLARS, sf as applySpatialDepthDataset, v as applyTheme, cp as attachFormValidation, rl as blendPalette, df as buildRedactedIssueUrl, lg as buildSmoothPath, cg as buildSparklinePoints, um as canonicalConfigSha256, el as clearPaletteCache, ul as computeAmbientDwellMs, tp as computeBackoffDelay, sh as computeConfigDiff, sc as contrastTextHex, ec as createFaserfLogger, ih as createLauncherConfigDocument, ap as createSubmitGuard, dd as createTweenTransition, sd as dampingFromRatio, rh as decryptSecretsWebCrypto, h as detectHaDarkMode, ch as downloadConfigJson, nh as encryptSecretsWebCrypto, tn as errorMessage, sm as extractAndScrubSecrets, uc as extractArtworkPalette, dc as extractPaletteFromImageUrl, lc as extractPaletteFromPixels, ah as filterConfigSections, ut as fmtBytes, it as fmtCompactCurrency, rt as fmtCurrency, ot as fmtDate, st as fmtDateTime, en as fmtDuration, b as fmtNumber, nt as fmtPercent, lt as fmtRelative, x as fmtValue, r as getDefaultBrandForEco, em as getSettingsPillarsForPlatform, _ as getStoredThemeState, at as getTimeGreeting, oe as initFaserfTheme, tc as installGlobalErrorHandlers, nl as interpolateColor, ns as isAsyncViewState, ue as isMissing, ll as isPinnableAmbientItem, as as matchAsyncView, te as migrateLegacyThemeKey, af as normalizeSpatialDepthMode, lh as parseConfigJsonText, ef as prefersReducedMotion, rf as projectMomentum, cl as redactChatForSharedScreen, us as redactClientLog, uf as redactSecrets, np as reducePlaybackState, oc as relativeLuminance, dg as renderAreaTimeChartSvg, os as renderAsyncView, t_ as renderBarComparison, e_ as renderDonutChartSvg, n_ as renderMultiSeriesAreaChart, r_ as renderPairedBarChart, ug as renderSparklineSvg, i_ as renderStackedMonthlyBarChart, is as resolveAsyncViewState, le as resolveLocale, of as resolveSpatialIntensity, g as resolveTheme, ic as rgbToOklch, nf as rubberbandOffset, tf as runFaserfViewTransition, ds as sanitizeUrlForLog, cm as scrubSecrets, tu as selectAmbientSpotlightStage, ie as setBrand, y as setEco, re as setStoredOled, ne as setStoredTheme, ae as watchSystemTheme };
