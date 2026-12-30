// Day tuner: today and tomorrow on a radio dial. The needle is now; drag to look
// ahead, throw it to spin, let go and it drifts back.
//
//   const t = tuner(host); t.set([{ title, start: Date, end: Date, color: "#b7a0ff" }]);
import { clamp, clock, ease, el, lerp, minutesNow, since } from "../kit.js";

const PPM = 2.7, SPAN = 2880, NEEDLE = 0.27;

export function tuner(host, { empty = "Nothing else on the calendar", now: time = () => new Date() } = {}) {
  host.classList.add("tn");
  const head = el("div", "tn-head", host), a = el("div", "tn-now", head), b = el("div", "tn-next", head);
  const nowLabel = el("small", "", a), nowTime = el("b", "", a);
  const nextLabel = el("small", "", b), nextTitle = el("b", "", b), nextIn = el("span", "tn-in", b);
  const band = el("div", "tn-band", host), strip = el("div", "tn-strip", band);
  strip.style.width = SPAN * PPM + "px";
  for (let m = 0; m <= SPAN; m += 15) {
    el("i", m % 60 ? (m % 30 ? "tk" : "tk m") : "tk h", strip).style.left = m * PPM + "px";
    if (m % 60 === 0) el("span", m === 1440 ? "tl tm" : "tl", strip, m === 1440 ? "Tomorrow" : clock(m).replace(":00", "")).style.left = m * PPM + "px";
  }
  el("div", "tn-needle", band);
  let raw = [], events = [], day = "", none = empty;
  let offset = 0, vel = 0, drag = null, released = -99;

  function build() {
    const n = time(), zero = new Date(n.getFullYear(), n.getMonth(), n.getDate());
    day = n.toDateString();
    // Wall-clock minutes, so a day that is 23 or 25 hours long still lines up with the dial.
    const wall = (d) => Math.round((new Date(d.getFullYear(), d.getMonth(), d.getDate()) - zero) / 864e5) * 1440 + d.getHours() * 60 + d.getMinutes();
    strip.querySelectorAll(".tn-ev").forEach((e) => e.remove());
    const lanes = [-1e9, -1e9];
    events = raw.filter((e) => !e.allDay).map((e) => ({ ...e, at: wall(e.start), to: wall(e.end) }))
      .filter((e) => e.to > 0 && e.at < SPAN).sort((x, y) => x.at - y.at);
    for (const e of events) {
      const at = Math.max(0, e.at), box = (e.box = el("div", "tn-ev", strip));
      box.style.cssText = `left:${at * PPM}px;min-width:${Math.max(44, (e.to - at) * PPM - 4)}px;--c:${e.color}`;
      el("b", "", box, e.title);
      el("small", "", box, `${clock(e.at)}, ${since(e.end - e.start)}`);
      // Two lanes: take the first one the previous label has cleared.
      const lane = lanes[0] <= at * PPM ? 0 : lanes[1] <= at * PPM ? 1 : lanes[0] < lanes[1] ? 0 : 1;
      box.classList.add("lane" + lane);
      lanes[lane] = at * PPM + box.offsetWidth + 8;
    }
  }

  band.addEventListener("pointerdown", (e) => { drag = { x: e.clientX, t: performance.now() }; vel = 0; band.setPointerCapture(e.pointerId); });
  band.addEventListener("pointermove", (e) => {
    if (!drag) return;
    const t = performance.now(), k = band.getBoundingClientRect().width / band.offsetWidth, dm = -(e.clientX - drag.x) / k / PPM;
    offset += dm; vel = dm / Math.max(0.008, (t - drag.t) / 1000); drag = { x: e.clientX, t };
  });
  for (const n of ["pointerup", "pointercancel"]) band.addEventListener(n, () => { if (drag) { drag = null; released = performance.now(); } });

  const put = (e, v) => { if (e.textContent !== v) e.textContent = v; };
  return {
    host,
    set(v, message = empty) { raw = v; none = message; build(); },
    frame(_t, dt) {
      const d = time(), n = minutesNow(d);
      if (d.toDateString() !== day) build();
      if (!drag) {
        offset += vel * dt; vel *= Math.exp(-3.2 * dt);
        if (performance.now() - released > 2600) offset = Math.abs(offset) < 0.05 ? 0 : lerp(offset, 0, ease(3, dt));
      }
      offset = clamp(offset, -n, SPAN - n - 1);
      const view = n + offset, tuned = Math.abs(offset) > 4;
      strip.style.transform = `translateX(${(band.offsetWidth * NEEDLE - view * PPM).toFixed(2)}px)`;
      put(nowLabel, tuned ? "Tuned to" : "Now");
      put(nowTime, clock(view) + (view >= 1440 ? " tomorrow" : ""));
      const on = events.find((e) => view >= e.at && view < e.to), next = events.find((e) => e.at > view), e = on ?? next;
      put(nextLabel, on ? "On now" : next ? "Next" : "");
      put(nextTitle, e?.title ?? none);
      put(nextIn, on ? `until ${clock(on.to)}` : !next ? "" : tuned ? `at ${clock(next.at)}` : `in ${since((next.at - n) * 6e4)}`);
      for (const x of events) {
        x.box.classList.toggle("past", x.to < n);
        // Keep a running event's name to the right of the needle.
        const under = (view - Math.max(0, x.at)) * PPM;
        x.box.style.paddingLeft = x === on && under + 190 < (x.to - x.at) * PPM ? `${Math.max(14, under + 12)}px` : "";
      }
      host.classList.toggle("tuned", tuned);
    },
  };
}
