// Circularity downloads dashboard: fetches /stats/api/summary and renders GitHub counts alongside
// tracked gateway and hourly winget activity. No external libraries, inline scripts or inline styles.

const $ = (id) => document.getElementById(id);
const number = new Intl.NumberFormat("en");
const dateLabel = new Intl.DateTimeFormat("en-GB", { day: "numeric", month: "short", timeZone: "UTC" });
const regionNames = (() => {
  try {
    return new Intl.DisplayNames(["en"], { type: "region" });
  } catch {
    return null;
  }
})();

const VALID_DAYS = [7, 30, 90];
const CHANNEL_LABELS = {
  web: "Website",
  winget: "winget",
  update: "Updater",
  scoop: "Scoop",
  direct: "Direct link",
};
const EXCLUDED_LABELS = {
  head: "HEAD requests",
  bot: "Bots and previews",
  automated: "Automated checks",
};
const THEME_KEY = "circularity-stats-theme";

const params = new URLSearchParams(location.search);
const initialDays = Number(params.get("days"));
let range = VALID_DAYS.includes(initialDays) ? initialDays : 7;
const sample = params.get("sample") === "1";

let lastSummary = null;
let chartState = { bins: [], observedZero: false };

function element(tag, className, ...children) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  node.append(...children);
  return node;
}

function svgElement(tag, attrs) {
  const node = document.createElementNS("http://www.w3.org/2000/svg", tag);
  for (const [name, value] of Object.entries(attrs)) node.setAttribute(name, String(value));
  return node;
}

function icon(path) {
  const svg = svgElement("svg", {
    viewBox: "0 0 24 24",
    fill: "none",
    stroke: "currentColor",
    "stroke-width": 1.7,
    "stroke-linecap": "round",
    "stroke-linejoin": "round",
    "aria-hidden": "true",
  });
  svg.append(svgElement("path", { d: path }));
  return svg;
}

function countryName(code) {
  if (code === "XX" || !code) return "Unknown";
  if (code === "T1") return "Tor";
  try {
    return regionNames?.of(code) ?? code;
  } catch {
    return code;
  }
}

function formatIsoDay(iso) {
  const ms = Date.parse(iso.length === 10 ? `${iso}T00:00:00Z` : iso);
  if (!Number.isFinite(ms)) return iso;
  return dateLabel.format(ms);
}

function setTheme(dark, persist = false) {
  document.documentElement.dataset.theme = dark ? "dark" : "light";
  $("theme-label").textContent = dark ? "Light mode" : "Dark mode";
  const path = dark
    ? "M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1.5 1.5m11 11L19 19M5 19l1.5-1.5m11-11L19 5M16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0Z"
    : "M20.7 15.1A9 9 0 0 1 8.9 3.3 9 9 0 1 0 20.7 15.1Z";
  document.querySelector(".theme-icon").replaceChildren(icon(path));
  if (persist) {
    try {
      localStorage.setItem(THEME_KEY, dark ? "dark" : "light");
    } catch {
      // Storage may be disabled in private windows.
    }
  }
}

function initTheme() {
  const urlTheme = params.get("theme");
  if (urlTheme === "dark" || urlTheme === "light") {
    setTheme(urlTheme === "dark");
    return;
  }
  let saved = null;
  try {
    saved = localStorage.getItem(THEME_KEY);
  } catch {
    saved = null;
  }
  setTheme(saved === "dark");
}

function classifyReleaseAssets(assets) {
  let winget = { present: false, count: 0 };
  let installer = { present: false, count: 0 };
  let portable = { present: false, count: 0 };
  let other = { present: false, count: 0 };

  for (const a of assets ?? []) {
    const key = a.key ?? "";
    const n = Number(a.n) || 0;
    if (key.startsWith("winget-")) {
      winget.present = true;
      winget.count += n;
    } else if (/\.zip$/i.test(key) || /portable/i.test(key)) {
      portable.present = true;
      portable.count += n;
    } else if (/\.exe$/i.test(key) || /setup/i.test(key)) {
      installer.present = true;
      installer.count += n;
    } else {
      other.present = true;
      other.count += n;
    }
  }
  return { winget, installer, portable, other };
}

