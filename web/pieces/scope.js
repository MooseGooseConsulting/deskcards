// Phosphor scope: a beam sweeps left to right and its old trace fades like a tube's.
// Give it readings as they arrive; it draws the beam smoothly between them.
// Put the canvas in a <div class="scope"> for the tube and its grid.
//
//   const s = scope(canvas, ["125,255,176", "143,162,255"]); s.push([0.4, 0.2]); s.frame(t, dt);
import { clamp, ease, fit, grown, lerp } from "../kit.js";

export function scope(c, inks, { sweepSeconds = 8 } = {}) {
  c.classList.add("scope-c");
  const g = c.getContext("2d");
  const want = inks.map(() => 0), is = inks.map(() => 0), last = inks.map(() => null);
  let x = 0;
  return {
    host: c,
    push(v) { v.forEach((n, i) => (want[i] = clamp(n))); },
    frame(_t, dt) {
      const before = c.width, d = fit(c, grown(c)), w = c.width, h = c.height;
      if (w !== before) last.fill(null);
      g.globalCompositeOperation = "destination-out";
      g.fillStyle = `rgba(0,0,0,${1 - 0.5 ** (dt / (sweepSeconds * 0.28))})`;
      g.fillRect(0, 0, w, h);
      g.globalCompositeOperation = "source-over";
      g.lineCap = "round";
      const from = x;
      x += dt / sweepSeconds;
      const wrap = x >= 1;
      if (wrap) x = 0;
      inks.forEach((ink, i) => {
        is[i] = lerp(is[i], want[i], ease(14, dt));
        const y = h * (0.93 - is[i] * 0.84);
        if (last[i] !== null && !wrap) {
          // A wide faint stroke under a thin bright one gives the glow without a blur filter.
          for (const [wide, a] of [[16, 0.05], [8, 0.12], [2.6, 0.95]]) {
            g.strokeStyle = `rgba(${ink},${a})`; g.lineWidth = wide * d;
            g.beginPath(); g.moveTo(from * w, last[i]); g.lineTo(x * w, y); g.stroke();
          }
          g.fillStyle = `rgba(${ink},.5)`;
          g.beginPath(); g.arc(x * w, y, 3.4 * d, 0, 7); g.fill();
        }
        last[i] = y;
      });
    },
  };
}
