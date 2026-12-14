// What the gateway needs from GitHub: which releases exist, their files, the latest version, and the
// download counts GitHub keeps. One API call fetches all of it, and it's cached at two levels (this
// isolate's memory and Cloudflare's cache) for 10 minutes, so GitHub's 60-an-hour unauthenticated
// limit is never close. If GitHub can't be reached, the last good copy is used, and failing that the
// gateway still redirects: analytics and lookups never stand between a person and a download.

import { REPOSITORY, versionFromTag } from "./routes.ts";

export interface ReleaseAsset {
	name: string;
	downloads: number;
	size: number;
}

export interface Release {
	version: string;
	publishedAt: string;
	prerelease: boolean;
	assets: ReleaseAsset[];
}

export interface Releases {
	fetchedAt: number;
	/** Newest first, drafts left out. */
	releases: Release[];
	/** The newest full release (not a pre-release). */
	latest: string | null;
}

const TTL_MS = 10 * 60_000;
const TIMEOUT_MS = 2500;
const CACHE_KEY = "https://circularity-downloads.internal/github/releases";

let memory: Releases | null = null;
/** When GitHub was last asked, successful or not, so lookups for made-up versions can't hammer it. */
let lastAttempt = 0;
/** After a failure, GitHub isn't asked again for 30 seconds, so an outage doesn't slow every download. */
let lastFailure = 0;

interface GitHubRelease {
	tag_name?: string;
	draft?: boolean;
	prerelease?: boolean;
	published_at?: string;
	assets?: { name?: string; download_count?: number; size?: number }[];
}

export function parseReleases(json: unknown, now = Date.now()): Releases {
	const list = Array.isArray(json) ? (json as GitHubRelease[]) : [];
	const releases: Release[] = [];
	for (const r of list) {
		const version = versionFromTag(r.tag_name);
		if (!version || r.draft) continue;
		releases.push({
			version,
			publishedAt: r.published_at ?? "",
			prerelease: !!r.prerelease,
			assets: (r.assets ?? [])
				.filter((a) => typeof a.name === "string")
				.map((a) => ({ name: a.name!, downloads: a.download_count ?? 0, size: a.size ?? 0 })),
		});
	}
	releases.sort((a, b) => b.publishedAt.localeCompare(a.publishedAt));
	const latest = releases.find((r) => !r.prerelease)?.version ?? null;
	return { fetchedAt: now, releases, latest };
}

async function fetchFromGitHub(token: string | undefined): Promise<Releases> {
	const headers: Record<string, string> = {
		"user-agent": "circularity-downloads",
		accept: "application/vnd.github+json",
		"x-github-api-version": "2022-11-28",
	};
	if (token) headers.authorization = `Bearer ${token}`;
	const response = await fetch(`https://api.github.com/repos/${REPOSITORY}/releases?per_page=100`, {
		headers,
		signal: AbortSignal.timeout(TIMEOUT_MS),
	});
	if (!response.ok) throw new Error(`GitHub answered ${response.status}`);
	return parseReleases(await response.json());
}

/**
 * The release list, from memory, Cloudflare's cache or GitHub; null only if none of them has it.
 * `refreshIfOlderThanMs` asks GitHub again when the copy is older than that (at most once a minute),
 * for a version that was published after the list was cached.
 */
export async function getReleases(
	token: string | undefined,
	ctx?: ExecutionContext,
	options: { refreshIfOlderThanMs?: number } = {},
): Promise<Releases | null> {
	const now = Date.now();
	const refresh = options.refreshIfOlderThanMs;
	if (refresh !== undefined) {
		if (memory && now - memory.fetchedAt < refresh) return memory;
		if (now - lastAttempt < 60_000) return memory;
	} else if (memory && now - memory.fetchedAt < TTL_MS) return memory;

	const cache = caches.default;
	if (refresh === undefined) {
		try {
			const hit = await cache.match(CACHE_KEY);
			if (hit) {
				const cached = (await hit.json()) as Releases;
				if (now - cached.fetchedAt < TTL_MS) return (memory = cached);
			}
		} catch {
			// The cache is an optimisation only.
		}
	}

	if (now - lastFailure < 30_000) return memory;
	lastAttempt = now;
	try {
		const fresh = await fetchFromGitHub(token);
		memory = fresh;
		const put = cache
			.put(
				CACHE_KEY,
				new Response(JSON.stringify(fresh), {
					headers: { "content-type": "application/json", "cache-control": `max-age=${TTL_MS / 1000}` },
				}),
			)
			.catch(() => {});
		if (ctx) ctx.waitUntil(put);
		return fresh;
	} catch {
		lastFailure = now;
		return memory; // Stale beats nothing.
	}
}

/**
 * The latest version without the API: github.com/…/releases/latest redirects to the tag's page.
 * Used only when the release list can't be had.
 */
export async function latestFromRedirect(): Promise<string | null> {
	try {
		const response = await fetch(`https://github.com/${REPOSITORY}/releases/latest`, {
			method: "HEAD",
			redirect: "manual",
			headers: { "user-agent": "circularity-downloads" },
			signal: AbortSignal.timeout(TIMEOUT_MS),
		});
		const location = response.headers.get("location") ?? "";
		const m = /\/releases\/tag\/([^/?#]+)$/.exec(location);
		return m ? versionFromTag(decodeURIComponent(m[1])) : null;
	} catch {
		return null;
	}
}

/** For tests. */
export function resetMemory(): void {
	memory = null;
	lastAttempt = 0;
	lastFailure = 0;
}
