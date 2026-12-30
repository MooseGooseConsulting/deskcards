// Small helpers every piece shares. No libraries.
export const REDUCED = matchMedia("(prefers-reduced-motion: reduce)");
export const SPRING = "linear(0,.009,.035 2.1%,.141,.281 6.7%,.723 12.9%,.938 16.7%,1.017,1.077,1.121,1.149 24.3%,1.159,1.163,1.161,1.154 29.9%,1.129 32.8%,1.051 39.6%,1.017 43.1%,.991,.977 51%,.974 53.8%,.975 57.1%,.997 69.8%,1.003 76.9%,1.004 83.8%,1)";
export const clamp = (v, a = 0, b = 1) => Math.max(a, Math.min(b, v));
export const lerp = (a, b, t) => a + (b - a) * t;
export const ease = (k, dt) => 1 - Math.exp(-k * dt);
export const pad2 = (n) => String(Math.floor(n)).padStart(2, "0");

export function el(tag, cls, parent, text) {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text != null) e.textContent = text;
  parent?.append(e);
  return e;
}

/** "2h 14m", "47m", "3d" */
export function since(ms) {
  const m = Math.max(0, Math.floor(ms / 6e4)), h = Math.floor(m / 60);
  return h >= 48 ? `${Math.floor(h / 24)}d` : h ? `${h}h ${pad2(m % 60)}m` : m ? `${m}m` : "now";
}

export function clock(minutes) {
  const m = ((Math.floor(minutes + 1e-6) % 1440) + 1440) % 1440, h = Math.floor(m / 60);
  return `${h % 12 || 12}:${pad2(m % 60)} ${h < 12 ? "AM" : "PM"}`;
}

export const minutesNow = (d = new Date()) => d.getHours() * 60 + d.getMinutes() + d.getSeconds() / 60;

/** How far a card has grown from its resting size. Canvases use it to stay sharp. */
export const grown = (host) => Number(host.closest("[data-k]")?.dataset.k || 1);

/** Sizes a canvas to real pixels and returns pixels per layout pixel. */
export function fit(c, k = 1, most = 4) {
  const d = Math.min(devicePixelRatio * k, most);
  const w = Math.max(2, Math.round(c.offsetWidth * d)), h = Math.max(2, Math.round(c.offsetHeight * d));
  if (c.width !== w || c.height !== h) { c.width = w; c.height = h; }
  return d;
}
