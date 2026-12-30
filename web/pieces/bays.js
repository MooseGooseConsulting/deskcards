// Drive bays: one sled per disk. The light blinks with the disk's real reads and
// writes, the tube is its temperature, and a disk with a fault lights its whole sled.
//
//   const b = bays(host);
//   b.set({ disks: [{ id, name, size, temp, hours, fault: "" }], pools: [{ name, used: 0.42, size: "40.0 TB", fault: "" }], note });
//   b.activity({ [id]: megabytesPerSecond });
import { clamp, el } from "../kit.js";

export function bays(host) {
  const front = el("div", "bay-front", host), pools = el("div", "bay-pools", host), note = el("p", "bay-note", host);
  let sleds = new Map(), key = "";
  return {
    host,
    set({ disks, pools: ps, note: say }) {
      const k = disks.map((d) => d.id).join();
      if (k !== key) {
        key = k; front.replaceChildren(); front.style.setProperty("--n", disks.length);
        sleds = new Map(disks.map((d) => {
          const s = el("div", "sled", front), top = el("div", "sled-top", s);
          const name = el("span", "sled-n", top), led = el("i", "led", top), v = el("div", "vents", s);
          for (let i = 0; i < 6; i++) el("i", "", v);
          const size = el("span", "sled-tb", s), tube = el("div", "sled-h", s), fill = el("i", "", tube);
          return [d.id, { s, name, led, size, fill, temp: el("b", "sled-hv", s), age: el("small", "sled-hl", s), rate: 0, on: false, next: 0 }];
        }));
      }
      for (const d of disks) {
        const s = sleds.get(d.id);
        s.name.textContent = d.name; s.size.textContent = d.size;
        s.temp.textContent = d.temp == null ? "–" : `${Math.round(d.temp)}°`;
        s.fill.style.height = `${clamp(((d.temp ?? 20) - 20) / 40) * 100}%`;
        s.age.textContent = d.fault || (d.hours == null ? "" : d.hours > 8760 ? `${(d.hours / 8766).toFixed(1)} years` : `${Math.round(d.hours / 24)} days`);
        s.s.classList.toggle("bad", !!d.fault);
        s.s.classList.toggle("warm", d.temp >= 50);
      }
      pools.replaceChildren(...ps.map((p) => {
        const r = el("div", "bay-pool" + (p.fault ? " bad" : "")), l = el("div", "bay-pl", r);
        el("span", "", l, p.name); el("b", "", l, p.fault || `${Math.round(p.used * 100)}% of ${p.size}`);
        el("i", "", el("div", "bay-bar", r)).style.width = `${p.used * 100}%`;
        return r;
      }));
      note.textContent = say;
    },
    activity(rates) { for (const [id, s] of sleds) s.rate = rates[id] ?? 0; },
    frame(t) {
      for (const s of sleds.values()) {
        if (t < s.next) continue;
        const busy = s.rate > 0 ? clamp(0.25 + Math.log10(1 + s.rate) * 0.45) : 0;
        s.on = !s.on && Math.random() < busy;
        s.next = t + (s.on ? 0.05 : 0.04 + Math.random() * 0.5 * (1 - busy));
        s.led.classList.toggle("on", s.on);
      }
    },
  };
}
