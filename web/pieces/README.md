# Pieces

Visual pieces for a dark page, as plain ES modules. `../gallery.html` shows each one live, with a snippet that runs as a whole page. Serve the folder over http, because browsers block module imports from `file://`.

## Copy one

1. Copy `kit.js`, `pieces.css` and `pieces/<file>.js`, keeping that layout: pieces import `../kit.js`. `day-ring.js` and `sun.js` import nothing.
2. Link `pieces.css`. Add `fonts/` beside it for Geist; without it the pieces use system fonts.
3. If a piece has `frame(t, dt)`, call it from `requestAnimationFrame` with both in seconds. Without it nothing moves, and the waiting list shows no times.

The pieces draw no card behind themselves; the page supplies the dark background. Under a CSS scale, canvases stay sharp only if the host or an ancestor has `data-k` set to the scale; the ring takes `scale()` instead.

## day-ring.js

One day on a 24-hour dial, square, as wide as its host. It runs its own frames.

- `new DayRing(host, { day, events, sun, face, empty, note, now, scale, onHover })`: `day` and `events` are required.
  - `empty`: the line under the clock when there is no calendar.
  - `note`: replaces the middle text.
  - `face`: the colour of a disc behind the dial.
  - `now()`: returns the Date to treat as the present.
  - `scale()`: how much a CSS transform enlarges the host; call `fit()` after it changes.
- `set({ day, events, sun, note, empty })`: pass only what changes; `null` clears `sun`, `note` or `empty`.
- `highlight(target)`, `pin(target)`, `clear()`, `fit()`, `destroy()`; a target is `{ kind: "event", id }`.
- Event: `{ id, title, start: Date, end: Date, color: "#rrggbb", calendar?, location?, url?, allDay? }`. All-day events are not drawn.
- `drawMini(canvas, day, events, sun, now?)`: a small still of one day, sized by the canvas's CSS width.

## sun.js

Daylight for the ring.

- `placeForZone(zone?)`: `{ name, lat, lon }`, or `null` for a time zone that is not in its table.
- `sunDay(day, place)`: `{ place, rise, set, samples }`, which is the ring's `sun`.
- `elevation(date, place)`: the sun's height in degrees.

## tuner.js

Today and tomorrow on a draggable dial.

- `tuner(host, { empty, now })`
- `set(events, message = empty)`: `message` shows when nothing is on or next.
- `frame(t, dt)`
- Event: `{ title, start: Date, end: Date, color, allDay? }`. All-day events are not drawn.

## headline.js

A few words made of particles, with a caption. The host is 300px tall unless you give it a height.

- `headline(host, { hold = 7, family = "Geist" })`: `hold` is seconds per line.
- `set([{ big, say, hot }])`: `big` is drawn, `say` is the caption, `hot` draws it orange.
- `restart()`, `frame(t, dt)`

## flaps.js

Split-flap text.

- `flapWord(parent, width, { right })`: returns `(text) => void`. Text is uppercased and cut at `width`. The cells take the parent's font size.
- `flapBoard(host, { rows = 4, width = 30, tag = 4, hold = 9 })`: `hold` is seconds per page.
  - `set([{ text, tag, hot }])`, `frame(t)`
  - Long text and extra items turn over in pages.
  - The board does not shrink to its host: each cell is about 37px wide, so choose a `width` that fits.
- `pages(text, width)`: the lines a long text is split into.

## waiting.js

A list of what is waiting on you, and a pill that opens into it.

- `waiting(host, { most = 4, open })`: `open(item)` makes rows clickable.
  - `set(items, emptyText)`, `frame()`
- `island(host, { most = 4, open })`: starts hidden; 900px wide.
  - `set(title, items)`, `show(bool)`, `spring(bool)` to open or close it. Pointing at it opens it.
- Item: `{ id, name, from, ask, since: milliseconds, hot }`. `hot` turns the waiting time orange after an hour.

## bays.js

One sled per disk, then a bar per pool.

- `bays(host)`
- `set({ disks, pools, note })`
  - Disk: `{ id, name, size: "12 TB", temp, hours, fault: "" }`. `temp` is in °C; `temp` and `hours` may be `null`.
  - Pool: `{ name, used: 0..1, size: "40.0 TB", fault: "" }`
- `activity({ [id]: megabytesPerSecond })`: blinks the lights.
- `frame(t)`

## scope.js

A sweeping trace. Put the canvas in `<div class="scope">` for the tube and grid, 176px tall unless you give it a height.

- `scope(canvas, ["r,g,b", ...], { sweepSeconds = 8 })`: one colour per trace.
- `push([0..1, ...])`: one value per trace.
- `frame(t, dt)`

## dither.js

A load bar, 45px tall unless you give the canvas a height.

- `ditherBar(canvas, { cell = 5, ink, hot, hotAt = 0.9 })`: `ink` and `hot` are `[r, g, b]`; above `hotAt` the bar uses `hot`.
- `set(0..1)`, `frame(t, dt)`
