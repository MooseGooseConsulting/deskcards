// Every piece, live, on invented data. The snippet beside each one is a whole page
// that runs with only kit.js, pieces.css and that piece's file.
import { el } from "./kit.js";
import { DayRing } from "./pieces/day-ring.js";
import { placeForZone, sunDay } from "./pieces/sun.js";
import { tuner } from "./pieces/tuner.js";
import { headline } from "./pieces/headline.js";
import { flapBoard, flapWord } from "./pieces/flaps.js";
import { waiting, island } from "./pieces/waiting.js";
import { bays } from "./pieces/bays.js";
import { scope } from "./pieces/scope.js";
import { ditherBar } from "./pieces/dither.js";

await Promise.all(["800 40px Geist", "600 40px 'Geist Mono'"].map((f) => document.fonts.load(f)));

const $ = (id, sel = ".host") => document.querySelector(`#${id} ${sel}`);
const live = []; // everything that wants a frame

// ---- what stands beside each piece
const snippet = (html, script) => `<link rel="stylesheet" href="pieces.css">
${html}
<script type="module">
${script}
</script>`;
const loop = (name) => `let last = 0;
requestAnimationFrame(function tick(now) {
  const dt = Math.min((now - last) / 1000, 0.06);
  ${name}.frame(now / 1000, dt);
  last = now;
  requestAnimationFrame(tick);
});`;

function about(id, name, good, code) {
  const a = el("aside", "", document.getElementById(id));
  el("h2", "", a, name); el("p", "", a, good); el("pre", "", a, code);
  return el("div", "controls", a);
}

/** A row of buttons, one pressed. The first is applied at once. */
function choose(controls, label, options) {
  const g = el("div", "group", controls);
  g.setAttribute("role", "group"); g.setAttribute("aria-label", label);
  options.forEach(([text, apply], i) => {
    const b = el("button", "", g, text);
    b.type = "button";
    const press = () => { for (const x of g.children) x.setAttribute("aria-pressed", x === b); apply(); };
    b.addEventListener("click", press);
    if (!i) press(); else b.setAttribute("aria-pressed", "false");
  });
}

// ---- sample calendar, on a clock that starts at 9:42 today
const opened = Date.now();
const base = new Date(); base.setHours(9, 42, 0, 0);
const now = () => new Date(base.getTime() + (Date.now() - opened));
const day = new Date(base.getFullYear(), base.getMonth(), base.getDate());
const at = (h, m = 0, d = 0) => new Date(day.getFullYear(), day.getMonth(), day.getDate() + d, h, m);
const ev = (title, start, end, color) => ({ id: title + start.getTime(), title, start, end, color });
const events = [
  ev("Plan the week", at(8), at(8, 30), "#b7a0ff"), ev("Deep work", at(9), at(11, 30), "#b7a0ff"), ev("Lunch out", at(12, 30), at(13, 30), "#efd070"),
  ev("Electrician", at(14, 30), at(16), "#79dcb8"), ev("Vendor call", at(15), at(15, 45), "#b7a0ff"), ev("Gym", at(18), at(19), "#efd070"), ev("Backup run", at(23), at(0, 30, 1), "#ff8ba4"),
  ev("Standup", at(9, 0, 1), at(9, 30, 1), "#b7a0ff"), ev("Plumber", at(11, 0, 1), at(13, 0, 1), "#79dcb8"),
];
const NONE = "No calendar connected";

