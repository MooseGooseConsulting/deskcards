// Split-flap cells with real 3D leaves. A change rolls through a few letters first.
//
//   const word = flapWord(host, 14); word("Ready to merge");
//   const b = flapBoard(host, { rows: 4, width: 30 }); b.set([{ text: "Call the bank", tag: "3d", hot: false }]);
import { el, REDUCED } from "../kit.js";

const LETTERS = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

class Cell {
  ch = " "; queue = []; busy = false;
  constructor(parent) {
    const root = el("span", "fl", parent);
    this.u = el("b", "", el("span", "h u", root), " ");
    this.d = el("b", "", el("span", "h d", root), " ");
    this.leaf = el("span", "leaf", root);
    this.lf = el("b", "", el("span", "h lf", this.leaf), " ");
    this.lb = el("b", "", el("span", "h lb", this.leaf), " ");
  }
  set(target, delay) {
    if (target === (this.queue.at(-1) ?? this.ch)) return;
    this.queue = Array.from({ length: 2 + Math.floor(Math.random() * 4) }, () => LETTERS[Math.floor(Math.random() * 26)]).concat(target);
    if (!this.busy) { this.busy = true; setTimeout(() => this.step(), delay); }
  }
  step() {
    const next = this.queue.shift();
    if (next == null) { this.busy = false; return; }
    this.u.textContent = this.lb.textContent = next;
    this.lf.textContent = this.d.textContent = this.ch;
    this.leaf.style.visibility = "visible";
    const done = () => { this.d.textContent = this.ch = next; this.leaf.style.visibility = "hidden"; this.step(); };
    if (REDUCED.matches || document.hidden) return done();
    this.leaf.animate([{ transform: "rotateX(0)" }, { transform: "rotateX(-180deg)" }],
      { duration: this.queue.length ? 70 : 150, easing: "cubic-bezier(.45,0,.85,.55)" }).onfinish = done;
  }
}

export function flapWord(parent, width, { right = false } = {}) {
  const line = el("span", "flw", parent);
  line.setAttribute("role", "text");
  const cells = Array.from({ length: width }, () => new Cell(line));
  return (text) => {
    line.setAttribute("aria-label", text);
    const s = text.toUpperCase().slice(0, width);
    [...(right ? s.padStart(width) : s.padEnd(width))].forEach((ch, i) => cells[i].set(ch, i * 28 + Math.random() * 40));
  };
}

/** Breaks a long line into pages that fit the row, at spaces where it can. */
export function pages(text, width) {
  const out = [];
  let line = "";
  for (let word of text.split(/\s+/).filter(Boolean)) {
    while (word.length > width) { if (line) out.push(line); line = ""; out.push(word.slice(0, width)); word = word.slice(width); }
    const joined = line ? `${line} ${word}` : word;
    if (joined.length > width) { out.push(line); line = word; } else line = joined;
  }
  return line ? [...out, line] : out.length ? out : [""];
}

export function flapBoard(host, { rows = 4, width = 30, tag = 4, hold = 9 } = {}) {
  const box = el("div", "fb", host);
  const lines = Array.from({ length: rows }, () => {
    const r = el("div", "fb-row", box), dot = el("i", "fb-dot", r);
    return { r, dot, text: flapWord(r, width), tag: flapWord(r, tag, { right: true }) };
  });
  let items = [], sheet = 0, page = 0, at = 0;
  const sheets = () => Math.max(1, Math.ceil(items.length / rows));
  const show = () => {
    sheet %= sheets();
    lines.forEach((l, i) => {
      const it = items[sheet * rows + i], p = it ? pages(it.text, width) : [""];
      l.text(p[page % p.length]);
      l.tag(it?.tag ?? "");
      l.r.classList.toggle("on", !!it); l.r.classList.toggle("hot", !!it?.hot);
    });
  };
  return {
    host,
    set(v) { items = v; show(); },
    frame(t) { if (t < at) return; at = t + hold; if (items.length > rows || items.some((i) => i.text.length > width)) {
      // A sheet stays until its longest title has been read to the end.
      const longest = Math.max(...items.slice(sheet * rows, (sheet + 1) * rows).map((i) => pages(i.text, width).length), 2);
      if (++page >= longest && sheets() > 1) { page = 0; sheet++; }
      show();
    } },
  };
}
