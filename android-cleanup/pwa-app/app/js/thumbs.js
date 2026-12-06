/* Small previews for picture items, made on the phone only when a row scrolls into view.
 * Each preview is a ~160 px copy held in memory (sharp enough to tell two similar photos apart);
 * the oldest are dropped past a few hundred. */
import { esc } from "./format.js";
import { icon } from "./ui.js";

const MAX = 300;
const BIGGEST = 40 * 1024 * 1024;   // do not decode giant pictures just for a thumbnail
const cache = new Map();            // item id -> object URL, or "" when it cannot be drawn
const queue = [];
let running = 0;
let lookup = () => null;
let observer = null;

function placeholder(it) {
  const name = it.kind === "dir" ? "folder" : it.media === "image" ? "image" : it.media === "video" ? "play" : it.media === "audio" ? "note" : it.category === "installer" ? "box" : "files";
  return icon(name, 22);
}

/** The markup for an item's preview slot. */
export function thumbHtml(it) {
  const url = cache.get(it.id);
  if (url) return '<span class="thumb"><img src="' + url + '" alt=""></span>';
  const wants = it.kind === "file" && it.media === "image" && it.size <= BIGGEST && !cache.has(it.id);
  return '<span class="thumb"' + (wants ? ' data-thumb="' + esc(it.id) + '"' : "") + ">" + placeholder(it) + "</span>";
}

/** The file behind an item: picked files carry it, scan items have a handle, other copies only their folder. */
export async function fileOfItem(it) {
  if (it.ref.file) return it.ref.file;
  if (it.ref.handle) return it.ref.handle.getFile();
  return (await it.ref.parent.getFileHandle(it.name)).getFile();
}

async function draw(it) {
  const file = await fileOfItem(it);
  const bmp = await createImageBitmap(file, { resizeWidth: 160, resizeQuality: "medium" });
  const c = document.createElement("canvas");
  c.width = bmp.width;
  c.height = bmp.height;
  c.getContext("2d").drawImage(bmp, 0, 0);
  if (bmp.close) bmp.close();
  const blob = await new Promise((resolve) => c.toBlob(resolve, "image/webp", 0.7));
  if (!blob) throw new Error("no preview");
  return URL.createObjectURL(blob);
}

function pump() {
  while (running < 3 && queue.length) {
    const el = queue.shift();
    const id = el.dataset.thumb;
    const it = lookup(id);
    if (!it || cache.has(id)) continue;
    running++;
    draw(it).then((url) => {
      cache.set(id, url);
      if (cache.size > MAX) {
        const oldest = cache.keys().next().value;
        const gone = cache.get(oldest);
        cache.delete(oldest);
        if (gone) URL.revokeObjectURL(gone);
      }
      if (el.isConnected) { el.innerHTML = '<img src="' + url + '" alt="">'; el.removeAttribute("data-thumb"); }
    }).catch(() => {
      cache.set(id, "");   // HEIC and friends: keep the icon and do not try again
    }).finally(() => { running--; pump(); });
  }
}

/** Call after drawing a list: previews load for the rows that are on screen. */
export function watchThumbs(container, find) {
  lookup = find;
  if (!("IntersectionObserver" in window) || !("createImageBitmap" in window)) return;
  if (!observer) {
    observer = new IntersectionObserver((entries) => {
      for (const e of entries) {
        if (!e.isIntersecting) continue;
        observer.unobserve(e.target);
        queue.push(e.target);
      }
      pump();
    }, { rootMargin: "200px" });
  }
  container.querySelectorAll("[data-thumb]").forEach((el) => observer.observe(el));
}

export function forgetThumbs() {
  for (const url of cache.values()) if (url) URL.revokeObjectURL(url);
  cache.clear();
  queue.length = 0;
}
