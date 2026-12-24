// SPDX-License-Identifier: GPL-2.0-or-later
// The web page the local API serves at / when Settings' Web page is on: the window in a
// phone's browser on the home network, with its rows, switches, chart and (in the outages
// build) schedule card, in the window's own words from /api/v1/page. New in 1.4.
// The page itself holds no readings, so it is served without the token; it reads
// everything from the API with the token, which it takes from the link once and keeps
// in the browser.

using System.Text;
using System.Text.Json;

namespace Bluetti.Core.LocalApi;

public static class WebPage
{
    /// <summary>
    /// What the browser is allowed to do with the page: run its own script and style, and talk to this
    /// server only. No other site, frame, form or link target.
    /// </summary>
    public const string Policy = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; " +
                                 "img-src 'self' data:; manifest-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    /// <summary>
    /// The page's icons and its web app manifest, served without the token like the page: the app's own
    /// icon (PowerMonitor/Assets/PowerMonitor.svg, with a sharp shadow in place of the blurred one, which
    /// Safari draws soft) for the tab and the top of the page, and PNGs for a phone's home screen. Those fill
    /// the whole square, with no corners or border of their own, since the phone rounds them itself.
    /// Null for any other address.
    /// </summary>
    public static (byte[] Body, string Type)? Asset(string path) => path switch
    {
        "/favicon.ico" => (Icon("icon-32.png"), "image/png"),
        "/icon.svg" => (Icon("icon.svg"), "image/svg+xml"),
        "/apple-touch-icon.png" => (Icon("icon-180.png"), "image/png"),
        "/icon-192.png" => (Icon("icon-192.png"), "image/png"),
        "/icon-512.png" => (Icon("icon-512.png"), "image/png"),
        "/manifest.webmanifest" => (Encoding.UTF8.GetBytes(Manifest.Replace("__ICONS__", IconTag)), "application/manifest+json"),
        _ => null,
    };

    static readonly Dictionary<string, byte[]> Icons = [];

    static byte[] Icon(string name)
    {
        lock (Icons)
        {
            if (Icons.TryGetValue(name, out var bytes)) return bytes;
            using var stream = typeof(WebPage).Assembly.GetManifestResourceStream("Bluetti.Core.Icons." + name)
                ?? throw new InvalidOperationException("Missing icon " + name);
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return Icons[name] = ms.ToArray();
        }
    }

    static readonly string[] IconNames = ["icon.svg", "icon-32.png", "icon-180.png", "icon-192.png", "icon-512.png"];