// ---- day ring
{
  const controls = about("day-ring", "Day ring", "Seeing how the whole day is shaped and how long until the next thing, from across a room.", snippet(
    `<div id="ring" style="width:600px"></div>`,
    `import { DayRing } from "./pieces/day-ring.js";
const at = (h, m = 0) =>
  new Date(new Date().setHours(h, m, 0, 0));
new DayRing(ring, { day: new Date(), events: [
  { id: "1", title: "Deep work", color: "#b7a0ff",
    start: at(9), end: at(11, 30) },
] });`));
  // Outside the zone table, a mid-latitude guess from the clock's offset keeps the daylight on.
  const place = placeForZone() ?? { name: "your time zone", lat: 40, lon: -day.getTimezoneOffset() / 4 };
  const sun = sunDay(day, place);
  const ring = new DayRing($("day-ring", ".ring"), { day, now, events, sun, face: "#14151c" });
  choose(controls, "Calendar", [
    ["Busy day", () => ring.set({ events, empty: null })],
    ["Nothing booked", () => ring.set({ events: [], empty: null })],
    ["No calendar", () => ring.set({ events: [], empty: NONE })],
  ]);
  choose(controls, "Daylight", [["Daylight", () => ring.set({ sun })], ["No daylight", () => ring.set({ sun: null })]]);
}

// ---- day tuner
{
  const controls = about("tuner", "Day tuner", "Looking ahead through today and tomorrow by dragging the dial; it drifts back to now when you let go.", snippet(
    `<div id="dial"></div>`,
    `import { tuner } from "./pieces/tuner.js";
const at = (h, m = 0) =>
  new Date(new Date().setHours(h, m, 0, 0));
const t = tuner(dial);
t.set([{ title: "Deep work", color: "#b7a0ff",
  start: at(9), end: at(11, 30) }]);
${loop("t")}`));
  const dial = tuner($("tuner"), { now });
  live.push(dial);
  choose(controls, "Calendar", [
    ["Busy day", () => dial.set(events)],
    ["Nothing booked", () => dial.set([])],
    ["No calendar", () => dial.set([], NONE)],
  ]);
}

// ---- split-flap
{
  const controls = about("flaps", "Split-flap board", "A short list where a change should catch your eye; long lines turn over in pages.", snippet(
    `<div id="list"></div>
<p id="state" style="font-size:24px"></p>`,
    `import { flapBoard, flapWord } from "./pieces/flaps.js";
const board = flapBoard(list, { rows: 4, width: 16 });
board.set([
  { text: "Book the dentist", tag: "2d", hot: false },
]);
flapWord(state, 14)("Ready to merge");
${loop("board")}`));
  const board = flapBoard($("flaps"), { rows: 4, width: 16, hold: 4 });
  live.push(board);
  const item = (text, tag, hot = false) => ({ text, tag, hot });
  const short = [item("Send roof photos", "2d"), item("Book the dentist", "25h")];
  choose(controls, "List", [
    ["Short list", () => board.set(short)],
    ["Long to-do", () => board.set([item("Renew the passport before the March trip and print two new photos for the form", "9d"), ...short])],
    ["Six items", () => board.set([...short, item("Water the ferns", "4h"), item("Return the cable", "11h", true), item("Pay water bill", "1d"), item("Label the boxes", "3d")])],
    ["Overdue", () => board.set([item("Return the cable", "11d", true), item("Pay water bill", "2d", true), ...short])],
    ["Empty", () => board.set([])],
  ]);
  const box = $("flaps", ".word"), word = flapWord(box, 14);
  const say = (text, tone) => () => { box.className = `word ${tone}`; word(text); };
  choose(controls, "Status word", [["Ready to merge", say("Ready to merge", "ok")], ["Checks running", say("Checks running", "")], ["Checks failed", say("Checks failed", "hot")]]);
}

// ---- waiting list
const ago = (m) => Date.now() - m * 6e4;
const agents = [
  { id: "1", name: "Greenhouse sensor rewrite", from: "Codex", ask: "Keep the old readings, or start the table fresh?", since: ago(134), hot: true },
  { id: "2", name: "Garden watering schedule", from: "Claude", ask: "Zone layout A or B? I can draw the valve map once you pick.", since: ago(41), hot: true },
  { id: "3", name: "Photo backup check", from: "Claude", ask: "All 4,210 photos match. Nothing left to do here.", since: ago(19), hot: false },
];
{
  const controls = about("waiting", "Waiting list", "Things that have stopped until you answer, each with how long it has waited; orange once a question passes an hour.", snippet(
    `<div id="box"></div>`,
    `import { waiting } from "./pieces/waiting.js";
const w = waiting(box, {
  open: (item) => console.log(item.id),
});
w.set([{ id: "1", name: "Plan review", from: "Claude",
  ask: "Merge it?", hot: true,
  since: Date.now() - 72e5 }]);
${loop("w")}`));
  const list = waiting($("waiting"), { most: 3, open: () => {} });
  live.push(list);
  choose(controls, "Items", [
    ["Three", () => list.set(agents)],
    ["One, just now", () => list.set([{ ...agents[2], since: Date.now() }])],
    ["Nobody", () => list.set([])],
  ]);
}

