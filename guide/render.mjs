#!/usr/bin/env node
/* Films guide/drive-guide.html into the set-up video, frame by frame, in headless Chrome.
 *
 *   node guide/render.mjs                    render guide/out/drive-guide.{mp4,webp,jpg}
 *   node guide/render.mjs --stills 3,20,66   only save PNG stills of those seconds (into --frames), for a look
 *   node guide/render.mjs --encode-only --frames <dir>   encode frames kept by an earlier --keep run
 *   options: --frames <dir> (temporary frames; default a new folder in the system temp dir, deleted after)
 *            --keep (keep the frames)  --chrome <path>  --fps <24>
 *
 * Needs Google Chrome, ffmpeg (libx264) and img2webp (libwebp). No npm packages: Chrome is driven over its
 * DevTools protocol with Node's own WebSocket, the way android-cleanup/pwa-app/tests/e2e/run.mjs does it.
 * Before filming it checks steps.json against move-spec/SPEC.md (python3 guide/install.py --steps).
 */
import { spawn, spawnSync } from "node:child_process";
import fs from "node:fs";
import http from "node:http";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const REPO = path.resolve(HERE, "..");
const OUT = path.join(HERE, "out");
const args = process.argv.slice(2);
const opt = (name, fallback) => { const i = args.indexOf(name); return i >= 0 ? args[i + 1] : fallback; };
const CHROME = opt("--chrome", process.env.CHROME || "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome");
const FPS = Number(opt("--fps", "24"));
const STILLS = opt("--stills", null);
const ENCODE_ONLY = args.includes("--encode-only");
const KEEP = args.includes("--keep") || !!STILLS || ENCODE_ONLY;
const FRAMES = opt("--frames", null) ? path.resolve(opt("--frames")) : fs.mkdtempSync(path.join(os.tmpdir(), "ark-guide-frames-"));
const W = 1280, H = 720;

const TYPES = { ".html": "text/html; charset=utf-8", ".js": "text/javascript", ".css": "text/css", ".svg": "image/svg+xml", ".json": "application/json", ".png": "image/png" };

function serve() {
  // Only guide/ and brand/ are served: the page reads its captions and the ARK Harbour tokens and mark, nothing else.
  const server = http.createServer((req, res) => {
    const p = decodeURIComponent(new URL(req.url, "http://x").pathname);
    const file = path.join(REPO, p);
    const allowed = [path.join(REPO, "guide") + path.sep, path.join(REPO, "brand") + path.sep].some((d) => file.startsWith(d));
    if (!allowed || !fs.existsSync(file) || fs.statSync(file).isDirectory()) { res.writeHead(404); res.end("not found"); return; }
    res.writeHead(200, { "Content-Type": TYPES[path.extname(file)] || "application/octet-stream", "Cache-Control": "no-store" });
    fs.createReadStream(file).pipe(res);
  });
  return new Promise((resolve) => server.listen(0, "127.0.0.1", () => resolve(server)));
}

class Cdp {
  constructor(ws) {
    this.ws = ws; this.id = 0; this.pending = new Map(); this.handlers = [];
    ws.addEventListener("message", (m) => {
      const msg = JSON.parse(m.data);
      if (msg.id && this.pending.has(msg.id)) {
        const { resolve, reject } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        if (msg.error) reject(new Error(msg.error.message)); else resolve(msg.result);
      } else if (msg.method) for (const h of this.handlers) h(msg);
    });
  }
  send(method, params, sessionId) {
    const id = ++this.id;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.ws.send(JSON.stringify({ id, method, params: params || {}, sessionId }));
    });
  }
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

function run(cmd, argv, what) {
  const r = spawnSync(cmd, argv, { stdio: ["ignore", "inherit", "inherit"] });
  if (r.status !== 0) throw new Error(what + " failed (" + cmd + " exit " + r.status + ")");
}