function renderGitHub(gh) {
  const lifetimeData = $("lifetime-data");
  const lifetimeUnavailable = $("lifetime-unavailable");
  const latestData = $("latest-data");
  const latestEmpty = $("latest-empty");
  const versionsList = $("versions");
  const versionsEmpty = $("versions-empty");
  const olderDetails = $("older-details");
  const olderList = $("older-versions");
  const releaseFiles = $("release-files");
  const releaseFileRows = $("release-file-rows");

  if (!gh) {
    lifetimeData.hidden = true;
    lifetimeUnavailable.hidden = false;
    latestData.hidden = true;
    latestEmpty.hidden = false;
    latestEmpty.textContent = "GitHub counts unavailable";
    versionsList.replaceChildren();
    versionsEmpty.hidden = false;
    versionsEmpty.textContent = "GitHub counts unavailable";
    olderDetails.hidden = true;
    olderList.replaceChildren();
    releaseFiles.hidden = true;
    releaseFileRows.replaceChildren();
    return;
  }

  lifetimeData.hidden = false;
  lifetimeUnavailable.hidden = true;
  $("lifetime-count").textContent = number.format(gh.total);

  const releases = gh.releases ?? [];
  if (!releases.length) {
    latestData.hidden = true;
    latestEmpty.hidden = false;
    latestEmpty.textContent = "No releases yet";
    versionsList.replaceChildren();
    versionsEmpty.hidden = false;
    versionsEmpty.textContent = "No releases yet";
    $("version-subtitle").textContent = "All time on GitHub";
    olderDetails.hidden = true;
    olderList.replaceChildren();
    releaseFiles.hidden = true;
    releaseFileRows.replaceChildren();
    return;
  }

  // Latest release summary and source bars.
  const latest = releases[0];
  latestData.hidden = false;
  latestEmpty.hidden = true;
  $("latest-version").textContent = latest.version;
  const dateEl = $("latest-date");
  if (latest.publishedAt) {
    dateEl.hidden = false;
    dateEl.setAttribute("datetime", latest.publishedAt.slice(0, 10));
    dateEl.textContent = `Released ${formatIsoDay(latest.publishedAt)}`;
  } else {
    dateEl.hidden = true;
    dateEl.textContent = "";
  }
  $("latest-count").textContent = number.format(latest.downloads);

  const parts = classifyReleaseAssets(latest.assets);
  const rows = [];
  if (parts.winget.present) rows.push({ key: "winget", label: "winget", count: parts.winget.count });
  if (parts.installer.present) rows.push({ key: "installer", label: "Installer", count: parts.installer.count });
  if (parts.portable.present) rows.push({ key: "portable", label: "Portable zip", count: parts.portable.count });
  if (parts.other.present) rows.push({ key: "other-file", label: "Other", count: parts.other.count });

  const mixKeys = $("mix-keys");
  mixKeys.replaceChildren();
  for (const { key, label, count } of rows) {
    const pct = latest.downloads > 0 ? (count / latest.downloads) * 100 : 0;
    const fill = element("span", key);
    fill.style.setProperty("width", `${pct}%`);
    const track = element("span", "mix-bar", fill);
    track.setAttribute("aria-hidden", "true");
    const valueChildren = [element("strong", "", number.format(count))];
    if (latest.downloads > 0) {
      valueChildren.push(element("span", "", `${Math.round(pct)}%`));
    }
    mixKeys.append(
      element("li", "", element("span", "mix-label", label), track, element("span", "mix-value", ...valueChildren)),
    );
  }

  // Downloads by version (top 6 + expandable earlier releases on one shared scale).
  versionsEmpty.hidden = true;
  versionsList.replaceChildren();
  olderList.replaceChildren();
  $("version-subtitle").textContent =
    releases.length > 6 ? "Latest six releases, all time on GitHub" : "All time on GitHub";

  const maxVersion = Math.max(0, ...releases.map((r) => r.downloads));
  releases.forEach((r, index) => {
    const fill = element("span", "version-fill");
    const widthPct = maxVersion > 0 && r.downloads > 0 ? (r.downloads / maxVersion) * 87 : 0;
    fill.style.setProperty("width", `${widthPct}%`);
    fill.setAttribute("aria-hidden", "true");
    const row = element(
      "li",
      "version-row",
      element("span", "version-label", r.version),
      element("span", "version-bar", fill, element("span", "version-count", number.format(r.downloads))),
    );
    (index < 6 ? versionsList : olderList).append(row);
  });

  if (releases.length > 6) {
    const count = releases.length - 6;
    olderDetails.hidden = false;
    $("older-summary").textContent = `Show ${count} earlier release${count === 1 ? "" : "s"}`;
  } else {
    olderDetails.hidden = true;
  }

  // Release file counts disclosure table.
  releaseFiles.hidden = false;
  releaseFileRows.replaceChildren(
    ...releases.map((r) => {
      const f = classifyReleaseAssets(r.assets);
      const headerCell = document.createElement("th");
      headerCell.setAttribute("scope", "row");
      headerCell.append(r.version);
      if (r.publishedAt) {
        const t = document.createElement("time");
        t.setAttribute("datetime", r.publishedAt.slice(0, 10));
        t.textContent = formatIsoDay(r.publishedAt);
        headerCell.append(" ", t);
      }
      const cell = (part, absentLabel) => {
        const td = document.createElement("td");
        if (part.present) {
          td.textContent = number.format(part.count);
        } else {
          td.setAttribute("aria-label", absentLabel);
          td.textContent = "—";
        }
        return td;
      };
      return element(
        "tr",
        "",
        headerCell,
        cell(f.winget, "No separate count"),
        cell(f.installer, "No installer"),
        cell(f.portable, "No portable zip"),
      );
    }),
  );
}

