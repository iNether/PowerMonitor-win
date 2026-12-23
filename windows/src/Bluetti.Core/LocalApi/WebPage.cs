// SPDX-License-Identifier: GPL-2.0-or-later
// The web page the local API serves at / when Settings' Web page is on: the readings,
// the outputs and the chart in a phone's browser on the home network. New in 1.3.2.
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
                                 "img-src data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    /// <summary>The words the page shows, in the app's language.</summary>
    public static Dictionary<string, string> Words() => new()
    {
        ["battery"] = Loc.T("Battery"),
        ["in"] = Loc.T("In"),
        ["out"] = Loc.T("Out"),
        ["grid"] = Loc.T("Grid"),
        ["noData"] = Loc.T("No data"),
        ["ac"] = Loc.T("AC output"),
        ["dc"] = Loc.T("DC output"),
        ["acOff"] = Loc.T("Turn off AC output?"),
        ["dcOff"] = Loc.T("Turn off DC output?"),
        ["on"] = Loc.T("On"),
        ["off"] = Loc.T("Off"),
        ["open"] = Loc.T("Open"),
        ["token"] = Loc.T("Token"),
        ["min"] = Loc.T("{0} min"),
        ["h"] = Loc.T("{0} h"),
        ["d"] = Loc.T("{0} d"),
        ["hMin"] = Loc.T("{0} h {1} min"),
        ["full"] = Loc.T("full in {0}"),
        ["empty"] = Loc.T("empty in {0}"),
        ["charged"] = Loc.T("charged"),
        ["w"] = Loc.T("W"),
        ["kw"] = Loc.T("kW"),
        ["v"] = Loc.T("V"),
        ["agoS"] = Loc.T("{0}s ago"),
        ["agoM"] = Loc.T("{0}m ago"),
        ["agoH"] = Loc.T("{0}h ago"),
        ["connecting"] = Loc.T("Connecting..."),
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
        return Template.Replace("__LANG__", lang).Replace("__WORDS__", json);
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
<title>Power Monitor</title>
<style>
:root { --bg:#f3f3f3; --card:#fff; --text:#1b1b1b; --muted:#616161; --line:#e0e0e0; --in:#34c759; --out:#ff9500; --bat:#0a84ff; --off:#8a8a8a; --maybe:#ff9500; }
@media (prefers-color-scheme: dark) { :root { --bg:#202020; --card:#2b2b2b; --text:#f3f3f3; --muted:#b4b4b4; --line:#3d3d3d; } }
* { box-sizing:border-box; }
body { margin:0; font:15px/1.4 "Segoe UI Variable","Segoe UI",system-ui,-apple-system,sans-serif; background:var(--bg); color:var(--text); }
main { max-width:560px; margin:0 auto; padding:16px; display:flex; flex-direction:column; gap:12px; }
.card { background:var(--card); border:1px solid var(--line); border-radius:8px; padding:14px 16px; }
h1 { font-size:16px; font-weight:600; margin:0; }
.muted { color:var(--muted); font-size:13px; }
.big { font-size:44px; font-weight:600; line-height:1.1; }
.row { display:flex; gap:12px; flex-wrap:wrap; }
.row > div { flex:1; min-width:90px; }
.label { color:var(--muted); font-size:12px; }
.value { font-size:20px; font-weight:600; }
.switch { display:flex; justify-content:space-between; align-items:center; padding:6px 0; }
button { font:inherit; border:1px solid var(--line); background:var(--bg); color:var(--text); border-radius:6px; padding:6px 12px; }
button.on { background:var(--bat); border-color:var(--bat); color:#fff; }
button.sel { border-color:var(--bat); color:var(--bat); }
.spans { display:flex; gap:6px; margin-bottom:8px; }
canvas { width:100%; height:180px; display:block; touch-action:pan-y; }
.keys { display:flex; gap:12px; font-size:12px; color:var(--muted); margin-top:6px; }
.keys span::before { content:""; display:inline-block; width:8px; height:8px; border-radius:4px; margin-right:4px; background:var(--c); }
.day { display:flex; height:22px; border-radius:4px; overflow:hidden; margin:4px 0 2px; }
.day i { flex:1; }
.hours { display:flex; justify-content:space-between; font-size:11px; color:var(--muted); }
input { font:inherit; width:100%; padding:8px; border:1px solid var(--line); border-radius:6px; background:var(--bg); color:var(--text); }
[hidden] { display:none !important; }
</style>
</head>
<body>
<main>
<section class="card" id="ask" hidden>
  <p id="askText"></p>
  <input id="tokenBox" autocomplete="off" spellcheck="false">
  <p><button id="tokenOpen"></button></p>
</section>
<section class="card" id="status" hidden>
  <h1 id="title">Power Monitor</h1>
  <div class="muted" id="problem"></div>
  <div class="big" id="soc">--</div>
  <div class="muted" id="eta"></div>
  <div class="row" style="margin-top:10px">
    <div><div class="label" id="lIn"></div><div class="value" id="vIn">--</div></div>
    <div><div class="label" id="lOut"></div><div class="value" id="vOut">--</div></div>
    <div id="gridBox"><div class="label" id="lGrid"></div><div class="value" id="vGrid">--</div></div>
  </div>
  <div class="muted" id="updated" style="margin-top:6px"></div>
</section>
<section class="card" id="outputs" hidden></section>
<section class="card" id="schedule" hidden></section>
<section class="card" id="chartCard" hidden>
  <div class="spans" id="spans"></div>
  <canvas id="chart" aria-label=""></canvas>
  <div class="keys"><span id="kIn" style="--c:var(--in)"></span><span id="kOut" style="--c:var(--out)"></span><span id="kBat" style="--c:var(--bat)"></span></div>
</section>
<section class="card muted" id="lost" hidden></section>
</main>
<script>
"use strict";
const W = __WORDS__;
const $ = id => document.getElementById(id);
const fmt = (s, ...a) => s.replace(/\{(\d)\}/g, (_, i) => a[+i]);
const KEY = "powermonitor.token";
let token = null, events = null, last = null, span = 3 * 3600, lostTimer = null;

function watts(v) {
  if (v == null) return "--";
  return Math.abs(v) >= 1000 ? (v / 1000).toFixed(Math.abs(v) >= 10000 ? 0 : 1) + " " + W.kw : Math.round(v) + " " + W.w;
}
function minutes(m) {
  if (m < 60) return fmt(W.min, m);
  const h = Math.floor(m / 60), r = m % 60;
  return r ? fmt(W.hMin, h, r) : fmt(W.h, h);
}
function ago(t) {
  const s = Math.max(0, Math.round((Date.now() - Date.parse(t)) / 1000));
  return s < 60 ? fmt(W.agoS, s) : s < 3600 ? fmt(W.agoM, Math.floor(s / 60)) : fmt(W.agoH, Math.floor(s / 3600));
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
  for (const id of ["status", "outputs", "schedule", "chartCard", "lost"]) $(id).hidden = true;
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

function show(s) {
  last = s;
  lost(false);
  $("status").hidden = false;
  const d = s.device || {};
  $("title").textContent = d.name || d.model || "Power Monitor";
  document.title = $("title").textContent;
  $("problem").textContent = s.connected ? "" : (s.problem || W.connecting);
  const b = s.battery || {};
  $("soc").textContent = b.percent == null ? "--" : Math.round(b.percent) + "%";
  $("eta").textContent = b.estimate === "toFull" && b.estimateMinutes != null ? fmt(W.full, minutes(b.estimateMinutes))
    : b.estimate === "toEmpty" && b.estimateMinutes != null ? fmt(W.empty, minutes(b.estimateMinutes))
    : b.estimate === "charged" ? W.charged : "";
  $("lIn").textContent = W.in; $("lOut").textContent = W.out; $("lGrid").textContent = W.grid;
  $("vIn").textContent = watts(s.input && s.input.totalWatts);
  $("vOut").textContent = watts(s.output && s.output.totalWatts);
  const g = s.grid || {};
  $("gridBox").hidden = g.volts == null;
  $("vGrid").textContent = g.volts == null ? "--" : Math.round(g.volts) + " " + W.v;
  $("updated").textContent = s.updated ? ago(s.updated) : "";
  outputs(s);
}

// The switches show only when Power Monitor's Settings allow remote control.
function outputs(s) {
  const box = $("outputs");
  const list = s.remoteControl && s.outputs ? ["ac", "dc"].filter(k => s.outputs[k] && s.outputs[k].switchable) : [];
  box.hidden = list.length === 0;
  box.replaceChildren(...list.map(k => {
    const row = document.createElement("div");
    row.className = "switch";
    const name = document.createElement("span");
    name.textContent = W[k];
    const on = s.outputs[k].on === true;
    const button = document.createElement("button");
    button.textContent = on ? W.on : W.off;
    if (on) button.className = "on";
    button.onclick = async () => {
      if (on && !confirm(W[k + "Off"])) return;
      button.disabled = true;
      try {
        await api("/api/v1/outputs/" + k, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ on: !on }) });
        refresh();
      } catch (e) { } finally { button.disabled = false; }
    };
    row.append(name, button);
    return row;
  }));
}

// The planned outages, in the build that has them: today and tomorrow, half hour by half hour.
async function schedule() {
  if (!W.today) return;
  try {
    const r = await api("/api/v1/outages");
    if (!r.ok) { $("schedule").hidden = true; return; }
    const o = await r.json();
    const box = $("schedule");
    const parts = [];
    const head = document.createElement("h1");
    head.textContent = fmt(W.queue, o.queue);
    parts.push(head);
    const today = new Date(); today.setHours(0, 0, 0, 0);
    for (const [i, label] of [[0, W.today], [1, W.tomorrow]]) {
      const date = new Date(today.getTime() + i * 86400000);
      const key = date.getFullYear() + "-" + String(date.getMonth() + 1).padStart(2, "0") + "-" + String(date.getDate()).padStart(2, "0");
      const day = (o.days || []).find(d => d.date === key);
      const title = document.createElement("div");
      title.className = "label";
      title.textContent = label;
      parts.push(title);
      if (!day || !day.halfHours) {
        const none = document.createElement("div");
        none.className = "muted";
        none.textContent = W.notPublished;
        parts.push(none);
        continue;
      }
      const bar = document.createElement("div");
      bar.className = "day";
      const now = new Date();
      const nowSlot = i === 0 ? now.getHours() * 2 + (now.getMinutes() >= 30 ? 1 : 0) : -1;
      day.halfHours.forEach((h, n) => {
        const cell = document.createElement("i");
        cell.style.background = h === "off" ? "var(--off)" : h === "maybe" ? "var(--maybe)" : "var(--in)";
        if (n < nowSlot) cell.style.opacity = "0.35";
        bar.append(cell);
      });
      parts.push(bar);
      const hours = document.createElement("div");
      hours.className = "hours";
      for (const t of ["0", "6", "12", "18", "24"]) { const s = document.createElement("span"); s.textContent = t; hours.append(s); }
      parts.push(hours);
    }
    box.replaceChildren(...parts);
    box.hidden = false;
  } catch (e) { }
}

// The chart: input and output in watts, the battery in percent, over the span picked.
const SPANS = [[3 * 3600, fmt(W.h, 3)], [24 * 3600, fmt(W.h, 24)], [7 * 86400, fmt(W.d, 7)]];
function spans() {
  $("spans").replaceChildren(...SPANS.map(([s, label]) => {
    const b = document.createElement("button");
    b.textContent = label;
    if (s === span) b.className = "sel";
    b.onclick = () => { span = s; spans(); history_(); };
    return b;
  }));
}
let points = [];
async function history_() {
  try {
    const r = await api("/api/v1/history?minutes=" + Math.round(span / 60));
    if (!r.ok) return;
    const h = await r.json();
    points = (h.points || []).map(p => ({ t: Date.parse(p.time), i: p.inputWatts, o: p.outputWatts, s: p.percent }));
    $("chartCard").hidden = false;
    draw();
  } catch (e) { }
}
function draw() {
  const c = $("chart"), dpr = window.devicePixelRatio || 1;
  const w = c.clientWidth, h = c.clientHeight;
  c.width = w * dpr; c.height = h * dpr;
  const g = c.getContext("2d");
  g.scale(dpr, dpr);
  g.clearRect(0, 0, w, h);
  const css = getComputedStyle(document.documentElement);
  const col = n => css.getPropertyValue(n).trim();
  const left = 40, bottom = 16, plotH = h - bottom, plotW = w - left - 4;
  const now = Date.now(), from = now - span * 1000;
  if (points.length === 0) {
    g.fillStyle = col("--muted"); g.font = "13px system-ui"; g.textAlign = "center";
    g.fillText(W.noData, left + plotW / 2, plotH / 2);
    return;
  }
  const cap = last && last.battery && last.battery.capacityWh;
  const peak = Math.max(1, ...points.map(p => Math.max(p.i || 0, p.o || 0)));
  const top = cap ? Math.max(cap, peak) : peak * 1.1;
  const x = t => left + (t - from) / (now - from) * plotW;
  const y = v => plotH - v / top * plotH;
  g.strokeStyle = col("--line"); g.lineWidth = 1; g.fillStyle = col("--muted"); g.font = "10px system-ui"; g.textAlign = "right";
  for (const f of [0, 0.5, 1]) {
    const yy = Math.round(y(top * f)) + 0.5;
    g.beginPath(); g.moveTo(left, yy); g.lineTo(left + plotW, yy); g.stroke();
    g.fillText(watts(top * f), left - 4, yy + 3);
  }
  g.textAlign = "center";
  for (let k = 0; k <= 4; k++) {
    const t = from + (now - from) * k / 4;
    const d = new Date(t);
    const label = span > 2 * 86400 ? d.toLocaleDateString(document.documentElement.lang, { weekday: "short" })
      : d.toLocaleTimeString(document.documentElement.lang, { hour: "2-digit", minute: "2-digit" });
    g.fillText(label, Math.min(Math.max(x(t), left + 14), left + plotW - 14), h - 3);
  }
  const line = (pick, scale, colour) => {
    g.strokeStyle = colour; g.lineWidth = 1.5; g.beginPath();
    let pen = false;
    for (const p of points) {
      const v = pick(p);
      if (v == null || p.t < from) { pen = false; continue; }
      const xx = x(p.t), yy = scale(v);
      if (pen) g.lineTo(xx, yy); else g.moveTo(xx, yy);
      pen = true;
    }
    g.stroke();
  };
  line(p => p.i, y, col("--in"));
  line(p => p.o, y, col("--out"));
  line(p => p.s, v => plotH - v / 100 * plotH, col("--bat"));
}
$("kIn").textContent = W.in; $("kOut").textContent = W.out; $("kBat").textContent = W.battery;
$("chart").setAttribute("aria-label", W.chart);
window.addEventListener("resize", draw);

async function refresh() {
  try {
    const r = await api("/api/v1/status");
    if (r.ok) show(await r.json());
  } catch (e) { if (e.message !== "refused") lost(true); }
}

// Live readings from the event stream; if it drops, the browser tries again on its own.
function listen() {
  if (events) events.close();
  events = new EventSource("/api/v1/events?token=" + encodeURIComponent(token));
  events.addEventListener("status", e => show(JSON.parse(e.data)));
  events.onerror = () => { lost(true); setTimeout(refresh, 3000); };
}

async function start() {
  await refresh();
  if (!token || !$("ask").hidden) return;
  listen();
  spans();
  history_();
  schedule();
}

takeToken();
if (!token) ask(false); else start();
setInterval(() => { if (token && $("ask").hidden) { history_(); schedule(); } }, 60000);
setInterval(() => { if (last && last.updated) $("updated").textContent = ago(last.updated); }, 5000);
</script>
</body>
</html>
""";
}
