// Writing download events to Workers Analytics Engine, and reading them back for the dashboard.
//
// One data point per request (blobs are strings, the one double is the count):
//   blob1 channel   blob2 version   blob3 kind (setup|portable)   blob4 arch (x64|arm64)
//   blob5 country   blob6 method    blob7 traffic class           blob8 requested (latest|pinned)
//   blob9 file name
// Nothing identifying is written: no IP address, user agent, ASN, referrer or ID of any kind.
// Analytics Engine keeps data for three months, so the dashboard looks back at most 90 days.

import type { Releases } from "./github.ts";
import type { Traffic } from "./classify.ts";

export const DATASET = "circularity_downloads";
export const WINDOWS = [7, 30, 90] as const;

export interface DownloadEvent {
	channel: string;
	version: string;
	kind: string;
	arch: string;
	country: string;
	method: string;
	traffic: Traffic;
	requested: "latest" | "pinned";
	file: string;
}

/** Never throws: a lost data point must not cost anyone their download. */
export function record(dataset: AnalyticsEngineDataset | undefined, e: DownloadEvent): void {
	try {
		dataset?.writeDataPoint({
			indexes: [e.channel],
			blobs: [e.channel, e.version, e.kind, e.arch, e.country, e.method, e.traffic, e.requested, e.file],
			doubles: [1],
		});
	} catch {
		// Analytics Engine unavailable or over its daily limit: the redirect goes ahead regardless.
	}
}

/**
 * Records a positive winget download delta from the hourly GitHub snapshot.
 * Winget snapshots have no country or architecture, so those blobs are written as empty strings
 * and excluded from the country and architecture breakdowns when summarizing. Never throws.
 */
export function recordWingetDelta(
	dataset: AnalyticsEngineDataset | undefined,
	version: string,
	file: string,
	delta: number,
): void {
	if (!Number.isFinite(delta) || delta <= 0) return;
	try {
		dataset?.writeDataPoint({
			indexes: ["winget"],
			blobs: ["winget", version, "setup", "", "", "SNAPSHOT", "download", "pinned", file],
			doubles: [delta],
		});
	} catch {
		// Analytics Engine unavailable or over its daily limit.
	}
}

// ---- Reading -------------------------------------------------------------------------------------

export interface DailyRow {
	t: number;
	channel: string;
	traffic: string;
	n: number;
}

export interface DetailRow {
	country: string;
	version: string;
	kind: string;
	arch: string;
	n: number;
}

// Gateway rows write doubles: [1]; hourly winget snapshot rows write doubles: [delta].
// Analytics Engine defaults missing doubles on older rows to 0, so `if(double1 > 0, double1, 1)`
// sums winget deltas by their value while keeping every gateway row (with or without double1) at 1.
const WEIGHTED_COUNT = "SUM(_sample_interval * if(double1 > 0, double1, 1))";

export function dailyQuery(): string {
	return `SELECT intDiv(toUInt32(timestamp), 86400) * 86400 AS t, blob1 AS channel, blob7 AS traffic,
		${WEIGHTED_COUNT} AS n
		FROM ${DATASET}
		WHERE timestamp > NOW() - INTERVAL '90' DAY
		GROUP BY t, channel, traffic
		ORDER BY t
		FORMAT JSON`;
}

export function detailQuery(days: number): string {
	if (!(WINDOWS as readonly number[]).includes(days)) throw new Error("Unsupported window");
	return `SELECT blob5 AS country, blob2 AS version, blob3 AS kind, blob4 AS arch, ${WEIGHTED_COUNT} AS n
		FROM ${DATASET}
		WHERE timestamp > NOW() - INTERVAL '${days}' DAY AND blob7 = 'download'
		GROUP BY country, version, kind, arch
		FORMAT JSON`;
}

export async function runQuery<T>(accountId: string, token: string, sql: string): Promise<T[]> {
	const response = await fetch(`https://api.cloudflare.com/client/v4/accounts/${accountId}/analytics_engine/sql`, {
		method: "POST",
		headers: { authorization: `Bearer ${token}` },
		body: sql,
		signal: AbortSignal.timeout(8000),
	});
	if (!response.ok) throw new Error(`Analytics Engine answered ${response.status}`);
	const json = (await response.json()) as { data?: Record<string, unknown>[] };
	return (json.data ?? []) as T[];
}

// ---- Shaping for the dashboard (pure) ------------------------------------------------------------

const DAY_S = 86_400;

export interface Count {
	key: string;
	n: number;
}

