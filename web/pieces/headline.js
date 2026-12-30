// Particle headline: thousands of points spring into the shape of a few words.
// Flick the mouse through it and it blows apart; click for the next line.
//
//   const h = headline(host); h.set([{ big: "3 need you", say: "Longest: Plan review", hot: false }]);
import { el, fit, grown } from "../kit.js";

export function headline(host, { hold = 7, family = "Geist" } = {}) {
  host.classList.add("hl");
  const c = el("canvas", "hl-c", host), g = c.getContext("2d");
  const cap = el("p", "hl-cap", host);
  const off = document.createElement("canvas"), o = off.getContext("2d", { willReadFrequently: true });
  let lines = [], idx = 0, next = 0, shown = null, still = 0;
  let N = 0, w = 0, h = 0, d = 1, X, Y, VX, VY, TX, TY, S;
  const p = { x: -1e4, y: -1e4, inside: false };

  function alloc() {
    const old = N ? { N, X, Y, w: old_w, h: old_h } : null;
    N = Math.round(Math.min(12000, Math.max(2600, (w * h) / 85)));
    [X, Y, VX, VY, TX, TY, S] = Array.from({ length: 7 }, () => new Float32Array(N));
    for (let i = 0; i < N; i++) {
      // Keep the shape when the card grows, instead of starting from noise.
      X[i] = old ? old.X[i % old.N] * (w / old.w) : Math.random() * w;
      Y[i] = old ? old.Y[i % old.N] * (h / old.h) : Math.random() * h;
      S[i] = Math.random();
    }
  }
  let old_w = 1, old_h = 1;

  function aim(text) {
    const step = Math.max(2, Math.round(d));
    const ow = (off.width = Math.ceil(w / step)), oh = (off.height = Math.ceil(h / step));
    o.fillStyle = "#fff"; o.textAlign = "center"; o.textBaseline = "alphabetic";
    let size = oh * 0.74;
    const font = () => { o.font = `800 ${size}px ${family}, system-ui, sans-serif`; o.letterSpacing = `${-size * 0.025}px`; };
    font();
    const wide = o.measureText(text).width;
    if (wide > ow * 0.92) { size *= (ow * 0.92) / wide; font(); }
    const m = o.measureText(text);
    o.fillText(text, ow / 2, oh * 0.43 + (m.actualBoundingBoxAscent - m.actualBoundingBoxDescent) / 2);
    const a = o.getImageData(0, 0, ow, oh).data, pts = [];
    for (let y = 0; y < oh; y++) for (let x = 0; x < ow; x++) if (a[(y * ow + x) * 4 + 3] > 120) pts.push(x * step, y * step);
    const k = pts.length / 2;
    for (let i = 0; i < N; i++) {
      // Spread evenly over the letters, so strokes read as solid from a distance.
      const q = k ? Math.min(k - 1, Math.floor(((i + S[i]) / N) * k)) : 0;
      TX[i] = k ? pts[q * 2] + (Math.random() - 0.5) * step : Math.random() * w;
      TY[i] = k ? pts[q * 2 + 1] + (Math.random() - 0.5) * step : Math.random() * h;
    }
    still = 0;
  }

  function kick(x, y, power) {
    for (let i = 0; i < N; i++) {
      const dx = X[i] - x, dy = Y[i] - y, f = (power * 9000 * d) / (dx * dx + dy * dy + 900 * d);
      VX[i] += dx * f * (0.6 + S[i]); VY[i] += dy * f * (0.6 + S[i]);
    }
    still = 0;
  }

  // A canvas doesn't ask for a web font by itself: draw again once it has arrived.
  document.fonts.load(`800 40px ${family}`).then(() => shown && N && aim(shown.big), () => {});

  host.addEventListener("pointermove", (e) => {
    const r = c.getBoundingClientRect(), x = ((e.clientX - r.left) / r.width) * w, y = ((e.clientY - r.top) / r.height) * h;
    const speed = p.inside ? Math.hypot(x - p.x, y - p.y) / w : 0;
    Object.assign(p, { x, y, inside: true });
    if (speed > 0.03) kick(x, y, Math.min(1.2, speed * 14));
    still = 0;
  });
  host.addEventListener("pointerleave", () => { p.inside = false; still = 0; });
  host.addEventListener("click", () => (next = 0));

  return {
    host,
    set(v) { const same = JSON.stringify(v) === JSON.stringify(lines); lines = v; if (!same && !v.some((l) => l.big === shown?.big)) next = 0; },
    /** Start again from the first, most important line. */
    restart() { idx = 0; next = 0; },
    frame(t, dt) {
      const before = c.width, bh = c.height;
      d = fit(c, grown(host));
      if (c.width !== before || c.height !== bh || !N) {
        w = c.width; h = c.height; alloc(); old_w = w; old_h = h;
        if (shown) aim(shown.big); else next = 0;
      }
      if (t > next && lines.length) {
        const l = lines[idx++ % lines.length];
        next = t + hold;
        if (l.big !== shown?.big) { shown = l; aim(l.big); kick(w / 2, h * 0.43, 0.22); }
        shown = l; cap.textContent = l.say; host.classList.toggle("hot", !!l.hot);
      }
      if (still > 1.2) return; // settled: nothing to redraw until something changes
      const steps = Math.max(1, Math.round(dt * 60)), rr = (70 * d) ** 2;
      let fast = 0;
      for (let s = 0; s < steps; s++) for (let i = 0; i < N; i++) {
        let ax = (TX[i] - X[i]) * 0.045, ay = (TY[i] - Y[i]) * 0.045;
        if (p.inside) {
          const dx = X[i] - p.x, dy = Y[i] - p.y, q = dx * dx + dy * dy;
          if (q < rr) { const f = (1 - q / rr) * 0.11; ax += dx * f; ay += dy * f; }
        }
        VX[i] = (VX[i] + ax) * 0.86; VY[i] = (VY[i] + ay) * 0.86;
        X[i] += VX[i]; Y[i] += VY[i];
      }
      g.clearRect(0, 0, w, h);
      const r = Math.max(1.5, d * (grown(host) > 1 ? 1.2 : 1.5)), hot = shown?.hot, bins = [[], [], []];
      for (let i = 0; i < N; i++) {
        const v = (Math.abs(VX[i]) + Math.abs(VY[i])) / d;
        if (v > 0.12) fast++;
        bins[v > 5 ? 2 : v > 1 ? 1 : 0].push(i);
      }
      [hot ? "#ff7a3c" : "#f1f1f4", hot ? "#ffb184" : "#b3a8ff", "#ff7a3c"].forEach((ink, b) => {
        g.fillStyle = ink;
        for (const i of bins[b]) g.fillRect(X[i] - r / 2, Y[i] - r / 2, r, r);
      });
      still = fast < N * 0.004 && !p.inside ? still + dt : 0;
    },
  };
}
