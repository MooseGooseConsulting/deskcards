// What is waiting on you: a list with live waiting times, and the black pill that
// springs open into the same list.
//
//   const items = [{ id, name, from: "Claude", ask: "Merge it?", since: Date.now(), hot: true }];
//   waiting(host, { open }).set(items);   island(host, { open }).set(items); 
import { el, since, SPRING } from "../kit.js";

const HOUR = 36e5;

export function waiting(host, { most = 4, open } = {}) {
  const list = el("div", "wt-list", host);
  let rows = [], last = 0;
  return {
    host,
    set(items, empty = "Nobody is waiting on you.") {
      rows = [];
      list.replaceChildren(...items.slice(0, most).map((w) => {
        const r = el(open ? "button" : "div", "wt-row"), top = el("div", "wt-top", r);
        el("b", "", top, w.name);
        rows.push([el("span", "wt-wait", top), w]);
        el("small", "", r, w.from);
        if (w.ask) el("p", "", r, w.ask);
        if (open) r.addEventListener("click", () => open(w));
        return r;
      }));
      if (!items.length) el("p", "wt-none", list, empty);
      last = 0;
    },
    frame() {
      const n = Date.now();
      if (n - last < 5000) return;
      last = n;
      for (const [e, w] of rows) { e.textContent = since(n - w.since); e.classList.toggle("hot", !!w.hot && n - w.since > HOUR); }
    },
  };
}

export function island(host, { most = 4, open, onSize } = {}) {
  host.classList.add("isl-host");
  const isl = el("div", "isl", host), pill = el("div", "isl-pill", isl);
  isl.style.transition = `width .7s ${SPRING},height .7s ${SPRING},border-radius .5s`;
  el("span", "isl-dot", pill);
  const count = el("span", "isl-count", pill), longest = el("span", "isl-long", pill), body = el("div", "isl-body", isl);
  const set = (v) => {
    isl.classList.toggle("open", v);
    isl.style.height = (v ? 84 + body.scrollHeight : 84) + "px";
    onSize?.();
  };
  isl.addEventListener("pointerenter", () => set(true));
  isl.addEventListener("pointerleave", () => set(false));
  return {
    host,
    set(title, items) {
      count.textContent = title;
      longest.textContent = items[0] ? `${items[0].name}  ${since(Date.now() - items[0].since)}` : "";
      body.replaceChildren(...items.slice(0, most).map((w) => {
        const r = el("button", "isl-row"), l = el("div", "", r);
        el("b", "", l, w.name); el("small", "", l, w.ask || w.from);
        el("span", "isl-wait", r, since(Date.now() - w.since));
        r.addEventListener("click", () => open?.(w));
        return r;
      }));
      if (isl.classList.contains("open")) set(true); // fit the new rows
    },
    show(v) { host.classList.toggle("on", v); if (!v) set(false); },
    spring: set,
  };
}
