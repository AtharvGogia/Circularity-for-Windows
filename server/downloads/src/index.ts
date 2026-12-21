// Circularity's download gateway and its private dashboard.
//
//   GET|HEAD /{channel}/{version}/{asset}   302 to the GitHub release file; the request is counted
//   GET /stats/                             the dashboard (Cloudflare Access, and the token is checked here)
//   GET /stats/api/summary?days=7|30|90     the dashboard's data
//   GET /healthz                            "ok", never counted
//
// The gateway never proxies installer bytes: GitHub serves the file, so its SHA256 (checked by winget
// and Scoop) and GitHub's own download count are unchanged. Analytics and lookups are best-effort; if
// either fails, the person still gets their redirect.
import { env } from "cloudflare:workers";
import { verifyAccess } from "./access.ts";
import { classify } from "./classify.ts";
import { getReleases, latestFromRedirect } from "./github.ts";
import { githubAssetUrl, parseDownloadPath, RELEASES_PAGE, resolveAsset, type DownloadRequest } from "./routes.ts";
import { sampleSummary } from "./sample.ts";
import { snapshotWinget } from "./winget.ts";
import {
	dailyQuery,
	detailQuery,
	record,
	runQuery,
	summarize,
	WINDOWS,
	type DailyRow,
	type DetailRow,
} from "./stats.ts";
import dashboardHtml from "./dashboard/index.html?raw";
import dashboardJs from "./dashboard/app.js?raw";
import dashboardCss from "./dashboard/app.css?raw";

const SITE = "https://circularity.atharvgogia.in/";
/** Optional secret (not declared in the config, so deploys don't require it): raises GitHub's rate limit. */
const githubToken = () => (env as unknown as { GITHUB_TOKEN?: string }).GITHUB_TOKEN;
const SUMMARY_TTL_S = 300;

function text(body: string, status = 200, headers: Record<string, string> = {}): Response {
	return new Response(body, {
		status,
		headers: { "content-type": "text/plain; charset=utf-8", "cache-control": "no-store", ...headers },
	});
}

function redirect(location: string): Response {
	return new Response(null, {
		status: 302,
		headers: {
			location,
			// Never cached, so every download passes through and is counted once.
			"cache-control": "no-store",
			"referrer-policy": "no-referrer",
			"x-robots-tag": "noindex",
		},
	});
}

// ---- Downloads -----------------------------------------------------------------------------------

async function download(request: Request, req: DownloadRequest, ctx: ExecutionContext): Promise<Response> {
	const cf = request.cf as IncomingRequestCfProperties | undefined;
	const base = {
		channel: req.channel,
		country: typeof cf?.country === "string" ? cf.country : "XX",
		method: request.method,
		traffic: classify(request.method, request.headers.get("user-agent"), cf?.asn),
		requested: req.requested === "latest" ? ("latest" as const) : ("pinned" as const),
	};

	try {
		let releases = await getReleases(githubToken(), ctx);
		let version = req.requested === "latest" ? (releases?.latest ?? (await latestFromRedirect())) : req.requested;
		if (!version) {
			// GitHub can't be reached at all: send people to the releases page rather than fail.
			record(env.DOWNLOADS, { ...base, version: "unknown", kind: "unknown", arch: "unknown", file: "unknown" });
			return redirect(`${RELEASES_PAGE}/latest`);
		}

		const asset = resolveAsset(req.asset, version);
		if (!asset) return text("Not found", 404);

		if (releases) {
			const has = () => releases!.releases.find((r) => r.version === version)?.assets.some((a) => a.name === asset.file);
			// A release published in the last few minutes may not be in the cached list yet.
			if (!has()) releases = (await getReleases(githubToken(), ctx, { refreshIfOlderThanMs: 60_000 })) ?? releases;
			if (!has()) return text("Not found", 404);
		}

		record(env.DOWNLOADS, { ...base, version, kind: asset.kind, arch: asset.arch, file: asset.file });
		return redirect(githubAssetUrl(version, asset.file));
	} catch {
		// Something unexpected: a pinned version still has a deterministic URL.
		const asset = req.requested === "latest" ? null : resolveAsset(req.asset, req.requested);
		return redirect(asset ? githubAssetUrl(req.requested, asset.file) : `${RELEASES_PAGE}/latest`);
	}
}

// ---- Dashboard -----------------------------------------------------------------------------------

