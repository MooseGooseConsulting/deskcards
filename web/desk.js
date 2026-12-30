// The desktop: places the pieces, feeds them, and lifts them over the open apps when you walk away.
// The app talks to this page in small messages; opened in a browser it runs on sample data instead.
import { clock, el, fit, minutesNow, since } from "./kit.js";
import { DayRing } from "./pieces/day-ring.js";
import { placeForZone, sunDay } from "./pieces/sun.js";
import { headline } from "./pieces/headline.js";
import { tuner } from "./pieces/tuner.js";
import { flapBoard, flapWord } from "./pieces/flaps.js";
import { waiting, island } from "./pieces/waiting.js";
import { bays } from "./pieces/bays.js";
import { scope } from "./pieces/scope.js";
import { ditherBar } from "./pieces/dither.js";

const app = window.chrome?.webview, send = (m) => app?.postMessage(m);
const desk = document.getElementById("desk"), $ = (n) => desk.querySelector(`[data-card=${n}]`), meta = (n) => $(n).querySelector(".pm");
const open = (x) => x.url && send({ t: "open", url: x.url });
const feeds = {}; // name -> { at, data, error }
// A feed older than this is shown greyed out with its age.
const FRESH = { todos: 10, agents: 5, prs: 15, drives: 25, gpu: 1, rack: 5, calendar: 60 };
const CARD = { todos: "todo", agents: "waiting", prs: "prs", drives: "bays" };

// ---- pieces
const place = placeForZone(), sun = (d) => (place ? sunDay(d, place) : null), today = () => { const n = new Date(); return new Date(n.getFullYear(), n.getMonth(), n.getDate()); };
const ring = new DayRing($("ring"), { day: today(), events: [], sun: sun(today()), face: "rgba(16,17,23,.86)", empty: "No calendar connected", scale: () => Number($("ring").dataset.k || 1) });
const dial = tuner($("tuner"), { empty: "No calendar connected" });
const words = headline($("headline"));
const todo = flapBoard($("todo"), { rows: 4, width: 26 });
const wait = waiting($("waiting"), { most: 3, open: app ? open : null });
const pill = island(desk.querySelector(".island"), { open, onSize: () => setTimeout(report, 750) });
const drives = bays($("bays"));

const local = el("div", "gp-local", $("gpus")), tube = scope(el("canvas", "", el("div", "scope", local)), ["125,255,176", "169,155,255"]);
const read = el("div", "gp-read", local), loadBox = el("div", "l0", read), powerBox = el("div", "l1", read);
const loadNow = el("b", "", loadBox), powerNow = el("b", "", powerBox);
el("span", "", loadBox, "load"); const powerOf = el("span", "", powerBox);
const localName = el("p", "gp-name", $("gpus")), rackBox = el("div", "gp-rack", $("gpus"));
let rack = [];
const prRows = Array.from({ length: 4 }, () => {
  const r = el("button", "pr-row off", $("prs")), l = el("div", "", r), title = el("b", "", l), small = el("small", "", l), st = el("span", "pr-st", r);
  const row = { r, title, small, st, flap: flapWord(st, 14), pr: null };
  r.addEventListener("click", () => row.pr && open(row.pr));
  return row;
});
const live = [dial, words, todo, wait, drives, tube];

// ---- feeds
const ok = (n) => feeds[n]?.data && !feeds[n].error && !stale(n) ? feeds[n].data : null;
const stale = (n) => Date.now() - feeds[n].at > FRESH[n] * 6e4;
const PR_TONE = { "Ready to merge": "ok", "Checks failed": "hot", "Changes asked": "hot", "Conflicts": "hot" };