// ---- headline
{
  const controls = about("headline", "Particle headline", "The one or two words that matter most right now, readable from across the room and scattered by a flick of the mouse.", snippet(
    `<div id="line" style="width:800px"></div>`,
    `import { headline } from "./pieces/headline.js";
const h = headline(line);
h.set([
  { big: "3 need you", say: "Plan review", hot: false },
]);
${loop("h")}`));
  const words = headline($("headline"));
  live.push(words);
  choose(controls, "Line", [
    ["Calm", () => words.set([{ big: "3 to do", say: "Book the dentist" }])],
    ["Urgent", () => words.set([{ big: "Drive trouble", say: "K2MN: 14 bad sectors", hot: true }])],
    ["Long line", () => words.set([{ big: "Water the greenhouse", say: "A longer headline shrinks until it fits" }])],
    ["Several, in turn", () => words.set([{ big: "2 need you", say: "Plan review" }, { big: "12:30", say: "Lunch out" }, { big: "9:42", say: "Wednesday" }])],
  ]);
}

// ---- drive bays
{
  const controls = about("bays", "Drive bays", "Spotting the disk in trouble and seeing which ones are busy, laid out like the front of the machine.", snippet(
    `<div id="rack"></div>`,
    `import { bays } from "./pieces/bays.js";
const b = bays(rack);
b.set({
  disks: [{ id: "a", name: "A41C", size: "12 TB",
    temp: 40, hours: 9000, fault: "" }],
  pools: [{ name: "tank", used: 0.42,
    size: "40.0 TB", fault: "" }],
  note: "Last check found nothing to repair.",
});
b.activity({ a: 40 }); // MB/s
${loop("b")}`));
  const drives = bays($("bays"));
  live.push(drives);
  const disks = [["A41C", 36, 21900], ["77QX", 38, 1300], ["K2MN", 35, 8100], ["9PTR", 37, 30600], ["D08V", 34, 12400]].map(([id, temp, hours]) => ({ id, name: id, size: "12 TB", temp, hours, fault: "" }));
  const pools = [{ name: "tank", used: 0.42, size: "40.0 TB", fault: "" }, { name: "fast", used: 0.31, size: "3.6 TB", fault: "" }];
  const show = (d = disks, p = pools, note = "Last full check December 13 found nothing to repair.") => () => drives.set({ disks: d, pools: p, note });
  const change = (i, what) => disks.map((d, n) => (n === i ? { ...d, ...what } : d));
  choose(controls, "Health", [
    ["Healthy", show()],
    ["Disk fault", show(change(2, { fault: "14 bad sectors" }))],
    ["Pool fault", show(disks, [{ ...pools[0], used: 0.97, fault: "Degraded" }, pools[1]], "One copy is missing until the disk is replaced.")],
    ["Hot disk", show(change(1, { temp: 61 }))],
    ["No reading", show(change(3, { temp: null, hours: null }))],
  ]);
  const traffic = (mb) => () => drives.activity(Object.fromEntries(disks.map((d, i) => [d.id, i === 4 ? mb / 20 : mb])));
  choose(controls, "Traffic", [["Reading and writing", traffic(40)], ["Flat out", traffic(250)], ["Idle", traffic(0)]]);
}

