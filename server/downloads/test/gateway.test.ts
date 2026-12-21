// Unit tests for the pure parts of the gateway. Run with `npm test` (Node 22.18+ runs TypeScript).
import assert from "node:assert/strict";
import { test } from "node:test";
import { verifyAccess } from "../src/access.ts";
import { classify } from "../src/classify.ts";
import { parseReleases } from "../src/github.ts";
import { githubAssetUrl, parseDownloadPath, resolveAsset, versionFromTag } from "../src/routes.ts";
import { dailyQuery, detailQuery, githubSummary, record, summarize } from "../src/stats.ts";
import { snapshotWinget, WINGET_COUNTS_KEY, type WingetStore } from "../src/winget.ts";

test("download paths parse", () => {
	assert.deepEqual(parseDownloadPath("/web/latest/setup"), { channel: "web", requested: "latest", asset: "setup" });
	assert.deepEqual(parseDownloadPath("/winget/0.7.0/CircularitySetup-0.7.0.exe"), {
		channel: "winget",
		requested: "0.7.0",
		asset: "CircularitySetup-0.7.0.exe",
	});
	assert.equal(parseDownloadPath("/update/0.3.3.1/setup")?.requested, "0.3.3.1");
});

test("anything else is refused", () => {
	for (const bad of [
		"/",
		"/web",
		"/web/latest",
		"/evil/latest/setup",
		"/WEB/latest/setup",
		"/web/latest/setup/",
		"/web/latest/../../x",
		"/web/0.7.0/..",
		"/web/0.7.0/%2e%2e",
		"/web/0.7/setup",
		"/web/v0.7.0/setup",
		"/web/0.7.0/setup?x=1",
		"/web/0.7.0/a%2Fb",
		"/web/0.7.0/https:",
		"//evil.example/x/y",
		"/web/0.7.0/" + "a".repeat(80),
		"/web/1.2.3.4.5/setup",
	])
		assert.equal(parseDownloadPath(bad), null, bad);
});

test("assets resolve to this version's files only", () => {
	assert.deepEqual(resolveAsset("setup", "0.7.0"), { file: "CircularitySetup-0.7.0.exe", kind: "setup", arch: "x64" });
	assert.deepEqual(resolveAsset("PORTABLE", "0.7.0"), { file: "Circularity-0.7.0-portable.zip", kind: "portable", arch: "x64" });
	assert.equal(resolveAsset("circularitysetup-0.7.0.exe", "0.7.0")?.file, "CircularitySetup-0.7.0.exe");
	assert.equal(resolveAsset("setup-arm64", "0.8.0")?.arch, "arm64");
	assert.equal(resolveAsset("CircularitySetup-0.6.2.exe", "0.7.0"), null);
	assert.equal(resolveAsset("notes.txt", "0.7.0"), null);
});

test("redirects only ever point at this repository's release files", () => {
	assert.equal(
		githubAssetUrl("0.7.0", "CircularitySetup-0.7.0.exe"),
		"https://github.com/AtharvGogia/Circularity-for-Windows/releases/download/v0.7.0/CircularitySetup-0.7.0.exe",
	);
	assert.throws(() => githubAssetUrl("0.7.0", "evil.exe"));
	assert.throws(() => githubAssetUrl("../x", "CircularitySetup-../x.exe"));
});

test("tags", () => {
	assert.equal(versionFromTag("v0.7.0"), "0.7.0");
	assert.equal(versionFromTag("0.3.3.1"), "0.3.3.1");
	assert.equal(versionFromTag("nightly"), null);
	assert.equal(versionFromTag(undefined), null);
});

test("traffic classes", () => {
	const chrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36";
	const winget = "winget-cli WindowsPackageManager/1.12.350 DesktopAppInstaller/Microsoft.DesktopAppInstaller v1.27.350.0";
	assert.equal(classify("GET", chrome, 9829), "download");
	assert.equal(classify("HEAD", chrome, 9829), "head");
	assert.equal(classify("GET", winget, 9829), "download");
	assert.equal(classify("GET", winget, 8075), "automated"); // winget from Azure: validation
	assert.equal(classify("GET", chrome, 8075), "download"); // a person on a cloud PC
	assert.equal(classify("GET", "Circularity/0.7.0.0", 24560), "download"); // the app's updater
	assert.equal(classify("GET", "Scoop/1.0 (+http://scoop.sh/) PowerShell/7.5 (Windows NT 10.0; Win64; x64; Desktop)", 3320), "download");
	assert.equal(classify("GET", "curl/8.9.1", 3320), "bot");
	assert.equal(classify("GET", "Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)", 15169), "bot");
	assert.equal(classify("GET", "Mozilla/5.0 (compatible; Discordbot/2.0; +https://discordapp.com)", 16509), "bot");
	assert.equal(classify("GET", "", 3320), "bot");
	assert.equal(classify("GET", null, undefined), "bot");
	assert.equal(classify("GET", "SomeDownloader/2.0", 16509), "automated");
});