/** Local development (`cf dev`) skips Access; production hostnames never resolve to localhost. */
function isLocal(url: URL): boolean {
	return url.hostname === "localhost" || url.hostname === "127.0.0.1";
}

const DASHBOARD_HEADERS = {
	"cache-control": "private, no-store",
	"content-security-policy":
		"default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'",
	"x-content-type-options": "nosniff",
	"referrer-policy": "no-referrer",
	"x-robots-tag": "noindex",
};

function asset(body: string, type: string): Response {
	return new Response(body, { headers: { "content-type": type, ...DASHBOARD_HEADERS } });
}

async function summary(url: URL, ctx: ExecutionContext): Promise<Response> {
	const days = Number(url.searchParams.get("days") ?? 30);
	if (!(WINDOWS as readonly number[]).includes(days)) return text("days must be 7, 30 or 90", 400);
	const json = (body: unknown) => asset(JSON.stringify(body), "application/json");

	if (isLocal(url) && url.searchParams.get("sample") === "1") return json(sampleSummary(days));

	const cacheKey = `https://circularity-downloads.internal/summary/${days}`;
	const hit = await caches.default.match(cacheKey).catch(() => undefined);
	if (hit) return json(await hit.json());

	const releases = await getReleases(githubToken(), ctx);
	const accountId = env.CF_ACCOUNT_ID;
	const token = env.ANALYTICS_TOKEN;
	let daily: DailyRow[] = [];
	let detail: DetailRow[] = [];
	let error: string | null = null;
	if (!accountId || !token || accountId.startsWith("<")) {
		error = "Analytics isn't configured yet: set CF_ACCOUNT_ID and the ANALYTICS_TOKEN secret.";
	} else {
		const [a, b] = await Promise.allSettled([
			runQuery<DailyRow>(accountId, token, dailyQuery()),
			runQuery<DetailRow>(accountId, token, detailQuery(days)),
		]);
		if (a.status === "fulfilled") daily = a.value;
		if (b.status === "fulfilled") detail = b.value;
		if (a.status === "rejected" || b.status === "rejected") error = "Couldn't read Analytics Engine; showing what loaded.";
	}

	const body = { ...summarize(daily, detail, releases, days), error };
	// Not cached when GitHub was unreachable, so Retry can pick up its recovery.
	if (!error && body.github)
		ctx.waitUntil(
			caches.default
				.put(cacheKey, new Response(JSON.stringify(body), { headers: { "cache-control": `max-age=${SUMMARY_TTL_S}` } }))
				.catch(() => {}),
		);
	return json(body);
}

async function dashboard(request: Request, url: URL, ctx: ExecutionContext): Promise<Response> {
	if (!isLocal(url)) {
		const who = await verifyAccess(request, { teamDomain: env.ACCESS_TEAM_DOMAIN, audience: env.ACCESS_AUD });
		if (!who) return text("Forbidden", 403, { "x-robots-tag": "noindex" });
	}
	const path = url.pathname;
	if (path === "/stats") return redirect("/stats/");
	if (path === "/stats/") return asset(dashboardHtml, "text/html; charset=utf-8");
	if (path === "/stats/app.js") return asset(dashboardJs, "text/javascript; charset=utf-8");
	if (path === "/stats/app.css") return asset(dashboardCss, "text/css; charset=utf-8");
	if (path === "/stats/api/summary") return summary(url, ctx);
	return text("Not found", 404);
}

// ---- Entry ---------------------------------------------------------------------------------------

export default {
	async fetch(request, _env, ctx) {
		const url = new URL(request.url);
		const path = url.pathname;
		const method = request.method;

		if (path === "/healthz") return text("ok");
		if (path === "/robots.txt") return text("User-agent: *\nDisallow: /\n");
		if (path === "/stats" || path.startsWith("/stats/")) {
			if (method !== "GET") return text("Method not allowed", 405, { allow: "GET" });
			return dashboard(request, url, ctx);
		}
		if (path === "/") return redirect(SITE);

		const req = parseDownloadPath(path);
		if (!req) return text("Not found", 404);
		if (method !== "GET" && method !== "HEAD") return text("Method not allowed", 405, { allow: "GET, HEAD" });
		return download(request, req, ctx);
	},

	async scheduled(_controller, _env, ctx) {
		const releases = await getReleases(githubToken(), ctx);
		await snapshotWinget(releases, env.WINGET_STATE, env.DOWNLOADS);
	},
} satisfies ExportedHandler;
