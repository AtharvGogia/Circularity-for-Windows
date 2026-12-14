// The dashboard: fetches /stats/api/summary and draws it. No libraries.
const $ = (id) => document.getElementById(id);
const fmt = new Intl.NumberFormat("en");
const regionNames = (() => {
	try {
		return new Intl.DisplayNames(["en"], { type: "region" });
	} catch {
		return null;
	}
})();
const CHANNELS = { web: "Website", winget: "winget", update: "In-app updater", scoop: "Scoop", direct: "Direct link" };
const TRAFFIC = {
	download: "Counted downloads",
	head: "HEAD requests",
	bot: "Bots and previews",
	automated: "Automated checks",
};
const KINDS = { setup: "Installer", portable: "Portable zip" };

const params = new URLSearchParams(location.search);
let days = Number(params.get("days")) || 30;
const sample = params.get("sample") === "1";

function country(code) {
	if (code === "XX" || !code) return "Unknown";
	if (code === "T1") return "Tor";
	try {
		return regionNames?.of(code) ?? code;
	} catch {
		return code;
	}
}

function el(tag, attrs = {}, ...children) {
	const node = document.createElement(tag);
	for (const [k, v] of Object.entries(attrs)) node.setAttribute(k, v);
	for (const c of children) node.append(c);
	return node;
}

function bars(id, rows, name = (k) => k, { limit = 10, muted = () => false } = {}) {
	const list = $(id);
	list.replaceChildren();
	const total = rows.reduce((a, r) => a + r.n, 0);
	if (!total) {
		list.append(el("li", { class: "empty" }, "Nothing yet"));
		return;
	}
	let shown = rows;
	if (rows.length > limit) {
		const rest = rows.slice(limit - 1).reduce((a, r) => a + r.n, 0);
		shown = [...rows.slice(0, limit - 1), { key: "__other", n: rest }];
	}
	const max = Math.max(...shown.map((r) => r.n));
	for (const r of shown) {
		const label = r.key === "__other" ? "Other" : name(r.key);
		const fill = el("div", { class: "fill" + (muted(r.key) ? " muted" : "") });
		fill.style.width = `${(r.n / max) * 100}%`;
		const share = Math.round((r.n / total) * 100);
		const value = el("span", { class: "value" }, fmt.format(r.n), el("span", { class: "share" }, `${share}%`));
		list.append(el("li", {}, el("span", { class: "label", title: label }, label), el("div", { class: "track" }, fill), value));
	}
}

function delta({ current, previous }, target) {
	const node = $(target);
	node.className = "note";
	if (!previous && !current) node.textContent = "No downloads in either period";
	else if (!previous) node.textContent = "None the period before";
	else {
		const change = Math.round(((current - previous) / previous) * 100);
		const arrow = change > 0 ? "▲" : change < 0 ? "▼" : "■";
		node.textContent = `${arrow} ${change > 0 ? "+" : ""}${change}% on the period before (${fmt.format(previous)})`;
		if (change > 0) node.classList.add("delta-up");
	}
}

function niceMax(v) {
	if (v <= 4) return 4;
	const p = 10 ** Math.floor(Math.log10(v));
	for (const m of [1, 2, 2.5, 5, 10]) if (m * p >= v) return m * p;
	return v;
}

function timeline(series) {
	const host = $("timeline");
	host.replaceChildren();
	const W = host.clientWidth || 800;
	const H = host.clientHeight || 240;
	const pad = { l: 36, r: 4, t: 8, b: 22 };
	const iw = W - pad.l - pad.r;
	const ih = H - pad.t - pad.b;
	const max = niceMax(Math.max(1, ...series.map((d) => Math.max(d.all, d.downloads))));
	const step = iw / series.length;
	const bw = Math.max(1, Math.min(18, step - 2));
	const y = (v) => pad.t + ih - (v / max) * ih;
	const x = (i) => pad.l + i * step + step / 2;

	const NS = "http://www.w3.org/2000/svg";
	const svg = document.createElementNS(NS, "svg");
	svg.setAttribute("viewBox", `0 0 ${W} ${H}`);
	svg.setAttribute("role", "img");
	svg.setAttribute("aria-label", "Download requests per day; the table below has the same numbers");
	const add = (tag, attrs) => {
		const n = document.createElementNS(NS, tag);
		for (const [k, v] of Object.entries(attrs)) n.setAttribute(k, v);
		svg.append(n);
		return n;
	};

	for (let i = 0; i <= 4; i++) {
		const v = (max / 4) * i;
		add("line", { x1: pad.l, x2: W - pad.r, y1: y(v), y2: y(v), class: i ? "gridline" : "baseline" });
		add("text", { x: pad.l - 6, y: y(v) + 4, "text-anchor": "end", class: "tick" }).textContent = fmt.format(v);
	}
	const wash = add("rect", { class: "hover-wash", y: pad.t, height: ih, width: step, visibility: "hidden" });

	series.forEach((d, i) => {
		if (!d.downloads) return;
		const top = y(d.downloads);
		const h = pad.t + ih - top;
		const r = Math.min(4, bw / 2, h);
		const x0 = x(i) - bw / 2;
		// Rounded top, square at the baseline.
		add("path", {
			class: "bar",
			d: `M${x0},${pad.t + ih}V${top + r}Q${x0},${top} ${x0 + r},${top}H${x0 + bw - r}Q${x0 + bw},${top} ${x0 + bw},${top + r}V${pad.t + ih}Z`,
		});
	});
	add("path", { class: "line", d: series.map((d, i) => `${i ? "L" : "M"}${x(i)},${y(d.all)}`).join("") });

	const labelEvery = Math.ceil(series.length / Math.max(2, Math.floor(iw / 70)));
	series.forEach((d, i) => {
		if (i % labelEvery !== 0 && i !== series.length - 1) return;
		if (i !== series.length - 1 && series.length - 1 - i < labelEvery) return;
		const date = new Date(`${d.day}T00:00:00Z`);
		add("text", { x: x(i), y: H - 4, "text-anchor": "middle", class: "tick" }).textContent = date.toLocaleDateString("en", {
			month: "short",
			day: "numeric",
			timeZone: "UTC",
		});
	});

	const tip = el("div", { class: "tooltip", hidden: "" });
	host.append(svg, tip);
	const hit = add("rect", { class: "hit", x: pad.l, y: 0, width: iw, height: H });
	const show = (clientX) => {
		const box = svg.getBoundingClientRect();
		const px = ((clientX - box.left) / box.width) * W;
		const i = Math.max(0, Math.min(series.length - 1, Math.floor((px - pad.l) / step)));
		const d = series[i];
		wash.setAttribute("x", pad.l + i * step);
		wash.setAttribute("visibility", "visible");
		const date = new Date(`${d.day}T00:00:00Z`).toLocaleDateString("en", { weekday: "short", month: "short", day: "numeric", timeZone: "UTC" });
		tip.replaceChildren(el("strong", {}, date), el("div", {}, `${fmt.format(d.downloads)} download requests`), el("span", {}, `${fmt.format(d.all)} requests in all`));
		tip.hidden = false;
		const left = (x(i) / W) * box.width;
		tip.style.left = `${Math.max(80, Math.min(box.width - 80, left))}px`;
		tip.style.top = `${(y(Math.max(d.all, d.downloads)) / H) * box.height - 8}px`;
	};
	hit.addEventListener("pointermove", (e) => show(e.clientX));
	hit.addEventListener("pointerdown", (e) => show(e.clientX)); // a tap on touch screens
	hit.addEventListener("pointerleave", () => {
		tip.hidden = true;
		wash.setAttribute("visibility", "hidden");
	});

	const body = $("timeline-table").tBodies[0];
	body.replaceChildren(
		...[...series].reverse().map((d) => el("tr", {}, el("td", {}, d.day), el("td", {}, fmt.format(d.downloads)), el("td", {}, fmt.format(d.all)))),
	);
}

