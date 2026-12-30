// Day Ring: one day on a 24-hour dial. Noon is up, midnight is down.
// No dependencies; the only styles it needs are injected below.
//
//   import { DayRing } from "./day-ring.js";
//   const ring = new DayRing(document.querySelector("#ring"), { day: new Date(), events });
//   ring.set({ day, events });      // arcs slide to the new day
//   ring.highlight({ id: "abc" });  // same effect as hovering that arc
//
// The host element needs a width; the ring draws itself square inside it.
// Options for a see-through desktop: `face` paints a disc behind the dial, `scale()`
// says how much a CSS transform has grown it (call fit() after), and `empty` is the
// line under the clock when there is no calendar to read.
const TAU = Math.PI * 2;
const GROUND = [20, 17, 24];
const TRACK = [33, 28, 40];
const INK = [241, 237, 244];
const DARK = [22, 17, 27];
const REDUCED = matchMedia("(prefers-reduced-motion: reduce)");
const clamp = (v, a, b) => Math.max(a, Math.min(b, v));
const mix = (a, b, t) => [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t];
const css = (c, a = 1) => `rgba(${c[0] | 0},${c[1] | 0},${c[2] | 0},${a})`;
const hex = (h) => {
    const n = parseInt(h.slice(1), 16);
    return [(n >> 16) & 255, (n >> 8) & 255, n & 255];
};
const angle = (h) => Math.PI / 2 + (h / 24) * TAU;
const wrap = (a) => a - TAU * Math.round(a / TAU);
const SKY = [
    [-18, [34, 28, 48]], [-12, [48, 36, 76]], [-6, [96, 52, 108]], [-2, [178, 76, 108]],
    [0, [230, 124, 110]], [4, [243, 184, 146]], [10, [242, 220, 188]], [25, [214, 230, 232]],
];
function sky(e) {
    if (e <= SKY[0][0])
        return SKY[0][1];
    for (let i = 1; i < SKY.length; i++) {
        if (e <= SKY[i][0])
            return mix(SKY[i - 1][1], SKY[i][1], (e - SKY[i - 1][0]) / (SKY[i][0] - SKY[i - 1][0]));
    }
    return SKY[SKY.length - 1][1];
}
/** Hours into `day` on the wall clock, clamped to 0..24. */
export function hourIn(day, d) {
    const a = new Date(day.getFullYear(), day.getMonth(), day.getDate());
    const b = new Date(day.getFullYear(), day.getMonth(), day.getDate() + 1);
    if (d <= a)
        return 0;
    if (d >= b)
        return 24;
    return d.getHours() + d.getMinutes() / 60 + d.getSeconds() / 3600;
}
export const onDay = (day, e) => {
    const a = new Date(day.getFullYear(), day.getMonth(), day.getDate());
    const b = new Date(day.getFullYear(), day.getMonth(), day.getDate() + 1);
    return e.start < b && e.end > a;
};
export function clockText(h) {
    const m = Math.round(h * 60) % 1440;
    if (m === 0)
        return "midnight";
    if (m === 720)
        return "noon";
    const hh = Math.floor(m / 60);
    return `${hh % 12 || 12}:${String(m % 60).padStart(2, "0")} ${hh < 12 ? "AM" : "PM"}`;
}
export function rangeText(a, b) {
    const x = clockText(a), y = clockText(b);
    const half = x.slice(-3);
    return `${/ [AP]M$/.test(x) && y.endsWith(half) ? x.slice(0, -3) : x} to ${y}`;
}
/** An event's hours as seen from one day, with the date spelled out where it runs past midnight. */
export function eventText(day, e) {
    const plain = (d) => clockText(d.getHours() + d.getMinutes() / 60);
    const far = (d) => `${plain(d)} ${d.toLocaleDateString("en-US", { weekday: "short", month: "short", day: "numeric" })}`;
    const midnight = new Date(day.getFullYear(), day.getMonth(), day.getDate() + 1);
    const early = e.start.toDateString() !== day.toDateString(), late = e.end > midnight;
    if (!early && !late)
        return rangeText(hourIn(day, e.start), hourIn(day, e.end));
    return `${early ? far(e.start) : plain(e.start)} to ${late ? far(e.end) : plain(e.end)}`;
}
export function spanText(minutes) {
    const m = Math.max(0, Math.round(minutes)), h = Math.floor(m / 60);
    return h ? (m % 60 ? `${h} h ${m % 60} min` : `${h} h`) : `${m} min`;
}
/** Stretches of the day with nothing on them, 5 minutes or longer. */
export function gapsIn(day, events) {
    const spans = events.filter((e) => !e.allDay && onDay(day, e)).map((e) => [hourIn(day, e.start), hourIn(day, e.end)]).sort((a, b) => a[0] - b[0]);
    const out = [];
    let at = 0;
    for (const [s, e] of spans) {
        if (s - at >= 1 / 12)
            out.push({ from: at, to: s });
        at = Math.max(at, e);
    }
    if (24 - at >= 1 / 12)
        out.push({ from: at, to: 24 });
    return out;
}
/** Overlapping events share the band side by side, like columns in a day view. */
export function layout(day, events) {
    const slots = events
        .filter((e) => !e.allDay && onDay(day, e))
        .map((ev) => ({ ev, s: hourIn(day, ev.start), e: hourIn(day, ev.end), lane: 0, lanes: 1 }))
        .sort((a, b) => a.s - b.s || b.e - a.e);
    let group = [], ends = [], until = -1;
    const close = () => { for (const g of group)
        g.lanes = ends.length; group = []; ends = []; };
    for (const s of slots) {
        if (s.s >= until)
            close();
        let lane = ends.findIndex((x) => x <= s.s);
        if (lane < 0)
            lane = ends.length;
        ends[lane] = s.e;
        s.lane = lane;
        group.push(s);
        until = Math.max(group.length === 1 ? -1 : until, s.e);
    }
    close();
    return slots;
}
class Spring {
    constructor(x, to = x, k = 420, c = 34) {
        this.x = x;
        this.to = to;
        this.k = k;
        this.c = c;
        this.v = 0;
    }
    step(dt) {
        if (REDUCED.matches) {
            this.x = this.to;
            this.v = 0;
            return false;
        }
        for (let t = dt; t > 0; t -= 1 / 240) {
            const h = Math.min(t, 1 / 240);
            this.v += (-this.k * (this.x - this.to) - this.c * this.v) * h;
            this.x += this.v * h;
        }
        if (Math.abs(this.x - this.to) < 1e-3 && Math.abs(this.v) < 2e-2) {
            this.x = this.to;
            this.v = 0;
            return false;
        }
        return true;
    }
}
const STYLE = `
.dayring{position:relative;width:100%;aspect-ratio:1;user-select:none;-webkit-user-select:none;container-type:inline-size;font-family:var(--sans,system-ui,sans-serif);line-height:1.4}
.dayring canvas{position:absolute;inset:0;width:100%;height:100%;touch-action:pan-y;cursor:crosshair}
.dayring-mid{position:absolute;left:50%;top:50%;width:48%;transform:translate(-50%,-50%);text-align:center;display:grid;gap:1.1cqw;justify-items:center;pointer-events:none;font-variant-numeric:tabular-nums}
.dayring-mid>*{margin:0;max-width:100%}
.dayring-k{font-size:max(13px,2.1cqw);color:#bcb3c7;font-weight:500}
.dayring-t{font-size:max(20px,5cqw);line-height:1.04;font-weight:600;color:#f7f4f9;text-wrap:balance;overflow-wrap:anywhere;padding-bottom:.14em;margin-bottom:-.14em!important;display:-webkit-box;-webkit-line-clamp:3;-webkit-box-orient:vertical;overflow:hidden}
.dayring-t.big{font-size:max(28px,8.2cqw);letter-spacing:-.02em}
.dayring-l{font-size:max(14px,2.5cqw);line-height:1.25;text-wrap:balance;color:#e4deea;font-weight:500}
.dayring-s{font-size:max(13px,1.95cqw);line-height:1.3;color:#bcb3c7;display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;overflow:hidden}
.dayring-mid a{pointer-events:auto;color:#f7f4f9;font-size:max(13px,1.9cqw);padding:.4em .2em}
.dayring-mid>:empty{display:none}
@media(prefers-reduced-motion:no-preference){.dayring-mid.swap>*{animation:dayring-in .14s cubic-bezier(.2,.8,.2,1)}}
@keyframes dayring-in{from{opacity:.2;transform:translateY(5px) scale(.985)}}
`;
export class DayRing {
    constructor(host, opts) {
        this.opts = opts;
        this.root = document.createElement("div");
        this.canvas = document.createElement("canvas");
        this.ctx = this.canvas.getContext("2d");
        this.mid = document.createElement("div");
        this.link = document.createElement("a");
        this.midKey = "";
        this.arcs = [];
        this.slots = [];
        this.gaps = [];
        this.events = [];
        this.note = null;
        this.sun = null;
        this.skyColors = [];
        this.size = 0;
        this.dpr = 1;
        this.focus = 0; // the lens centre, in radians
        this.lens = new Spring(0, 0, 300, 30);
        this.gapGlow = new Spring(0);
        this.gapShown = null;
        this.second = new Spring(0, 0, 500, 44);
        this.pointer = null; // hour under the pointer
        this.hover = null;
        this.outside = null; // set by highlight()
        this.pinned = null;
        this.drag = null;
        this.span = null;
        this.raf = 0;
        this.last = 0;
        this.timer = 0;
        if (!document.getElementById("dayring-style")) {
            const st = document.createElement("style");
            st.id = "dayring-style";
            st.textContent = STYLE;
            document.head.prepend(st);
        }
        this.day = opts.day;
        this.root.className = "dayring";
        this.mid.className = "dayring-mid";
        this.mid.setAttribute("aria-live", "off");
        const p = (c) => { const e = document.createElement("p"); e.className = `dayring-${c}`; this.mid.append(e); return e; };
        this.parts = { k: p("k"), t: p("t"), l: p("l"), s: p("s") };
        this.link.target = "_blank";
        this.link.rel = "noopener";
        this.canvas.setAttribute("role", "img");
        this.root.append(this.canvas, this.mid);
        host.append(this.root);
        const c = this.canvas;
        c.addEventListener("pointermove", (e) => this.onMove(e));
        c.addEventListener("pointerdown", (e) => this.onDown(e));
        c.addEventListener("pointerup", (e) => this.onUp(e));
        c.addEventListener("pointercancel", () => { this.drag = null; this.leave(); });
        c.addEventListener("pointerleave", () => { if (!this.drag)
            this.leave(); });
        this.ro = new ResizeObserver(() => { this.fit(); this.wake(); });
        this.ro.observe(this.root);
        this.fit();
        this.set({ day: opts.day, events: opts.events, sun: opts.sun, note: opts.note, empty: opts.empty });
        this.tick();
    }
    set(next) {
        if (next.day && next.day.toDateString() !== this.day.toDateString()) {
            this.pinned = null;
            this.span = null;
        }
        this.day = next.day ?? this.day;
        this.events = next.events ?? this.events;
        if (next.note !== undefined)
            this.note = next.note;
        if (next.empty !== undefined)
            this.empty = next.empty;
        if (next.sun !== undefined) {
            this.sun = next.sun;
            this.skyColors = this.sun ? this.sun.samples.map(sky) : [];
        }
        this.slots = layout(this.day, this.events);
        this.gaps = this.note || this.empty ? [] : gapsIn(this.day, this.events); // don't call time free before we know
        const has = (t) => t?.kind !== "event" || this.slots.some((s) => s.ev.id === t.id);
        if (!has(this.pinned))
            this.pinned = null;
        if (!has(this.hover))
            this.hover = null;
        if (!has(this.outside))
            this.outside = null;
        // Arcs keep their order round the dial, so the nth arc of one day slides
        // to the nth arc of the next instead of blinking out and in.
        const live = this.arcs.filter((a) => a.slot);
        const byId = new Map(live.map((a) => [a.slot.ev.id, a]));
        const same = this.slots.some((s) => byId.has(s.ev.id));
        const used = new Set();
        this.slots.forEach((slot, i) => {
            let arc = same ? byId.get(slot.ev.id) : live[i];
            const mid = (slot.s + slot.e) / 2, col = hex(slot.ev.color);
            if (!arc) {
                arc = { slot, s: new Spring(mid), e: new Spring(mid), a: new Spring(0), b: new Spring(1), hot: new Spring(0, 0, 520, 24), dim: new Spring(0), show: new Spring(0), from: col, to: col, tint: new Spring(1) };
                this.arcs.push(arc);
            }
            used.add(arc);
            arc.slot = slot;
            arc.s.to = slot.s;
            arc.e.to = slot.e;
            arc.a.to = slot.lane / slot.lanes;
            arc.b.to = (slot.lane + 1) / slot.lanes;
            arc.show.to = 1;
            arc.from = mix(arc.from, arc.to, clamp(arc.tint.x, 0, 1));
            arc.to = col;
            arc.tint.x = 0;
            arc.tint.to = 1;
        });
        for (const a of live)
            if (!used.has(a)) {
                a.slot = null;
                a.show.to = 0;
                a.s.to = a.e.to = (a.s.x + a.e.x) / 2;
            }
        this.canvas.setAttribute("aria-label", `24-hour dial with ${this.slots.length} events`);
        this.wake();
    }
    /** Light something up from outside, such as a list row. Null clears it. */
    highlight(t) {
        this.outside = t;
        if (t && t.kind !== "sun" && this.pointer === null) {
            const slot = t.kind === "event" ? this.slots.find((s) => s.ev.id === t.id) : null;
            const h = slot ? (slot.s + slot.e) / 2 : t.kind === "gap" ? (t.from + t.to) / 2 : null;
            if (h !== null)
                this.focus = angle(h);
        }
        this.wake();
    }
    pin(t) { this.pinned = t; this.span = null; this.wake(); }
    clear() { this.pin(null); }
    /** Stop drawing while nobody can see the ring, and catch up when they can. */
    pause(on) {
        if (on === !!this.paused)
            return;
        this.paused = on;
        clearTimeout(this.timer);
        if (on) {
            cancelAnimationFrame(this.raf);
            this.raf = 0;
        }
        else
            this.tick();
    }
    destroy() {
        cancelAnimationFrame(this.raf);
        clearTimeout(this.timer);
        this.ro.disconnect();
        this.root.remove();
    }
    // ---- pointer
    polar(e) {
        const r = this.canvas.getBoundingClientRect();
        const x = e.clientX - r.left - r.width / 2, y = e.clientY - r.top - r.height / 2;
        const h = (((Math.atan2(y, x) - Math.PI / 2) / TAU) * 24 + 48) % 24;
        return { h, r: Math.hypot(x, y) / (r.width / 2) };
    }
    // The lens is centred on the pointer, and a lens doesn't move its own centre,
    // so the hour under the pointer is always the plain angle, however strong it is.
    hit(h, r) {
        if (r > B.skyIn - 0.02 && r < B.in - 0.005 && this.sun)
            return { kind: "sun" };
        const slack = (5 / ((this.size / 2) * B.out) / TAU) * 24;
        const at = this.slots.filter((s) => h >= s.s - slack && h <= s.e + slack);
        if (at.length) {
            const lane = (r - B.in) / (B.out - B.in);
            const inLane = at.filter((s) => lane >= s.lane / s.lanes && lane <= (s.lane + 1) / s.lanes);
            const near = (s) => Math.max(s.s - h, h - s.e, 0);
            const best = (inLane.length ? inLane : at).sort((a, b) => near(a) - near(b))[0];
            return { kind: "event", id: best.ev.id };
        }
        const g = this.gaps.find((g) => h >= g.from && h <= g.to);
        return g ? { kind: "gap", ...g } : null;
    }
    onMove(e) {
        const { h, r } = this.polar(e);
        if (this.drag) {
            let d = h - this.drag.last;
            if (d > 12)
                d -= 24;
            if (d < -12)
                d += 24;
            this.drag.last = h;
            this.drag.to = clamp(this.drag.to + d, 0, 24);
            if (!this.drag.moved && Math.hypot(e.clientX - this.drag.x, e.clientY - this.drag.y) > 5)
                this.drag.moved = true;
            if (this.drag.moved) {
                const q = (v) => Math.round(v * 12) / 12;
                this.span = { from: q(Math.min(this.drag.from, this.drag.to)), to: q(Math.max(this.drag.from, this.drag.to)) };
                this.pinned = null;
            }
        }
        else if (r < B.skyIn - 0.02 || r > 1.02) {
            this.leave();
            return;
        }
        this.pointer = h;
        this.focus = angle(h);
        const t = this.drag?.moved ? null : this.hit(h, r);
        if (!sameTarget(t, this.hover)) {
            this.hover = t;
            this.opts.onHover?.(t);
        }
        this.wake();
    }
    onDown(e) {
        const { h, r } = this.polar(e);
        if (e.button !== 0 || r < B.in || r > 1.02) {
            this.clear();
            return;
        }
        this.drag = { from: h, to: h, last: h, moved: false, x: e.clientX, y: e.clientY };
        this.canvas.setPointerCapture(e.pointerId);
        this.onMove(e);
    }
    onUp(e) {
        const d = this.drag;
        this.drag = null;
        if (!d)
            return;
        if (!d.moved) {
            const t = this.hover;
            this.pin(t && !(t.kind === "event" && sameTarget(t, this.pinned)) ? t : null);
        }
        if (e.pointerType === "touch")
            this.leave();
        this.wake();
    }
    leave() {
        if (this.pointer === null && this.hover === null)
            return;
        this.pointer = null;
        if (this.hover) {
            this.hover = null;
            this.opts.onHover?.(null);
        }
        this.wake();
    }
    // ---- clock and frames: it draws while something moves, then once a second
    now() { return this.opts.now?.() ?? new Date(); }
    tick() {
        this.second.to += 1;
        this.wake();
        this.timer = window.setTimeout(() => this.tick(), 1000 - (this.now().getTime() % 1000));
    }
    wake() {
        if (!this.raf && !this.paused) {
            this.last = performance.now();
            this.raf = requestAnimationFrame((t) => this.frame(t));
        }
    }
    fit() {
        this.size = this.root.clientWidth;
        this.dpr = Math.min((window.devicePixelRatio || 1) * (this.opts.scale?.() ?? 1), 3.5);
        const px = Math.max(2, Math.round(this.size * this.dpr));
        if (this.canvas.width !== px)
            this.canvas.width = this.canvas.height = px;
    }
    frame(t) {
        this.raf = 0;
        const dt = clamp((t - this.last) / 1000, 1 / 240, 0.05);
        this.last = t;
        const lit = this.hover ?? this.outside ?? this.pinned;
        this.lens.to = this.pointer !== null || (this.outside && this.outside.kind !== "sun") ? 1 : 0;
        const gap = lit?.kind === "gap" ? lit : null;
        if (gap)
            this.gapShown = gap;
        this.gapGlow.to = gap ? 1 : 0;
        let moving = this.lens.step(dt);
        moving = this.gapGlow.step(dt) || moving;
        moving = this.second.step(dt) || moving;
        const litId = lit?.kind === "event" ? lit.id : null;
        for (const a of this.arcs) {
            const on = !!a.slot && a.slot.ev.id === litId;
            a.hot.to = on ? 1 : 0;
            a.dim.to = litId && !on ? 1 : 0;
            for (const s of [a.s, a.e, a.a, a.b, a.hot, a.dim, a.show, a.tint])
                moving = s.step(dt) || moving;
        }
        this.arcs = this.arcs.filter((a) => a.slot || a.show.x > 0.01);
        this.draw();
        this.write(lit);
        if (moving)
            this.raf = requestAnimationFrame((n) => this.frame(n));
    }
    // ---- drawing
    /** Hour to screen angle, through the lens. */
    at(h) {
        const a = angle(h), amp = this.lens.x;
        if (amp < 0.001)
            return a;
        const d = wrap(a - this.focus), x = Math.abs(d) / LENS;
        if (x >= 1)
            return a;
        const m = 1.7 * amp;
        // `a` must stay continuous for arcs that cross the wrap point, so return an offset from it.
        return a + Math.sign(d) * ((((m + 1) * x) / (m * x + 1)) * LENS - Math.abs(d));
    }
    sector(r0, r1, a0, a1, round) {
        const c = this.ctx;
        const k = Math.max(0, Math.min(round, (r1 - r0) / 2 - 0.5, ((a1 - a0) * r0) / 2 - 0.5));
        const i0 = r0 + k, i1 = r1 - k;
        c.beginPath();
        c.arc(0, 0, i1, a0 + k / i1, a1 - k / i1);
        c.arc(0, 0, i0, a1 - k / i0, a0 + k / i0, true);
        c.closePath();
        c.lineJoin = "round";
        c.lineWidth = k * 2;
        return k > 0;
    }
    draw() {
        const c = this.ctx, S = (this.size / 2) * this.dpr, u = this.dpr * clamp(this.size / 860, 0.55, 1.6);
        if (S < 4)
            return;
        c.setTransform(1, 0, 0, 1, 0, 0);
        c.clearRect(0, 0, S * 2, S * 2);
        c.translate(S, S);
        const rIn = B.in * S, rOut = B.out * S;
        const now = this.now(), today = now.toDateString() === this.day.toDateString();
        const nowH = hourIn(this.day, now), past = !today && now > this.day;
        if (this.opts.face) {
            c.fillStyle = this.opts.face;
            c.beginPath();
            c.arc(0, 0, S - 1, 0, TAU);
            c.fill();
        }
        // Track, daylight wash and sky ring
        c.fillStyle = css(TRACK);
        c.beginPath();
        c.arc(0, 0, rOut, 0, TAU);
        c.arc(0, 0, rIn, 0, TAU, true);
        c.fill();
        const n = this.skyColors.length - 1;
        const sunLit = (this.hover ?? this.outside ?? this.pinned)?.kind === "sun";
        for (let i = 0; i < n; i++) {
            const a0 = this.at((i / n) * 24), a1 = this.at(((i + 1) / n) * 24) + 0.003;
            const col = this.skyColors[i], e = this.sun.samples[i];
            if (e > -1) {
                c.fillStyle = css(col, 0.11 * clamp((e + 1) / 8, 0, 1));
                c.beginPath();
                c.arc(0, 0, rOut, a0, a1 - 0.003);
                c.arc(0, 0, rIn, a1 - 0.003, a0, true);
                c.fill();
            }
            c.fillStyle = css(col);
            c.beginPath();
            c.arc(0, 0, (B.skyOut + (sunLit ? 0.006 : 0)) * S, a0, a1);
            c.arc(0, 0, (B.skyIn - (sunLit ? 0.008 : 0)) * S, a1, a0, true);
            c.fill();
        }
        // Trail: the last two hours, fading
        if (today) {
            const a1 = this.at(nowH), a0 = this.at(nowH - 2);
            const g = c.createConicGradient(a0, 0, 0), f = clamp((a1 - a0) / TAU, 0.001, 0.999);
            g.addColorStop(0, css(INK, 0));
            g.addColorStop(f, css(INK, 0.2));
            g.addColorStop(Math.min(1, f + 0.0005), css(INK, 0));
            c.fillStyle = g;
            c.beginPath();
            c.arc(0, 0, rOut, a0, a1);
            c.arc(0, 0, rIn, a1, a0, true);
            c.fill();
        }
        // Ticks: quarter hours always, 5 minutes only inside the lens
        for (let i = 0; i < 288; i++) {
            const h = i / 12, a = this.at(h), near = Math.abs(wrap(angle(h) - this.focus)) / LENS;
            const pull = this.lens.x * Math.exp(-near * near * 14);
            const hour = i % 12 === 0, quarter = i % 3 === 0;
            const alpha = hour ? 0.75 : quarter ? 0.3 + pull * 0.4 : this.lens.x * clamp(1 - near * 1.8, 0, 1) * 0.5;
            if (alpha < 0.02)
                continue;
            const r0 = (B.tick + 0.002) * S, len = (hour ? 0.026 : quarter ? 0.015 : 0.009) * S + pull * 0.016 * S;
            c.strokeStyle = css(INK, alpha);
            c.lineWidth = (hour ? 2 : 1.2) * u;
            c.beginPath();
            c.moveTo(Math.cos(a) * r0, Math.sin(a) * r0);
            c.lineTo(Math.cos(a) * (r0 + len), Math.sin(a) * (r0 + len));
            c.stroke();
        }
        c.textAlign = "center";
        c.textBaseline = "middle";
        const family = getComputedStyle(this.root).fontFamily;
        for (let h = 0; h < 24; h++) {
            const main = h % 6 === 0, a = this.at(h);
            const label = h === 0 ? "Midnight" : h === 12 ? "Noon" : main ? `${h % 12} ${h < 12 ? "AM" : "PM"}` : String(h % 12);
            c.font = `${main ? 600 : 500} ${Math.max(main ? 12 : 10.5, (main ? 0.036 : 0.031) * this.size * 0.5) * this.dpr}px ${family}`;
            c.fillStyle = css(INK, main ? 0.95 : 0.6);
            // Side labels read better turned along the rim than stacked across it.
            c.save();
            c.rotate(a);
            c.translate(B.num * S, 0);
            c.rotate(Math.PI / 2);
            if (Math.sin(a) > 0.02)
                c.rotate(Math.PI);
            c.fillText(label, 0, 0);
            c.restore();
        }
        // The free stretch under the pointer
        if (this.gapShown && this.gapGlow.x > 0.01) {
            const g = this.gapShown, v = clamp(this.gapGlow.x, 0, 1);
            const a0 = this.at(g.from), a1 = this.at(g.to) - (g.to - g.from >= 23.99 ? 0.0001 : 0);
            if (this.sector(rIn + 3 * u, rOut - 3 * u, a0 + (3 * u) / rOut, a1 - (3 * u) / rOut, 6 * u)) {
                c.fillStyle = css(INK, 0.09 * v);
                c.fill();
                c.lineWidth = 1.5 * u;
                c.strokeStyle = css(INK, 0.55 * v);
                c.setLineDash([5 * u, 5 * u]);
                c.stroke();
                c.setLineDash([]);
            }
        }
        // The pointer's own hand goes under the events, so it never crosses a title
        if (this.pointer !== null) {
            const a = this.at(this.pointer);
            c.strokeStyle = css(INK, 0.8 * clamp(this.lens.x, 0, 1));
            c.lineWidth = 1.5 * u;
            c.beginPath();
            c.moveTo(Math.cos(a) * B.skyIn * S, Math.sin(a) * B.skyIn * S);
            c.lineTo(Math.cos(a) * B.tick * S, Math.sin(a) * B.tick * S);
            c.stroke();
        }
        // Events, the hovered one last so it sits on top
        for (const arc of [...this.arcs].sort((a, b) => a.hot.x - b.hot.x)) {
            const show = clamp(arc.show.x, 0, 1), hot = Math.max(0, arc.hot.x), w = rOut - rIn;
            const done = past || (today && arc.e.to <= nowH);
            let col = mix(arc.from, arc.to, clamp(arc.tint.x, 0, 1));
            col = mix(col, TRACK, (done ? 0.5 : 0) * (1 - clamp(hot, 0, 1)));
            col = mix(col, TRACK, clamp(arc.dim.x, 0, 1) * 0.45);
            col = mix(col, [255, 255, 255], clamp(hot, 0, 1) * 0.16);
            const inset = 2 * u, a0 = this.at(arc.s.x), a1 = this.at(arc.e.x);
            const r0 = rIn + arc.a.x * w + inset - hot * 5 * u, r1 = rIn + arc.b.x * w - inset + hot * 11 * u;
            const pad = inset / rOut, wide = Math.max(a1 - a0 - pad * 2, (3 * u) / rOut);
            if (hot > 0.02) {
                c.shadowColor = css(col, 0.55 * clamp(hot, 0, 1));
                c.shadowBlur = 34 * u * hot;
            }
            c.globalAlpha = show;
            const rounded = this.sector(r0, r1, a0 + pad, a0 + pad + wide, 7 * u);
            c.fillStyle = c.strokeStyle = css(col);
            c.fill();
            c.shadowBlur = 0;
            if (rounded)
                c.stroke();
            // While something is on, its title keeps to the roomier side of the hand.
            let l0 = a0 + pad, l1 = l0 + wide;
            const hand = this.at(nowH), clear = (7 * u) / rOut;
            if (today && hand > l0 - clear && hand < l1 + clear) {
                if (hand - l0 > l1 - hand)
                    l1 = hand - clear;
                else
                    l0 = hand + clear;
            }
            if (arc.slot)
                this.label(arc.slot.ev.title, l0, l1, r0, r1, u, mix(DARK, INK, done && hot < 0.5 ? 0.85 : 0), family);
            c.globalAlpha = 1;
        }
        // Dragged span
        if (this.span) {
            const a0 = this.at(this.span.from), a1 = this.at(this.span.to);
            this.sector(rIn - 4 * u, rOut + 4 * u, a0, Math.max(a1, a0 + 0.004), 5 * u);
            c.fillStyle = css(INK, 0.16);
            c.fill();
            c.lineWidth = 2.5 * u;
            c.strokeStyle = css(INK, 1);
            c.stroke();
        }
        // Seconds, inside the sky ring
        if (today) {
            const sec = now.getSeconds();
            for (let i = 0; i < 60; i++) {
                const a = -Math.PI / 2 + (i / 60) * TAU, pop = i === sec ? 1 + 0.8 * Math.max(0, 1 - Math.abs(this.second.x - this.second.to)) : 1;
                c.fillStyle = css(INK, i <= sec ? 0.6 : 0.13);
                c.beginPath();
                c.arc(Math.cos(a) * B.sec * S, Math.sin(a) * B.sec * S, 1.7 * u * pop, 0, TAU);
                c.fill();
            }
        }
        // Now
        if (today) {
            const a = this.at(nowH);
            c.save();
            c.rotate(a);
            c.strokeStyle = css(GROUND);
            c.lineWidth = 8 * u;
            c.lineCap = "round";
            c.beginPath();
            c.moveTo(B.skyIn * S, 0);
            c.lineTo(B.tick * S, 0);
            c.stroke();
            c.strokeStyle = "#fff";
            c.lineWidth = 3.5 * u;
            c.beginPath();
            c.moveTo(B.skyIn * S, 0);
            c.lineTo(B.tick * S, 0);
            c.stroke();
            c.fillStyle = "#fff";
            c.beginPath();
            c.arc(B.skyIn * S, 0, 7 * u, 0, TAU);
            c.fill();
            c.restore();
        }
        // The pointer's time, on the rim
        if (this.pointer !== null && this.lens.x > 0.05) {
            const h = Math.round(this.pointer * 12) / 12, a = this.at(this.pointer), v = clamp(this.lens.x, 0, 1);
            const text = clockText(h), fs = Math.max(13, this.size * 0.021) * this.dpr;
            c.font = `600 ${fs}px ${family}`;
            const w = c.measureText(text).width + fs * 1.1, hh = fs * 1.7;
            const x = clamp(Math.cos(a) * B.num * S, -S + w / 2 + 1, S - w / 2 - 1), y = clamp(Math.sin(a) * B.num * S, -S + hh / 2 + 1, S - hh / 2 - 1);
            c.globalAlpha = v;
            c.fillStyle = css(INK);
            c.beginPath();
            c.roundRect(x - w / 2, y - hh / 2, w, hh, hh / 2);
            c.fill();
            c.fillStyle = css(DARK);
            c.fillText(text, x, y + fs * 0.04);
            c.globalAlpha = 1;
        }
    }
    /** Text bent along an arc, wrapped and shrunk to fit, flipped on the lower half so it never hangs upside down. */
    label(text, a0, a1, r0, r1, u, color, family) {
        const c = this.ctx, depth = r1 - r0, mid = (a0 + a1) / 2, flip = Math.sin(mid) > 0.02 ? -1 : 1;
        const small = Math.max(12 * u, 10 * this.dpr), big = Math.min(21 * u, depth * 0.5);
        if (big < small || a1 <= a0)
            return;
        const words = text.split(/\s+/).filter(Boolean);
        let lines = [], fs = big;
        const radius = (i, n) => (r0 + r1) / 2 + flip * ((n - 1) / 2 - i) * fs * 1.12;
        const room = (r) => (a1 - a0) * r - fs * 0.7;
        const wrapAt = (n) => {
            const out = [];
            let line = "";
            for (const w of words) {
                const next = line ? `${line} ${w}` : w;
                if (c.measureText(next).width <= room(radius(out.length, n))) {
                    line = next;
                    continue;
                }
                if (!line)
                    return null;
                out.push(line);
                line = w;
                if (out.length >= n || c.measureText(w).width > room(radius(out.length, n)))
                    return null;
            }
            return [...out, line];
        };
        for (fs = big; fs >= small && !lines.length; fs -= u) {
            c.font = `600 ${fs}px ${family}`;
            for (let n = 1; n <= Math.floor((depth - 6 * u) / (fs * 1.12)); n++) {
                const got = wrapAt(n);
                if (got && got.length === n) {
                    lines = got;
                    break;
                }
            }
            if (lines.length)
                break;
        }
        if (!lines.length) {
            fs = small;
            c.font = `600 ${fs}px ${family}`;
            let t = text;
            while (t.length > 3 && c.measureText(`${t}…`).width > room((r0 + r1) / 2))
                t = t.slice(0, -1);
            if (t.length <= 3)
                return;
            lines = [`${t.trimEnd()}…`];
        }
        c.fillStyle = css(color);
        lines.forEach((line, i) => {
            const r = radius(i, lines.length), chars = [...line], widths = chars.map((x) => c.measureText(x).width);
            let at = mid - (flip * widths.reduce((a, b) => a + b, 0)) / 2 / r;
            chars.forEach((ch, k) => {
                const half = (flip * widths[k]) / 2 / r;
                at += half;
                c.save();
                c.rotate(at);
                c.translate(r, 0);
                c.rotate((flip * Math.PI) / 2);
                c.fillText(ch, 0, fs * 0.04);
                c.restore();
                at += half;
            });
        });
    }
    // ---- the middle
    write(lit) {
        const m = this.describe(lit);
        const { k, t, l, s } = this.parts;
        if (k.textContent !== m.k)
            k.textContent = m.k;
        if (t.textContent !== m.t)
            t.textContent = m.t;
        if (l.textContent !== m.l)
            l.textContent = m.l;
        if (s.textContent !== m.s)
            s.textContent = m.s;
        if (m.key === this.midKey)
            return;
        this.midKey = m.key;
        t.classList.toggle("big", !!m.big);
        if (m.url) {
            this.link.href = m.url;
            this.link.textContent = "Open in Google Calendar";
            this.mid.append(this.link);
        }
        else
            this.link.remove();
        this.mid.classList.remove("swap");
        void this.mid.offsetWidth;
        this.mid.classList.add("swap");
    }
    describe(lit) {
        const now = this.now(), today = now.toDateString() === this.day.toDateString();
        const until = (d) => (d.getTime() - now.getTime()) / 6e4;
        if (this.span && !lit?.kind.startsWith("event")) {
            const { from, to } = this.span;
            const hits = this.slots.filter((s) => s.s < to - 0.001 && s.e > from + 0.001).map((s) => s.ev.title);
            return { key: "span", k: rangeText(from, to), t: spanText((to - from) * 60), big: true, l: hits.length ? `Runs into ${hits.slice(0, 2).join(" and ")}${hits.length > 2 ? `, ${hits.length - 2} more` : ""}` : "Nothing in the way", s: "" };
        }
        if (lit?.kind === "event") {
            const slot = this.slots.find((s) => s.ev.id === lit.id);
            if (slot) {
                const ev = slot.ev, a = until(ev.start), b = until(ev.end);
                const when = a > 0 ? (a < 1440 ? `Starts in ${spanText(Math.ceil(a))}` : "") : b > 0 ? `On now, ${spanText(Math.ceil(b))} left` : b > -1440 ? `Ended ${spanText(-b)} ago` : "";
                const clash = this.slots.filter((o) => o !== slot && o.s < slot.e - 0.001 && o.e > slot.s + 0.001).map((o) => o.ev.title);
                const pinned = sameTarget(this.pinned, lit);
                return {
                    key: `event ${ev.id} ${pinned}`, k: when || ev.calendar || "", t: ev.title,
                    l: `${eventText(this.day, ev)}, ${spanText((ev.end.getTime() - ev.start.getTime()) / 6e4)}`,
                    s: [clash.length ? `Overlaps ${clash.join(" and ")}` : "", ev.location ?? ""].filter(Boolean).join(". "),
                    url: pinned ? ev.url : undefined,
                };
            }
        }
        if (lit?.kind === "gap") {
            const { from, to } = lit;
            const next = this.slots.find((s) => Math.abs(s.s - to) < 0.001);
            return { key: `gap ${from}`, k: "Free", t: spanText((to - from) * 60), big: true, l: rangeText(from, to), s: next ? `Then ${next.ev.title}` : "Nothing after this" };
        }
        if (lit?.kind === "sun" && this.sun?.rise && this.sun.set) {
            const { rise, set, place } = this.sun;
            return { key: "sun", k: `Daylight in ${place}`, t: spanText((set.getTime() - rise.getTime()) / 6e4), big: true, l: `${clockText(hourIn(this.day, rise))} to ${clockText(hourIn(this.day, set))}`, s: "" };
        }
        const date = this.day.toLocaleDateString("en-US", { weekday: "long", month: "long", day: "numeric" });
        if (this.note)
            return { key: `note ${this.note}`, k: date, t: this.note, l: "", s: "" };
        if (today && this.empty)
            return { key: "empty", k: date, t: clockText(now.getHours() + now.getMinutes() / 60), big: true, l: this.empty, s: "" };
        if (today) {
            const on = this.slots.filter((s) => s.ev.start <= now && s.ev.end > now).sort((a, b) => +a.ev.end - +b.ev.end)[0];
            const next = this.slots.find((s) => s.ev.start > now);
            const clock = clockText(now.getHours() + now.getMinutes() / 60);
            if (on)
                return { key: `on ${on.ev.id}`, k: clock, t: spanText(Math.ceil(until(on.ev.end))), big: true, l: `left of ${on.ev.title}`, s: next ? `Then ${next.ev.title} at ${clockText(next.s)}` : "" };
            if (next)
                return { key: `next ${next.ev.id}`, k: clock, t: spanText(Math.ceil(until(next.ev.start))), big: true, l: `until ${next.ev.title}`, s: eventText(this.day, next.ev) };
            return { key: "done", k: date, t: clock, big: true, l: "Nothing else today", s: "" };
        }
        const busy = 24 - this.gaps.reduce((a, g) => a + g.to - g.from, 0);
        return { key: `day ${date}`, k: this.day.toLocaleDateString("en-US", { month: "long", day: "numeric" }), t: this.day.toLocaleDateString("en-US", { weekday: "long" }), l: this.slots.length ? `${this.slots.length} event${this.slots.length > 1 ? "s" : ""}, ${spanText(busy * 60)} booked` : "Nothing booked", s: "" };
    }
}
// Radii as fractions of half the ring's width
const B = { sec: 0.565, skyIn: 0.6, skyOut: 0.622, in: 0.64, out: 0.845, tick: 0.862, num: 0.94 };
const LENS = 1.25; // half-width of the lens in radians, a little under 5 hours
export function sameTarget(a, b) {
    if (!a || !b)
        return a === b;
    if (a.kind !== b.kind)
        return false;
    if (a.kind === "event")
        return a.id === b.id;
    if (a.kind === "gap")
        return a.from === b.from && a.to === b.to;
    return true;
}
/** A small still of one day, for week strips. */
export function drawMini(canvas, day, events, sun, now = new Date()) {
    const dpr = Math.min(window.devicePixelRatio || 1, 2.5), size = canvas.clientWidth * dpr;
    if (size < 4)
        return;
    canvas.width = canvas.height = size;
    const c = canvas.getContext("2d"), S = size / 2, r0 = 0.72 * S, r1 = 0.98 * S;
    c.translate(S, S);
    c.fillStyle = css(TRACK);
    c.beginPath();
    c.arc(0, 0, r1, 0, TAU);
    c.arc(0, 0, r0, 0, TAU, true);
    c.fill();
    if (sun) {
        const n = sun.samples.length - 1;
        for (let i = 0; i < n; i += 4) {
            c.strokeStyle = css(sky(sun.samples[i + 2]));
            c.lineWidth = 0.05 * S;
            c.beginPath();
            c.arc(0, 0, 0.66 * S, angle((i / n) * 24), angle(((i + 4) / n) * 24) + 0.01);
            c.stroke();
        }
    }
    const isPast = now.toDateString() !== day.toDateString() && now > day;
    for (const s of layout(day, events)) {
        const w = (r1 - r0) / s.lanes, a = r0 + s.lane * w;
        c.fillStyle = css(mix(hex(s.ev.color), TRACK, isPast ? 0.45 : 0));
        c.beginPath();
        c.arc(0, 0, a + w - 0.5, angle(s.s), Math.max(angle(s.e), angle(s.s) + 0.05));
        c.arc(0, 0, a + 0.5, Math.max(angle(s.e), angle(s.s) + 0.05), angle(s.s), true);
        c.fill();
    }
    if (now.toDateString() === day.toDateString()) {
        const a = angle(hourIn(day, now));
        c.strokeStyle = "#fff";
        c.lineWidth = 2 * dpr;
        c.beginPath();
        c.moveTo(Math.cos(a) * r0 * 0.88, Math.sin(a) * r0 * 0.88);
        c.lineTo(Math.cos(a) * r1, Math.sin(a) * r1);
        c.stroke();
    }
}
