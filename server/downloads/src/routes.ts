// Parses a download path into a request the gateway can redirect. Pure: no I/O, so it's unit tested.
//
//   /{channel}/{version}/{asset}
//     channel  winget | web | update | direct | scoop
//     version  latest, or x.y.z (optionally x.y.z.w)
//     asset    setup | portable | setup-arm64 | portable-arm64, or the release's exact file name
//
// Everything that reaches GitHub is built from the constants below, never from the request, so the
// gateway can't be used as an open redirect, and the strict pattern rules out traversal and encodings.

export const REPOSITORY = "AtharvGogia/Circularity-for-Windows";
export const RELEASES_PAGE = `https://github.com/${REPOSITORY}/releases`;

export const CHANNELS = ["winget", "web", "update", "direct", "scoop"] as const;
export type Channel = (typeof CHANNELS)[number];

export type Arch = "x64" | "arm64";
export type Kind = "setup" | "portable";

interface AssetTemplate {
	alias: string;
	kind: Kind;
	arch: Arch;
	file: (version: string) => string;
}

/**
 * The files a release can carry. Only x64 is published today; the ARM64 names are reserved so the
 * gateway and dashboard need no change when an ARM64 build ships. A file the release doesn't have is
 * a 404 (checked against GitHub's release list whenever that list is available).
 */
export const ASSETS: readonly AssetTemplate[] = [
	{ alias: "setup", kind: "setup", arch: "x64", file: (v) => `CircularitySetup-${v}.exe` },
	{ alias: "portable", kind: "portable", arch: "x64", file: (v) => `Circularity-${v}-portable.zip` },
	{ alias: "setup-arm64", kind: "setup", arch: "arm64", file: (v) => `CircularitySetup-${v}-arm64.exe` },
	{ alias: "portable-arm64", kind: "portable", arch: "arm64", file: (v) => `Circularity-${v}-arm64-portable.zip` },
];

export const VERSION = /^\d{1,4}\.\d{1,4}\.\d{1,4}(?:\.\d{1,4})?$/;
const PATH = /^\/([a-z]{1,10})\/(latest|\d{1,4}(?:\.\d{1,4}){2,3})\/([A-Za-z0-9.-]{1,64})$/;

export interface DownloadRequest {
	channel: Channel;
	/** "latest" or an exact version. */
	requested: string;
	/** The alias or file name from the path; matched against a version once it's known. */
	asset: string;
}

export function parseDownloadPath(pathname: string): DownloadRequest | null {
	if (pathname.length > 120) return null;
	const m = PATH.exec(pathname);
	if (!m) return null;
	const [, channel, requested, asset] = m;
	if (!(CHANNELS as readonly string[]).includes(channel)) return null;
	if (requested !== "latest" && !VERSION.test(requested)) return null;
	if (asset.includes("..")) return null;
	return { channel: channel as Channel, requested, asset };
}

export interface ResolvedAsset {
	file: string;
	kind: Kind;
	arch: Arch;
}

/**
 * Matches the path's asset against a known version: an alias ("setup") or that version's exact file
 * name (case-insensitive). An exact name from a different version doesn't match.
 */
export function resolveAsset(asset: string, version: string): ResolvedAsset | null {
	const lower = asset.toLowerCase();
	for (const t of ASSETS) {
		const file = t.file(version);
		if (lower === t.alias || lower === file.toLowerCase()) return { file, kind: t.kind, arch: t.arch };
	}
	return null;
}

/** The only place a redirect target is built. */
export function githubAssetUrl(version: string, file: string): string {
	if (!VERSION.test(version) || !ASSETS.some((t) => t.file(version) === file))
		throw new Error("Refusing to build a URL for an unknown asset");
	return `https://github.com/${REPOSITORY}/releases/download/v${version}/${file}`;
}

/** "v0.7.0" -> "0.7.0"; anything else -> null. */
export function versionFromTag(tag: string | null | undefined): string | null {
	if (!tag) return null;
	const v = tag.startsWith("v") ? tag.slice(1) : tag;
	return VERSION.test(v) ? v : null;
}