    /// <summary>
    /// A tag of the icons' bytes, added to their addresses (?v=…) so a phone that kept an older icon
    /// (an iPhone holds on to its home screen icon) fetches it again whenever the icons change.
    /// </summary>
    public static string IconTag { get; } = Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(IconNames.SelectMany(Icon).ToArray()))[..10].ToLowerInvariant();

    // Added to a phone's home screen, the page opens on its own, with the app's icon and name.
    const string Manifest = """
{"name":"Power Monitor","short_name":"Power Monitor","start_url":"/","scope":"/","display":"standalone","background_color":"#202020","theme_color":"#0078D4",
 "icons":[{"src":"/icon-192.png?v=__ICONS__","sizes":"192x192","type":"image/png","purpose":"any maskable"},{"src":"/icon-512.png?v=__ICONS__","sizes":"512x512","type":"image/png","purpose":"any maskable"},{"src":"/icon.svg?v=__ICONS__","sizes":"any","type":"image/svg+xml"}]}
""";

    /// <summary>The project's page on GitHub, which the app's icon at the top of the page opens, as in the window.</summary>
    public const string ProjectPage = "https://github.com/" + UpdateCheck.Repository;

    /// <summary>
    /// The page's own words, in the app's language. Most of what it shows comes ready in the window's words
    /// from /api/v1/page; these are the few the page puts together itself.
    /// </summary>
    public static Dictionary<string, string> Words() => new()
    {
        ["battery"] = Loc.T("Battery"),
        ["in"] = Loc.T("In"),
        ["out"] = Loc.T("Out"),
        ["inN"] = Loc.T("In {0}"),
        ["outN"] = Loc.T("Out {0}"),
        ["batteryN"] = Loc.T("Battery {0}%"),
        ["github"] = Loc.T("Power Monitor on GitHub"),
        ["gridN"] = Loc.T("Grid {0}"),
        ["v"] = Loc.T("V"),
        ["other"] = Loc.T("From {0}, not this station"),
        ["noData"] = Loc.T("No data"),
        ["w"] = Loc.T("W"),
        ["kw"] = Loc.T("kW"),
        ["switchFailed"] = Loc.T("Could not switch the {0} output: {1}"),
        ["remoteOff"] = Loc.T("To switch the outputs from here, turn on Allow remote control under Other apps in Power Monitor's Settings."),
        ["open"] = Loc.T("Open"),
        ["token"] = Loc.T("Token"),
        ["chart"] = Loc.T("History chart"),
        ["ask"] = Loc.T("Paste the token from Power Monitor's Settings, under Local API."),
        ["refused"] = Loc.T("That token didn't work. Copy the link or the token again from Power Monitor's Settings."),
        ["lost"] = Loc.T("Power Monitor isn't answering. Trying again…"),
    };

    /// <summary>
    /// The page, with its words in the app's language. <paramref name="extra"/> adds words that only some
    /// builds have (the outages build's schedule); the page shows those parts only when they're there.
    /// </summary>
    public static string Html(IReadOnlyDictionary<string, string>? extra = null)
    {
        var words = Words();
        if (extra is not null)
            foreach (var (k, v) in extra) words[k] = v;
        // Inside a <script> block: escape "<" so no word can end the block.
        var json = JsonSerializer.Serialize(words, Relaxed).Replace("<", "\\u003c");
        var lang = Loc.Culture.Name;
        return Template.Replace("__LANG__", lang).Replace("__PROJECT__", ProjectPage).Replace("__ICONS__", IconTag).Replace("__WORDS__", json);
    }

    static readonly JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static byte[] Bytes(IReadOnlyDictionary<string, string>? extra = null) => Encoding.UTF8.GetBytes(Html(extra));

    const string Template = """
<!DOCTYPE html>
<html lang="__LANG__">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="referrer" content="no-referrer">
<meta name="color-scheme" content="light dark">
<meta name="theme-color" content="#0078D4">
<link rel="icon" href="/icon.svg?v=__ICONS__" type="image/svg+xml">
<link rel="icon" href="/favicon.ico?v=__ICONS__" sizes="32x32" type="image/png">
<link rel="apple-touch-icon" href="/apple-touch-icon.png?v=__ICONS__">
<link rel="manifest" href="/manifest.webmanifest?v=__ICONS__">
<meta name="apple-mobile-web-app-title" content="Power Monitor">
<title>Power Monitor</title>
<style>
:root { --bg:#f3f3f3; --card:#fbfbfb; --text:#1b1b1b; --muted:#5d5d5d; --line:#e5e5e5; --track:#d6d6d6;
  --accent:#005fb8; --green:#0f7b0f; --orange:#ff9500; --blue:#0a84ff; --sky:#64d2ff; --warning:#9d5d00; --danger:#c42b1c;
  --tip:#f9f9f9; --sel:#f0f0f0; }
@media (prefers-color-scheme: dark) { :root { --bg:#202020; --card:#2b2b2b; --text:#ffffff; --muted:#c5c5c5; --line:#3a3a3a; --track:#4a4a4a;
  --accent:#60cdff; --green:#6ccb5f; --warning:#fce100; --danger:#ff99a4; --tip:#2c2c2c; --sel:#383838; } }
* { box-sizing:border-box; }
body { margin:0; font:14px/1.43 "Segoe UI Variable Text","Segoe UI",system-ui,-apple-system,sans-serif; background:var(--bg); color:var(--text); -webkit-text-size-adjust:100%; }
main { max-width:520px; margin:0 auto; padding:12px; display:flex; flex-direction:column; gap:12px; }
.card { background:var(--card); border:1px solid var(--line); border-radius:8px; padding:14px 16px; }
.head { display:flex; gap:12px; align-items:center; }
.head > .names { flex:1; min-width:0; }
.app { flex:none; align-self:center; display:flex; align-items:center; justify-content:center; width:44px; height:44px; margin:0 -6px 0 -6px; border-radius:6px; }
.app:hover { background:var(--sel); }
.app img { width:36px; height:36px; display:block; }
h1 { font-size:16px; font-weight:600; margin:0; overflow:hidden; text-overflow:ellipsis; white-space:nowrap; }
.caption { color:var(--muted); font-size:12px; }
.strong { font-weight:600; }
.ring { position:relative; width:72px; height:72px; flex:none; }
.ring svg { position:absolute; inset:0; transform:rotate(-90deg); }
.ring b { position:absolute; inset:0; display:flex; align-items:center; justify-content:center; font-size:20px; font-weight:600; }
.ring b small { font-size:13px; font-weight:600; }
.rows { display:grid; grid-template-columns:auto 1fr; column-gap:12px; row-gap:6px; margin-top:12px; align-items:center; }
.rows .l { color:var(--muted); }
.rows .v { display:flex; align-items:center; gap:8px; min-width:0; }
.rows .v span { flex:1; overflow-wrap:anywhere; }
.warning { color:var(--warning); } .danger { color:var(--danger); }
.toggle { flex:none; width:40px; height:20px; border-radius:10px; border:1px solid var(--muted); background:transparent; position:relative; padding:0; }
.toggle::after { content:""; position:absolute; top:3px; left:3px; width:12px; height:12px; border-radius:6px; background:var(--muted); transition:left .15s; }
.toggle.on { background:var(--accent); border-color:var(--accent); }
.toggle.on::after { left:23px; background:var(--card); }
.toggle:disabled { opacity:.45; }
.status { margin-top:10px; display:flex; justify-content:flex-end; }
.status span { cursor:default; }
#statusTip { white-space:pre-line; margin-top:4px; }
.seg { display:flex; gap:2px; flex-wrap:wrap; margin-bottom:8px; }
button { font:inherit; font-size:12px; border:1px solid var(--line); background:var(--card); color:var(--text); border-radius:4px; padding:2px 8px 3px; }
button.sel { background:var(--accent); border-color:var(--accent); color:var(--card); }
.plot { position:relative; }
canvas { width:100%; height:170px; display:block; touch-action:pan-y; }
.tip { position:absolute; top:2px; background:var(--tip); border:1px solid var(--line); border-radius:4px; padding:4px 8px 6px; font-size:12px; font-weight:600; pointer-events:none; white-space:nowrap; }
.keys { display:flex; gap:12px; font-size:12px; margin-top:6px; }
.keys span::before { content:""; display:inline-block; width:8px; height:8px; border-radius:4px; margin-right:4px; background:var(--c); }
.sched-head { display:flex; align-items:center; gap:8px; }
.sched-head h1 { flex:1; }
.timer { display:flex; align-items:center; gap:5px; font-size:20px; font-weight:600; }
.timer svg { width:16px; height:16px; }
.alert { color:var(--danger); font-weight:600; display:flex; gap:6px; align-items:center; margin-top:10px; }
.verdict { display:flex; gap:6px; margin-top:10px; }
.verdict i { flex:none; width:9px; height:9px; border-radius:5px; margin-top:6px; }
hr { border:0; border-top:1px solid var(--line); margin:12px 0; }
.strip { margin-top:8px; }
.strip .top { display:flex; justify-content:space-between; }
.bar { position:relative; height:38px; touch-action:pan-y; }
.bar .in { position:absolute; inset:5px 0; border-radius:6px; overflow:hidden; }
.bar .in > * { position:absolute; top:0; bottom:0; }
.bar .hand { position:absolute; top:1.5px; bottom:1.5px; width:3px; margin-left:-1.5px; border-radius:1.5px; background:var(--blue); }
.bar .note { left:0; right:0; display:flex; align-items:center; justify-content:center; font-size:11px; color:var(--muted); }
.axis { position:relative; height:14px; font-size:11px; color:var(--muted); }
.axis span { position:absolute; transform:translateX(-50%); }
.axis span:first-child { transform:none; } .axis span:last-child { transform:translateX(-100%); }
.hover { position:absolute; bottom:100%; margin-bottom:6px; background:var(--tip); border:1px solid var(--line); border-radius:4px; padding:5px 8px 7px; font-size:12px; white-space:pre-line; z-index:5; pointer-events:none; max-width:100%; }
.days { display:grid; grid-template-columns:repeat(auto-fill, minmax(110px, 1fr)); gap:2px; margin-top:6px; }
.days > div { display:grid; grid-template-columns:14px 1fr auto; gap:4px; align-items:center; padding:3px 4px; border-radius:4px; }
.days .now { background:var(--sel); }
.days .past { opacity:.45; }
.days .t { font-size:13px; line-height:17px; }
.days svg { width:12px; height:12px; }
input { font:inherit; width:100%; padding:8px; border:1px solid var(--line); border-radius:4px; background:var(--bg); color:var(--text); }
#ask button { font-size:14px; padding:5px 14px; margin-top:10px; }
[hidden] { display:none !important; }
</style>
</head>
<body>
<main>
<section class="card" id="ask" hidden>
  <p id="askText"></p>
  <input id="tokenBox" autocomplete="off" spellcheck="false">
  <button id="tokenOpen"></button>
</section>
<section class="card" id="station" hidden>
  <div class="head">
    <a class="app" id="app" href="__PROJECT__" target="_blank" rel="noopener noreferrer"><img src="/icon.svg?v=__ICONS__" alt=""></a>
    <div class="names"><h1 id="title">Power Monitor</h1><div class="caption" id="source"></div></div>
    <div class="ring" id="ring"><svg viewBox="0 0 72 72"><circle cx="36" cy="36" r="32" fill="none" stroke="var(--track)" stroke-width="4"/>
      <circle id="arc" cx="36" cy="36" r="32" fill="none" stroke="var(--accent)" stroke-width="4" stroke-linecap="round" stroke-dasharray="0 999"/></svg><b id="percent">—</b></div>
  </div>
  <div class="strong" id="eta"></div>
  <div class="caption" id="average"></div>
  <div class="rows" id="rows"></div>
  <div class="status caption"><span id="statusText"></span></div>
  <div class="caption" id="statusTip" hidden></div>
</section>
<section class="card" id="schedule" hidden></section>
<section class="card" id="chartCard" hidden>
  <div class="seg" id="spans"></div>
  <div class="plot"><canvas id="chart"></canvas><div class="tip" id="tip" hidden></div></div>
  <div class="keys"><span id="kIn" style="--c:var(--green)"></span><span id="kOut" style="--c:var(--orange)"></span><span id="kBat" style="--c:var(--blue)"></span></div>
</section>
<section class="card caption" id="lost" hidden></section>
</main>
<script>
"use strict";
const W = __WORDS__;
const LANG = document.documentElement.lang;
const $ = id => document.getElementById(id);
const fmt = (s, ...a) => s.replace(/\{(\d)\}/g, (_, i) => a[+i]);
function el(tag, cls, text) {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text != null) e.textContent = text;
  return e;
}
const KEY = "powermonitor.token", SPAN = "powermonitor.span";
let token = null, events = null, view = null, chart = null, span = null, lostTimer = null;

// The app's way of writing power: "450 W", "2.3 kW", "12 kW".
function power(v) {
  if (v == null) return "—";
  return Math.abs(v) >= 1000 ? (v / 1000).toFixed(Math.abs(v) >= 10000 ? 0 : 1) + " " + W.kw : Math.round(v) + " " + W.w;
}
function css(name) { return getComputedStyle(document.documentElement).getPropertyValue(name).trim(); }
// A colour from the page's palette or Settings, with an alpha from 0 to 1.
function alpha(colour, a) {
  const probe = el("i"); probe.style.color = colour; document.body.append(probe);
  const m = getComputedStyle(probe).color.match(/\d+(\.\d+)?/g) || [128, 128, 128];
  probe.remove();
  return `rgba(${m[0]},${m[1]},${m[2]},${a})`;
}

// The token comes once in the link (?token=…), then stays in this browser; the address bar drops it.
function takeToken() {
  const q = new URLSearchParams(location.search);
  if (q.get("token")) {
    localStorage.setItem(KEY, q.get("token"));
    history.replaceState(null, "", location.pathname);
  }
  token = localStorage.getItem(KEY);
}
function ask(refused) {
  if (events) { events.close(); events = null; }
  $("askText").textContent = refused ? W.refused : W.ask;
  $("ask").hidden = false;
  for (const id of ["station", "schedule", "chartCard", "lost"]) $(id).hidden = true;
}
$("tokenOpen").textContent = W.open;
$("tokenBox").placeholder = W.token;
$("tokenOpen").onclick = () => {
  const t = $("tokenBox").value.trim();
  if (!t) return;
  localStorage.setItem(KEY, t);
  token = t;
  $("ask").hidden = true;
  start();
};

async function api(path, options = {}) {
  const r = await fetch(path, { ...options, headers: { ...(options.headers || {}), Authorization: "Bearer " + token }, cache: "no-store" });
  if (r.status === 401) { localStorage.removeItem(KEY); ask(true); throw new Error("refused"); }
  return r;
}
function lost(on) {
  $("lost").textContent = W.lost;
  $("lost").hidden = !on;
}

// ---- The window's top part, in its own words ----
let busy = false, again = false;
async function refresh() {
  if (busy) { again = true; return; }
  busy = true;
  try {
    const r = await api("/api/v1/page");
    if (r.ok) { render(await r.json()); lost(false); }
  } catch (e) { if (e.message !== "refused") lost(true); }
  finally {
    busy = false;
    if (again) { again = false; refresh(); }
  }
}

function render(v) {
  view = v;
  if (v.time) skew = Date.parse(v.time) / 1000 - Date.now() / 1000;
  $("station").hidden = false;
  $("title").textContent = v.title;
  document.title = v.title;
  $("source").textContent = v.source || "";
  const p = v.percent;
  const arc = 2 * Math.PI * 32;
  $("arc").setAttribute("stroke-dasharray", p == null ? "0 999" : `${arc * Math.min(100, Math.max(0, p)) / 100} 999`);
  $("percent").replaceChildren(...(p == null ? ["—"] : [String(Math.round(p)), el("small", null, "%")]));
  $("ring").setAttribute("aria-label", p == null ? "" : Math.round(p) + "%");
  $("eta").textContent = v.eta;
  $("average").textContent = v.average;
  rows(v);
  $("statusText").textContent = v.status;
  $("statusText").title = v.statusTip || "";
  $("statusTip").textContent = v.statusTip || "";
  if (!v.statusTip) $("statusTip").hidden = true;
  // Outage-only mode in the outages build: no station, so only the schedule, as in the window.
  const station = v.station !== false;
  for (const id of ["ring", "eta", "average", "rows"]) $(id).hidden = !station;
  schedule(v.outage);
  if (!station) { $("chartCard").hidden = true; return; }
  spans(v.chart);
  chartSoon();
}
$("statusText").onclick = () => { if (view && view.statusTip) $("statusTip").hidden = !$("statusTip").hidden; };

function rows(v) {
  const box = $("rows");
  box.replaceChildren();
  let locked = false;
  for (const r of v.rows) {
    box.append(el("div", "l", r.label));
    const value = el("div", "v");
    const text = el("span", r.level || null, r.value);
    value.append(text);
    // The switch, where the window has one (the station says the state and the model can switch it).
    // It works only while Settings allow remote control; until then it shows greyed out, with a line saying how.
    if (r.output && r.switchable) {
      const t = el("button", "toggle" + (r.on ? " on" : ""));
      t.setAttribute("role", "switch");
      t.setAttribute("aria-checked", r.on ? "true" : "false");
      t.setAttribute("aria-label", r.label);
      t.disabled = !r.canSwitch || !v.connected || v.switching;
      if (!r.canSwitch) { locked = true; t.title = W.remoteOff; }
      else t.onclick = () => flip(r, t);
      value.append(t);
    }
    box.append(value);
  }
  if (locked) {
    const hint = el("div", "caption", W.remoteOff);
    hint.style.gridColumn = "1 / -1";
    box.append(hint);
  }
}

async function flip(r, button) {
  const on = !r.on;
  // Turning off asks first, as the window does, unless nothing is plugged in.
  if (!on && r.ask && !confirm(r.ask.title + "\n\n" + r.ask.text)) return;
  button.disabled = true;
  try {
    const res = await api("/api/v1/outputs/" + r.output, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ on }) });
    if (!res.ok) {
      let message = String(res.status);
      try { const j = await res.json(); message = j.message || j.error || message; } catch (e) { }
      alert(fmt(W.switchFailed, r.output.toUpperCase(), message));
    }
  } catch (e) { }
  refresh();
}

// ---- The chart, drawn as the window draws it ----
let spansShown = "";
function spans(c) {
  $("chartCard").hidden = false;
  const list = c.spans;
  const has = x => x === "all" ? list.some(s => s.all) : list.some(s => !s.all && s.seconds === x);
  if (span == null) {
    const kept = localStorage.getItem(SPAN);
    const wanted = kept === "all" ? "all" : Number(kept);
    span = kept && has(wanted) ? wanted : has(c.home) ? c.home : list[0].seconds;
  }
  if (!has(span)) span = list[0].seconds;
  const shown = list.map(s => s.label).join("|") + "|" + span + "|" + (zoomed != null);
  if (shown === spansShown) return;
  spansShown = shown;
  $("spans").replaceChildren(...list.map(s => {
    const b = el("button", null, s.label);
    const key = s.all ? "all" : s.seconds;
    // Filled while the chart shows that span up to now, as in the window; none while zoomed.
    const on = key === span && zoomed == null;
    if (on) b.className = "sel";
    b.setAttribute("aria-pressed", on ? "true" : "false");
    b.onclick = () => {
      span = key;
      zoomed = null;
      localStorage.setItem(SPAN, String(span));
      spans(view.chart);
      loadChart();
    };
    return b;
  }));
}
function seconds() {
  if (span !== "all") return span;
  const all = view.chart.spans.find(s => s.all);
  return all ? all.seconds : view.chart.spans[0].seconds;
}

// ---- Where the chart is: the span up to now, or a stretch zoomed or moved to ----
const MIN_SPAN = 120, WHEEL = 1.25;
let zoomed = null, skew = 0;
// The PC's clock, which the readings and the chart go by, from this browser's.
const pcNow = () => Date.now() / 1000 + skew;
function earliest() { return Math.min(view.chart.earliest, pcNow() - MIN_SPAN); }
function shown() {
  const now = pcNow();
  if (!zoomed) return clamp({ from: now - seconds(), to: now });
  // At now, it keeps following new readings.
  if (zoomed.follows) return clamp({ from: now - (zoomed.to - zoomed.from), to: now });
  return zoomed;
}
function clamp(v) {
  const now = pcNow(), lo = earliest();
  const width = Math.min(Math.max(v.to - v.from, MIN_SPAN), now - lo);
  const from = Math.min(Math.max(v.from, lo), now - width);
  return { from, to: from + width };
}
function setView(v) {
  v = clamp(v);
  const now = pcNow();
  v.follows = now - v.to <= Math.max(5, (v.to - v.from) * 0.002);
  zoomed = v;
  spans(view.chart);
  draw();
  fetchLater();
}
let fetchTimer = null;
function fetchLater() {
  clearTimeout(fetchTimer);
  // Data a span either side is already there; fetch again once the chart stops moving.
  fetchTimer = setTimeout(loadChart, 250);
}

let chartAt = 0;
// Short spans follow every reading, as in the window; long ones once a minute; a stretch in the past stays.
function chartSoon() {
  if (zoomed && !zoomed.follows) return;
  const s = shown().to - shown().from;
  const wait = s <= 3600 ? 5000 : s <= 86400 ? 15000 : 60000;
  if (Date.now() - chartAt >= wait) loadChart();
}
async function loadChart() {
  if (!view || view.station === false) return;
  chartAt = Date.now();
  try {
    const v = shown(), width = v.to - v.from;
    // A span either side, so moving or zooming out has data to show at once.
    const from = Math.max(earliest(), v.from - width), to = Math.min(pcNow(), v.to + width);
    const across = Math.max(100, Math.round($("chart").clientWidth * (to - from) / width));
    const r = await api(`/api/v1/page/chart?from=${from.toFixed(1)}&to=${to.toFixed(1)}&width=${Math.min(4000, across)}`);
    if (!r.ok) return;
    chart = await r.json();
    draw();
  } catch (e) { }
}

const LEFT = 46, RIGHT = 6, AXIS = 16;
const height = (w, top) => top <= 0 ? 0 : Math.sqrt(Math.min(Math.max(w, 0), top) / top);
let pointer = null;

function planColours() {
  const o = view && view.outage, c = (o && o.colours) || {};
  const on = c.on || css("--green"), ink = css("--text"), maybeStrip = c.maybe || css("--orange");
  return {
    // Under the time labels, in the schedule bar's colours.
    strip: { on: alpha(on, 0.31), off: c.off ? alpha(c.off, 0.31) : alpha(ink, 0.19), maybe: alpha(maybeStrip, 0.31) },
    // Over the data, only under the finger or the mouse.
    shade: { on: alpha(on, 0.19), off: c.off ? alpha(c.off, 0.19) : alpha(ink, 0.08), maybe: alpha(c.maybe || "#ffd60a", 0.19) },
  };
}

function draw() {
  const c = $("chart");
  if (!chart || !view || c.clientWidth === 0) return;
  const dpr = window.devicePixelRatio || 1;
  const w = c.clientWidth, h = c.clientHeight;
  c.width = Math.round(w * dpr); c.height = Math.round(h * dpr);
  const g = c.getContext("2d");
  g.scale(dpr, dpr);
  g.clearRect(0, 0, w, h);
  const v = shown();
  const plotW = Math.max(1, w - LEFT - RIGHT), plotH = h - AXIS;
  const X = t => LEFT + (t - v.from) / Math.max(1, v.to - v.from) * plotW;
  const Y = f => plotH - f * plotH;
  const muted = css("--muted"), line = css("--line"), font = "11px " + getComputedStyle(document.body).fontFamily;
  g.font = font;
  g.save();
  g.beginPath(); g.rect(LEFT, 0, plotW, h); g.clip();

  // The plan behind the time labels, in the outages build.
  const colours = planColours();
  for (const [a, b, state] of chart.plan) {
    const x1 = X(Math.max(a, v.from)), x2 = X(Math.min(b, v.to));
    if (x2 - x1 < 0.5) continue;
    g.fillStyle = colours.strip[state] || "transparent";
    g.fillRect(x1, plotH, x2 - x1, AXIS);
  }
  // The plan under the finger, over the data.
  if (pointer != null && !gesture) {
    const t = v.from + (pointer - LEFT) / plotW * (v.to - v.from);
    const s = chart.plan.find(([a, b]) => t >= a && t < b);
    if (s) {
      const x1 = X(Math.max(s[0], v.from)), x2 = X(Math.min(s[1], v.to));
      g.fillStyle = colours.shade[s[2]] || "transparent";
      g.fillRect(x1, 0, x2 - x1, plotH);
    }
  }
  g.restore();

  // One set of faint lines, labelled in watts; the top is the station's capacity or Settings' value.
  g.strokeStyle = line; g.lineWidth = 1;
  const rule = (f, dashed) => {
    const y = Math.round(Y(f)) + 0.5;
    g.setLineDash(dashed ? [2, 3] : []);
    g.beginPath(); g.moveTo(LEFT, y); g.lineTo(LEFT + plotW, y); g.stroke();
  };
  rule(0, false);
  g.fillStyle = muted; g.textAlign = "right"; g.textBaseline = "middle";
  for (const l of chart.lines) {
    rule(l.height, true);
    g.fillText(l.label, LEFT - 6, Math.max(6, Y(l.height)));
  }
  g.setLineDash([]);
  g.fillStyle = css("--text"); g.textAlign = "center"; g.textBaseline = "alphabetic";
  for (const t of ticks(v.from, v.to)) g.fillText(tickLabel(t, v.to - v.from), X(t), h - 3);

  // The stretch being dragged across with the mouse, to zoom into.
  if (gesture && gesture.kind === "select" && gesture.moved) {
    const x1 = Math.min(gesture.x0, gesture.x), x2 = Math.max(gesture.x0, gesture.x);
    g.fillStyle = alpha(css("--blue"), 0.19); g.strokeStyle = css("--blue");
    g.fillRect(x1, 0, x2 - x1, plotH); g.strokeRect(x1 + 0.5, 0.5, x2 - x1 - 1, plotH - 1);
  }

  const points = chart.runs.flat().filter(p => p[0] >= v.from && p[0] <= v.to);
  if (points.length === 0) {
    g.fillStyle = muted; g.font = "14px " + getComputedStyle(document.body).fontFamily; g.textAlign = "center"; g.textBaseline = "middle";
    g.fillText(W.noData, LEFT + plotW / 2, plotH / 2);
    hideTip();
    return;
  }
  g.save();
  g.beginPath(); g.rect(LEFT, 0, plotW, plotH + 1); g.clip();
  const series = (run, pick, colour, dashed) => {
    g.strokeStyle = colour; g.lineWidth = 1.5; g.lineJoin = "round"; g.setLineDash(dashed ? [3, 2] : []);
    g.beginPath();
    let pen = false;
    for (const p of run) {
      const val = pick(p);
      if (val == null) { pen = false; continue; }
      if (pen) g.lineTo(X(p[0]), Y(val)); else g.moveTo(X(p[0]), Y(val));
      pen = true;
    }
    if (run.length === 1 && pick(run[0]) != null) g.lineTo(X(run[0][0]) + 1, Y(pick(run[0])));
    g.stroke();
    g.setLineDash([]);
  };
  const blue = css("--blue");
  for (const run of chart.runs) {
    series(run, p => p[2] == null ? null : height(p[2], chart.top), css("--orange"));
    series(run, p => p[1] == null ? null : height(p[1], chart.top), css("--green"));
    // Another station's battery level is only history: faded and dashed.
    for (let i = 0; i < run.length;) {
      let j = i;
      while (j + 1 < run.length && (run[j + 1][4] == null) === (run[i][4] == null)) j++;
      const part = run.slice(i, Math.min(j + 2, run.length));
      series(part, p => p[3] == null ? null : p[3] / 100, run[i][4] == null ? blue : alpha(blue, 0.5), run[i][4] != null);
      i = j + 1;
    }
  }
  g.restore();
  if (pointer != null && !gesture) tip(g, points, v, plotW, plotH);
  else hideTip();
}

// Time marks on round times of the PC's clock, as the window puts them: every 5 minutes for 15 minutes,
// up to every day or two past a week, kept away from both edges.
function ticks(from, to) {
  const range = to - from, offset = chart.offset;
  const step = range <= 900 ? 300 : range <= 3600 ? 900 : range <= 3 * 3600 ? 1800 : range <= 6 * 3600 ? 3600
    : range <= 12 * 3600 ? 7200 : range <= 36 * 3600 ? 6 * 3600 : range <= 8 * 86400 ? 86400 : range <= 40 * 86400 ? 5 * 86400 : 60 * 86400;
  const margin = range * 0.08, list = [];
  for (let t = Math.ceil((from + margin + offset) / step) * step - offset; t <= to - margin; t += step) list.push(t);
  return list;
}
function tickLabel(t, range) {
  const d = new Date((t + chart.offset) * 1000);
  const options = range <= 36 * 3600 ? { timeZone: "UTC", hour: "2-digit", minute: "2-digit", hourCycle: "h23" }
    : range <= 40 * 86400 ? { timeZone: "UTC", weekday: "short", day: "numeric" } : { timeZone: "UTC", month: "short", day: "numeric" };
  return new Intl.DateTimeFormat(LANG, options).format(d);
}

// A line at the point nearest the finger or the mouse, and its values in the top corner away from it.
function tip(g, points, v, plotW, plotH) {
  const x = Math.min(Math.max(pointer, LEFT), LEFT + plotW);
  const t = v.from + (x - LEFT) / plotW * (v.to - v.from);
  let p = points[0];
  for (const q of points) if (Math.abs(q[0] - t) < Math.abs(p[0] - t)) p = q;
  g.strokeStyle = css("--muted"); g.lineWidth = 1;
  g.beginPath(); g.moveTo(Math.round(x) + 0.5, 0); g.lineTo(Math.round(x) + 0.5, plotH); g.stroke();
  const box = $("tip");
  const lines = [[clock(t, v.to - v.from), "var(--text)"]];
  const plan = chart.plan.find(([a, b]) => t >= a && t < b);
  const labels = view && view.outage && view.outage.planLabels;
  if (plan && labels) lines.push([labels[plan[2]], "var(--text)"]);
  lines.push([fmt(W.inN, power(p[1])), "var(--green)"], [fmt(W.outN, power(p[2])), "var(--orange)"]);
  if (p[3] != null) lines.push([fmt(W.batteryN, Math.round(p[3])), "var(--blue)"]);
  if (p[5] != null) lines.push([fmt(W.gridN, Math.round(p[5]) + " " + W.v), "var(--muted)"]);
  if (p[4] != null) lines.push([fmt(W.other, p[4]), "var(--muted)"]);
  box.replaceChildren(...lines.map(([text, colour]) => { const d = el("div", null, text); d.style.color = colour; return d; }));
  box.hidden = false;
  const left = x > LEFT + plotW / 2;
  box.style.left = left ? LEFT + 4 + "px" : "";
  box.style.right = left ? "" : RIGHT + 4 + "px";
}
function hideTip() { $("tip").hidden = true; }

// The time in the PC's own time, as the window shows it: "14:30", with the day past 24 hours.
function clock(t, range) {
  const d = new Date((t + chart.offset) * 1000);
  const options = { timeZone: "UTC", hour: "2-digit", minute: "2-digit", hourCycle: "h23" };
  if (range > 24 * 3600) options.weekday = "short";
  return new Intl.DateTimeFormat(LANG, options).format(d);
}

// ---- Touching and pointing at the chart ----
// One finger reads the values (and the page still scrolls up and down); two fingers pinch to zoom and
// slide to move along, the times under them staying under them; a double tap goes back to the span.
// With a mouse, as in the window: drag across to zoom into that stretch, drag with the right button to
// move along, the wheel to zoom around the pointer (Shift or a sideways wheel to move), double-click to go back.
const canvas = $("chart");
const touches = new Map();
let gesture = null, lastTap = 0, tapStart = null, pinched = false, touch = false;
const plotWidth = () => Math.max(1, canvas.clientWidth - LEFT - RIGHT);
const timeAt = (x, v) => v.from + (x - LEFT) / plotWidth() * (v.to - v.from);
function back() { zoomed = null; gesture = null; spans(view.chart); draw(); loadChart(); }

canvas.addEventListener("pointerdown", e => {
  if (!chart || !view) return;
  touch = e.pointerType !== "mouse";
  if (touch) {
    touches.set(e.pointerId, e.offsetX);
    if (touches.size === 2) {
      const [a, b] = [...touches.values()].sort((p, q) => p - q);
      const v = shown();
      gesture = { kind: "pinch", ta: timeAt(a, v), tb: timeAt(b, v) };
      pinched = true;
      pointer = null;
      draw();
      return;
    }
    if (touches.size === 1) { tapStart = { at: Date.now(), x: e.offsetX }; pinched = false; }
    pointer = e.offsetX; draw();
    return;
  }
  if (e.button === 0) gesture = { kind: "select", x0: e.offsetX, x: e.offsetX, moved: false };
  else if (e.button === 2) gesture = { kind: "grab", x0: e.offsetX, view: shown(), moved: false };
  else return;
  canvas.setPointerCapture(e.pointerId);
});
canvas.addEventListener("pointermove", e => {
  if (!chart || !view) return;
  if (touch && touches.has(e.pointerId)) {
    touches.set(e.pointerId, e.offsetX);
    if (gesture && gesture.kind === "pinch" && touches.size >= 2) {
      const [a, b] = [...touches.values()].sort((p, q) => p - q);
      if (b - a < 10) return;
      const width = (gesture.tb - gesture.ta) * plotWidth() / (b - a);
      const from = gesture.ta - (a - LEFT) / plotWidth() * width;
      setView({ from, to: from + width });
      return;
    }
    if (!gesture) { pointer = e.offsetX; draw(); }
    return;
  }
  if (gesture && gesture.kind === "select") {
    gesture.x = Math.min(Math.max(e.offsetX, LEFT), LEFT + plotWidth());
    gesture.moved = gesture.moved || Math.abs(gesture.x - gesture.x0) >= 3;
    draw();
  } else if (gesture && gesture.kind === "grab") {
    const dx = e.offsetX - gesture.x0;
    if (!gesture.moved && Math.abs(dx) < 3) return;
    gesture.moved = true;
    const by = -dx / plotWidth() * (gesture.view.to - gesture.view.from);
    setView({ from: gesture.view.from + by, to: gesture.view.to + by });
  } else if (e.pointerType === "mouse") { pointer = e.offsetX; draw(); }
});
function release(e) {
  if (touches.has(e.pointerId)) {
    const x = touches.get(e.pointerId);
    touches.delete(e.pointerId);
    if (gesture && gesture.kind === "pinch" && touches.size < 2) { gesture = null; draw(); }
    // Two quick taps in one place, with one finger, go back to the span.
    if (touches.size === 0 && !pinched && e.type === "pointerup" && tapStart && Date.now() - tapStart.at < 250 && Math.abs(x - tapStart.x) < 10) {
      if (Date.now() - lastTap < 350) { lastTap = 0; back(); }
      else lastTap = Date.now();
    }
    return;
  }
  if (!gesture) return;
  const g = gesture;
  gesture = null;
  // A click without a drag only reads the values.
  if (g.kind === "select" && g.moved && e.type === "pointerup") {
    const v = shown(), a = timeAt(g.x0, v), b = timeAt(g.x, v);
    setView({ from: Math.min(a, b), to: Math.max(a, b) });
  } else draw();
}
canvas.addEventListener("pointerup", release);
canvas.addEventListener("pointercancel", release);
canvas.addEventListener("pointerleave", e => { if (e.pointerType === "mouse" && !gesture) { pointer = null; hideTip(); draw(); } });
// A drag with the right button moves the chart, so it opens no menu.
canvas.addEventListener("contextmenu", e => e.preventDefault());
canvas.addEventListener("dblclick", () => back());
canvas.addEventListener("wheel", e => {
  if (!chart || !view) return;
  e.preventDefault();
  const v = shown();
  const sideways = e.shiftKey || Math.abs(e.deltaX) > Math.abs(e.deltaY);
  const notches = (sideways ? (e.shiftKey ? e.deltaY || e.deltaX : e.deltaX) : e.deltaY) / (e.deltaMode === 1 ? 3 : 100);
  if (sideways) {
    const by = notches * 0.1 * (v.to - v.from);
    setView({ from: v.from + by, to: v.to + by });
  } else {
    const at = Math.min(Math.max(timeAt(e.offsetX, v), v.from), v.to), f = Math.pow(WHEEL, notches);
    setView({ from: at - (at - v.from) * f, to: at + (v.to - at) * f });
  }
}, { passive: false });
document.addEventListener("pointerdown", e => { if (touch && e.target !== canvas && pointer != null) { pointer = null; hideTip(); draw(); } });
$("app").title = W.github; $("app").setAttribute("aria-label", W.github);
$("kIn").textContent = W.in; $("kOut").textContent = W.out; $("kBat").textContent = W.battery;
canvas.setAttribute("aria-label", W.chart);
canvas.setAttribute("role", "img");
window.addEventListener("resize", () => { draw(); schedule(view && view.outage); });

// ---- The outages build's schedule card ----
const BOLT = '<svg viewBox="0 0 16 16"><path d="M9.5 1 3 9h4.5L6 15l7-8.5H8.5L9.5 1z" fill="currentColor"/></svg>';
const BOLT_OFF = '<svg viewBox="0 0 16 16"><path d="M9.5 1 3 9h4.5L6 15l7-8.5H8.5L9.5 1z" fill="none" stroke="currentColor" stroke-width="1.2"/><path d="M2 2l12 12" stroke="currentColor" stroke-width="1.5"/></svg>';
function svg(html) { const s = el("span"); s.innerHTML = html; return s.firstChild; }
let scheduleShown = "", stripsOff = [];
// A tap outside a bar closes its times (one listener for all bars, which are drawn anew often).
document.addEventListener("pointerdown", e => { for (const off of stripsOff) off(e.target); });

function schedule(o) {
  const box = $("schedule");
  if (!o) { box.hidden = true; scheduleShown = ""; return; }
  const key = JSON.stringify(o) + "|" + box.clientWidth;
  if (key === scheduleShown) return;
  scheduleShown = key;
  stripsOff = [];
  const c = o.colours || {};
  const on = c.on || css("--green"), maybe = c.maybe || css("--orange"), ink = css("--text");
  const slotColour = (s, past, emergency) => {
    let colour, a;
    if (emergency && s) [colour, a] = [css("--danger"), 0.45];
    else if (s === "on") [colour, a] = [on, 1];
    else if (s === "off") [colour, a] = c.off ? [c.off, 1] : [ink, 0.5];
    else if (s === "maybe") [colour, a] = [maybe, 1];
    else [colour, a] = [ink, 0.08];
    return alpha(colour, past ? a * 0.35 : a);
  };
  const parts = [];

  const head = el("div", "sched-head");
  head.append(el("h1", null, o.title));
  if (o.timer) {
    const t = el("div", "timer");
    if (o.timer.bolt) {
      const bolt = svg(o.timer.bolt === "off" ? BOLT_OFF : BOLT);
      if (o.timer.boltColour) bolt.style.color = o.timer.boltColour;
      t.append(bolt);
    }
    const text = el("span", null, o.timer.text);
    if (o.timer.tone === "early") text.style.color = maybe;
    else if (o.timer.tone === "overdue") text.style.color = "var(--danger)";
    else if (o.timer.colour) text.style.color = o.timer.colour;
    t.append(text);
    t.title = o.timer.tip || "";
    t.setAttribute("aria-label", o.timer.words || o.timer.text);
    head.append(t);
  }
  parts.push(head);

  for (const day of o.days) parts.push(strip(day, o, slotColour));

  if (o.emergency) {
    const a = el("div", "alert");
    a.append(el("span", null, "⚠"), el("span", null, o.emergency.title));
    parts.push(a, el("div", "caption", o.emergency.text));
  }
  const v = el("div", "verdict");
  if (o.verdict) {
    const dot = el("i");
    dot.style.background = o.verdict.tone === "short" ? "var(--danger)" : o.verdict.tone === "tight" ? "var(--warning)" : "var(--green)";
    dot.title = o.verdict.label;
    dot.setAttribute("aria-label", o.verdict.label);
    v.append(dot);
  }
  v.append(el("span", "strong", o.text));
  parts.push(v);
  if (o.detail) parts.push(el("div", "caption", o.detail));

  parts.push(el("hr"));
  const list = o.days[0];
  const top = el("div", "strip");
  const row = el("div", "top");
  row.append(el("span", "caption", list.label), el("span", "caption", list.summary));
  top.append(row);
  parts.push(top);
  if (list.stretches && list.stretches.length > 1) {
    const days = el("div", "days");
    for (const s of list.stretches) {
      const cell = el("div", s.now ? "now" : s.past ? "past" : null);
      const colour = s.state === "on" ? on : s.state === "maybe" ? maybe : (c.off || css("--muted"));
      const icon = el("span");
      if (s.state === "off") { const b = svg(BOLT_OFF); b.style.color = colour; icon.append(b); }
      else if (s.state === "maybe") { icon.textContent = "?"; icon.style.color = colour; icon.className = "strong"; }
      // An outage's times in the text colour: its grey is too dim to read them by.
      const timeColour = s.state === "off" ? css("--text") : colour;
      const times = el("div");
      for (const t of [s.from, s.to]) { const d = el("div", "t", t); d.style.color = timeColour; times.append(d); }
      cell.append(icon, times, el("span", "caption", s.length));
      cell.setAttribute("aria-label", s.words);
      days.append(cell);
    }
    parts.push(days);
  }
  if (o.status) { const s = el("div", "caption", o.status); s.style.whiteSpace = "pre-line"; s.style.marginTop = "8px"; parts.push(s); }
  box.replaceChildren(...parts);
  box.hidden = false;
}

// One day's bar: the plan half hour by half hour, the hand at now, the battery band from now,
// and tomorrow's guess while its plan is not out yet. A finger on it shows the stretch's times.
function strip(day, o, slotColour) {
  const wrap = el("div", "strip");
  const top = el("div", "top");
  top.append(el("span", day.today ? "strong" : null, day.label), el("span", "caption", day.total));
  wrap.append(top);
  const bar = el("div", "bar");
  const inner = el("div", "in");
  const pct = x => (x / 48 * 100) + "%";
  if (!day.slots) inner.style.background = alpha(css("--text"), 0.07);
  for (const r of day.runs || []) {
    const cell = el("div");
    const gapBefore = r.gapBefore ? 1 : 0, gapAfter = r.gapAfter ? 1 : 0;
    cell.style.left = `calc(${pct(r.from)} + ${gapBefore}px)`;
    cell.style.width = `calc(${pct(r.to - r.from)} - ${gapBefore + gapAfter}px)`;
    cell.style.background = slotColour(r.state, r.past, o.emergency != null);
    inner.append(cell);
  }
  for (const g of day.guess || []) {
    const cell = el("div");
    cell.style.left = pct(g.from); cell.style.width = pct(g.to - g.from);
    cell.style.background = alpha((o.colours && o.colours.guess) || "#ff9624", g.opacity);
    inner.append(cell);
  }
  // Faint lines every 3 hours, where no change of state puts a gap already.
  for (let i = 1; i < 8; i++) {
    if (day.slots && day.slots[i * 6] !== day.slots[i * 6 - 1]) continue;
    const t = el("div");
    t.style.left = pct(i * 6); t.style.width = "1px"; t.style.marginLeft = "-0.5px";
    t.style.background = alpha(css("--text"), 0.18);
    inner.append(t);
  }
  // The battery time if the grid went off now: a blue band fading at its end; on battery it stays shown.
  const band = o.band;
  const bandLayers = [];
  if (band) {
    for (const [p, colour, line] of [[band.now, css("--blue"), false], [band.usual, css("--sky"), true]]) {
      if (!p) continue;
      const end = p.slots == null ? Infinity : band.from + p.slots;
      const a = Math.max(band.from, day.start), b = Math.min(Math.min(end, 96), day.start + 48);
      if (b <= a) continue;
      const fadeFrom = Math.max(band.from, end - 3);
      const stops = [];
      for (let k = 0; k <= 16; k++) {
        const at = a + (b - a) * k / 16;
        const e = at <= fadeFrom ? 0 : Math.min(1, (at - fadeFrom) / Math.max(1e-6, end - fadeFrom));
        const strength = (line ? 235 : 150) / 255 * (1 - e) * (1 - e);
        stops.push(`${alpha(colour, strength.toFixed(3))} ${(k / 16 * 100).toFixed(1)}%`);
      }
      const layer = el("div");
      layer.style.left = pct(a - day.start); layer.style.width = pct(b - a);
      layer.style.background = `linear-gradient(to right, ${stops.join(", ")})`;
      if (line) { layer.style.top = "calc(50% - 1.5px)"; layer.style.bottom = "auto"; layer.style.height = "3px"; layer.style.borderRadius = "1.5px"; }
      layer.style.display = band.always ? "" : "none";
      inner.append(layer);
      bandLayers.push(layer);
    }
  }
  if (!day.slots) inner.append(el("div", "note", day.notPublished));
  bar.append(inner);
  if (day.now != null) {
    const hand = el("div", "hand");
    hand.style.left = pct(day.now);
    bar.append(hand);
  }
  const hover = el("div", "hover");
  hover.hidden = true;
  bar.append(hover);
  const at = e => {
    const r = bar.getBoundingClientRect();
    const slot = Math.min(47, Math.max(0, Math.floor((e.clientX - r.left) / r.width * 48)));
    let text = day.texts[slot];
    if (band && band.text) text += "\n" + band.text;
    hover.textContent = text;
    hover.hidden = false;
    for (const l of bandLayers) l.style.display = "";
    const w = hover.offsetWidth;
    hover.style.left = Math.max(0, Math.min(e.clientX - r.left - w / 2, r.width - w)) + "px";
  };
  const off = () => { hover.hidden = true; for (const l of bandLayers) l.style.display = band && band.always ? "" : "none"; };
  bar.addEventListener("pointerdown", at);
  bar.addEventListener("pointermove", e => { if (e.pointerType === "mouse" || e.buttons) at(e); });
  bar.addEventListener("pointerleave", e => { if (e.pointerType === "mouse") off(); });
  stripsOff.push(target => { if (!bar.contains(target)) off(); });
  wrap.append(bar);
  const axis = el("div", "axis");
  for (const hour of [0, 6, 12, 18, 24]) {
    const s = el("span", null, String(hour).padStart(2, "0") + ":00");
    s.style.left = (hour / 24 * 100) + "%";
    axis.append(s);
  }
  wrap.append(axis);
  return wrap;
}

// ---- Live readings ----
function listen() {
  if (events) events.close();
  events = new EventSource("/api/v1/events?token=" + encodeURIComponent(token));
  events.addEventListener("status", () => refresh());
  events.onerror = () => { lost(true); setTimeout(refresh, 3000); };
}

async function start() {
  await refresh();
  if (!token || !$("ask").hidden) return;
  listen();
  loadChart();
}

takeToken();
if (!token) ask(false); else start();
// The "12s ago" beside the readings, and the schedule's countdown, move on between readings.
setInterval(() => { if (token && $("ask").hidden) refresh(); }, 10000);
setInterval(() => { if (token && $("ask").hidden && view) loadChart(); }, 60000);
</script>
</body>
</html>
""";
}
