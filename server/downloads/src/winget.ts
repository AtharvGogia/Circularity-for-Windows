// Hourly snapshot of GitHub's winget asset download counts.
//
// winget never passes through this gateway: its manifest points directly at a separate copy of the
// installer (`winget-CircularitySetup-x.y.z.exe`). GitHub only reports a running total per asset
// with no dates, so an hourly cron compares each version's winget total against the last-seen value
// in KV and writes the positive delta as one Analytics Engine data point per version.
//
// The very first run seeds every version silently, so the counts from before tracking started never
// show up as a spike. After that, a release that appears for the first time counts from zero, so the
// downloads in its first hour are kept. Stored counts only ever go up: a lower or missing count (a stale
// cached release list, or a release that dropped off the list) keeps the old value, so the same
// downloads can never be counted twice.

import type { Releases } from "./github.ts";
import { recordWingetDelta } from "./stats.ts";

export const WINGET_COUNTS_KEY = "winget:counts";

export interface WingetStore {
	get(key: string): Promise<string | null>;
	put(key: string, value: string): Promise<void>;
}

export interface WingetVersionCount {
	version: string;
	file: string;
	downloads: number;
}

/** Sums all `winget-*` assets per release version. Releases with no winget asset are omitted. */
export function wingetCountsByVersion(releases: Releases): WingetVersionCount[] {
	const out: WingetVersionCount[] = [];
	for (const r of releases.releases) {
		const assets = r.assets.filter((a) => a.name.startsWith("winget-"));
		if (!assets.length) continue;
		const downloads = assets.reduce((sum, a) => sum + a.downloads, 0);
		const file = assets.length === 1 ? assets[0].name : assets.map((a) => a.name).sort().join(",");
		out.push({ version: r.version, file, downloads });
	}
	return out;
}

function parseStored(raw: string | null): Record<string, number> {
	if (!raw) return {};
	try {
		const parsed = JSON.parse(raw) as unknown;
		if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) return {};
		const out: Record<string, number> = {};
		for (const [version, count] of Object.entries(parsed as Record<string, unknown>)) {
			if (typeof count === "number" && Number.isFinite(count) && count >= 0) out[version] = count;
		}
		return out;
	} catch {
		return {};
	}
}

export interface SnapshotResult {
	recorded: { version: string; file: string; delta: number }[];
	stored: Record<string, number>;
}

export async function snapshotWinget(
	releases: Releases | null,
	store: WingetStore | undefined,
	dataset: AnalyticsEngineDataset | undefined,
): Promise<SnapshotResult> {
	if (!releases || !releases.releases.length || !store) return { recorded: [], stored: {} };

	const current = wingetCountsByVersion(releases);
	const raw = await store.get(WINGET_COUNTS_KEY);
	const previous = parseStored(raw);
	const next: Record<string, number> = { ...previous };
	const recorded: { version: string; file: string; delta: number }[] = [];
	let changed = raw === null && current.length > 0;

	for (const item of current) {
		if (raw === null) {
			next[item.version] = item.downloads; // First run ever: seed silently.
			continue;
		}
		const prev = previous[item.version] ?? 0; // A new release counts from zero.
		if (item.downloads > prev) {
			next[item.version] = item.downloads;
			recorded.push({ version: item.version, file: item.file, delta: item.downloads - prev });
			changed = true;
		}
	}

	// Save the new watermark before writing data points so a KV failure can't cause double-counting.
	if (changed) {
		await store.put(WINGET_COUNTS_KEY, JSON.stringify(next));
	}

	for (const r of recorded) {
		recordWingetDelta(dataset, r.version, r.file, r.delta);
	}

	return { recorded, stored: next };
}
