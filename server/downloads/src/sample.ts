// Made-up numbers for working on the dashboard locally (/stats/api/summary?sample=1 on localhost only).
// Clearly fake, and never served in production.
import { parseReleases } from "./github.ts";
import { summarize, type DailyRow, type DetailRow, type Summary } from "./stats.ts";

function random(seed: number) {
	return () => {
		seed = (seed * 1103515245 + 12345) & 0x7fffffff;
		return seed / 0x7fffffff;
	};
}

export function sampleSummary(days: number, now = Date.now()): Summary & { error: string; sample: true } {
	const rnd = random(7);
	const today = Math.floor(now / 86_400_000) * 86_400;
	const daily: DailyRow[] = [];
	const gatewayChannels = { web: 8, update: 4, scoop: 2, direct: 1 } as Record<string, number>;
	let wingetWindowTotal = 0;

	for (let d = 89; d >= 0; d--) {
		const t = today - d * 86_400;
		const trend = 1 + (89 - d) / 60 + (d < 20 && d > 15 ? 2.5 : 0);
		for (const [channel, weight] of Object.entries(gatewayChannels)) {
			daily.push({ t, channel, traffic: "download", n: Math.round(weight * trend * (0.5 + rnd())) });
			daily.push({ t, channel, traffic: "head", n: Math.round(weight * 0.3 * rnd()) });
		}
		daily.push({ t, channel: "web", traffic: "bot", n: Math.round(5 * rnd()) });
		daily.push({ t, channel: "update", traffic: "automated", n: Math.round(2 * rnd()) });

		// Daily winget deltas recorded by the hourly snapshot (download traffic only, no country/arch).
		const wingetDelta = Math.round(6 * trend * (0.4 + rnd()));
		if (wingetDelta > 0) {
			daily.push({ t, channel: "winget", traffic: "download", n: wingetDelta });
			if (d < days) wingetWindowTotal += wingetDelta;
		}
	}

	const countries = ["IN", "US", "DE", "GB", "BR", "JP", "FR", "CA", "PL", "NL", "KR", "AU"];
	const detail: DetailRow[] = [];
	countries.forEach((country, i) => {
		for (const version of ["0.8.0", "0.7.0", "0.6.2"]) {
			const n = Math.round(((180 / (i + 1)) * (version === "0.8.0" ? 1 : version === "0.7.0" ? 0.35 : 0.1) * days) / 30);
			if (n <= 0) continue;
			detail.push({ country, version, kind: "setup", arch: "x64", n });
			if (version === "0.8.0") {
				const portable = Math.round(n / 6);
				if (portable > 0) detail.push({ country, version, kind: "portable", arch: "x64", n: portable });
			}
		}
	});
	// Winget snapshot detail rows carry empty country and arch so they don't distort those breakdowns.
	if (wingetWindowTotal > 0) {
		detail.push({ country: "", version: "0.8.0", kind: "setup", arch: "", n: wingetWindowTotal });
	}

	const releases = parseReleases(
		[
			{
				tag_name: "v0.8.0",
				published_at: "2026-12-17T10:00:00Z",
				assets: [
					{ name: "winget-CircularitySetup-0.8.0.exe", download_count: 94 },
					{ name: "CircularitySetup-0.8.0.exe", download_count: 11 },
					{ name: "Circularity-0.8.0-portable.zip", download_count: 8 },
				],
			},
			{
				tag_name: "v0.7.0",
				published_at: "2026-12-13T10:00:00Z",
				assets: [
					{ name: "CircularitySetup-0.7.0.exe", download_count: 98 },
					{ name: "Circularity-0.7.0-portable.zip", download_count: 6 },
				],
			},
			{
				tag_name: "v0.6.2",
				published_at: "2026-11-20T10:00:00Z",
				assets: [{ name: "CircularitySetup-0.6.2.exe", download_count: 36 }],
			},
			{
				tag_name: "v0.6.1",
				published_at: "2026-11-10T10:00:00Z",
				assets: [{ name: "CircularitySetup-0.6.1.exe", download_count: 21 }],
			},
			{
				tag_name: "v0.6.0",
				published_at: "2026-10-28T10:00:00Z",
				assets: [{ name: "CircularitySetup-0.6.0.exe", download_count: 8 }],
			},
			{
				tag_name: "v0.5.5",
				published_at: "2026-10-12T10:00:00Z",
				assets: [{ name: "CircularitySetup-0.5.5.exe", download_count: 12 }],
			},
			{
				tag_name: "v0.5.4",
				published_at: "2026-09-30T10:00:00Z",
				assets: [{ name: "CircularitySetup-0.5.4.exe", download_count: 4 }],
			},
			{
				tag_name: "v0.5.3",
				published_at: "2026-09-15T10:00:00Z",
				assets: [{ name: "CircularitySetup-0.5.3.exe", download_count: 25 }],
			},
		],
		now,
	);
	return { ...summarize(daily, detail, releases, days, now), error: "Sample data: these numbers are made up.", sample: true };
}
