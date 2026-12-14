import { bindings, defineConfig } from "cf/config";
import * as entrypoint from "./src/index.ts" with { type: "cf-worker" };

export default defineConfig({
	worker: {
		name: "circularity-downloads",
		compatibilityDate: "2026-11-01",
		entrypoint,
		// Only the custom domain serves the gateway and dashboard; workers.dev stays off.
		domains: ["dl.circularity.atharvgogia.in"],
		workersDev: false,
		env: {
			// Download events. Created on first write; nothing to set up.
			DOWNLOADS: bindings.analyticsEngineDataset({ name: "circularity_downloads" }),
			// For the dashboard's queries (the SQL API needs the account).
			CF_ACCOUNT_ID: bindings.text("<account id>"),
			// The Cloudflare Access application protecting /stats (see README).
			ACCESS_TEAM_DOMAIN: bindings.text("https://<team>.cloudflareaccess.com"),
			ACCESS_AUD: bindings.text("<access application audience tag>"),
			// An API token with only "Account Analytics: Read". Set with `cf secret put ANALYTICS_TOKEN`.
			ANALYTICS_TOKEN: bindings.secret(),
			// Optional: a fine-grained GitHub token with no permissions, only to raise the API rate limit.
			GITHUB_TOKEN: bindings.secret(),
		},
	},
});