const show = {
  todos(d) {
    const items = (d.items ?? []).filter((i) => i.state !== "done");
    todo.set(items.map((i) => ({ text: i.title, tag: i.since ? since(Date.now() - new Date(i.since)).split(" ")[0] : "", hot: i.state === "overdue" || i.state === "blocked" })));
    meta("todo").textContent = items.length ? `${items.length} open` : "All clear";
  },
  agents(d) {
    wait.set(d.map((a) => ({ ...a, hot: a.asked })), "No agents are waiting on you.");
    const asked = d.filter((a) => a.asked).length;
    meta("waiting").textContent = !d.length ? "" : asked ? `${asked} asked you something` : `${d.length} finished, your turn`;
  },
  prs(d) {
    prRows.forEach((row, i) => {
      const p = (row.pr = d.list[i]);
      row.r.classList.toggle("off", !p);
      if (!p) return;
      row.title.textContent = p.title; row.small.textContent = `${p.repo} #${p.n}, ${since(Date.now() - new Date(p.updated))} ago`;
      row.flap(p.state); row.st.className = `pr-st ${PR_TONE[p.state] ?? ""}`;
    });
    meta("prs").textContent = d.note ?? `${d.total} open`;
  },
  drives(d) {
    drives.set(d);
    const bad = d.disks.filter((x) => x.fault).length + d.pools.filter((x) => x.fault).length;
    meta("bays").textContent = bad ? `${bad} need${bad > 1 ? "" : "s"} attention` : "All healthy";
    meta("bays").classList.toggle("hot", !!bad);
  },
  io(d) { drives.activity(d); },
  gpu(d) {
    tube.push([d.load / 100, d.power / d.limit]);
    loadNow.textContent = `${Math.round(d.load)}%`; powerNow.textContent = `${Math.round(d.power)} W`; powerOf.textContent = `of ${Math.round(d.limit)} W`;
    localName.textContent = `${d.name}, ${Math.round(d.temp)}°, ${Math.round(d.used)} of ${Math.round(d.memory)} GB in use`;
  },
  rack(d) {
    if (rack.length !== d.gpus.length) {
      rack.forEach((x) => live.splice(live.indexOf(x.bar), 1));
      rackBox.replaceChildren();
      rack = d.gpus.map(() => {
        const r = el("div", "gp-row", rackBox), pct = el("b", "", r), bar = ditherBar(el("canvas", "dither", r));
        live.push(bar);
        return { pct, bar, say: el("span", "", r) };
      });
    }
    d.gpus.forEach((g, i) => {
      rack[i].bar.set(g.load); rack[i].pct.textContent = `${Math.round(g.load * 100)}%`;
      rack[i].say.textContent = `${Math.round(g.power)} W  ${Math.round(g.temp)}°  ${Math.round(g.used)}/${Math.round(g.memory)}GB`;
    });
    meta("gpus").textContent = d.up ? `This PC, and ${d.name}` : `${d.name} is down`;
    meta("gpus").classList.toggle("hot", !d.up);
  },
  calendar(d) {
    const events = d.events.map((e) => ({ ...e, start: new Date(e.start), end: new Date(e.end) }));
    const none = d.connected === false ? "No calendar connected" : null;
    ring.set({ events, empty: none, note: null });
    dial.set(events, none ?? "Nothing else on the calendar");
  },
};

// The headline's lines, most urgent first. Each is something true right now.
function lines() {
  const out = [], a = ok("agents"), t = ok("todos"), d = ok("drives"), r = ok("rack"), c = ok("calendar"), now = new Date();
  const bad = d && [...d.disks, ...d.pools].find((x) => x.fault);
  if (bad) out.push({ big: "Drive trouble", say: `${bad.name}: ${bad.fault}`, hot: true });
  if (r && !r.up) out.push({ big: `${r.name} down`, say: "Not answering", hot: true });
  const asked = a?.filter((x) => x.asked) ?? [];
  if (asked.length) out.push({ big: `${asked.length} need${asked.length > 1 ? "" : "s"} you`, say: asked[0].name });
  const next = c?.events.map((e) => ({ ...e, start: new Date(e.start) })).filter((e) => !e.allDay && e.start > now).sort((x, y) => x.start - y.start)[0];
  if (next && next.start - now < 432e5) out.push({ big: clock(minutesNow(next.start)), say: next.title });
  const todos = t?.items?.filter((i) => i.state !== "done") ?? [];
  if (todos.length) out.push({ big: `${todos.length} to do`, say: todos[0].title });
  out.push({ big: clock(minutesNow(now)).replace(/ .M/, ""), say: now.toLocaleDateString("en-US", { weekday: "long", month: "long", day: "numeric" }) });
  return out;
}

function receive(m) {
  if (m.t === "mode") return setMode(m.v);
  if (m.t === "covered") { covered = m.v; ring.pause(covered); return; }
  if (m.t !== "feed") return;
  const f = (feeds[m.k] ??= {});
  if (m.error) f.error = m.error; else { f.data = m.data; f.at = m.at ?? Date.now(); f.error = null; show[m.k]?.(m.data); }
  age(m.k);
  if (m.k !== "gpu" && m.k !== "io") words.set(lines());
}

function age(k) {
  const f = feeds[k], card = CARD[k];
  if (k === "calendar" && f?.data) {
    const old = f.data.connected !== false && stale(k);
    for (const n of ["ring", "tuner"]) $(n).classList.toggle("stale", old);
    if (old) ring.set({ note: `Calendar last read ${since(Date.now() - f.at)} ago` });
    else if (f.wasOld) show.calendar(f.data);
    f.wasOld = old;
    return;
  }
  if (k === "gpu" || k === "rack") {
    // Both share one card, so each greys its own part. The rack's age goes in the header, this PC's on its own line.
    if (!f?.data) return;
    const old = stale(k), ago = `last heard ${since(Date.now() - f.at)} ago`;
    for (const x of k === "gpu" ? [local] : [rackBox]) x.classList.toggle("old", old);
    if (old && k === "gpu") localName.textContent = `${f.data.name}, ${ago}`;
    if (old && k === "rack") { meta("gpus").textContent = `${f.data.name} ${ago}`; meta("gpus").classList.add("hot"); }
    if (!old && f.wasOld && k === "rack") show.rack(f.data);
    f.wasOld = old;
    return;
  }
  if (!card || !f) return;
  const old = f.data ? stale(k) : !!f.error;
  $(card).classList.toggle("stale", old);
  if (old) meta(card).textContent = f.data ? `last heard ${since(Date.now() - f.at)} ago` : f.error;
  else if (f.data && f.wasOld) show[k](f.data);
  f.wasOld = old;
}

