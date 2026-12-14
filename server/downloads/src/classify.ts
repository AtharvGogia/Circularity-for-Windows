// Sorts a request into a traffic class. Only the class is stored, never the user agent or network.
//
//   download   counted: a GET that looks like a person's browser, winget, Scoop or the app's updater
//   head       a HEAD request (link checkers, winget validation, download managers probing the size)
//   bot        a crawler, link-preview fetcher, scanner or script, by its user agent
//   automated  a client like winget or a script, from a cloud provider's network: most likely
//              package validation (winget's runs in Azure) or CI rather than a person
//
// Cloudflare's bot score needs the Bot Management add-on, so this is a user-agent heuristic. It
// errs towards counting: an unknown client from a home network is a download.

export type Traffic = "download" | "head" | "bot" | "automated";

const BOT_AGENT =
	/bot\b|bot\/|crawler|spider|slurp|scrapy|curl\/|wget\/|python-|python\/|httpx|aiohttp|go-http-client|java\/|okhttp|libwww|node-fetch|undici|axios|headless|phantomjs|lighthouse|pingdom|uptime|statuscake|monitor|virustotal|preview|facebookexternalhit|embedly|whatsapp|telegram|discord|slack|skype|linkedin|twitter|redditbot|\bfetch\b/i;

/** Clients that download for a person: winget, Scoop (PowerShell), the app's own updater (.NET). */
const PACKAGE_AGENT = /winget|windowspackagemanager|desktopappinstaller|powershell|scoop|circularity|\.net|dotnet/i;

/** Big cloud networks, where installers are fetched by pipelines rather than people. */
const CLOUD_ASNS = new Set([
	8075, // Microsoft (Azure: winget's validation pipeline, GitHub-hosted runners)
	8068, 8069, // Microsoft
	16509, 14618, // Amazon AWS
	15169, 396982, // Google, Google Cloud
	36459, // GitHub
	14061, // DigitalOcean
	24940, // Hetzner
	16276, // OVH
	63949, // Akamai Linode
]);

export function classify(method: string, userAgent: string | null, asn: number | undefined): Traffic {
	if (method === "HEAD") return "head";
	const ua = (userAgent ?? "").trim();
	if (ua === "") return "bot";
	const packageClient = PACKAGE_AGENT.test(ua);
	if (!packageClient && BOT_AGENT.test(ua)) return "bot";
	if (asn !== undefined && CLOUD_ASNS.has(asn)) {
		// A browser on a cloud network can be a person on a cloud PC; a package client there is a pipeline.
		const browser = /mozilla\/5\.0/i.test(ua) && !packageClient;
		if (!browser) return "automated";
	}
	return "download";
}
