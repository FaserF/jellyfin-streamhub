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
function y(e, t, n) {
	let { theme: r } = _(t);
	return v(r, e, {
		root: t,
		hass: n,
		persist: !0
	});
}
function b(e, t = globalThis.document?.documentElement ?? null) {
	t && t.setAttribute(o, e);
}
function re(e, t = globalThis.document?.documentElement ?? null) {
	t && t.setAttribute(s, e);
}
function ie(e, t) {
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
function ae(e) {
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
var oe = "—";
function se(e) {
	if (e && typeof e == "string") try {
		return Intl.getCanonicalLocales(e.replace("_", "-"))[0];
	} catch {}
}
function ce(e) {
	if (typeof e == "string") return se(e) ?? ce();
	let t = e ?? {}, n = t.hass ?? (t.locale && typeof t.locale == "object" ? t : void 0), r = [
		typeof t.locale == "string" ? t.locale : void 0,
		n?.locale && typeof n.locale == "object" ? n.locale.language : void 0,
		n?.language ?? (typeof t.language == "string" ? t.language : void 0),
		typeof document < "u" ? document.documentElement?.lang : void 0,
		typeof navigator < "u" ? navigator.language : void 0
	];
	for (let e of r) {
		let t = se(e);
		if (t) return t;
	}
	return "en";
}
function le(e) {
	return e == null ? !0 : typeof e == "string" ? e.trim() === "" : typeof e == "number" ? !Number.isFinite(e) : e instanceof Date && Number.isNaN(e.getTime());
}
function ue(e) {
	if (typeof e == "number") return Number.isFinite(e) ? e : null;
	if (typeof e == "bigint") return Number(e);
	if (typeof e == "string" && e.trim() !== "") {
		let t = Number(e);
		return Number.isFinite(t) ? t : null;
	}
	return null;
}
function de(e) {
	if (e == null || e === "") return null;
	let t = e instanceof Date ? e : new Date(e);
	return Number.isNaN(t.getTime()) ? null : t;
}
function et(e) {
	let { locale: t, hass: n, fallback: r, ...i } = e ?? {};
	return {
		locale: ce({
			locale: t,
			hass: n
		}),
		fallback: r ?? "—",
		intl: i
	};
}
function x(e, t) {
	let { locale: n, fallback: r, intl: i } = et(t), a = ue(e);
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
function tt(e, t) {
	return x(e, {
		style: "percent",
		maximumFractionDigits: 1,
		...t
	});
}
function nt(e, t = "EUR", n) {
	return x(e, {
		style: "currency",
		currency: t,
		maximumFractionDigits: 2,
		...n
	});
}
function rt(e, t) {
	let { locale: n, fallback: r, intl: i } = et(t), a = de(e);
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
function it(e, t) {
	return rt(e, {
		dateStyle: "medium",
		timeStyle: "short",
		...t
	});
}
var at = [
	["year", 31536e3],
	["month", 2592e3],
	["week", 604800],
	["day", 86400],
	["hour", 3600],
	["minute", 60],
	["second", 1]
];
function ot(e, t) {
	let { locale: n, fallback: r } = et(t), i = de(e), a = de(t?.now ?? Date.now());
	if (!i || !a) return r;
	let o = Math.round((i.getTime() - a.getTime()) / 1e3), s = Math.abs(o), [c, l] = at.find(([, e]) => s >= e) ?? ["second", 1];
	try {
		return new Intl.RelativeTimeFormat(n, {
			numeric: t?.numeric ?? "auto",
			style: t?.style ?? "long"
		}).format(Math.round(o / l), c);
	} catch {
		return it(i, {
			locale: n,
			fallback: r
		});
	}
}
function st(e, t) {
	let { locale: n, fallback: r } = et(t), i = ue(e);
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
var ct = [
	["day", 864e5],
	["hour", 36e5],
	["minute", 6e4],
	["second", 1e3]
];
function lt(e, t) {
	let { locale: n, fallback: r } = et(t), i = ue(e);
	if (i === null || i < 0) return r;
	let a = t?.unit === "s" ? 1e3 : t?.unit === "min" ? 6e4 : 1, o = Math.round(i * a), s = t?.style ?? "narrow";
	if (o < 1e3) return new Intl.NumberFormat(n, {
		style: "unit",
		unit: "millisecond",
		unitDisplay: s
	}).format(o);
	let c = [];
	for (let [e, r] of ct) {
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
function S(e, t) {
	let n = t?.fallback ?? "—";
	if (le(e)) return n;
	if (typeof e == "string") {
		let t = e.trim();
		return t === "undefined" || t === "null" || t === "NaN" || t === "Invalid Date" || t === "[object Object]" ? n : e;
	}
	if (typeof e == "number" || typeof e == "bigint") return x(e, t);
	if (typeof e == "boolean") return e ? "✓" : "✗";
	if (e instanceof Date) return it(e, t);
	if (Array.isArray(e)) {
		let r = e.map((e) => S(e, {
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
		]) if (e in r && !le(r[e]) && typeof r[e] != "object") return S(r[e], t);
		let i = e.toString;
		if (i && i !== Object.prototype.toString) {
			let t = String(e);
			return t && t !== "[object Object]" ? t : n;
		}
		return n;
	}
	return n;
}
function ut(e, t = "Unexpected error") {
	if (le(e)) return t;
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
				let e = ut(n, "");
				if (e) return e;
			}
		}
		if (typeof t.status == "number") return `HTTP ${t.status}`;
	}
	return S(e, { fallback: t });
}
// ../node_modules/@lit/reactive-element/css-tag.js
var dt = globalThis, en = dt.ShadowRoot && (dt.ShadyCSS === void 0 || dt.ShadyCSS.nativeShadow) && "adoptedStyleSheets" in Document.prototype && "replace" in CSSStyleSheet.prototype, tn = Symbol(), nn = /* @__PURE__ */ new WeakMap(), rn = class {
	constructor(e, t, n) {
		if (this._$cssResult$ = !0, n !== tn) throw Error("CSSResult is not constructable. Use `unsafeCSS` or `css` instead.");
		this.cssText = e, this.t = t;
	}
	get styleSheet() {
		let e = this.o, t = this.t;
		if (en && e === void 0) {
			let n = t !== void 0 && t.length === 1;
			n && (e = nn.get(t)), e === void 0 && ((this.o = e = new CSSStyleSheet()).replaceSync(this.cssText), n && nn.set(t, e));
		}
		return e;
	}
	toString() {
		return this.cssText;
	}
}, an = (e) => new rn(typeof e == "string" ? e : e + "", void 0, tn), C = (e, ...t) => new rn(e.length === 1 ? e[0] : t.reduce((t, n, r) => t + ((e) => {
	if (!0 === e._$cssResult$) return e.cssText;
	if (typeof e == "number") return e;
	throw Error("Value passed to 'css' function must be a 'css' function result: " + e + ". Use 'unsafeCSS' to pass non-literal values, but take care to ensure page security.");
})(n) + e[r + 1], e[0]), e, tn), on = (e, t) => {
	if (en) e.adoptedStyleSheets = t.map((e) => e instanceof CSSStyleSheet ? e : e.styleSheet);
	else for (let n of t) {
		let t = document.createElement("style"), r = dt.litNonce;
		r !== void 0 && t.setAttribute("nonce", r), t.textContent = n.cssText, e.appendChild(t);
	}
}, sn = en ? (e) => e : (e) => e instanceof CSSStyleSheet ? ((e) => {
	let t = "";
	for (let n of e.cssRules) t += n.cssText;
	return an(t);
})(e) : e, { is: cn, defineProperty: ln, getOwnPropertyDescriptor: un, getOwnPropertyNames: dn, getOwnPropertySymbols: er, getPrototypeOf: tr } = Object, nr = globalThis, rr = nr.trustedTypes, ir = rr ? rr.emptyScript : "", ar = nr.reactiveElementPolyfillSupport, w = (e, t) => e, or = {
	toAttribute(e, t) {
		switch (t) {
			case Boolean:
				e = e ? ir : null;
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
}, sr = (e, t) => !cn(e, t), cr = {
	attribute: !0,
	type: String,
	converter: or,
	reflect: !1,
	useDefault: !1,
	hasChanged: sr
};
Symbol.metadata ??= Symbol("metadata"), nr.litPropertyMetadata ??= /* @__PURE__ */ new WeakMap();
var T = class extends HTMLElement {
	static addInitializer(e) {
		this._$Ei(), (this.l ??= []).push(e);
	}
	static get observedAttributes() {
		return this.finalize(), this._$Eh && [...this._$Eh.keys()];
	}
	static createProperty(e, t = cr) {
		if (t.state && (t.attribute = !1), this._$Ei(), this.prototype.hasOwnProperty(e) && ((t = Object.create(t)).wrapped = !0), this.elementProperties.set(e, t), !t.noAccessor) {
			let n = Symbol(), r = this.getPropertyDescriptor(e, n, t);
			r !== void 0 && ln(this.prototype, e, r);
		}
	}
	static getPropertyDescriptor(e, t, n) {
		let { get: r, set: i } = un(this.prototype, e) ?? {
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
		return this.elementProperties.get(e) ?? cr;
	}
	static _$Ei() {
		if (this.hasOwnProperty(w("elementProperties"))) return;
		let e = tr(this);
		e.finalize(), e.l !== void 0 && (this.l = [...e.l]), this.elementProperties = new Map(e.elementProperties);
	}
	static finalize() {
		if (this.hasOwnProperty(w("finalized"))) return;
		if (this.finalized = !0, this._$Ei(), this.hasOwnProperty(w("properties"))) {
			let e = this.properties, t = [...dn(e), ...er(e)];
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
			for (let e of n) t.unshift(sn(e));
		} else e !== void 0 && t.push(sn(e));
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
		return on(e, this.constructor.elementStyles), e;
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
			let i = (n.converter?.toAttribute === void 0 ? or : n.converter).toAttribute(t, n.type);
			this._$Em = e, i == null ? this.removeAttribute(r) : this.setAttribute(r, i), this._$Em = null;
		}
	}
	_$AK(e, t) {
		let n = this.constructor, r = n._$Eh.get(e);
		if (r !== void 0 && this._$Em !== r) {
			let e = n.getPropertyOptions(r), i = typeof e.converter == "function" ? { fromAttribute: e.converter } : e.converter?.fromAttribute === void 0 ? or : e.converter;
			this._$Em = r;
			let a = i.fromAttribute(t, e.type);
			this[r] = a ?? this._$Ej?.get(r) ?? a, this._$Em = null;
		}
	}
	requestUpdate(e, t, n, r = !1, i) {
		if (e !== void 0) {
			let a = this.constructor;
			if (!1 === r && (i = this[e]), n ??= a.getPropertyOptions(e), !((n.hasChanged ?? sr)(i, t) || n.useDefault && n.reflect && i === this._$Ej?.get(e) && !this.hasAttribute(a._$Eu(e, n)))) return;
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
T.elementStyles = [], T.shadowRootOptions = { mode: "open" }, T[w("elementProperties")] = /* @__PURE__ */ new Map(), T[w("finalized")] = /* @__PURE__ */ new Map(), ar?.({ ReactiveElement: T }), (nr.reactiveElementVersions ??= []).push("2.1.2");
// ../node_modules/lit-html/lit-html.js
var lr = globalThis, ur = (e) => e, dr = lr.trustedTypes, ei = dr ? dr.createPolicy("lit-html", { createHTML: (e) => e }) : void 0, ti = "$lit$", E = `lit$${Math.random().toFixed(9).slice(2)}$`, ni = "?" + E, ri = `<${ni}>`, D = document, O = () => D.createComment(""), k = (e) => e === null || typeof e != "object" && typeof e != "function", ii = Array.isArray, ai = (e) => ii(e) || typeof e?.[Symbol.iterator] == "function", oi = "[ 	\n\f\r]", si = /<(?:(!--|\/[^a-zA-Z])|(\/?[a-zA-Z][^>\s]*)|(\/?$))/g, ci = /-->/g, li = />/g, A = RegExp(`>|${oi}(?:([^\\s"'>=/]+)(${oi}*=${oi}*(?:[^ 	
\r"'\`<>=]|("|')|))|$)`, "g"), ui = /'/g, di = /"/g, ea = /^(?:script|style|textarea|title)$/i, ta = (e) => (t, ...n) => ({
	_$litType$: e,
	strings: t,
	values: n
}), j = ta(1), na = ta(2), M = Symbol.for("lit-noChange"), N = Symbol.for("lit-nothing"), ra = /* @__PURE__ */ new WeakMap(), P = D.createTreeWalker(D, 129);
function ia(e, t) {
	if (!ii(e) || !e.hasOwnProperty("raw")) throw Error("invalid template strings array");
	return ei === void 0 ? t : ei.createHTML(t);
}
var aa = (e, t) => {
	let n = e.length - 1, r = [], i, a = t === 2 ? "<svg>" : t === 3 ? "<math>" : "", o = si;
	for (let t = 0; t < n; t++) {
		let n = e[t], s, c, l = -1, u = 0;
		for (; u < n.length && (o.lastIndex = u, (c = o.exec(n)) !== null);) u = o.lastIndex, o === si ? c[1] === "!--" ? o = ci : c[1] === void 0 ? c[2] === void 0 ? c[3] !== void 0 && (o = A) : (ea.test(c[2]) && (i = RegExp("</" + c[2], "g")), o = A) : o = li : o === A ? c[0] === ">" ? (o = i ?? si, l = -1) : c[1] === void 0 ? l = -2 : (l = o.lastIndex - c[2].length, s = c[1], o = c[3] === void 0 ? A : c[3] === "\"" ? di : ui) : o === di || o === ui ? o = A : o === ci || o === li ? o = si : (o = A, i = void 0);
		let d = o === A && e[t + 1].startsWith("/>") ? " " : "";
		a += o === si ? n + ri : l >= 0 ? (r.push(s), n.slice(0, l) + ti + n.slice(l) + E + d) : n + E + (l === -2 ? t : d);
	}
	return [ia(e, a + (e[n] || "<?>") + (t === 2 ? "</svg>" : t === 3 ? "</math>" : "")), r];
}, oa = class e {
	constructor({ strings: t, _$litType$: n }, r) {
		let i;
		this.parts = [];
		let a = 0, o = 0, s = t.length - 1, c = this.parts, [l, u] = aa(t, n);
		if (this.el = e.createElement(l, r), P.currentNode = this.el.content, n === 2 || n === 3) {
			let e = this.el.content.firstChild;
			e.replaceWith(...e.childNodes);
		}
		for (; (i = P.nextNode()) !== null && c.length < s;) {
			if (i.nodeType === 1) {
				if (i.hasAttributes()) for (let e of i.getAttributeNames()) if (e.endsWith(ti)) {
					let t = u[o++], n = i.getAttribute(e).split(E), r = /([.?@])?(.*)/.exec(t);
					c.push({
						type: 1,
						index: a,
						name: r[2],
						strings: n,
						ctor: r[1] === "." ? ua : r[1] === "?" ? da : r[1] === "@" ? eo : la
					}), i.removeAttribute(e);
				} else e.startsWith(E) && (c.push({
					type: 6,
					index: a
				}), i.removeAttribute(e));
				if (ea.test(i.tagName)) {
					let e = i.textContent.split(E), t = e.length - 1;
					if (t > 0) {
						i.textContent = dr ? dr.emptyScript : "";
						for (let n = 0; n < t; n++) i.append(e[n], O()), P.nextNode(), c.push({
							type: 2,
							index: ++a
						});
						i.append(e[t], O());
					}
				}
			} else if (i.nodeType === 8) {
				if (i.data === ni) c.push({
					type: 2,
					index: a
				});
				else {
					let e = -1;
					for (; (e = i.data.indexOf(E, e + 1)) !== -1;) c.push({
						type: 7,
						index: a
					}), e += E.length - 1;
				}
			}
			a++;
		}
	}
	static createElement(e, t) {
		let n = D.createElement("template");
		return n.innerHTML = e, n;
	}
};
function F(e, t, n = e, r) {
	if (t === M) return t;
	let i = r === void 0 ? n._$Cl : n._$Co?.[r], a = k(t) ? void 0 : t._$litDirective$;
	return i?.constructor !== a && (i?._$AO?.(!1), a === void 0 ? i = void 0 : (i = new a(e))._$AT(e, n, r), r === void 0 ? n._$Cl = i : (n._$Co ??= [])[r] = i), i !== void 0 && (t = F(e, i._$AS(e, t.values), i, r)), t;
}
var sa = class {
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
		let { el: { content: t }, parts: n } = this._$AD, r = (e?.creationScope ?? D).importNode(t, !0);
		P.currentNode = r;
		let i = P.nextNode(), a = 0, o = 0, s = n[0];
		for (; s !== void 0;) {
			if (a === s.index) {
				let t;
				s.type === 2 ? t = new ca(i, i.nextSibling, this, e) : s.type === 1 ? t = new s.ctor(i, s.name, s.strings, this, e) : s.type === 6 && (t = new to(i, this, e)), this._$AV.push(t), s = n[++o];
			}
			a !== s?.index && (i = P.nextNode(), a++);
		}
		return P.currentNode = D, r;
	}
	p(e) {
		let t = 0;
		for (let n of this._$AV) n !== void 0 && (n.strings === void 0 ? n._$AI(e[t]) : (n._$AI(e, n, t), t += n.strings.length - 2)), t++;
	}
}, ca = class e {
	get _$AU() {
		return this._$AM?._$AU ?? this._$Cv;
	}
	constructor(e, t, n, r) {
		this.type = 2, this._$AH = N, this._$AN = void 0, this._$AA = e, this._$AB = t, this._$AM = n, this.options = r, this._$Cv = r?.isConnected ?? !0;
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
		e = F(this, e, t), k(e) ? e === N || e == null || e === "" ? (this._$AH !== N && this._$AR(), this._$AH = N) : e !== this._$AH && e !== M && this._(e) : e._$litType$ === void 0 ? e.nodeType === void 0 ? ai(e) ? this.k(e) : this._(e) : this.T(e) : this.$(e);
	}
	O(e) {
		return this._$AA.parentNode.insertBefore(e, this._$AB);
	}
	T(e) {
		this._$AH !== e && (this._$AR(), this._$AH = this.O(e));
	}
	_(e) {
		this._$AH !== N && k(this._$AH) ? this._$AA.nextSibling.data = e : this.T(D.createTextNode(e)), this._$AH = e;
	}
	$(e) {
		let { values: t, _$litType$: n } = e, r = typeof n == "number" ? this._$AC(e) : (n.el === void 0 && (n.el = oa.createElement(ia(n.h, n.h[0]), this.options)), n);
		if (this._$AH?._$AD === r) this._$AH.p(t);
		else {
			let e = new sa(r, this), n = e.u(this.options);
			e.p(t), this.T(n), this._$AH = e;
		}
	}
	_$AC(e) {
		let t = ra.get(e.strings);
		return t === void 0 && ra.set(e.strings, t = new oa(e)), t;
	}
	k(t) {
		ii(this._$AH) || (this._$AH = [], this._$AR());
		let n = this._$AH, r, i = 0;
		for (let a of t) i === n.length ? n.push(r = new e(this.O(O()), this.O(O()), this, this.options)) : r = n[i], r._$AI(a), i++;
		i < n.length && (this._$AR(r && r._$AB.nextSibling, i), n.length = i);
	}
	_$AR(e = this._$AA.nextSibling, t) {
		for (this._$AP?.(!1, !0, t); e !== this._$AB;) {
			let t = ur(e).nextSibling;
			ur(e).remove(), e = t;
		}
	}
	setConnected(e) {
		this._$AM === void 0 && (this._$Cv = e, this._$AP?.(e));
	}
}, la = class {
	get tagName() {
		return this.element.tagName;
	}
	get _$AU() {
		return this._$AM._$AU;
	}
	constructor(e, t, n, r, i) {
		this.type = 1, this._$AH = N, this._$AN = void 0, this.element = e, this.name = t, this._$AM = r, this.options = i, n.length > 2 || n[0] !== "" || n[1] !== "" ? (this._$AH = Array(n.length - 1).fill(/* @__PURE__ */ new String()), this.strings = n) : this._$AH = N;
	}
	_$AI(e, t = this, n, r) {
		let i = this.strings, a = !1;
		if (i === void 0) e = F(this, e, t, 0), (a = !k(e) || e !== this._$AH && e !== M) && (this._$AH = e);
		else {
			let r = e, o, s;
			for (e = i[0], o = 0; o < i.length - 1; o++) (s = F(this, r[n + o], t, o)) === M && (s = this._$AH[o]), a ||= !k(s) || s !== this._$AH[o], s === N ? e = N : e !== N && (e += (s ?? "") + i[o + 1]), this._$AH[o] = s;
		}
		a && !r && this.j(e);
	}
	j(e) {
		e === N ? this.element.removeAttribute(this.name) : this.element.setAttribute(this.name, e ?? "");
	}
}, ua = class extends la {
	constructor() {
		super(...arguments), this.type = 3;
	}
	j(e) {
		this.element[this.name] = e === N ? void 0 : e;
	}
}, da = class extends la {
	constructor() {
		super(...arguments), this.type = 4;
	}
	j(e) {
		this.element.toggleAttribute(this.name, !!e && e !== N);
	}
}, eo = class extends la {
	constructor(e, t, n, r, i) {
		super(e, t, n, r, i), this.type = 5;
	}
	_$AI(e, t = this) {
		if ((e = F(this, e, t, 0) ?? N) === M) return;
		let n = this._$AH, r = e === N && n !== N || e.capture !== n.capture || e.once !== n.once || e.passive !== n.passive, i = e !== N && (n === N || r);
		r && this.element.removeEventListener(this.name, this, n), i && this.element.addEventListener(this.name, this, e), this._$AH = e;
	}
	handleEvent(e) {
		typeof this._$AH == "function" ? this._$AH.call(this.options?.host ?? this.element, e) : this._$AH.handleEvent(e);
	}
}, to = class {
	constructor(e, t, n) {
		this.element = e, this.type = 6, this._$AN = void 0, this._$AM = t, this.options = n;
	}
	get _$AU() {
		return this._$AM._$AU;
	}
	_$AI(e) {
		F(this, e);
	}
};
(0, lr.litHtmlPolyfillSupport)?.(oa, ca), (lr.litHtmlVersions ??= []).push("3.3.3");
var no = (e, t, n) => {
	let r = n?.renderBefore ?? t, i = r._$litPart$;
	if (i === void 0) {
		let e = n?.renderBefore ?? null;
		r._$litPart$ = i = new ca(t.insertBefore(O(), e), e, void 0, n ?? {});
	}
	return i._$AI(e), i;
}, ro = globalThis, I = class extends T {
	constructor() {
		super(...arguments), this.renderOptions = { host: this }, this._$Do = void 0;
	}
	createRenderRoot() {
		let e = super.createRenderRoot();
		return this.renderOptions.renderBefore ??= e.firstChild, e;
	}
	update(e) {
		let t = this.render();
		this.hasUpdated || (this.renderOptions.isConnected = this.isConnected), super.update(e), this._$Do = no(t, this.renderRoot, this.renderOptions);
	}
	connectedCallback() {
		super.connectedCallback(), this._$Do?.setConnected(!0);
	}
	disconnectedCallback() {
		super.disconnectedCallback(), this._$Do?.setConnected(!1);
	}
	render() {
		return M;
	}
};
I._$litElement$ = !0, I.finalized = !0, ro.litElementHydrateSupport?.({ LitElement: I }), (0, ro.litElementPolyfillSupport)?.({ LitElement: I }), (ro.litElementVersions ??= []).push("4.2.2");
// ../node_modules/@lit/reactive-element/decorators/property.js
var io = {
	attribute: !0,
	type: String,
	converter: or,
	reflect: !1,
	hasChanged: sr
}, ao = (e = io, t, n) => {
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
function L(e) {
	return (t, n) => typeof n == "object" ? ao(e, t, n) : ((e, t, n) => {
		let r = t.hasOwnProperty(n);
		return t.constructor.createProperty(n, e), r ? Object.getOwnPropertyDescriptor(t, n) : void 0;
	})(e, t, n);
}
// ../node_modules/@lit/reactive-element/decorators/state.js
function oo(e) {
	return L({
		...e,
		state: !0,
		attribute: !1
	});
}
// ../node_modules/@lit/reactive-element/decorators/base.js
var so = (e, t, n) => (n.configurable = !0, n.enumerable = !0, Reflect.decorate && typeof t != "object" && Object.defineProperty(e, t, n), n);
// \0@oxc-project+runtime@0.163.0/helpers/esm/decorate.js
function R(e, t, n, r) {
	var i = arguments.length, a = i < 3 ? t : r === null ? r = Object.getOwnPropertyDescriptor(t, n) : r, o;
	if (typeof Reflect == "object" && typeof Reflect.decorate == "function") a = Reflect.decorate(e, t, n, r);
	else for (var s = e.length - 1; s >= 0; s--) (o = e[s]) && (a = (i < 3 ? o(a) : i > 3 ? o(t, n, a) : o(t, n)) || a);
	return i > 3 && a && Object.defineProperty(t, n, a), a;
}
// src/components/states.ts
var co = class extends I {
	constructor(...e) {
		super(...e), this.heading = "No data available", this.description = "", this.actionLabel = "";
	}
	static {
		this.styles = C`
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
		return j`
      <div class="wrap" role="status" data-faserf-empty>
        <h3>${this.heading}</h3>
        ${this.description ? j`<p>${this.description}</p>` : null}
        <slot></slot>
        ${this.actionLabel ? j`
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
R([L({ type: String })], co.prototype, "heading", void 0), R([L({ type: String })], co.prototype, "description", void 0), R([L({
	type: String,
	attribute: "action-label"
})], co.prototype, "actionLabel", void 0);
var z = class extends I {
	constructor(...e) {
		super(...e), this.heading = "Something went wrong", this.message = "", this.retryLabel = "Retry", this.hideRetry = !1;
	}
	static {
		this.styles = C`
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
		return j`
      <div class="wrap" role="alert" data-faserf-error>
        <h3>${this.heading}</h3>
        ${this.message ? j`<p>${this.message}</p>` : null}
        <slot></slot>
        ${this.hideRetry ? null : j`<button type="button" data-retry-btn @click=${this._onRetry}>${this.retryLabel}</button>`}
      </div>
    `;
	}
};
R([L({ type: String })], z.prototype, "heading", void 0), R([L({ type: String })], z.prototype, "message", void 0), R([L({
	type: String,
	attribute: "retry-label"
})], z.prototype, "retryLabel", void 0), R([L({
	type: Boolean,
	attribute: "hide-retry"
})], z.prototype, "hideRetry", void 0);
var lo = class extends I {
	constructor(...e) {
		super(...e), this.count = 3, this.height = "1.25rem", this.label = "Loading…";
	}
	static {
		this.styles = C`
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
		return j`
      <div class="stack" role="status" aria-busy="true" aria-label=${this.label} data-faserf-skeleton>
        ${e.map(() => j`<div class="bar" style=${`--skeleton-height:${this.height}`}></div>`)}
      </div>
    `;
	}
};
R([L({ type: Number })], lo.prototype, "count", void 0), R([L({ type: String })], lo.prototype, "height", void 0), R([L({ type: String })], lo.prototype, "label", void 0), customElements.get("faserf-empty-state") || customElements.define("faserf-empty-state", co), customElements.get("faserf-error-state") || customElements.define("faserf-error-state", z), customElements.get("faserf-skeleton") || customElements.define("faserf-skeleton", lo);
// src/view-state.ts
function uo(e) {
	if (!e || typeof e != "object") return !1;
	let t = e.status;
	return t === "loading" || t === "empty" || t === "error" || t === "data";
}
function es(e) {
	return le(e) ? !0 : Array.isArray(e) ? e.length === 0 : e instanceof Map || e instanceof Set ? e.size === 0 : typeof e == "object" && Object.getPrototypeOf(e) === Object.prototype && Object.keys(e).length === 0;
}
function ts(e) {
	if (uo(e)) return e.status === "error" ? {
		...e,
		message: e.message || ut(e.error)
	} : e;
	if (e.loading) return { status: "loading" };
	if (e.error !== null && e.error !== void 0 && e.error !== "") return {
		status: "error",
		error: e.error,
		message: ut(e.error),
		heading: e.errorHeading,
		retryLabel: e.retryLabel
	};
	let t = e.data;
	return t == null || (e.isEmpty ? e.isEmpty(t) : es(t)) ? {
		status: "empty",
		heading: e.emptyHeading,
		description: e.emptyDescription,
		actionLabel: e.emptyActionLabel
	} : {
		status: "data",
		data: t
	};
}
function ns(e, t) {
	let n = ts(e);
	switch (n.status) {
		case "loading": return t.loading();
		case "error": return t.error(n.message, n);
		case "empty": return t.empty(n);
		case "data": return t.data(n.data);
	}
}
function rs(e, t) {
	return ns(e, {
		loading: () => j`
      <faserf-skeleton
        .count=${t.skeletonCount ?? 3}
        .height=${t.skeletonHeight ?? "1.25rem"}
        .label=${t.skeletonLabel ?? "Loading…"}
      ></faserf-skeleton>
    `,
		error: (e, n) => j`
      <faserf-error-state
        .heading=${n.heading ?? t.errorHeading ?? "Something went wrong"}
        .message=${e}
        .retryLabel=${n.retryLabel ?? t.retryLabel ?? "Retry"}
        ?hide-retry=${!t.onRetry}
        @retry=${() => t.onRetry?.()}
      ></faserf-error-state>
    `,
		empty: (e) => j`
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
var is = {
	debug: 10,
	info: 20,
	warning: 30,
	error: 40,
	critical: 50,
	silent: 100
}, as = 4e3, os = 8e3, ss = [
	[/(\bBearer\s+)([A-Za-z0-9._~+/=-]{8,})/gi, "$1[REDACTED_TOKEN]"],
	[/((?:Authorization|X-Api-Key|X-Auth-Token|Cookie)\s*[:=]\s*(?:(?:Bearer|Basic|Token)\s+)?)([^\s;"']+)/gi, "$1[REDACTED_TOKEN]"],
	[/\b([a-zA-Z][a-zA-Z0-9+.-]*:\/\/)([^:@/\s]+):([^@/\s]+)@/g, "$1[REDACTED_CRED]@"],
	[/((?:password|passwd|pwd|secret|token|api[_-]?key|access_token|refresh_token|client_secret)\s*[:=]\s*['"]?)([^\s'",;}\]]+)/gi, "$1[REDACTED_SECRET]"],
	[/\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b/g, "[REDACTED_EMAIL]"]
];
function cs(e) {
	let t = e;
	for (let [e, n] of ss) t = t.replace(e, n);
	return t;
}
function ls(e) {
	try {
		let t = typeof window < "u" ? window.location.origin : "http://localhost", n = new URL(e, t);
		for (let e of Array.from(n.searchParams.keys())) /(token|key|secret|password|auth|sig|session|cookie)/i.test(e) && n.searchParams.set(e, "[REDACTED]");
		return n.toString();
	} catch {
		return cs(e);
	}
}
function us(e = {}) {
	let t = e.source ?? "ui", n = e.level ?? "info", r = e.forwardLevel ?? "warning", i = Math.max(10, e.maxEntries ?? 250), a = Math.max(1, e.batchMaxSize ?? 20), o = Math.max(250, e.flushIntervalMs ?? 2e3), s = Math.max(1, e.rateLimitEvents ?? 30), c = Math.max(1e3, e.rateLimitWindowMs ?? 6e4), l = e.console !== !1, u = e.endpoint, d = e.fetchFn ?? (typeof fetch == "function" ? fetch.bind(globalThis) : void 0), f = [], p = [], m = [], h = /* @__PURE__ */ new Set(), g = null, _ = !1, ee = !1, te = () => {
		let e = f.slice();
		for (let t of h) t(e);
	}, v = () => {
		let e = Date.now();
		for (; m.length > 0 && e - m[0] > c;) m.shift();
		return m.length >= s ? !1 : (m.push(e), !0);
	}, ne = () => {
		g === null && !ee && u && p.length !== 0 && (g = setTimeout(() => {
			g = null, y(!1);
		}, o));
	}, y = async (t = !1) => {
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
	}, b = (e, a, o = {}) => {
		let s = is[e];
		if (s < is[n] && s < is[r]) return;
		let c = cs(String(a ?? "")).slice(0, as), d = o.stack ? cs(String(o.stack)).slice(0, os) : void 0, m = {
			id: `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 8)}`,
			ts: (/* @__PURE__ */ new Date()).toISOString(),
			level: e,
			origin: "frontend",
			source: cs(o.source ?? t).slice(0, 120),
			message: c,
			...d ? { stack: d } : {},
			...o.trace_id ? { trace_id: o.trace_id.slice(0, 64) } : {},
			...o.error_type ? { error_type: o.error_type.slice(0, 120) } : {},
			...o.component ? { component: o.component.slice(0, 120) } : {}
		};
		if (s >= is[n]) {
			if (f.push(m), f.length > i && f.splice(0, f.length - i), l && typeof console < "u") {
				let t = `[${m.level.toUpperCase()}] [${m.source}]`;
				e === "error" || e === "critical" ? console.error(t, m.message) : e === "warning" ? console.warn(t, m.message) : e === "debug" ? console.debug(t, m.message) : console.info(t, m.message);
			}
			te();
		}
		u && s >= is[r] && v() && (p.push(m), e === "critical" || e === "error" ? y(!1) : ne());
	}, re = () => {
		y(!0);
	};
	return typeof window < "u" && window.addEventListener("pagehide", re), {
		debug: (e, t) => b("debug", e, t),
		info: (e, t) => b("info", e, t),
		warning: (e, t) => b("warning", e, t),
		error: (e, t) => b("error", e, t),
		critical: (e, t) => b("critical", e, t),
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
		flush: y,
		dispose: () => {
			ee = !0, g !== null && (clearTimeout(g), g = null), typeof window < "u" && window.removeEventListener("pagehide", re), h.clear();
		}
	};
}
function ds(e, t = {}) {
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
				return r.status >= 500 && e.warning(`HTTP ${r.status} ${ls(a)}`, {
					source: "fetch",
					trace_id: r.headers.get("X-Request-ID") ?? void 0
				}), r;
			} catch (t) {
				throw e.error(`Network error fetching ${ls(a)}: ${t instanceof Error ? t.message : String(t)}`, {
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
var B = {
	dominant: "#3b82f6",
	vibrant: "#8b5cf6",
	muted: "#1e293b",
	onDominant: "#f8fafc",
	onVibrant: "#f8fafc",
	background: "#0b1120",
	oklch: {
		dominant: {
			l: .62,
			c: .18,
			h: 259
		},
		vibrant: {
			l: .61,
			c: .21,
			h: 292
		},
		muted: {
			l: .28,
			c: .04,
			h: 255
		}
	}
}, ec = 48, V = /* @__PURE__ */ new Map();
function H(e) {
	let t = e / 255;
	return t <= .04045 ? t / 12.92 : ((t + .055) / 1.055) ** 2.4;
}
function tc(e, t, n) {
	let r = H(e), i = H(t), a = H(n), o = Math.cbrt(.4122214708 * r + .5363325363 * i + .0514459929 * a), s = Math.cbrt(.2119034982 * r + .6806995451 * i + .1073969566 * a), c = Math.cbrt(.0883024619 * r + .2817188376 * i + .6299787005 * a), l = .2104542553 * o + .793617785 * s - .0040720468 * c, u = 1.9779984951 * o - 2.428592205 * s + .4505937099 * c, d = .0259040371 * o + .7827717662 * s - .808675766 * c, f = Math.sqrt(u * u + d * d), p = (Math.atan2(d, u) * 180 / Math.PI + 360) % 360;
	return {
		l: Number(l.toFixed(3)),
		c: Number(f.toFixed(3)),
		h: Number(p.toFixed(1))
	};
}
function nc(e, t, n) {
	let r = (e) => Math.max(0, Math.min(255, Math.round(e)));
	return `#${r(e).toString(16).padStart(2, "0")}${r(t).toString(16).padStart(2, "0")}${r(n).toString(16).padStart(2, "0")}`;
}
function rc(e, t, n) {
	return .2126 * H(e) + .7152 * H(t) + .0722 * H(n);
}
function ic(e, t, n) {
	let r = rc(e, t, n);
	return 1.05 / (r + .05) >= (r + .05) / .055 ? "#f8fafc" : "#090a0d";
}
function ac(e, t) {
	if (V.has(e) && V.delete(e), V.set(e, t), V.size > ec) {
		let e = V.keys().next().value;
		e !== void 0 && V.delete(e);
	}
	return t;
}
function oc(e, t) {
	if (t && V.has(t)) return ac(t, V.get(t));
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
		dominant: nc(i, a, o),
		vibrant: nc(c, l, u),
		muted: nc(d, f, p),
		onDominant: ic(i, a, o),
		onVibrant: ic(c, l, u),
		background: nc(i * .14, a * .14, o * .18),
		oklch: {
			dominant: tc(i, a, o),
			vibrant: tc(c, l, u),
			muted: tc(d, f, p)
		}
	};
	return t ? ac(t, m) : m;
}
async function sc(e) {
	return e ? V.has(e) ? ac(e, V.get(e)) : typeof document > "u" || typeof Image > "u" ? B : new Promise((t) => {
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
				t(oc(a, e));
			} catch {
				t(B);
			}
		}, n.onerror = () => t(B), n.src = e;
	}) : B;
}
function cc() {
	V.clear();
}
// src/ambient-ribbon.ts
function lc(e) {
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
function uc(e, t, n) {
	let r = Math.max(0, Math.min(1, n));
	if (!t.startsWith("#") || !e.startsWith("#")) return r < .5 ? e : t;
	let i = lc(e), a = lc(t);
	return `rgb(${Math.round(i[0] + (a[0] - i[0]) * r)}, ${Math.round(i[1] + (a[1] - i[1]) * r)}, ${Math.round(i[2] + (a[2] - i[2]) * r)})`;
}
function dc(e, t, n) {
	return !t || n <= 0 ? e : n >= 1 ? t : [
		uc(e[0], t[0], n),
		uc(e[1], t[1], n),
		uc(e[2], t[2], n)
	];
}
var el = class {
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
		let { width: t, height: n } = this.canvas, [r, i, a] = dc(this.opts.fromColors, this.opts.toColors, this.opts.crossfadeProgress);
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
}, tl = class {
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
}, nl = {
	xs: 120,
	fast: 160,
	s: 180,
	base: 240,
	m: 260,
	slow: 360,
	l: 420
}, rl = {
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
	]
};
function il(e, t, n = 1) {
	return Number((2 * e * Math.sqrt(t * n)).toFixed(2));
}
var al = {
	snappy: {
		type: "spring",
		stiffness: 520,
		damping: il(.78, 520),
		mass: 1
	},
	fluid: {
		type: "spring",
		stiffness: 320,
		damping: il(.86, 320),
		mass: 1
	},
	bouncy: {
		type: "spring",
		stiffness: 420,
		damping: il(.58, 420),
		mass: 1
	}
}, ol = {
	scale: 1.06,
	ringWidthPx: 2,
	glowAlpha: .28
}, sl = {
	minContrast: 4.5,
	scrimTop: .32,
	scrimMid: .4,
	scrimBottom: .76,
	tonalSurfaceAlpha: .18
};
function cl(e = "base", t = "emphasized") {
	return {
		type: "tween",
		duration: nl[e] / 1e3,
		ease: rl[t]
	};
}
// src/media-connector.ts
var ll = {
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
function ul(e, t = 1e3, n = 3e4, r = .2, i = Math.random) {
	let a = Math.min(n, t * 2 ** Math.max(0, Math.floor(e)));
	if (r <= 0) return a;
	let o = a * r, s = (i() * 2 - 1) * o;
	return Math.max(100, Math.round(a + s));
}
function dl(e, t) {
	if (t.type === "snapshot") {
		let n = t.rev ?? t.state.rev ?? e.rev;
		return {
			...ll,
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
var eu = class {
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
}, tu = class {
	constructor(e) {
		this.ws = null, this.state = ll, this.phase = "idle", this.attempt = 0, this.reconnectTimer = null, this.closedManually = !1, this.reqCounter = 0, this.pending = /* @__PURE__ */ new Map(), this.opts = {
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
			} else this.state = dl(this.state, n), this.opts.onState?.(this.state);
		}, e.onclose = () => {
			this.ws = null, this.rejectAllPending(/* @__PURE__ */ Error("WebSocket closed")), this.closedManually ? this.setPhase("closed") : this.scheduleReconnect();
		}, e.onerror = () => {
			e.close();
		};
	}
	scheduleReconnect() {
		if (this.reconnectTimer !== null) return;
		let e = ul(this.attempt, this.opts.baseBackoffMs, this.opts.maxBackoffMs);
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
function nu() {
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
function ru(e, t) {
	let n = e.dataset.error;
	if (!n) return;
	let r = (e.getAttribute("aria-describedby") || "").split(/\s+/).filter((e) => e && e !== n);
	t && r.push(n), r.length ? e.setAttribute("aria-describedby", r.join(" ")) : e.removeAttribute("aria-describedby");
}
function iu(e) {
	let t = e.cloneNode(!0);
	return t.querySelectorAll("[aria-hidden=\"true\"]").forEach((e) => e.remove()), (t.textContent || "").replace(/\s+/g, " ").trim();
}
function au(e = document) {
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
		let i = e.labels?.[0], a = i ? `${iu(i)}: ` : "";
		s && clearTimeout(s), r.textContent = "", c = e, s = setTimeout(() => {
			r.textContent = `${a}${iu(n)}`;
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
		f ? (l && !i.has(e) && (u(e), i.add(e)), e.setAttribute("aria-invalid", "true"), ru(e, !0), r.add(e)) : (r.has(e) || e.getAttribute("aria-invalid") !== "true") && (e.setAttribute("aria-invalid", "false"), ru(e, !1), r.delete(e), i.delete(e), c === e && o && (s && clearTimeout(s), o.textContent = ""));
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
// src/components/connector-badge.ts
var ou = {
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
}, U = class extends I {
	constructor(...e) {
		super(...e), this.service = "", this.label = "", this.status = "unconfigured", this.href = "", this.actionLabel = "";
	}
	static {
		this.styles = C`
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
		let e = ou[this.status] ?? ou.unconfigured, t = this.label || this.service || "Service", n = typeof this.latencyMs == "number" && Number.isFinite(this.latencyMs) && this.latencyMs >= 0, r = this.status === "auth_required" ? "Re-auth" : this.status === "unconfigured" ? "Connect" : this.href ? "Open" : "", i = this.actionLabel || r, a = this.status === "auth_required" ? "reauth" : "connect";
		return j`
      <span
        class=${`badge ${e.tone}`}
        role="status"
        data-faserf-connector=${this.service || t}
        data-status=${this.status}
      >
        <span class="dot" aria-hidden="true">${e.icon}</span>
        <span class="label">${t}</span>
        <span class="meta">${e.label}${n ? ` · ${Math.round(this.latencyMs)}ms` : ""}</span>
        ${i && this.href && this.status === "connected" ? j`<a class="link" href=${this.href}>${i}</a>` : i ? j`
                <button type="button" class="action" @click=${() => this._emit(a)}>
                  ${i}
                </button>
              ` : null}
      </span>
    `;
	}
};
R([L({ type: String })], U.prototype, "service", void 0), R([L({ type: String })], U.prototype, "label", void 0), R([L({ type: String })], U.prototype, "status", void 0), R([L({
	type: Number,
	attribute: "latency-ms"
})], U.prototype, "latencyMs", void 0), R([L({ type: String })], U.prototype, "href", void 0), R([L({
	type: String,
	attribute: "action-label"
})], U.prototype, "actionLabel", void 0), customElements.get("faserf-connector-badge") || customElements.define("faserf-connector-badge", U);
// src/components/peer-onboarding.ts
var W = class extends I {
	constructor(...e) {
		super(...e), this.peers = [], this.scanning = !1, this.heading = "Connected FaserF Services", this.description = "Auto-discovered peers on your network via MQTT/mDNS.", this.allowManual = !0, this._manualUrl = "", this._manualError = "";
	}
	static {
		this.styles = C`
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
		return j`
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

        ${this.scanning && !this.peers.length ? j`<faserf-skeleton count="2" height="3.5rem" label="Scanning for peer services"></faserf-skeleton>` : this.peers.length ? j`
                <div class="peer-list">
                  ${this.peers.map((e) => j`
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
                          ${e.capabilities.length ? j`
                                <div class="chips">
                                  ${e.capabilities.map((e) => j`<span class="chip">${e.replace(/_/g, " ")}</span>`)}
                                </div>
                              ` : null}
                        </div>
                      </article>
                    `)}
                </div>
              ` : j`<div class="empty">No peers discovered yet. Start a peer service or add a URL manually below.</div>`}
        ${this.allowManual ? j`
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
                ${this._manualError ? j`<p class="err-msg" role="alert">${this._manualError}</p>` : null}
              </form>
            ` : null}
      </section>
    `;
	}
};
R([L({ type: Array })], W.prototype, "peers", void 0), R([L({ type: Boolean })], W.prototype, "scanning", void 0), R([L({ type: String })], W.prototype, "heading", void 0), R([L({ type: String })], W.prototype, "description", void 0), R([L({
	type: Boolean,
	attribute: "allow-manual"
})], W.prototype, "allowManual", void 0), R([oo()], W.prototype, "_manualUrl", void 0), R([oo()], W.prototype, "_manualError", void 0), customElements.get("faserf-peer-onboarding") || customElements.define("faserf-peer-onboarding", W);
// src/components/app-shell.ts
var G = class extends I {
	constructor(...e) {
		super(...e), this.heading = "", this.subtitle = "", this.hasNav = !1, this.headingLevel = 1;
	}
	static {
		this.styles = C`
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
			case 2: return j`<h2 class="title">${this.heading}</h2>`;
			case 3: return j`<h3 class="title">${this.heading}</h3>`;
			case 4: return j`<h4 class="title">${this.heading}</h4>`;
			case 5: return j`<h5 class="title">${this.heading}</h5>`;
			case 6: return j`<h6 class="title">${this.heading}</h6>`;
			default: return j`<h1 class="title">${this.heading}</h1>`;
		}
	}
	render() {
		return j`
      <a class="skip-link" href="#main-content">Skip to content</a>
      <header>
        <div class="brand">
          <slot name="brand"></slot>
          ${this.heading || this.subtitle ? j`
                <div class="titles">
                  ${this._renderHeading()}
                  ${this.subtitle ? j`<p class="subtitle">${this.subtitle}</p>` : null}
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
R([L({ type: String })], G.prototype, "heading", void 0), R([L({ type: String })], G.prototype, "subtitle", void 0), R([L({
	type: Boolean,
	attribute: "has-nav"
})], G.prototype, "hasNav", void 0), R([L({
	type: Number,
	attribute: "heading-level"
})], G.prototype, "headingLevel", void 0), customElements.get("faserf-app-shell") || customElements.define("faserf-app-shell", G);
// src/components/footer.ts
var su = "https://github.com/FaserF", cu = "https://github.com/FaserF/repo-template", lu = "AI Transparency: Artificial intelligence assists in developing, reviewing, and maintaining FaserF open-source repositories under human oversight.", K = class extends I {
	constructor(...e) {
		super(...e), this.repoUrl = cu, this.profileUrl = su, this.sponsorUrl = "", this.attributionUrl = cu, this.attributionLabel = "FaserF/repo-template", this.showAiNotice = !0, this.aiNotice = lu;
	}
	static {
		this.styles = C`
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
		return j`
      <footer data-faserf-footer>
        <div class="extra"><slot></slot></div>
        <div class="links">
          <a href=${this.repoUrl} target="_blank" rel="noopener noreferrer" data-faserf-footer-repo>
            GitHub Repository ↗
          </a>
          <a href=${this.profileUrl} target="_blank" rel="noopener noreferrer" data-faserf-footer-profile>
            @FaserF ↗
          </a>
          ${this.sponsorUrl ? j`<a href=${this.sponsorUrl} target="_blank" rel="noopener noreferrer" data-faserf-footer-sponsor class="sponsor">♥ Support / Donate</a>` : null}
          <a href=${this.attributionUrl} target="_blank" rel="noopener noreferrer" data-faserf-footer-attribution>
            ${this.attributionLabel}
          </a>
        </div>
        ${this.showAiNotice ? j`<p class="ai" data-faserf-ai-notice>${this.aiNotice}</p>` : null}
      </footer>
    `;
	}
};
R([L({
	type: String,
	attribute: "repo-url"
})], K.prototype, "repoUrl", void 0), R([L({
	type: String,
	attribute: "profile-url"
})], K.prototype, "profileUrl", void 0), R([L({
	type: String,
	attribute: "sponsor-url"
})], K.prototype, "sponsorUrl", void 0), R([L({
	type: String,
	attribute: "attribution-url"
})], K.prototype, "attributionUrl", void 0), R([L({
	type: String,
	attribute: "attribution-label"
})], K.prototype, "attributionLabel", void 0), R([L({
	type: Boolean,
	attribute: "show-ai-notice"
})], K.prototype, "showAiNotice", void 0), R([L({
	type: String,
	attribute: "ai-notice"
})], K.prototype, "aiNotice", void 0), customElements.get("faserf-footer") || customElements.define("faserf-footer", K);
// src/components/theme-switch.ts
var q = class extends I {
	constructor(...e) {
		super(...e), this.theme = "auto", this.oled = !1, this.hideOled = !1, this._onExternalChange = (e) => {
			let t = e.detail;
			t && (this.theme = t.theme, this.oled = t.oled);
		};
	}
	static {
		this.styles = C`
    :host {
      display: inline-flex;
      align-items: center;
      gap: var(--faserf-space-xs, 0.5rem);
      flex-wrap: wrap;
    }
    .group {
      display: inline-flex;
      align-items: center;
      padding: 3px;
      border-radius: var(--faserf-radius-full, 999px);
      border: 1px solid var(--faserf-border, rgba(127, 127, 127, 0.25));
      background: var(--faserf-surface-2, rgba(127, 127, 127, 0.1));
      gap: 2px;
    }
    button {
      appearance: none;
      border: 1px solid transparent;
      background: transparent;
      color: var(--faserf-text-muted, #94a3b8);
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
        background-color var(--faserf-duration-fast, 140ms) var(--faserf-ease-standard, ease),
        color var(--faserf-duration-fast, 140ms) var(--faserf-ease-standard, ease),
        border-color var(--faserf-duration-fast, 140ms) var(--faserf-ease-standard, ease);
    }
    button:hover:not(:disabled) {
      color: var(--faserf-text, #f3f6fb);
    }
    button[aria-pressed="true"],
    button[aria-checked="true"] {
      background: var(--faserf-accent, oklch(0.58 0.17 265));
      color: var(--faserf-on-accent, #ffffff);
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
      button {
        transition: none;
      }
    }
  `;
	}
	connectedCallback() {
		super.connectedCallback();
		let e = _();
		this.theme = e.theme, this.oled = e.oled, v(this.theme, this.oled, { persist: !1 }), this._unwatch = ie((e) => {
			this.theme = e.theme, this.oled = e.oled;
		}), globalThis.document?.documentElement?.addEventListener("faserf:theme-change", this._onExternalChange);
	}
	disconnectedCallback() {
		super.disconnectedCallback(), this._unwatch?.(), globalThis.document?.documentElement?.removeEventListener("faserf:theme-change", this._onExternalChange);
	}
	_selectTheme(e) {
		this.theme = e;
		let t = v(e, this.oled, { persist: !0 });
		this.dispatchEvent(new CustomEvent("change", {
			bubbles: !0,
			composed: !0,
			detail: t
		}));
	}
	_toggleOled() {
		this.oled = !this.oled;
		let e = v(this.theme, this.oled, { persist: !0 });
		this.dispatchEvent(new CustomEvent("change", {
			bubbles: !0,
			composed: !0,
			detail: e
		}));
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
		return j`
      <div class="group" role="radiogroup" aria-label="Color theme">
        ${e.map((e, t) => j`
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
      ${this.hideOled ? null : j`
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
R([L({ type: String })], q.prototype, "theme", void 0), R([L({ type: Boolean })], q.prototype, "oled", void 0), R([L({
	type: Boolean,
	attribute: "hide-oled"
})], q.prototype, "hideOled", void 0), customElements.get("faserf-theme-switch") || customElements.define("faserf-theme-switch", q);
// src/components/about-sheet.ts
var J = class extends I {
	constructor(...e) {
		super(...e), this.open = !1, this.heading = "About", this.version = "", this.license = "MIT", this.githubRepo = "", this.credits = [], this._lastFocus = null;
	}
	static {
		this.styles = C`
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
		return j`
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
              ${e ? j`<a class="action" href=${e} target="_blank" rel="noopener noreferrer">GitHub Repo ↗</a>` : null}
              ${t ? j`<a class="action primary" href=${t} target="_blank" rel="noopener noreferrer">Report Issue ↗</a>` : null}
            </div>
            ${this.credits.length > 0 ? j`
                  <div class="credits">
                    ${this.credits.map((e) => j`<span class="chip">${e}</span>`)}
                  </div>
                ` : null}
            <slot></slot>
          </div>
        </div>
      </dialog>
    `;
	}
};
R([L({
	type: Boolean,
	reflect: !0
})], J.prototype, "open", void 0), R([L({ type: String })], J.prototype, "heading", void 0), R([L({ type: String })], J.prototype, "version", void 0), R([L({ type: String })], J.prototype, "license", void 0), R([L({
	type: String,
	attribute: "github-repo"
})], J.prototype, "githubRepo", void 0), R([L({ type: Array })], J.prototype, "credits", void 0), R([function(e, t) {
	return (t, n, r) => {
		let i = (t) => t.renderRoot?.querySelector(e) ?? null;
		return so(t, n, { get() {
			return i(this);
		} });
	};
}("dialog")], J.prototype, "_dialog", void 0), customElements.get("faserf-about-sheet") || customElements.define("faserf-about-sheet", J);
// src/components/status-banner.ts
var Y = class extends I {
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
		this.styles = C`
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
		return j`
      <div class=${`banner ${e}`} role="status" aria-live="polite" data-faserf-status-banner=${this.mode}>
        <span>${t}</span>
        <div class="actions">
          ${this.mode === "update" ? j`<button type="button" class="primary" @click=${this._onReload}>Reload</button>` : null}
          <button type="button" aria-label="Dismiss status message" @click=${this._onDismiss}>Dismiss</button>
        </div>
      </div>
    `;
	}
};
R([L({ type: String })], Y.prototype, "mode", void 0), R([L({ type: String })], Y.prototype, "message", void 0), R([L({
	type: Boolean,
	attribute: "auto-listen"
})], Y.prototype, "autoListen", void 0), R([oo()], Y.prototype, "_updateCallback", void 0), customElements.get("faserf-status-banner") || customElements.define("faserf-status-banner", Y);
// src/components/toast.ts
var X = class extends I {
	constructor(...e) {
		super(...e), this.open = !1, this.message = "", this.tone = "info", this.actionLabel = "";
	}
	static {
		this.styles = C`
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
		return !this.open || !this.message ? null : j`
      <div class=${`toast ${this.tone}`} role="status" aria-live="polite" data-faserf-toast>
        <span>${this.message}</span>
        <div class="actions">
          ${this.actionLabel ? j`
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
R([L({
	type: Boolean,
	reflect: !0
})], X.prototype, "open", void 0), R([L({ type: String })], X.prototype, "message", void 0), R([L({ type: String })], X.prototype, "tone", void 0), R([L({
	type: String,
	attribute: "action-label"
})], X.prototype, "actionLabel", void 0), customElements.get("faserf-toast") || customElements.define("faserf-toast", X);
// src/components/card.ts
var uu = class extends I {
	constructor(...e) {
		super(...e), this.heading = "", this.subtitle = "", this.interactive = !1;
	}
	static {
		this.styles = C`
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
		return j`
      <article data-faserf-card>
        ${this.heading || this.subtitle ? j`
              <header>
                <div>
                  ${this.heading ? j`<h3>${this.heading}</h3>` : null}
                  ${this.subtitle ? j`<p class="sub">${this.subtitle}</p>` : null}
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
R([L({ type: String })], uu.prototype, "heading", void 0), R([L({ type: String })], uu.prototype, "subtitle", void 0), R([L({
	type: Boolean,
	reflect: !0
})], uu.prototype, "interactive", void 0), customElements.get("faserf-card") || customElements.define("faserf-card", uu);
// src/components/stat.ts
var Z = class extends I {
	constructor(...e) {
		super(...e), this.label = "", this.value = "", this.delta = "", this.trend = "neutral", this.subtitle = "";
	}
	static {
		this.styles = C`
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
		return j`
      <div class="stat" data-faserf-stat>
        <div class="label">${this.label}</div>
        <div class="value">${S(this.value)}</div>
        ${this.delta || this.subtitle ? j`
              <div class="meta">
                ${this.delta ? j`<span class=${`delta ${this.trend}`}>${this.delta}</span>` : null}
                ${this.subtitle ? j`<span>${this.subtitle}</span>` : null}
              </div>
            ` : null}
      </div>
    `;
	}
};
R([L({ type: String })], Z.prototype, "label", void 0), R([L({ type: String })], Z.prototype, "value", void 0), R([L({ type: String })], Z.prototype, "delta", void 0), R([L({ type: String })], Z.prototype, "trend", void 0), R([L({ type: String })], Z.prototype, "subtitle", void 0), customElements.get("faserf-stat") || customElements.define("faserf-stat", Z);
// src/components/data-table.ts
var Q = class extends I {
	constructor(...e) {
		super(...e), this.columns = [], this.rows = [], this.loading = !1, this.error = "", this.emptyTitle = "No records found", this.emptyDescription = "", this.caption = "";
	}
	static {
		this.styles = C`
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
		return this.loading ? j`<faserf-skeleton count="4" height="2.25rem"></faserf-skeleton>` : this.error ? j`
        <faserf-error-state
          heading="Failed to load data"
          .message=${ut(this.error)}
          @retry=${(e) => {
			e.stopPropagation(), this.dispatchEvent(new CustomEvent("retry", {
				bubbles: !0,
				composed: !0
			}));
		}}
        ></faserf-error-state>
      ` : this.rows.length ? j`
      <div class="table-wrap" data-faserf-data-table>
        <table role="table">
          ${this.caption ? j`<caption>${this.caption}</caption>` : null}
          <thead role="rowgroup">
            <tr role="row">
              ${this.columns.map((e) => j`<th scope="col" role="columnheader" class=${`align-${e.align ?? "left"}`}>${e.label}</th>`)}
            </tr>
          </thead>
          <tbody role="rowgroup">
            ${this.rows.map((e) => j`
                <tr role="row">
                  ${this.columns.map((t) => j`
                      <td role="cell" data-label=${t.label} class=${`align-${t.align ?? "left"}`}>
                        ${S(e[t.key])}
                      </td>
                    `)}
                </tr>
              `)}
          </tbody>
        </table>
      </div>
    ` : j`
        <faserf-empty-state
          .heading=${this.emptyTitle}
          .description=${this.emptyDescription}
        ></faserf-empty-state>
      `;
	}
};
R([L({ type: Array })], Q.prototype, "columns", void 0), R([L({ type: Array })], Q.prototype, "rows", void 0), R([L({ type: Boolean })], Q.prototype, "loading", void 0), R([L({ type: String })], Q.prototype, "error", void 0), R([L({
	type: String,
	attribute: "empty-title"
})], Q.prototype, "emptyTitle", void 0), R([L({
	type: String,
	attribute: "empty-description"
})], Q.prototype, "emptyDescription", void 0), R([L({ type: String })], Q.prototype, "caption", void 0), customElements.get("faserf-data-table") || customElements.define("faserf-data-table", Q);
// src/components/charts.ts
var $ = [
	"var(--faserf-accent)",
	"var(--faserf-ok)",
	"var(--faserf-info)",
	"var(--faserf-warn)",
	"var(--faserf-err)",
	"var(--faserf-accent-300)"
];
function du(e, t = 64, n = 22, r = 2) {
	let i = e.filter((e) => typeof e == "number" && Number.isFinite(e));
	if (i.length < 2) return "";
	let a = Math.min(...i), o = Math.max(...i) - a || 1, s = Math.max(1, n - r * 2);
	return i.map((e, c) => {
		let l = c / (i.length - 1) * t, u = n - r - (e - a) / o * s;
		return `${l.toFixed(1)},${u.toFixed(1)}`;
	}).join(" ");
}
function ed(e) {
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
function td(e, t = {}) {
	let n = t.width ?? 64, r = t.height ?? 22, i = du(e, n, r);
	if (!i) return null;
	let a = t.color ?? "var(--faserf-accent)";
	return j`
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
function nd(e, t = {}) {
	let n = e.filter((e) => typeof e.value == "number" && Number.isFinite(e.value));
	if (n.length < 2) return j`<faserf-empty-state heading=${t.emptyHeading ?? "Not enough data points yet"}></faserf-empty-state>`;
	let r = t.width ?? 720, i = t.height ?? 190, a = r - 56 - 12, o = n.map((e) => e.value), s = Math.min(...o), c = Math.max(...o), l = c - s || 1, u = t.color ?? "var(--faserf-accent)", d = t.gradientId ?? "faserf-area-grad", f = t.formatValue ?? ((e) => x(e)), p = n.map((e, t) => ({
		x: 56 + t / (n.length - 1) * a,
		y: i - (e.value - s) / l * (i - 32) - 16,
		p: e
	})), m = ed(p), h = `${m} L ${p[p.length - 1].x.toFixed(1)},${i - 16} L 56,${i - 16} Z`, g = p[t.activeIndex != null && t.activeIndex >= 0 && t.activeIndex < p.length ? t.activeIndex : p.length - 1];
	return j`
    <div style="width:100%;min-width:0;">
      <div style="display:flex;flex-wrap:wrap;gap:10px;align-items:baseline;margin-bottom:8px;font-size:var(--faserf-text-sm,0.875rem);">
        ${g.p.label ? j`<strong>${g.p.label}</strong>` : null}
        <span class="faserf-num" style="font-weight:700;color:${u};">${f(g.p.value)}</span>
        ${g.p.sub ? j`<span style="color:var(--faserf-text-muted);font-size:var(--faserf-text-xs,0.75rem);">${g.p.sub}</span>` : null}
      </div>
      ${na`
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
	].map((e) => na`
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
        <span>${S(n[0].label ?? n[0].x)}</span>
        <span>${S(n[Math.floor(n.length / 2)].label ?? n[Math.floor(n.length / 2)].x)}</span>
        <span>${S(n[n.length - 1].label ?? n[n.length - 1].x)}</span>
      </div>
    </div>
  `;
}
function rd(e, t = {}) {
	let n = e.filter((e) => typeof e.value == "number" && Number.isFinite(e.value) && e.value > 0), r = n.reduce((e, t) => e + t.value, 0);
	if (r <= 0) return j`<faserf-empty-state heading=${t.emptyHeading ?? "No allocation data yet"}></faserf-empty-state>`;
	let i = t.size ?? 164, a = i / 2, o = i / 2, s = Math.max(24, i * .35), c = 2 * Math.PI * s, l = t.formatValue ?? ((e) => x(e)), u = t.selectedIndex ?? null, d = u !== null && u >= 0 && u < n.length ? n[u] : null, f = d ? d.label : t.centerLabel ?? "Total", p = d ? `${l(d.value)} (${(d.value / r * 100).toFixed(1)}%)` : t.centerValue ?? l(r), m = 0;
	return j`
    <div style="display:flex;flex-wrap:wrap;gap:16px;align-items:center;">
      ${na`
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
		return na`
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
		return j`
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
function id(e, t = {}) {
	if (!e.length) return j`<faserf-empty-state heading=${t.emptyHeading ?? "No breakdown data available"}></faserf-empty-state>`;
	let n = e.slice(0, t.maxItems ?? 12), r = Math.max(...n.map((e) => Math.max(0, e.pct ?? e.value)), 1);
	return j`
    <div style="display:flex;flex-direction:column;gap:10px;">
      ${n.map((e) => {
		let n = Math.min(100, Math.max(0, (e.pct ?? e.value) / r * 100)), i = e.color ?? t.defaultColor ?? "var(--faserf-accent)", a = e.displayValue ?? x(e.value), o = e.pct === void 0 ? null : `${e.pct.toFixed(1)}%`;
		return j`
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
                ${o ? j` <span style="color:var(--faserf-text-muted);">· ${o}</span>` : null}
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
export { el as AmbientRibbonEngine, $ as CHART_PALETTE, sl as FASERF_ARTWORK_TOKENS, t as FASERF_BRANDS, s as FASERF_BRAND_ATTR, nl as FASERF_DURATIONS_MS, rl as FASERF_EASINGS, e as FASERF_ECOS, o as FASERF_ECO_ATTR, n as FASERF_ECO_DEFAULT_BRAND, ol as FASERF_FOCUS_TOKENS, oe as FASERF_MISSING, l as FASERF_OLED_ATTR, a as FASERF_OLED_STORAGE_KEY, al as FASERF_SPRINGS, c as FASERF_THEME_ATTR, i as FASERF_THEME_STORAGE_KEY, J as FaserfAboutSheet, G as FaserfAppShell, uu as FaserfCard, U as FaserfConnectorBadge, Q as FaserfDataTable, co as FaserfEmptyState, z as FaserfErrorState, K as FaserfFooter, W as FaserfPeerOnboarding, lo as FaserfSkeleton, Z as FaserfStat, Y as FaserfStatusBanner, q as FaserfThemeSwitch, X as FaserfToast, ll as INITIAL_PLAYBACK_STATE, eu as MediaHubClient, tu as PlaybackSocket, tl as SpoilerVeilEngine, v as applyTheme, au as attachFormValidation, dc as blendPalette, ed as buildSmoothPath, du as buildSparklinePoints, cc as clearPaletteCache, ul as computeBackoffDelay, ic as contrastTextHex, us as createFaserfLogger, nu as createSubmitGuard, cl as createTweenTransition, il as dampingFromRatio, h as detectHaDarkMode, ut as errorMessage, sc as extractArtworkPalette, oc as extractPaletteFromPixels, st as fmtBytes, nt as fmtCurrency, rt as fmtDate, it as fmtDateTime, lt as fmtDuration, x as fmtNumber, tt as fmtPercent, ot as fmtRelative, S as fmtValue, r as getDefaultBrandForEco, _ as getStoredThemeState, ae as initFaserfTheme, ds as installGlobalErrorHandlers, uc as interpolateColor, uo as isAsyncViewState, le as isMissing, ns as matchAsyncView, te as migrateLegacyThemeKey, cs as redactClientLog, dl as reducePlaybackState, rc as relativeLuminance, nd as renderAreaTimeChartSvg, rs as renderAsyncView, id as renderBarComparison, rd as renderDonutChartSvg, td as renderSparklineSvg, ts as resolveAsyncViewState, ce as resolveLocale, g as resolveTheme, tc as rgbToOklch, ls as sanitizeUrlForLog, re as setBrand, b as setEco, y as setStoredOled, ne as setStoredTheme, ie as watchSystemTheme };
