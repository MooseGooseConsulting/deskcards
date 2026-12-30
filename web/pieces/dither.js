// Dither load: a bar whose length is the number. It is solid at the root and breaks
// into dots towards its edge, so the length reads first and the texture second.
//
//   const b = ditherBar(canvas); b.set(0.62); b.frame(t, dt);
import { clamp, ease, fit, grown, lerp } from "../kit.js";

const BAYER = [0, 32, 8, 40, 2, 34, 10, 42, 48, 16, 56, 24, 50, 18, 58, 26, 12, 44, 4, 36, 14, 46, 6, 38, 60, 28, 52, 20, 62, 30, 54, 22, 3, 35, 11, 43, 1, 33, 9, 41, 51, 19, 59, 27, 49, 17, 57, 25, 15, 47, 7, 39, 13, 45, 5, 37, 63, 31, 55, 23, 61, 29, 53, 21].map((v) => (v + 0.5) / 64);
const hash = (a, b) => { const s = Math.sin(a * 127.1 + b * 311.7) * 43758.5453; return s - Math.floor(s); };
function noise(x, y) {
  const ix = Math.floor(x), iy = Math.floor(y), fx = x - ix, fy = y - iy, u = fx * fx * (3 - 2 * fx), v = fy * fy * (3 - 2 * fy);
  return lerp(lerp(hash(ix, iy), hash(ix + 1, iy), u), lerp(hash(ix, iy + 1), hash(ix + 1, iy + 1), u), v);
}

export function ditherBar(c, { cell = 5, ink = [241, 241, 244], hot = [255, 106, 36], hotAt = 0.9 } = {}) {
  c.classList.add("dither");
  const g = c.getContext("2d"), buf = document.createElement("canvas"), b = buf.getContext("2d");
  let img, want = 0, is = 0, drawn = -1;
  return {
    host: c,
    set(v) { want = clamp(v); },
    frame(t, dt) {
      is = lerp(is, want, ease(5, dt));
      const before = `${c.width}x${c.height}`;
      fit(c, grown(c));
      if (`${c.width}x${c.height}` === before && is < 0.004 && drawn === 0) return; // idle cards cost nothing
      const cw = Math.max(8, Math.round(c.offsetWidth / cell)), ch = Math.max(3, Math.round(c.offsetHeight / cell));
      if (buf.width !== cw || buf.height !== ch || !img) { buf.width = cw; buf.height = ch; img = b.createImageData(cw, ch); }
      const px = img.data, edge = is < 0.004 ? 0 : is * cw, fade = Math.min(edge, 26), [r, gr, bl] = is > hotAt ? hot : ink;
      px.fill(0);
      for (let y = 0; y < ch; y++) for (let x = 0; x < cw; x++) {
        const i = (y * cw + x) * 4;
        if (x < edge) {
          const left = clamp((edge - x) / (fade || 1));
          const tone = 0.34 + left * 0.8 + (noise(x * 0.22 + t * (0.5 + is * 2), y * 0.35) - 0.5) * 0.5;
          if (x > edge - 1.5 || tone > BAYER[(y % 8) * 8 + (x % 8)]) { px[i] = r; px[i + 1] = gr; px[i + 2] = bl; px[i + 3] = 255; }
        } else if (x % 4 === 0 && y % 4 === 1) { px[i] = px[i + 1] = px[i + 2] = 255; px[i + 3] = 34; }
      }
      b.putImageData(img, 0, 0);
      g.imageSmoothingEnabled = false;
      g.clearRect(0, 0, c.width, c.height);
      g.drawImage(buf, 0, 0, c.width, c.height);
      drawn = is < 0.004 ? 0 : is;
    },
  };
}