test("analytics failures never throw", () => {
	const broken = {
		writeDataPoint() {
			throw new Error("over the limit");
		},
	} as unknown as AnalyticsEngineDataset;
	const e = { channel: "web", version: "0.7.0", kind: "setup", arch: "x64", country: "IN", method: "GET", traffic: "download", requested: "pinned", file: "f" } as const;
	assert.doesNotThrow(() => record(broken, e));
	assert.doesNotThrow(() => record(undefined, e));
	const points: unknown[] = [];
	record({ writeDataPoint: (p: unknown) => points.push(p) } as unknown as AnalyticsEngineDataset, e);
	assert.deepEqual(points, [{ indexes: ["web"], blobs: ["web", "0.7.0", "setup", "x64", "IN", "GET", "download", "pinned", "f"], doubles: [1] }]);
});

test("the detail query only takes known windows", () => {
	assert.match(detailQuery(30), /INTERVAL '30' DAY/);
	assert.throws(() => detailQuery(31));
	assert.throws(() => detailQuery(NaN));
});

test("release list parsing skips drafts and finds the latest full release", () => {
	const r = parseReleases([
		{ tag_name: "v0.8.0-beta", draft: false, prerelease: true, published_at: "2026-12-14T00:00:00Z", assets: [] },
		{ tag_name: "v0.9.0", draft: true, published_at: "2026-12-15T00:00:00Z" },
		{ tag_name: "v0.8.0", prerelease: true, published_at: "2026-12-13T00:00:00Z", assets: [] },
		{ tag_name: "v0.7.0", published_at: "2026-12-10T00:00:00Z", assets: [{ name: "CircularitySetup-0.7.0.exe", download_count: 45, size: 1 }] },
		{ tag_name: "v0.6.2", published_at: "2026-11-20T00:00:00Z", assets: [] },
	]);
	assert.equal(r.latest, "0.7.0");
	assert.deepEqual(r.releases.map((x) => x.version), ["0.8.0", "0.7.0", "0.6.2"]);
	assert.equal(r.releases[1].assets[0].downloads, 45);
	assert.equal(parseReleases({ message: "rate limited" }).latest, null);
});

test("summary: filtered vs unfiltered, growth and the daily series", () => {
	const now = Date.parse("2026-12-15T12:00:00Z");
	const today = Date.parse("2026-12-15T00:00:00Z") / 1000;
	const D = 86400;
	const daily = [
		{ t: today, channel: "web", traffic: "download", n: 3 },
		{ t: today - D, channel: "web", traffic: "download", n: 10 },
		{ t: today - D, channel: "winget", traffic: "download", n: 5 },
		{ t: today - D, channel: "winget", traffic: "automated", n: 4 },
		{ t: today - D, channel: "web", traffic: "head", n: 2 },
		{ t: today - 2 * D, channel: "web", traffic: "download", n: 5 },
		{ t: today - 8 * D, channel: "web", traffic: "download", n: 7 },
		{ t: today - 40 * D, channel: "web", traffic: "bot", n: 9 },
	].map((r) => ({ ...r, t: String(r.t), n: String(r.n) })) as never;
	const detail = [
		{ country: "IN", version: "0.7.0", kind: "setup", arch: "x64", n: "6" },
		{ country: "US", version: "0.7.0", kind: "setup", arch: "x64", n: "2" },
		{ country: "IN", version: "0.6.2", kind: "portable", arch: "x64", n: "1" },
	] as never;
	const s = summarize(daily, detail, null, 7, now);

	assert.equal(s.requests.downloads, 23); // 3 + 15 + 5 (the day-8 row is outside 7 days)
	assert.equal(s.requests.all, 29);
	assert.deepEqual(s.requests.byTraffic, { download: 23, head: 2, bot: 0, automated: 4 });
	assert.equal(s.daily.length, 7);
	assert.equal(s.daily.at(-1)?.day, "2026-12-15");
	assert.deepEqual(s.daily.at(-2), { day: "2026-12-14", downloads: 15, all: 21 });
	assert.equal(s.today, 3);
	assert.deepEqual(s.growth.day, { current: 15, previous: 5 });
	assert.deepEqual(s.growth.week, { current: 20, previous: 7 });
	assert.deepEqual(s.channels, [{ key: "web", n: 18 }, { key: "winget", n: 5 }]);
	assert.deepEqual(s.countries, [{ key: "IN", n: 7 }, { key: "US", n: 2 }]);
	assert.deepEqual(s.versions, [{ key: "0.7.0", n: 8 }, { key: "0.6.2", n: 1 }]);
	assert.equal(s.trackingSince, "2026-11-05");
	assert.equal(s.github, null);
});

