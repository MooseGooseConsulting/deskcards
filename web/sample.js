// Invented data in the shapes the app sends, for trying the page in a browser.
// Keys: A for the away view, D for the desk.
export function run(receive) {
  const now = Date.now(), ago = (m) => now - m * 6e4, iso = (m) => new Date(ago(m)).toISOString();
  document.body.style.background = "url(sample-wall.jpg) center/cover,linear-gradient(150deg,#4b6b8f,#c98f6a 60%,#5a4a63)";
  const feed = (k, data) => receive({ t: "feed", k, data });
  const at = (h, m, d = 0) => { const x = new Date(); x.setHours(h, m, 0, 0); x.setDate(x.getDate() + d); return x.toISOString(); };
  const ev = (title, a, b, color, location) => ({ id: title, title, start: a, end: b, color, location, calendar: "Sample" });
  feed("calendar", { events: [
    ev("Plan the week", at(8, 0), at(8, 30), "#b7a0ff"), ev("Deep work", at(9, 0), at(11, 30), "#b7a0ff"), ev("Lunch with Dana", at(12, 30), at(13, 30), "#efd070", "Corner deli"),
    ev("Electrician", at(14, 30), at(16, 0), "#79dcb8", "Garage panel"), ev("Vendor call", at(15, 0), at(15, 45), "#b7a0ff"), ev("Gym", at(18, 0), at(19, 0), "#efd070"), ev("Backup run", at(23, 0), at(0, 30, 1), "#ff8ba4"),
    ev("Standup", at(9, 0, 1), at(9, 30, 1), "#b7a0ff"), ev("Plumber", at(11, 0, 1), at(13, 0, 1), "#79dcb8"), ev("Movie night", at(19, 0, 1), at(21, 0, 1), "#efd070")] });
  feed("todos", { items: [["Renew the passport before the March trip", 12960], ["Send the roof photos", 2900], ["Book the dentist", 1500], ["Return the wrong cable", 700, "overdue"]].map(([title, m, state]) => ({ title, state: state ?? "open", since: iso(m) })) });
  feed("agents", [["Greenhouse sensor rewrite", "Codex", "Keep the old readings, or start the table fresh?", 134, true], ["Garden watering schedule", "Claude", "Zone layout A or B? I can draw the valve map once you pick.", 41, true], ["Photo backup check", "Claude", "All 4,210 photos match. Nothing left to do here.", 19, false]].map(([name, from, ask, m, asked], i) => ({ id: "s" + i, name, from, ask, asked, since: ago(m) })));
  feed("prs", { total: 7, list: [["garden", 41, "Water by soil moisture instead of a timer", "Checks running", 12], ["photos", 39, "Skip duplicates when importing", "Ready to merge", 180], ["garden", 38, "Read the new sensor's battery level", "Checks failed", 1500], ["recipes", 12, "Scale quantities to the number of guests", "Changes asked", 4400]].map(([repo, n, title, state, m]) => ({ repo, n, title, state, updated: iso(m) })) });
  const bad = new URLSearchParams(location.search).has("fault");
  feed("drives", { disks: [["A41C", 36, 21900], ["77QX", 38, 1300], ["K2MN", 35, 8100], ["9PTR", 37, 30600], ["D08V", 34, 12400]].map(([id, temp, hours], i) => ({ id, name: id, size: "12 TB", temp, hours, fault: bad && i === 2 ? "14 bad sectors" : "" })), pools: [{ name: "tank", used: 0.42, size: "40.0 TB", fault: "" }, { name: "fast", used: 0.31, size: "3.6 TB", fault: "" }], note: "Last full check December 13 found nothing to repair." });
  let n = 0;
  setInterval(() => {
    const s = 0.5 + 0.5 * Math.sin(++n / 9), spike = Math.random() < 0.25 ? 0.2 : 0;
    feed("gpu", { name: "RTX 5090", load: Math.min(100, 20 + s * 55 + spike * 100), power: 90 + s * 300 + spike * 80, limit: 600, temp: 41, used: 18, memory: 32 });
    if (n % 10 === 1) { feed("io", { A41C: 40, "77QX": 38, K2MN: 45, "9PTR": 40, D08V: 2 }); feed("rack", { name: "Rack", up: true, gpus: [0.97, 0.62, 0.18, 0].map((load, i) => ({ load: Math.max(0, load - (i % 2) * Math.random() * 0.1), power: 14 + load * 311, temp: 24 + load * 40, used: load ? 88 : 0, memory: 96 })) }); }
  }, 200);
  addEventListener("keydown", (e) => { const v = { a: "away", d: "desk" }[e.key]; if (v) receive({ t: "mode", v }); });
}