function aggregate(records, size) {
  const groups = [];
  for (let index = 0; index < records.length; index += size) {
    const slice = records.slice(index, index + size);
    const covered = slice.filter((row) => row.downloads !== null);
    groups.push({
      start: slice[0].day,
      downloads: covered.length ? covered.reduce((sum, row) => sum + row.downloads, 0) : null,
    });
  }
  return groups;
}

function roundMax(max) {
  if (max <= 10) return Math.max(2, max);
  const magnitude = 10 ** Math.floor(Math.log10(max));
  return [1, 2, 2.5, 3, 4, 5, 6, 8, 10].map((factor) => factor * magnitude).find((value) => value >= max) ?? max;
}

function drawChart() {
  const host = $("activity-chart");
  const { bins, observedZero } = chartState;
  const width = host.clientWidth;
  const height = host.clientHeight;
  if (!width || !height || !bins.length) return;

  const max = roundMax(Math.max(0, ...bins.map((bin) => bin.downloads ?? 0)));
  const maxStr = number.format(max);
  const left = Math.max(23, maxStr.length * 7 + 10);
  const baseline = height - 23;
  const top = 22;
  const step = (width - left - 2) / bins.length;
  const barWidth = Math.min(29, step * 0.56);

  const svg = svgElement("svg", {
    viewBox: `0 0 ${width} ${height}`,
    role: "img",
    "aria-labelledby": "chart-title chart-description",
  });
  const add = (tag, attrs, value) => {
    const node = svgElement(tag, attrs);
    if (value !== undefined) node.textContent = value;
    svg.append(node);
  };

  add("title", { id: "chart-title" }, `Tracked downloads over the last ${range} days`);
  add(
    "desc",
    { id: "chart-description" },
    bins
      .map(({ start, downloads }) => `${formatIsoDay(start)}: ${downloads === null ? "before tracking" : number.format(downloads)}`)
      .join("; "),
  );

  for (const tick of [max, 0]) {
    const y = tick ? top : baseline;
    add("line", { x1: left, y1: y, x2: width, y2: y, class: "chart-grid" });
    add("text", { x: left - 7, y: y + 4, "text-anchor": "end", class: "chart-axis" }, number.format(tick));
  }

  bins.forEach(({ start, downloads }, index) => {
    const x = left + (index + 0.5) * step;
    const barHeight = ((downloads ?? 0) / max) * (baseline - top);
    const y = baseline - barHeight;
    if (downloads !== null && downloads > 0) {
      add("rect", {
        x: x - barWidth / 2,
        y,
        width: barWidth,
        height: barHeight,
        rx: Math.min(3, barHeight / 2),
        class: "chart-bar",
      });
      add("text", { x, y: y - 6, "text-anchor": "middle", class: "chart-value" }, number.format(downloads));
    }
    const ms = Date.parse(`${start}T00:00:00Z`);
    const shortLabel = range === 7 && index > 0 ? String(new Date(ms).getUTCDate()) : dateLabel.format(ms);
    add("text", { x, y: height - 5, "text-anchor": "middle", class: "chart-axis" }, shortLabel);
  });

  if (observedZero) {
    add(
      "text",
      { x: left + (width - left) / 2, y: (top + baseline) / 2 + 4, "text-anchor": "middle", class: "chart-zero-note" },
      "No tracked downloads in this range.",
    );
  }

  host.replaceChildren(svg);
}

function detailGroup(title, rows) {
  const list = element("ul", "");
  for (const [label, count] of rows) {
    list.append(element("li", "", label, element("strong", "", number.format(count))));
  }
  return element("section", "", element("h3", "", title), rows.length ? list : element("p", "subtitle", "No activity in this range."));
}

function topRows(counts, labelFn, limit = 10) {
  const nonZero = (counts ?? []).filter((r) => r.n > 0);
  if (nonZero.length <= limit) return nonZero.map((r) => [labelFn(r.key), r.n]);
  const head = nonZero.slice(0, limit - 1).map((r) => [labelFn(r.key), r.n]);
  const rest = nonZero.slice(limit - 1).reduce((sum, r) => sum + r.n, 0);
  return [...head, ["Other", rest]];
}