// ---- Access --------------------------------------------------------------------------------------

const TEAM = "https://example-team.cloudflareaccess.com";
const AUD = "aud-tag-123";

function b64url(data: Uint8Array | string): string {
	const bytes = typeof data === "string" ? new TextEncoder().encode(data) : data;
	return Buffer.from(bytes).toString("base64url");
}

async function setup() {
	const pair = (await crypto.subtle.generateKey(
		{ name: "RSASSA-PKCS1-v1_5", modulusLength: 2048, publicExponent: new Uint8Array([1, 0, 1]), hash: "SHA-256" },
		true,
		["sign", "verify"],
	)) as CryptoKeyPair;
	const jwk = { ...(await crypto.subtle.exportKey("jwk", pair.publicKey)), kid: "k1" };
	globalThis.fetch = (async (url: string) => {
		assert.equal(String(url), `${TEAM}/cdn-cgi/access/certs`);
		return new Response(JSON.stringify({ keys: [jwk] }));
	}) as typeof fetch;
	const sign = async (payload: object, header: object = { alg: "RS256", kid: "k1" }, key = pair.privateKey) => {
		const head = `${b64url(JSON.stringify(header))}.${b64url(JSON.stringify(payload))}`;
		const sig = new Uint8Array(await crypto.subtle.sign("RSASSA-PKCS1-v1_5", key, new TextEncoder().encode(head)));
		return `${head}.${b64url(sig)}`;
	};
	return { sign };
}

const req = (token?: string) => new Request("https://dl.example/stats/", { headers: token ? { "cf-access-jwt-assertion": token } : {} });

test("Access tokens are verified and everything else fails closed", async () => {
	const { sign } = await setup();
	const now = Math.floor(Date.now() / 1000);
	const good = { aud: [AUD], iss: TEAM, exp: now + 600, nbf: now - 5, email: "me@example.com" };
	const config = { teamDomain: TEAM, audience: AUD };

	assert.equal(await verifyAccess(req(await sign(good)), config), "me@example.com");
	assert.equal(await verifyAccess(req(), config), null);
	assert.equal(await verifyAccess(req("not.a.jwt"), config), null);
	assert.equal(await verifyAccess(req(await sign({ ...good, aud: ["other"] })), config), null);
	assert.equal(await verifyAccess(req(await sign({ ...good, iss: "https://evil.cloudflareaccess.com" })), config), null);
	assert.equal(await verifyAccess(req(await sign({ ...good, exp: now - 3600 })), config), null);
	assert.equal(await verifyAccess(req(await sign(good, { alg: "none", kid: "k1" })), config), null);
	assert.equal(await verifyAccess(req(await sign(good, { alg: "RS256", kid: "unknown" })), config), null);
	// Signed by someone else's key.
	const other = (await crypto.subtle.generateKey(
		{ name: "RSASSA-PKCS1-v1_5", modulusLength: 2048, publicExponent: new Uint8Array([1, 0, 1]), hash: "SHA-256" },
		true,
		["sign", "verify"],
	)) as CryptoKeyPair;
	assert.equal(await verifyAccess(req(await sign(good, undefined, other.privateKey)), config), null);
	// Tampered payload.
	const [h, , s] = (await sign(good)).split(".");
	assert.equal(await verifyAccess(req(`${h}.${b64url(JSON.stringify({ ...good, email: "x" }))}.${s}`), config), null);
	// Not configured: refuse everyone.
	assert.equal(await verifyAccess(req(await sign(good)), { teamDomain: undefined, audience: AUD }), null);
	assert.equal(await verifyAccess(req(await sign(good)), { teamDomain: TEAM, audience: "" }), null);
	assert.equal(await verifyAccess(req(await sign(good)), { teamDomain: "https://<team>.cloudflareaccess.com", audience: AUD }), null);
});