export interface Summary {
	generatedAt: string;
	days: number;
	trackingSince: string | null;
	requests: { all: number; downloads: number; byTraffic: Record<Traffic, number> };
	channels: Count[];
	daily: { day: string; downloads: number; all: number }[];
	growth: Record<"day" | "week" | "month", { current: number; previous: number }>;
	today: number;
	countries: Count[];
	versions: Count[];
	arch: Count[];
	kinds: Count[];
	github: GitHubSummary | null;
}

export interface GitHubSummary {
	fetchedAt: string;
	total: number;
	/** Downloads of the installer copies only winget links to; winget never passes through this gateway. */
	winget: number;
	releases: { version: string; publishedAt: string; downloads: number; assets: Count[] }[];
}

function tally(rows: { key: string; n: number }[]): Count[] {
	const map = new Map<string, number>();
	for (const r of rows) map.set(r.key, (map.get(r.key) ?? 0) + r.n);
	return [...map].map(([key, n]) => ({ key, n })).sort((a, b) => b.n - a.n || a.key.localeCompare(b.key));
}

const isoDay = (t: number) => new Date(t * 1000).toISOString().slice(0, 10);

export function summarize(
	daily: DailyRow[],
	detail: DetailRow[],
	releases: Releases | null,
	days: number,
	now = Date.now(),
): Summary {
	const rows = daily.map((r) => ({ ...r, t: Number(r.t), n: Number(r.n) }));
	const todayStart = Math.floor(now / 1000 / DAY_S) * DAY_S;
	const windowStart = todayStart - (days - 1) * DAY_S;
	const inWindow = rows.filter((r) => r.t >= windowStart);

	const byTraffic: Record<Traffic, number> = { download: 0, head: 0, bot: 0, automated: 0 };
	for (const r of inWindow) if (r.traffic in byTraffic) byTraffic[r.traffic as Traffic] += r.n;
	const all = Object.values(byTraffic).reduce((a, b) => a + b, 0);

	const downloadsOn = new Map<number, number>();
	const allOn = new Map<number, number>();
	for (const r of rows) {
		allOn.set(r.t, (allOn.get(r.t) ?? 0) + r.n);
		if (r.traffic === "download") downloadsOn.set(r.t, (downloadsOn.get(r.t) ?? 0) + r.n);
	}
	const series = [];
	for (let t = windowStart; t <= todayStart; t += DAY_S)
		series.push({ day: isoDay(t), downloads: downloadsOn.get(t) ?? 0, all: allOn.get(t) ?? 0 });

	// Growth compares whole UTC days, so today's partial count doesn't drag every period down.
	const sumDays = (fromDaysAgo: number, count: number) => {
		let s = 0;
		for (let i = 0; i < count; i++) s += downloadsOn.get(todayStart - (fromDaysAgo + i) * DAY_S) ?? 0;
		return s;
	};
	const growth = {
		day: { current: sumDays(1, 1), previous: sumDays(2, 1) },
		week: { current: sumDays(1, 7), previous: sumDays(8, 7) },
		month: { current: sumDays(1, 30), previous: sumDays(31, 30) },
	};

	const first = rows.length ? Math.min(...rows.map((r) => r.t)) : null;
	const details = detail.map((r) => ({ ...r, n: Number(r.n) }));

	return {
		generatedAt: new Date(now).toISOString(),
		days,
		trackingSince: first === null ? null : isoDay(first),
		requests: { all, downloads: byTraffic.download, byTraffic },
		channels: tally(inWindow.filter((r) => r.traffic === "download").map((r) => ({ key: r.channel, n: r.n }))),
		daily: series,
		growth,
		today: downloadsOn.get(todayStart) ?? 0,
		countries: tally(details.filter((r) => r.country !== "").map((r) => ({ key: r.country, n: r.n }))),
		versions: tally(details.filter((r) => r.version !== "").map((r) => ({ key: r.version, n: r.n }))),
		arch: tally(details.filter((r) => r.arch !== "").map((r) => ({ key: r.arch, n: r.n }))),
		kinds: tally(details.filter((r) => r.kind !== "").map((r) => ({ key: r.kind, n: r.n }))),
		github: releases ? githubSummary(releases) : null,
	};
}

export function githubSummary(releases: Releases): GitHubSummary {
	const list = releases.releases.map((r) => ({
		version: r.version,
		publishedAt: r.publishedAt,
		downloads: r.assets.reduce((a, x) => a + x.downloads, 0),
		assets: r.assets.map((a) => ({ key: a.name, n: a.downloads })),
	}));
	return {
		fetchedAt: new Date(releases.fetchedAt).toISOString(),
		total: list.reduce((a, r) => a + r.downloads, 0),
		winget: list.reduce((a, r) => a + r.assets.reduce((b, x) => b + (x.key.startsWith("winget-") ? x.n : 0), 0), 0),
		releases: list,
	};
}
