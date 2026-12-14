# Circularity download gateway

A Cloudflare Worker that counts downloads on their way to GitHub, plus a private dashboard of the
counts. It redirects to the release file on GitHub and never serves the file itself, so installers,
their SHA256 hashes and GitHub's own download counts are unchanged. Circularity itself doesn't
change: nothing runs in the app.

```
GET|HEAD /{channel}/{version}/{asset}  302 to the file on GitHub, counted
  channel  web | winget | update | scoop | direct
  version  latest, or x.y.z
  asset    setup | portable (| setup-arm64 | portable-arm64), or the exact file name
GET /stats/                            the dashboard (Cloudflare Access)
GET /healthz                           "ok", never counted
```

Examples: `/web/latest/setup`, `/update/0.7.0/CircularitySetup-0.7.0.exe`, `/scoop/0.7.0/portable`.

## What is recorded

For each request, one Workers Analytics Engine data point holds:
- the channel, version, file, kind (installer or portable) and architecture;
- the country (from Cloudflare);
- the method, and whether the path said `latest` or a version;
- a traffic class, plus the time, which is added automatically.

There are four traffic classes:

| Class | What it is | Counted as a download |
|---|---|---|
| `download` | a GET from a browser, winget, Scoop or the app's updater | yes |
| `head` | a HEAD request (link checkers, validators, download managers) | no |
| `bot` | crawlers, link previews, scanners, `curl`/scripts, no user agent | no |
| `automated` | a non-browser client from a cloud network (winget's validation runs in Azure; CI) | no |

**Not stored:** IP addresses, user agents, network (ASN), referrers, cookies or any identifier. The
user agent and network are used only to pick the class, then dropped. Analytics Engine keeps data for
three months.

**What a count means.** It counts **download requests**: redirects the gateway issued. It can't see
whether the download finished, or whether anything was installed.

GitHub's per-file `download_count` is shown separately on the dashboard, with no dates or sources. It
already includes downloads that came through the gateway, so the two numbers overlap and are never
added together.

## Behaviour when something fails

- **Analytics Engine fails or is over its limit:** the data point is dropped and the redirect still
  happens.
- **GitHub's API is unreachable:**
  - the last good release list is used (cached for 10 minutes, in memory and in Cloudflare's cache);
  - without one, `latest` is found from `github.com/…/releases/latest`;
  - failing that, the request goes to the releases page;
  - after a failure GitHub isn't asked again for 30 seconds.
- **A version or file not in the release list** is a 404. Before answering 404, the list is checked
  once more (at most once a minute), so a release published moments ago works.
- **Security:**
  - Redirect targets are built only from constants and a strictly validated path. No query string,
    encoded character or `..` is accepted, so the gateway can't send anyone anywhere else.
  - Responses are `no-store`, so each download passes through, and is counted, once.

## The dashboard

`/stats/` shows:
- download requests and all requests (filtered and unfiltered), and today so far;
- day, week and month growth against the period before;
- downloads per day;
- channels, countries, versions, architecture, and installer vs portable;
- GitHub's own counts.

Windows are 7, 30 or 90 days. Results are cached for 5 minutes, and each load uses two Analytics
Engine queries.

It is protected twice:
1. A **Cloudflare Access** application on `dl.circularity.atharvgogia.in/stats`.
2. The Worker **checks the Access token itself** (signature, audience, issuer, expiry). It refuses
   every request if `ACCESS_TEAM_DOMAIN` or `ACCESS_AUD` isn't set, so a missing Access app doesn't
   expose the dashboard.

The Analytics token lives only in the Worker as a secret; the page never sees it.

## Develop

Uses the [`cf` CLI](https://developers.cloudflare.com/cf/).

```bash
npm install
npm test             # unit tests (Node 22.18+)
npm run typecheck
npx cf dev           # http://localhost:5173
```

On `localhost` the dashboard skips Access. `http://localhost:5173/stats/?sample=1` shows made-up
data, and only on localhost.

## Deploy

0. **Enable Analytics Engine** once for the account: Workers & Pages → Analytics Engine. Until then,
   deploys fail with error 10089.
1. **Fill in `cloudflare.config.ts`** (already filled in for the live deployment):
   - `CF_ACCOUNT_ID`: the account ID.
   - `ACCESS_TEAM_DOMAIN`: `https://<team>.cloudflareaccess.com`.
   - `ACCESS_AUD`: the Access application's audience tag.
2. **Create a Cloudflare API token** with only **Account → Account Analytics → Read**, then
   `npx cf secret put ANALYTICS_TOKEN`. For the very first deploy, when the Worker doesn't exist yet,
   pass it with `npx cf deploy --secrets-file <file>` instead.
3. **Optional GitHub token:** a fine-grained token with no permissions, set with
   `npx cf secret put GITHUB_TOKEN`. It isn't declared in the config, so deploys don't require it. It only raises GitHub's rate limit. Not needed at today's
   traffic: the release list is fetched about six times an hour per location.
4. **Create the Access application** under Zero Trust → Access → Applications → Self-hosted:
   - domain `dl.circularity.atharvgogia.in`, path `stats`;
   - one Allow policy for your email.

   Copy its audience tag into step 1. Zero Trust's free plan covers this.
5. **Deploy** with `npx cf deploy`. This creates the custom domain `dl.circularity.atharvgogia.in`
   and its certificate. The dataset is created on the first data point.
6. **Check:**
   - `curl -I https://dl.circularity.atharvgogia.in/web/latest/setup` gives a 302 to GitHub;
   - `/healthz` gives `ok`;
   - `/stats/` asks you to sign in.

## Cost

Everything fits Cloudflare's free tiers:
- Workers: 100,000 requests a day.
- Analytics Engine: 100,000 data points written and 10,000 read queries a day.
- Access: 50 users.

Each download is one request and one data point, and each dashboard load is at most two queries.

## Limits

- **Bot detection is a heuristic.** Cloudflare's bot score needs the paid Bot Management add-on.
  People behind unusual download tools on cloud networks can land in `automated`, and a disguised
  bot can land in `download`.
- **winget validation** is told apart by "package client from a cloud network". That's reliable for
  winget's Azure-hosted pipeline, but a real person using winget on an Azure VM is classed the same.
- **Only redirected downloads are seen.** Links straight to GitHub (old installs' updaters, the
  winget manifest, links elsewhere on the web) appear only in GitHub's totals.
- **Analytics Engine samples** at very high volumes. Counts use `_sample_interval`, so totals stay
  right, but small slices become estimates. Irrelevant at Circularity's size.
- **Three months of history.** Older days drop out of Analytics Engine. Keeping long-term totals
  would need a nightly roll-up (for example into the `circularity-usage` D1 database); that isn't
  built.
- **ARM64** names are reserved, but no ARM64 build exists, so architecture is all x64 for now.
