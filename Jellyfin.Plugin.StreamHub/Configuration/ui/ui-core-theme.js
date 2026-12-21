// src/theme.ts
var e = "faserf-theme", t = "faserf-oled", n = "data-faserf-eco", r = "data-faserf-theme", i = "data-faserf-oled", a = [
	"faserf_addon_theme",
	"faserf_theme",
	"faserf-theme-pref",
	"theme"
];
function o(e) {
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
function s(e) {
	try {
		return globalThis.localStorage?.getItem(e) ?? null;
	} catch {
		return null;
	}
}
function c(e, t) {
	try {
		globalThis.localStorage?.setItem(e, t);
	} catch {}
}
function l(e) {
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
	return null;
}
function u(e, t) {
	if (typeof e?.themes?.darkMode == "boolean") return e.themes.darkMode;
	let n = t ?? globalThis.document?.documentElement;
	if (n && typeof globalThis.getComputedStyle == "function") {
		let e = l(globalThis.getComputedStyle(n).getPropertyValue("--primary-background-color"));
		if (e !== null) return e < .5;
	}
	return null;
}
function d(e, t, n) {
	if (e === "light") return "light";
	if (e === "dark") return "dark";
	let r = u(t, n);
	return r === null ? typeof globalThis.matchMedia == "function" && globalThis.matchMedia("(prefers-color-scheme: light)").matches ? "light" : "dark" : r ? "dark" : "light";
}
function f(n = globalThis.document?.documentElement ?? null) {
	let r = s(e), i = s(t), l = o(r);
	if (l) {
		let n = i === "1" || i !== "0" && !!l.oled;
		return r !== l.theme && c(e, l.theme), i === null && l.oled !== void 0 && c(t, n ? "1" : "0"), {
			theme: l.theme,
			oled: n
		};
	}
	for (let n of a) {
		let r = o(s(n));
		if (r) {
			let n = !!r.oled;
			return c(e, r.theme), c(t, n ? "1" : "0"), {
				theme: r.theme,
				oled: n
			};
		}
	}
	let u = o(n?.getAttribute("data-faserf-theme"));
	if (u) {
		let n = !!u.oled;
		return c(e, u.theme), c(t, n ? "1" : "0"), {
			theme: u.theme,
			oled: n
		};
	}
	return {
		theme: "auto",
		oled: i === "1"
	};
}
function p(a, o, s) {
	let l = s?.root ?? globalThis.document?.documentElement ?? null, u = d(a, s?.hass, l), f = u === "dark" && o;
	return s?.persist !== !1 && (c(e, a), c(t, o ? "1" : "0")), l && (l.setAttribute(r, a), l.style.colorScheme = u, f ? l.setAttribute(i, "") : l.removeAttribute(i), s?.eco && l.setAttribute(n, s.eco), l.dispatchEvent(new CustomEvent("faserf:theme-change", {
		bubbles: !0,
		detail: {
			theme: a,
			oled: o,
			resolved: u
		}
	}))), {
		theme: a,
		oled: o,
		resolved: u
	};
}
function ee(e, t, n) {
	let { oled: r } = f(t);
	return p(e, r, {
		root: t,
		hass: n,
		persist: !0
	});
}
function te(e, t, n) {
	let { theme: r } = f(t);
	return p(r, e, {
		root: t,
		hass: n,
		persist: !0
	});
}
function ne(e, t = globalThis.document?.documentElement ?? null) {
	t && t.setAttribute(n, e);
}
function re(e, t) {
	if (typeof globalThis.matchMedia != "function") return () => void 0;
	let n = globalThis.matchMedia("(prefers-color-scheme: light)"), r = () => {
		let n = f(t?.root);
		n.theme === "auto" && e(p("auto", n.oled, {
			root: t?.root,
			hass: t?.hass,
			persist: !1
		}));
	};
	return n.addEventListener?.("change", r), () => n.removeEventListener?.("change", r);
}
function ie(e) {
	let t = f(e?.root);
	return p(s("faserf-theme") === null ? e?.defaultTheme ?? t.theme : t.theme, t.oled, {
		root: e?.root,
		eco: e?.eco,
		hass: e?.hass,
		persist: !1
	});
}
export { e, t, n, r, i, u, d, f, p, ee, te, ne, re, ie };
