#!/usr/bin/env node
/* Writes app/src/main/java/co/immanuel/arkcleanup/ui/Icons.kt from the web app's icon set
 * (pwa-app/app/js/ui.js) plus the handful the native screens need on top, so both apps draw the
 * same pictures. Icons are 24 x 24, stroked, round caps: each becomes one string of path data.
 *
 *     node tools/make_icons.mjs
 */
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ui = fs.readFileSync(path.join(HERE, "..", "..", "pwa-app", "app", "js", "ui.js"), "utf8");
const block = /const PATHS = \{([\s\S]*?)\n\};/.exec(ui)[1];
const icons = {};
for (const m of block.matchAll(/^\s*([a-z]+): '([^']*)',?$/gm)) icons[m[1]] = m[2];

// Native-only additions, in the same style.
Object.assign(icons, {
  back: '<path d="M20 12H5M11 6l-6 6 6 6"/>',
  right: '<path d="M9 5l7 7-7 7"/>',
  down: '<path d="M5 9l7 7 7-7"/>',
  up: '<path d="M5 15l7-7 7 7"/>',
  more: '<circle cx="12" cy="5" r="1.1"/><circle cx="12" cy="12" r="1.1"/><circle cx="12" cy="19" r="1.1"/>',
  search: '<circle cx="11" cy="11" r="6.5"/><path d="M16 16l4.5 4.5"/>',
  settings: '<path d="M4 7h10M18 7h2M4 17h4M12 17h8"/><circle cx="16" cy="7" r="2"/><circle cx="10" cy="17" r="2"/>',
  trash: '<path d="M5 7h14M10 7V4h4v3M7 7l1 13h8l1-13M10 11v6M14 11v6"/>',
  restore: '<path d="M4 9h10a5 5 0 0 1 0 10H9"/><path d="M8 5L4 9l4 4"/>',
  share: '<circle cx="6" cy="12" r="2.4"/><circle cx="17" cy="6" r="2.4"/><circle cx="17" cy="18" r="2.4"/><path d="M8.2 10.9l6.6-3.8M8.2 13.1l6.6 3.8"/>',
  sort: '<path d="M4 7h16M7 12h10M10 17h4"/>',
  edit: '<path d="M5 19l1-4L16.5 4.5a2.1 2.1 0 0 1 3 3L9 18z"/><path d="M14.5 6.5l3 3"/>',
  copy: '<rect x="9" y="9" width="11" height="11" rx="2"/><path d="M5 15V6a2 2 0 0 1 2-2h8"/>',
  moveto: '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/><path d="M9 13h6M13 10.5l2.5 2.5-2.5 2.5"/>',
  newfolder: '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/><path d="M12 10.5v5M9.5 13h5"/>',
  info: '<circle cx="12" cy="12" r="9"/><path d="M12 11v5M12 8h.01"/>',
  warn: '<path d="M12 4l9 16H3z"/><path d="M12 10v4M12 17h.01"/>',
  refresh: '<path d="M20 12a8 8 0 1 1-2.6-5.9"/><path d="M20 4v5h-5"/>',
  open: '<path d="M14 4h6v6M20 4l-9 9"/><path d="M18 14v4a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4"/>',
  eye: '<path d="M2.5 12s3.5-6.5 9.5-6.5 9.5 6.5 9.5 6.5-3.5 6.5-9.5 6.5S2.5 12 2.5 12z"/><circle cx="12" cy="12" r="2.8"/>',
  eyeoff: '<path d="M2.5 12s3.5-6.5 9.5-6.5 9.5 6.5 9.5 6.5-3.5 6.5-9.5 6.5S2.5 12 2.5 12z"/><path d="M4 4l16 16"/>',
  sd: '<path d="M7 3h7l4 4v12a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z"/><path d="M9 7v3M12 7v3"/>',
  selectall: '<rect x="4" y="4" width="16" height="16" rx="3"/><path d="M8 12.5l3 3 5-6"/>',
  layers: '<path d="M12 4l8 4-8 4-8-4z"/><path d="M4 12l8 4 8-4"/><path d="M4 16l8 4 8-4"/>',
  chart: '<path d="M5 20V10M12 20V4M19 20v-7"/>',
  apps: '<rect x="4" y="4" width="6.5" height="6.5" rx="1.5"/><rect x="13.5" y="4" width="6.5" height="6.5" rx="1.5"/><rect x="4" y="13.5" width="6.5" height="6.5" rx="1.5"/><circle cx="16.75" cy="16.75" r="3.25"/>',
  phone: '<rect x="6" y="3" width="12" height="18" rx="2.2"/><path d="M11 18h2"/>',
  manage: '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/><path d="M8 15v-2M12 15v-4M16 15v-3"/>',
  lock: '<rect x="5" y="11" width="14" height="9" rx="2"/><path d="M8 11V8a4 4 0 0 1 8 0v3"/>',
});