// ---- island
{
  const controls = about("island", "Island", "A short notice that drops in over whatever you are doing, and springs open into the list when pointed at.", snippet(
    `<div id="pill"></div>`,
    `import { island } from "./pieces/waiting.js";
const i = island(pill);
i.set("1 finished while you were away", [
  { id: "1", name: "Plan review", from: "Claude",
    since: Date.now() - 6e5 },
]);
i.show(true);`));
  const pill = island($("island"));
  pill.set("3 finished while you were away", agents);
  requestAnimationFrame(() => choose(controls, "State", [
    ["Open", () => { pill.show(true); pill.spring(true); }],
    ["Pill", () => { pill.show(true); pill.spring(false); }],
    ["Hidden", () => pill.show(false)],
  ]));
  // The piece opens and closes itself under the pointer: keep the pressed button true.
  for (const [type, text] of [["pointerenter", "Open"], ["pointerleave", "Pill"]])
    $("island", ".isl").addEventListener(type, () => {
      for (const b of controls.querySelectorAll('[aria-label="State"] button')) b.setAttribute("aria-pressed", b.textContent === text);
    });
  choose(controls, "Items", [["Three", () => pill.set("3 finished while you were away", agents)], ["One", () => pill.set("1 finished while you were away", agents.slice(2))]]);
}

// ---- scope
{
  const controls = about("scope", "Phosphor scope", "The last few seconds of one or two live readings, where the shape of the movement matters more than the exact value.", snippet(
    `<div class="scope"><canvas id="tube"></canvas></div>`,
    `import { scope } from "./pieces/scope.js";
const s = scope(tube, ["125,255,176", "169,155,255"]);
// readings from 0 to 1
setInterval(() => s.push([Math.random(), 0.4]), 500);
${loop("s")}`));
  const tube = scope($("scope", "canvas"), ["125,255,176", "169,155,255"]);
  live.push(tube);
  const big = $("scope", ".read b"), small = $("scope", ".read span");
  small.textContent = "load";
  let level = () => 0, n = 0;
  const push = () => { const v = Math.max(0, Math.min(1, level(++n))); tube.push([v, 0.12 + v * 0.62]); big.textContent = `${Math.round(v * 100)}%`; };
  const set = (f) => () => { level = f; push(); };
  choose(controls, "Load", [
    ["Busy", set((i) => 0.5 + 0.28 * Math.sin(i / 7) + (Math.random() < 0.2 ? 0.18 : 0))],
    ["Near 100%", set(() => 0.97 + Math.random() * 0.03)],
    ["Idle", set(() => Math.random() * 0.04)],
  ]);
  setInterval(push, 200);
}

// ---- dither bars
{
  const controls = about("dither", "Dither load bars", "Comparing several loads at a glance: the length is the number, and a bar past 90% turns orange.", snippet(
    `<canvas id="bar" style="width:400px"></canvas>`,
    `import { ditherBar } from "./pieces/dither.js";
const b = ditherBar(bar);
b.set(0.62); // 0 to 1
${loop("b")}`));
  const rows = [0, 1, 2, 3].map(() => {
    const r = el("div", "", $("dither", ".rack")), pct = el("b", "", r), bar = ditherBar(el("canvas", "", r));
    live.push(bar);
    return { pct, bar };
  });
  const slider = el("input", "", controls);
  const set = (values) => () => { values.forEach((v, i) => { rows[i].bar.set(v); rows[i].pct.textContent = `${Math.round(v * 100)}%`; }); slider.value = values[0] * 100; };
  choose(controls, "Loads", [["Mixed", set([0.62, 0.97, 0.18, 0])], ["All near 100%", set([0.98, 1, 0.96, 0.93])], ["All idle", set([0, 0, 0, 0])]]);
  controls.append(slider);
  slider.type = "range"; slider.setAttribute("aria-label", "First bar's load");
  slider.addEventListener("input", () => { rows[0].bar.set(slider.value / 100); rows[0].pct.textContent = `${slider.value}%`; });
}

let last = performance.now();
requestAnimationFrame(function tick(t) {
  requestAnimationFrame(tick);
  const dt = Math.max(0, Math.min((t - last) / 1000, 0.06));
  last = t;
  for (const p of live) p.frame(t / 1000, dt);
});