test("winget's installer copy is totalled on its own", () => {
	const gh = githubSummary(
		parseReleases([
			{ tag_name: "v0.8.0", assets: [{ name: "CircularitySetup-0.8.0.exe", download_count: 11 }, { name: "winget-CircularitySetup-0.8.0.exe", download_count: 94 }] },
			{ tag_name: "v0.7.0", assets: [{ name: "CircularitySetup-0.7.0.exe", download_count: 98 }] },
		]),
	);
	assert.equal(gh.winget, 94);
	assert.equal(gh.total, 203);
});

// ---- Hourly winget snapshot ----------------------------------------------------------------------

function memoryStore(initial: Record<string, string> = {}) {
	const map = new Map<string, string>(Object.entries(initial));
	let puts = 0;
	const store: WingetStore = {
		async get(key) {
			return map.get(key) ?? null;
		},
		async put(key, value) {
			puts++;
			map.set(key, value);
		},
	};
	return { store, map, get puts() { return puts; } };
}

function captureDataset() {
	const points: AnalyticsEngineDataPoint[] = [];
	const dataset = { writeDataPoint: (p: AnalyticsEngineDataPoint) => points.push(p) } as unknown as AnalyticsEngineDataset;
	return { dataset, points };
}

test("winget snapshot: first-run seeding writes nothing", async () => {
	const kv = memoryStore();
	const ae = captureDataset();
	const releases = parseReleases([
		{
			tag_name: "v0.8.0",
			assets: [
				{ name: "CircularitySetup-0.8.0.exe", download_count: 11 },
				{ name: "winget-CircularitySetup-0.8.0.exe", download_count: 94 },
			],
		},
		{ tag_name: "v0.7.0", assets: [{ name: "CircularitySetup-0.7.0.exe", download_count: 98 }] },
	]);

	const res = await snapshotWinget(releases, kv.store, ae.dataset);
	assert.deepEqual(res.recorded, []);
	assert.deepEqual(ae.points, []);
	assert.deepEqual(JSON.parse(kv.map.get(WINGET_COUNTS_KEY)!), { "0.8.0": 94 });
	assert.equal(kv.puts, 1);
});

test("winget snapshot: growth writes the delta", async () => {
	const kv = memoryStore({ [WINGET_COUNTS_KEY]: JSON.stringify({ "0.8.0": 94 }) });
	const ae = captureDataset();
	const releases = parseReleases([
		{
			tag_name: "v0.8.0",
			assets: [
				{ name: "CircularitySetup-0.8.0.exe", download_count: 15 },
				{ name: "winget-CircularitySetup-0.8.0.exe", download_count: 101 },
			],
		},
	]);

	const res = await snapshotWinget(releases, kv.store, ae.dataset);
	assert.deepEqual(res.recorded, [{ version: "0.8.0", file: "winget-CircularitySetup-0.8.0.exe", delta: 7 }]);
	assert.deepEqual(ae.points, [
		{
			indexes: ["winget"],
			blobs: ["winget", "0.8.0", "setup", "", "", "SNAPSHOT", "download", "pinned", "winget-CircularitySetup-0.8.0.exe"],
			doubles: [7],
		},
	]);
	assert.deepEqual(JSON.parse(kv.map.get(WINGET_COUNTS_KEY)!), { "0.8.0": 101 });
});

test("winget snapshot: no change writes nothing", async () => {
	const kv = memoryStore({ [WINGET_COUNTS_KEY]: JSON.stringify({ "0.8.0": 94 }) });
	const ae = captureDataset();
	const releases = parseReleases([
		{
			tag_name: "v0.8.0",
			assets: [{ name: "winget-CircularitySetup-0.8.0.exe", download_count: 94 }],
		},
	]);

	const res = await snapshotWinget(releases, kv.store, ae.dataset);
	assert.deepEqual(res.recorded, []);
	assert.deepEqual(ae.points, []);
	assert.equal(kv.puts, 0);
});

test("winget snapshot: a lower count (stale data) never rewinds the stored count", async () => {
	const kv = memoryStore({ [WINGET_COUNTS_KEY]: JSON.stringify({ "0.8.0": 94 }) });
	const ae = captureDataset();
	const releases = parseReleases([
		{
			tag_name: "v0.8.0",
			assets: [{ name: "winget-CircularitySetup-0.8.0.exe", download_count: 80 }],
		},
	]);

	const res = await snapshotWinget(releases, kv.store, ae.dataset);
	assert.deepEqual(res.recorded, []);
	assert.deepEqual(ae.points, []);
	assert.deepEqual(JSON.parse(kv.map.get(WINGET_COUNTS_KEY)!), { "0.8.0": 94 });
	assert.equal(kv.puts, 0);

	// A fresh count afterwards emits only the real growth.
	const later = parseReleases([
		{ tag_name: "v0.8.0", assets: [{ name: "winget-CircularitySetup-0.8.0.exe", download_count: 95 }] },
	]);
	const res2 = await snapshotWinget(later, kv.store, ae.dataset);
	assert.deepEqual(res2.recorded.map((r) => r.delta), [1]);
});