function github(gh) {
	const body = $("gh-table").tBodies[0];
	if (!gh) {
		$("gh-total").textContent = "Unavailable";
		body.replaceChildren();
		return;
	}
	$("gh-total").textContent = `${fmt.format(gh.total)} downloads in all`;
	body.replaceChildren(
		...gh.releases.map((r) =>
			el(
				"tr",
				{},
				el("td", {}, `v${r.version}`),
				el("td", {}, r.publishedAt ? r.publishedAt.slice(0, 10) : "–"),
				el("td", {}, r.assets.map((a) => `${a.key} (${fmt.format(a.n)})`).join(", ") || "No files"),
				el("td", {}, fmt.format(r.downloads)),
			),
		),
	);
}

let last = null;

function render(s) {
	last = s;
	const since = s.trackingSince ? `tracking since ${s.trackingSince}` : "no requests recorded yet";
	$("meta").textContent = `Last ${s.days} days, ${since}, updated ${new Date(s.generatedAt).toLocaleTimeString("en", { hour: "2-digit", minute: "2-digit" })}`;
	const notice = $("notice");
	notice.hidden = !s.error;
	notice.textContent = s.error ?? "";

	$("t-downloads").textContent = fmt.format(s.requests.downloads);
	$("t-all").textContent = fmt.format(s.requests.all);
	const excluded = s.requests.all - s.requests.downloads;
	$("t-excluded").textContent = `${fmt.format(excluded)} left out of the count as HEAD, bot or automated`;
	$("t-today").textContent = fmt.format(s.today);

	for (const k of ["day", "week", "month"]) {
		$(`g-${k}`).textContent = fmt.format(s.growth[k].current);
		delta(s.growth[k], `g-${k}-d`);
	}

	timeline(s.daily);
	bars("channels", s.channels, (k) => CHANNELS[k] ?? k);
	const traffic = Object.entries(s.requests.byTraffic).map(([key, n]) => ({ key, n })).sort((a, b) => b.n - a.n);
	bars("traffic", traffic, (k) => TRAFFIC[k] ?? k, { muted: (k) => k !== "download" });
	bars("countries", s.countries, country, { limit: 12 });
	bars("versions", s.versions, (k) => `v${k}`);
	bars("arch", s.arch, (k) => (k === "arm64" ? "ARM64" : k));
	bars("kinds", s.kinds, (k) => KINDS[k] ?? k);
	github(s.github);
}

async function load() {
	for (const b of document.querySelectorAll(".range button")) b.setAttribute("aria-pressed", String(Number(b.dataset.days) === days));
	$("meta").textContent = "Loading…";
	try {
		const response = await fetch(`/stats/api/summary?days=${days}${sample ? "&sample=1" : ""}`, { credentials: "same-origin" });
		if (!response.ok) throw new Error(`The server answered ${response.status}`);
		render(await response.json());
	} catch (e) {
		$("meta").textContent = "Couldn't load the numbers";
		const notice = $("notice");
		notice.hidden = false;
		notice.textContent = `${e.message}. Reload the page to try again; if your sign-in expired, it will ask you to sign in.`;
	}
}

document.querySelector(".range").addEventListener("click", (e) => {
	const b = e.target.closest("button[data-days]");
	if (!b) return;
	days = Number(b.dataset.days);
	const url = new URL(location.href);
	url.searchParams.set("days", String(days));
	history.replaceState(null, "", url);
	load();
});

let resizeTimer;
addEventListener("resize", () => {
	clearTimeout(resizeTimer);
	resizeTimer = setTimeout(() => last && timeline(last.daily), 150);
});

load();
