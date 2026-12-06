/* Small text helpers shared by every screen. No DOM, so the tests can import them. */

export function human(n) {
  const u = ["B", "KB", "MB", "GB", "TB"];
  let i = 0;
  n = Number(n) || 0;
  while (n >= 1024 && i < u.length - 1) { n /= 1024; i++; }
  return (i === 0 ? n.toFixed(0) : n.toFixed(n >= 100 ? 0 : 1).replace(/\.0$/, "")) + " " + u[i];
}

export function plural(n, word) {
  return Number(n).toLocaleString("en") + " " + word + (n === 1 ? "" : "s");
}

/** How old a file is, from its last-changed date. */
export function ago(days) {
  if (days < 1) return "from today";
  if (days < 2) return "from yesterday";
  if (days < 31) return Math.floor(days) + " days old";
  if (days < 365) { const m = Math.max(1, Math.round(days / 30)); return m + (m === 1 ? " month old" : " months old"); }
  const y = (days / 365).toFixed(1).replace(/\.0$/, "");
  return y + (y === "1" ? " year old" : " years old");
}

/** "3 days ago" for a moment in the past. */
export function when(ms, now) {
  const mins = Math.max(0, Math.round(((now == null ? Date.now() : now) - ms) / 60000));
  if (mins < 2) return "just now";
  if (mins < 60) return mins + " minutes ago";
  const hours = Math.round(mins / 60);
  if (hours < 24) return hours + (hours === 1 ? " hour ago" : " hours ago");
  const days = Math.round(hours / 24);
  if (days < 31) return days + (days === 1 ? " day ago" : " days ago");
  const months = Math.round(days / 30);
  return months + (months === 1 ? " month ago" : " months ago");
}

export function compact(n) {
  n = Number(n) || 0;
  if (n < 1000) return String(n);
  if (n < 10000) return (n / 1000).toFixed(1).replace(/\.0$/, "") + "k";
  if (n < 1000000) return Math.round(n / 1000) + "k";
  return (n / 1000000).toFixed(1).replace(/\.0$/, "") + "M";
}

const ESC = { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" };
export function esc(s) { return String(s == null ? "" : s).replace(/[&<>"']/g, (c) => ESC[c]); }

/** A stable colour for a name, so the same app always gets the same avatar. */
export function hue(str) {
  let h = 0x811c9dc5;   // FNV-1a, then a final mix: similar names must not land on the same colour
  for (let i = 0; i < str.length; i++) { h ^= str.charCodeAt(i); h = Math.imul(h, 0x01000193) >>> 0; }
  h ^= h >>> 15;
  h = Math.imul(h, 0x2c1b3c6d) >>> 0;
  h ^= h >>> 12;
  return (h >>> 0) % 360;
}

export function dateText(ms) {
  const d = new Date(ms);
  const p = (x) => String(x).padStart(2, "0");
  return d.getFullYear() + "-" + p(d.getMonth() + 1) + "-" + p(d.getDate());
}
