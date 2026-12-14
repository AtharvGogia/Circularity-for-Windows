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
	const channels = { web: 9, winget: 5, update: 4, scoop: 1, direct: 1 } as Record<string, number>;
	for (let d = 89; d >= 0; d--) {
		const t = today - d * 86_400;
		const trend = 1 + (89 - d) / 60 + (d < 20 && d > 15 ? 2.5 : 0);
		for (const [channel, weight] of Object.entries(channels)) {
			daily.push({ t, channel, traffic: "download", n: Math.round(weight * trend * (0.5 + rnd())) });
			daily.push({ t, channel, traffic: "head", n: Math.round(weight * 0.3 * rnd()) });
			if (channel === "winget") daily.push({ t, channel, traffic: "automated", n: Math.round(2 * rnd()) });
		}
		daily.push({ t, channel: "web", traffic: "bot", n: Math.round(6 * rnd()) });
	}
	const countries = ["IN", "US", "DE", "GB", "BR", "JP", "FR", "CA", "PL", "NL", "KR", "AU"];
	const detail: DetailRow[] = [];
	countries.forEach((country, i) => {
		for (const version of ["0.7.0", "0.6.2", "0.6.1"]) {
			const n = Math.round((400 / (i + 1)) * (version === "0.7.0" ? 1 : version === "0.6.2" ? 0.3 : 0.08) * days / 30);
			detail.push({ country, version, kind: "setup", arch: "x64", n });
			if (version === "0.7.0") detail.push({ country, version, kind: "portable", arch: "x64", n: Math.round(n / 6) });
		}
	});
	const releases = parseReleases(
		[
			{ tag_name: "v0.7.0", published_at: "2026-12-10T10:00:00Z", assets: [{ name: "CircularitySetup-0.7.0.exe", download_count: 45 }, { name: "Circularity-0.7.0-portable.zip", download_count: 3 }] },
			{ tag_name: "v0.6.2", published_at: "2026-11-20T10:00:00Z", assets: [{ name: "CircularitySetup-0.6.2.exe", download_count: 36 }] },
			{ tag_name: "v0.6.1", published_at: "2026-11-10T10:00:00Z", assets: [{ name: "CircularitySetup-0.6.1.exe", download_count: 21 }] },
		],
		now,
	);
	return { ...summarize(daily, detail, releases, days, now), error: "Sample data: these numbers are made up.", sample: true };
}