// ---- desk, away, and coming back
const RISE = { ring: [40, 30, 1.293], headline: [1690, 30, 1.579], waiting: [1690, 530, 1.579], todo: [1690, 1298, 1.085] };
let mode = "desk", covered = false, before = null, pillTimer = 0;

function setMode(v) {
  // "rest" is going straight back to the desk with no pill, for a game or the lock screen.
  const quiet = v === "rest";
  if (quiet) { v = "desk"; clearTimeout(pillTimer); pill.show(false); desk.dataset.mode = "desk"; }
  if (v === mode) return;
  mode = v; desk.dataset.mode = v === "desk" && !quiet ? "welcome" : v;
  if (v === "away") { before = snapshot(); pill.show(false); words.restart(); }
  if (v !== "leaving") for (const [n, [x, y, k]] of Object.entries(RISE)) {
    const c = $(n), on = v === "away";
    c.classList.toggle("rise", on);
    c.dataset.k = on ? k : 1;
    c.style.transform = on ? `translate(${x - c.offsetLeft}px,${y - c.offsetTop}px) scale(${k})` : "";
  }
  if (v !== "leaving") { ring.fit(); ring.wake(); }
  if (v === "desk" && !quiet) welcome();
  report();
}

const snapshot = () => ({ agents: new Set(ok("agents")?.map((a) => a.id)), todos: ok("todos")?.items?.length ?? 0 });

const settle = () => { if (mode !== "desk") return; desk.dataset.mode = "desk"; send({ t: "settled" }); };

// Coming back: the pill drops in for a few seconds, but only if something changed.
function welcome() {
  const fresh = before ? (ok("agents") ?? []).filter((a) => !before.agents.has(a.id)) : [];
  if (!fresh.length) return settle();
  pill.set(`${fresh.length} finished while you were away`, fresh);
  pill.show(true);
  setTimeout(() => pill.spring(true), 420);
  clearTimeout(pillTimer);
  const leave = () => { if (desk.querySelector(".isl:hover")) return (pillTimer = setTimeout(leave, 1500)); pill.show(false); setTimeout(settle, 220); };
  pillTimer = setTimeout(leave, 8000);
}

// Tells the app where the cards are, so clicks between them still reach the desktop.
function report() {
  const k = scale(), top = (innerHeight - 1668 * k) / 2 / k, px = (x, y, ...b) => [x, y + top, ...b].map((n) => Math.round(n * k * devicePixelRatio)), isl = desk.querySelector(".isl");
  send({ t: "shape", cards: [...desk.querySelectorAll(".card")].filter((c) => c.offsetWidth).map((c) => {
    // Where it rests, whatever it is animating towards.
    return px(c.offsetLeft, c.offsetTop, c.offsetWidth, c.offsetHeight, c.classList.contains("ring") ? c.offsetWidth / 2 : 22);
  }), island: px((3072 - isl.offsetWidth) / 2, 16, isl.offsetWidth, parseFloat(isl.style.height) || 84, 42) });
}
const scale = () => Math.min(innerWidth / 3072, innerHeight / 1668);
function layout() { desk.style.transform = `translateY(${(innerHeight - 1668 * scale()) / 2}px) scale(${scale()})`; report(); }
addEventListener("resize", layout);

// ---- one loop for everything: 30 frames a second at rest, 60 when raised, none when covered
let last = performance.now(), t = 0;
function tick(now) {
  requestAnimationFrame(tick);
  const gap = (now - last) / 1000;
  if ((covered && mode === "desk") || gap < (mode === "desk" ? 0.03 : 0.014)) return;
  last = now; const dt = Math.min(gap, 0.06); t += dt;
  for (const p of live) p.frame(t, dt);
}
setInterval(() => {
  Object.keys(feeds).forEach(age);
  words.set(lines());
  if (ring.day.toDateString() !== new Date().toDateString()) ring.set({ day: today(), sun: sun(today()) });
}, 20e3);

await document.fonts.load("800 40px Geist"); await document.fonts.load("600 40px 'Geist Mono'");
layout(); ring.fit(); ring.wake(); words.set(lines());
requestAnimationFrame(tick);
if (app) { app.addEventListener("message", (e) => receive(e.data)); send({ t: "ready" }); }
else (await import("./sample.js")).run(receive);