test("winget snapshot: a release missing from the list keeps its stored count", async () => {
	const kv = memoryStore({ [WINGET_COUNTS_KEY]: JSON.stringify({ "0.8.0": 94, "0.7.0": 50 }) });
	const ae = captureDataset();
	const only080 = parseReleases([
		{ tag_name: "v0.8.0", assets: [{ name: "winget-CircularitySetup-0.8.0.exe", download_count: 94 }] },
	]);
	await snapshotWinget(only080, kv.store, ae.dataset);
	const both = parseReleases([
		{ tag_name: "v0.8.0", assets: [{ name: "winget-CircularitySetup-0.8.0.exe", download_count: 94 }] },
		{ tag_name: "v0.7.0", assets: [{ name: "winget-CircularitySetup-0.7.0.exe", download_count: 50 }] },
	]);
	const res = await snapshotWinget(both, kv.store, ae.dataset);
	assert.deepEqual(res.recorded, []);
	assert.deepEqual(ae.points, []);
});

test("winget snapshot: sums multiple winget assets per version; a new release counts from zero", async () => {
	const kv = memoryStore({ [WINGET_COUNTS_KEY]: JSON.stringify({ "0.8.0": 94 }) });
	const ae = captureDataset();
	const releases = parseReleases([
		{
			tag_name: "v0.9.0",
			published_at: "2026-12-20T00:00:00Z",
			assets: [
				{ name: "winget-CircularitySetup-0.9.0.exe", download_count: 10 },
				{ name: "winget-CircularitySetup-0.9.0-arm64.exe", download_count: 3 },
			],
		},
		{
			tag_name: "v0.8.0",
			published_at: "2026-12-17T00:00:00Z",
			assets: [{ name: "winget-CircularitySetup-0.8.0.exe", download_count: 97 }],
		},
	]);

	const res = await snapshotWinget(releases, kv.store, ae.dataset);
	assert.deepEqual(res.recorded, [
		{ version: "0.9.0", file: "winget-CircularitySetup-0.9.0-arm64.exe,winget-CircularitySetup-0.9.0.exe", delta: 13 },
		{ version: "0.8.0", file: "winget-CircularitySetup-0.8.0.exe", delta: 3 },
	]);
	assert.equal(ae.points.length, 2);
	assert.deepEqual(ae.points.map((p) => p.doubles), [[13], [3]]);
	assert.deepEqual(JSON.parse(kv.map.get(WINGET_COUNTS_KEY)!), { "0.9.0": 13, "0.8.0": 97 });
});

test("queries weight rows by double1 with fallback to 1, and summary omits empty country/arch from winget rows", () => {
	assert.match(dailyQuery(), /SUM\(_sample_interval \* if\(double1 > 0, double1, 1\)\) AS n/);
	assert.match(detailQuery(7), /SUM\(_sample_interval \* if\(double1 > 0, double1, 1\)\) AS n/);

	const now = Date.parse("2026-12-15T12:00:00Z");
	const today = Date.parse("2026-12-15T00:00:00Z") / 1000;
	const daily = [
		{ t: today, channel: "web", traffic: "download", n: 3 },
		{ t: today, channel: "winget", traffic: "download", n: 12 },
	];
	const detail = [
		{ country: "IN", version: "0.8.0", kind: "setup", arch: "x64", n: 3 },
		{ country: "", version: "0.8.0", kind: "setup", arch: "", n: 12 },
	];
	const s = summarize(daily, detail, null, 7, now);
	assert.equal(s.requests.downloads, 15);
	assert.deepEqual(s.channels, [
		{ key: "winget", n: 12 },
		{ key: "web", n: 3 },
	]);
	assert.deepEqual(s.countries, [{ key: "IN", n: 3 }]);
	assert.deepEqual(s.arch, [{ key: "x64", n: 3 }]);
	assert.deepEqual(s.versions, [{ key: "0.8.0", n: 15 }]);
	assert.deepEqual(s.kinds, [{ key: "setup", n: 15 }]);
});
