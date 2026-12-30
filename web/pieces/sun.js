// Sun elevation and rise/set times (NOAA's short approximation, good to about
// a minute at mid latitudes). The city is picked from the browser's time zone.
const PLACES = {
    "America/Chicago": { name: "Nashville", lat: 36.17, lon: -86.78 },
    "America/Phoenix": { name: "Phoenix", lat: 33.45, lon: -112.07 },
    "America/New_York": { name: "New York", lat: 40.71, lon: -74.01 },
    "America/Denver": { name: "Denver", lat: 39.74, lon: -104.99 },
    "America/Los_Angeles": { name: "Los Angeles", lat: 34.05, lon: -118.24 },
};
/** Null for a zone that isn't in the table: draw no daylight rather than the wrong one. */
export function placeForZone(zone = Intl.DateTimeFormat().resolvedOptions().timeZone) {
    return PLACES[zone] ?? null;
}
const RAD = Math.PI / 180;
export function elevation(d, p) {
    const yearStart = Date.UTC(d.getUTCFullYear(), 0, 1);
    const g = ((2 * Math.PI) / 365.25) * ((d.getTime() - yearStart) / 864e5);
    const eq = 229.18 * (0.000075 + 0.001868 * Math.cos(g) - 0.032077 * Math.sin(g) - 0.014615 * Math.cos(2 * g) - 0.040849 * Math.sin(2 * g));
    const dec = 0.006918 - 0.399912 * Math.cos(g) + 0.070257 * Math.sin(g) - 0.006758 * Math.cos(2 * g) + 0.000907 * Math.sin(2 * g) - 0.002697 * Math.cos(3 * g) + 0.00148 * Math.sin(3 * g);
    const minutes = d.getUTCHours() * 60 + d.getUTCMinutes() + d.getUTCSeconds() / 60;
    const hourAngle = ((minutes + eq + 4 * p.lon) / 4 - 180) * RAD;
    const s = Math.sin(p.lat * RAD) * Math.sin(dec) + Math.cos(p.lat * RAD) * Math.cos(dec) * Math.cos(hourAngle);
    return Math.asin(s) / RAD;
}
/** Elevation every 5 minutes of the local day, plus sunrise and sunset. */
export function sunDay(day, p) {
    const at = (min) => new Date(day.getFullYear(), day.getMonth(), day.getDate(), 0, min);
    const samples = [];
    for (let m = 0; m <= 1440; m += 5)
        samples.push(elevation(at(m), p));
    let rise = null, set = null, prev = elevation(at(0), p);
    for (let m = 1; m <= 1440; m++) {
        const e = elevation(at(m), p);
        if (prev < -0.833 && e >= -0.833)
            rise = at(m);
        if (prev >= -0.833 && e < -0.833)
            set = at(m);
        prev = e;
    }
    return { place: p.name, rise, set, samples };
}