const num = (n) => String(Math.round(n * 1000) / 1000);
function shape(tag, a) {
  const f = (k, d) => (a[k] == null ? d : parseFloat(a[k]));
  if (tag === "path") return a.d.match(/[a-zA-Z]|-?\d*\.?\d+(?:e-?\d+)?/g).join(" ");   // re-spaced, so "2.2.8" cannot be misread
  if (tag === "circle" || tag === "ellipse") {
    const cx = f("cx"), cy = f("cy"), rx = tag === "circle" ? f("r") : f("rx"), ry = tag === "circle" ? f("r") : f("ry");
    return `M ${num(cx - rx)} ${num(cy)} a ${num(rx)} ${num(ry)} 0 1 0 ${num(2 * rx)} 0 a ${num(rx)} ${num(ry)} 0 1 0 ${num(-2 * rx)} 0 z`;
  }
  if (tag === "rect") {
    const x = f("x"), y = f("y"), w = f("width"), h = f("height"), r = Math.min(f("rx", 0), w / 2, h / 2);
    if (!r) return `M ${num(x)} ${num(y)} h ${num(w)} v ${num(h)} h ${num(-w)} z`;
    return `M ${num(x + r)} ${num(y)} h ${num(w - 2 * r)} a ${num(r)} ${num(r)} 0 0 1 ${num(r)} ${num(r)} v ${num(h - 2 * r)} a ${num(r)} ${num(r)} 0 0 1 ${num(-r)} ${num(r)} ` +
      `h ${num(-(w - 2 * r))} a ${num(r)} ${num(r)} 0 0 1 ${num(-r)} ${num(-r)} v ${num(-(h - 2 * r))} a ${num(r)} ${num(r)} 0 0 1 ${num(r)} ${num(-r)} z`;
  }
  throw new Error("unknown shape " + tag);
}

const lines = [];
for (const name of Object.keys(icons).sort()) {
  const parts = [];
  for (const m of icons[name].matchAll(/<(path|rect|circle|ellipse)\s+([^>]*?)\/>/g)) {
    const attrs = {};
    for (const a of m[2].matchAll(/([a-z]+)="([^"]*)"/g)) attrs[a[1]] = a[2];
    parts.push(shape(m[1], attrs));
  }
  if (!parts.length) throw new Error("no shapes in " + name);
  lines.push(`    "${name}" to "${parts.join(" ")}",`);
}

const out = `/* GENERATED by tools/make_icons.mjs from pwa-app/app/js/ui.js. Do not edit by hand: change the
 * icon there (or the native additions in the tool) and run it again.
 *
 * ARK Cleanup's icons: 24 x 24, stroked, round caps and joins, the same pictures as the web app.
 */
package co.immanuel.arkcleanup.ui

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.addPathNodes
import androidx.compose.ui.unit.dp

private val PATHS: Map<String, String> = mapOf(
${lines.join("\n")}
)

private val cache = HashMap<String, ImageVector>()

/** The icon with this name; a dot when there is none. Tint it with Icon(tint = ...). */
fun icon(name: String): ImageVector = synchronized(cache) {
    cache.getOrPut(name) {
        ImageVector.Builder(name = name, defaultWidth = 24.dp, defaultHeight = 24.dp, viewportWidth = 24f, viewportHeight = 24f)
            .addPath(pathData = addPathNodes(PATHS[name] ?: PATHS.getValue("dot")), stroke = SolidColor(Color.Black), strokeLineWidth = 1.9f,
                strokeLineCap = StrokeCap.Round, strokeLineJoin = StrokeJoin.Round)
            .build()
    }
}

val ICON_NAMES: Set<String> get() = PATHS.keys
`;
const file = path.join(HERE, "..", "app", "src", "main", "java", "co", "immanuel", "arkcleanup", "ui", "Icons.kt");
fs.writeFileSync(file, out);
console.log("wrote", path.relative(process.cwd(), file), Object.keys(icons).length, "icons");