function renderActivity(s) {
  const trackedDownloads = s.requests?.downloads ?? 0;
  const allRequests = s.requests?.all ?? 0;
  $("tracked-count").textContent = number.format(trackedDownloads);
  $("sample-badge").hidden = !s.sample;
  $("request-count").textContent = `${number.format(trackedDownloads)} counted of ${number.format(allRequests)} requests`;

  const chartHost = $("activity-chart");
  const chartEmpty = $("chart-empty");
  const series = s.daily ?? [];
  const groupSize = range === 7 ? 1 : range / 6;
  const unit = groupSize === 1 ? "Daily counts" : `${groupSize}-day totals`;

  if (!s.trackingSince) {
    chartState = { bins: [], observedZero: false };
    chartHost.hidden = true;
    chartHost.replaceChildren();
    chartEmpty.hidden = false;
    chartEmpty.textContent = "Tracking hasn’t recorded any activity yet";
    $("chart-caption").textContent = `${unit} (UTC)`;
  } else {
    chartHost.hidden = false;
    chartEmpty.hidden = true;
    const records = series.map((d) => ({
      day: d.day,
      downloads: d.day < s.trackingSince ? null : d.downloads,
      all: d.all,
    }));
    chartState = { bins: aggregate(records, groupSize), observedZero: trackedDownloads === 0 };
    const startedMidRange = series.length > 0 && series[0].day < s.trackingSince;
    $("chart-caption").textContent = `${unit} (UTC)${startedMidRange ? `, since ${formatIsoDay(s.trackingSince)}` : ""}`;
    drawChart();
  }

  const excludedRows = Object.entries(s.requests?.byTraffic ?? {})
    .filter(([k, n]) => k !== "download" && n > 0)
    .sort((a, b) => b[1] - a[1])
    .map(([k, n]) => [EXCLUDED_LABELS[k] ?? k, n]);

  $("tracking-body").replaceChildren(
    detailGroup("Channels", topRows(s.channels, (k) => CHANNEL_LABELS[k] ?? k)),
    detailGroup("Countries", topRows(s.countries, countryName)),
    detailGroup("Processors", topRows(s.arch, (k) => (k === "arm64" ? "ARM64" : k))),
    detailGroup("Excluded requests", excludedRows),
  );

  const trackedDays = s.trackingSince ? series.filter((d) => d.day >= s.trackingSince) : [];
  $("daily-rows").replaceChildren(
    ...trackedDays
      .slice()
      .reverse()
      .map((d) =>
        element(
          "tr",
          "",
          element("td", "", formatIsoDay(d.day)),
          element("td", "", number.format(d.downloads)),
          element("td", "", number.format(d.all)),
        ),
      ),
  );
}

function render(s) {
  lastSummary = s;
  const notice = $("notice");
  if (s.error && !s.sample) {
    notice.hidden = false;
    notice.textContent = s.error;
  } else {
    notice.hidden = true;
    notice.textContent = "";
  }
  renderGitHub(s.github);
  renderActivity(s);
}

const rangeButtons = [...document.querySelectorAll(".range button")];
let latestLoad = 0;

async function load() {
  const ticket = ++latestLoad; // A slower, older response must not overwrite a newer range.
  for (const button of rangeButtons) {
    button.setAttribute("aria-pressed", String(Number(button.dataset.days) === range));
  }
  try {
    const response = await fetch(`/stats/api/summary?days=${range}${sample ? "&sample=1" : ""}`, {
      credentials: "same-origin",
    });
    if (!response.ok) throw new Error(`The server answered ${response.status}`);
    const body = await response.json();
    if (ticket === latestLoad) render(body);
  } catch (err) {
    if (ticket !== latestLoad) return;
    const notice = $("notice");
    notice.hidden = false;
    notice.textContent = `${err.message}. Reload the page to try again; if your sign-in expired, it will ask you to sign in.`;
  }
}

document.querySelector(".mark").append(icon("M20 12a8 8 0 1 1-8-8m0 4v8m-3-3 3 3 3-3m-11-1a4 4 0 0 1 4-4"));
initTheme();

$("theme-button").addEventListener("click", () => {
  setTheme(document.documentElement.dataset.theme !== "dark", true);
});

$("gh-retry").addEventListener("click", () => {
  load();
});

for (const button of rangeButtons) {
  button.addEventListener("click", () => {
    range = Number(button.dataset.days);
    const url = new URL(location.href);
    url.searchParams.set("days", String(range));
    history.replaceState(null, "", url);
    load();
  });
}

new ResizeObserver(() => {
  if (lastSummary) drawChart();
}).observe($("activity-chart"));

load();
