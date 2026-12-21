import { bindings, defineConfig, triggers } from "cf/config";
import * as entrypoint from "./src/index.ts" with { type: "cf-worker" };

export default defineConfig({
	worker: {
		name: "circularity-downloads",
		compatibilityDate: "2026-11-01",
		entrypoint,
		// Only the custom domain serves the gateway and dashboard; workers.dev stays off.
		domains: ["dl.circularity.atharvgogia.in"],
		workersDev: false,
		// Hourly snapshot of GitHub's winget asset totals so winget growth appears in Recent activity.
		triggers: [triggers.scheduled({ schedule: "0 * * * *" })],
		env: {
			// Download events. Created on first write; nothing to set up.
			DOWNLOADS: bindings.analyticsEngineDataset({ name: "circularity_downloads" }),
			// Last-seen GitHub download counts per version for winget assets.
			WINGET_STATE: bindings.kv(),
			// For the dashboard's queries (the SQL API needs the account).
			CF_ACCOUNT_ID: bindings.text("24a569d6a56b4b230f8753e42013856e"),
			// The Cloudflare Access application protecting /stats (see README).
			ACCESS_TEAM_DOMAIN: bindings.text("https://drgogia.cloudflareaccess.com"),
			ACCESS_AUD: bindings.text("a55c651286a8ebbce0806d3bf3216ee97b8c4a080c4d6113d39a18710a996494"),
			// An API token with only "Account Analytics: Read". Set with `cf secret put ANALYTICS_TOKEN`.
			ANALYTICS_TOKEN: bindings.secret(),
		},
	},
});