async function film() {
  const steps = spawnSync("python3", [path.join(HERE, "install.py"), "--steps"], { stdio: "inherit" });
  if (steps.status !== 0) throw new Error("steps.json does not match move-spec/SPEC.md");

  fs.mkdirSync(FRAMES, { recursive: true });
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), "ark-guide-chrome-"));
  const server = await serve();
  const url = "http://127.0.0.1:" + server.address().port + "/guide/drive-guide.html?t=0";
  const chrome = spawn(CHROME, ["--headless=new", "--remote-debugging-port=0", "--user-data-dir=" + profile, "--no-first-run",
    "--no-default-browser-check", "--hide-scrollbars", "--force-color-profile=srgb", "--font-render-hinting=none", "about:blank"], { stdio: "ignore" });
  const problems = [];
  try {
    const portFile = path.join(profile, "DevToolsActivePort");
    for (let i = 0; i < 100 && !fs.existsSync(portFile); i++) await sleep(100);
    const [port, wsPath] = fs.readFileSync(portFile, "utf8").trim().split("\n");
    const ws = new WebSocket("ws://127.0.0.1:" + port + wsPath);
    await new Promise((resolve, reject) => { ws.addEventListener("open", resolve); ws.addEventListener("error", reject); });
    const cdp = new Cdp(ws);
    const { targetId } = await cdp.send("Target.createTarget", { url: "about:blank" });
    const { sessionId } = await cdp.send("Target.attachToTarget", { targetId, flatten: true });
    const S = (method, params) => cdp.send(method, params, sessionId);
    cdp.handlers.push((msg) => {
      if (msg.method === "Runtime.exceptionThrown") problems.push("exception: " + (msg.params.exceptionDetails.exception?.description || msg.params.exceptionDetails.text));
      if (msg.method === "Log.entryAdded" && msg.params.entry.level === "error") problems.push("log: " + msg.params.entry.text + " " + (msg.params.entry.url || ""));
    });
    await S("Page.enable"); await S("Runtime.enable"); await S("Log.enable");
    await S("Emulation.setDeviceMetricsOverride", { width: W, height: H, deviceScaleFactor: 1, mobile: false });
    await S("Emulation.setEmulatedMedia", { features: [{ name: "prefers-color-scheme", value: "light" }, { name: "prefers-reduced-motion", value: "no-preference" }] });
    await S("Page.navigate", { url });
    const ev = async (expression) => {
      const r = await S("Runtime.evaluate", { expression, awaitPromise: true, returnByValue: true });
      if (r.exceptionDetails) throw new Error("in page: " + (r.exceptionDetails.exception?.description || r.exceptionDetails.text));
      return r.result.value;
    };
    for (let i = 0; i < 100 && !(await ev("!!window.ready").catch(() => false)); i++) await sleep(100);
    await ev("window.ready");
    await sleep(300);   // the mark inside the SVG is an <image>; give it a moment beyond decode()
    const duration = await ev("window.DURATION");
    if (problems.length) throw new Error("the page reported problems:\n  " + problems.join("\n  "));

    const times = STILLS ? STILLS.split(",").map(Number) : Array.from({ length: Math.round(duration * FPS) }, (_, i) => i / FPS);
    const t0 = Date.now();
    for (let i = 0; i < times.length; i++) {
      await ev(`renderAt(${times[i]})`);
      const { data } = await S("Page.captureScreenshot", { format: "png", clip: { x: 0, y: 0, width: W, height: H, scale: 1 } });
      const name = STILLS ? "still-" + String(times[i]).replace(".", "_") + "s.png" : "f" + String(i).padStart(5, "0") + ".png";
      fs.writeFileSync(path.join(FRAMES, name), Buffer.from(data, "base64"));
      if (!STILLS && i % 240 === 0) process.stdout.write(`  frame ${i}/${times.length}\r`);
    }
    if (problems.length) throw new Error("the page reported problems:\n  " + problems.join("\n  "));
    console.log(`  ${times.length} frame(s) in ${((Date.now() - t0) / 1000).toFixed(1)} s -> ${FRAMES}`);
    return { duration, count: times.length };
  } finally {
    const gone = new Promise((r) => chrome.once("exit", r));
    chrome.kill();
    await Promise.race([gone, sleep(5000)]);
    server.close();
    fs.rmSync(profile, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 });
  }
}

function encode(count) {
  fs.mkdirSync(OUT, { recursive: true });
  const seq = path.join(FRAMES, "f%05d.png");
  // MP4 for Android (VideoView), the Mac web UI (<video>) and the landing page. Main profile 3.1 plays on every Android
  // decoder (High is common but not required); a key frame every 2 s keeps seeking quick.
  run("ffmpeg", ["-v", "error", "-y", "-framerate", String(FPS), "-i", seq, "-c:v", "libx264", "-preset", "veryslow", "-tune", "animation",
    "-crf", "26", "-profile:v", "main", "-level", "3.1", "-g", "48", "-pix_fmt", "yuv420p", "-movflags", "+faststart", "-an", path.join(OUT, "drive-guide.mp4")], "mp4");
  // Poster: the title card.
  run("ffmpeg", ["-v", "error", "-y", "-i", path.join(FRAMES, "f" + String(Math.round(2.5 * FPS)).padStart(5, "0") + ".png"), "-q:v", "3",
    path.join(OUT, "drive-guide.jpg")], "poster");
  // Animated WebP for Windows (Avalonia has no video player; SkiaSharp decodes WebP frames): 12 fps, 960x540.
  const small = path.join(FRAMES, "webp");
  fs.mkdirSync(small, { recursive: true });
  run("ffmpeg", ["-v", "error", "-y", "-framerate", String(FPS), "-i", seq, "-vf", "fps=12,scale=960:540:flags=lanczos", path.join(small, "w%05d.png")], "webp frames");
  const files = fs.readdirSync(small).filter((f) => f.endsWith(".png")).sort();
  // Near-lossless, not lossy: libwebp's lossy sub-frames blend into blocky, pale rectangles (seen even with -exact).
  // Fully lossless is clean too but ~3.5 MB; near-lossless 60 looks the same at about two thirds of that.
  const argv = ["-loop", "0", "-near_lossless", "60", "-lossless", "-q", "100", "-m", "6"];
  // 1000/12 ms a frame: 83, 83, 84 keeps the WebP the same length as the MP4.
  files.forEach((f, k) => argv.push("-d", k % 3 === 2 ? "84" : "83", path.join(small, f)));
  argv.push("-o", path.join(OUT, "drive-guide.webp"));
  run("img2webp", argv, "webp");
}

const t = ENCODE_ONLY ? { count: fs.readdirSync(FRAMES).filter((f) => /^f\d{5}\.png$/.test(f)).length } : await film();
if (!STILLS) {
  encode(t.count);
  for (const f of ["drive-guide.mp4", "drive-guide.webp", "drive-guide.jpg"]) {
    console.log(`  ${f}: ${(fs.statSync(path.join(OUT, f)).size / 1024 / 1024).toFixed(2)} MB`);
  }
  if (!KEEP) fs.rmSync(FRAMES, { recursive: true, force: true });
  console.log("done. Next: python3 guide/install.py");
}
