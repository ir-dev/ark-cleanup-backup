# The set-up video: "Use a drive on your router"

A 78-second captioned animation, with no voice, that shows a person who is not technical how to share a USB drive
from their Wi-Fi router and move files to it with **Move to a drive**
([../move-spec/SPEC.md](../move-spec/SPEC.md)). The scenes:
1. a title card;
2. the six steps from SPEC.md, one scene each: find the USB port, plug in the drive (with power for a big disk),
   switch on sharing, same Wi-Fi with **Find my drive**, sign in (not the Wi-Fi password), **Move to a drive**;
3. an end card.

Every app ships the same video inside it and never streams it. Each app also shows the six steps as a numbered list
under the video, and only that list when the video is missing or motion is turned off.

| File | What it is |
|---|---|
| `drive-guide.html` | The storyboard: SVG and HTML in ARK Harbour (Harbour Light). `window.renderAt(t)` draws the frame for `t` seconds, with no clock of its own, so every render is identical. Colours come only from `../brand/tokens.css`, the mark from `../brand/mark.svg`, captions from `steps.json`. Nothing loads from other sites. |
| `steps.json` | The captions: the title, the six steps word for word as SPEC.md, and the end card. |
| `render.mjs` | Films the storyboard in headless Chrome (over the DevTools protocol, no npm packages), then encodes it with ffmpeg and img2webp. |
| `install.py` | Copies the outputs into the apps. `--check` verifies them; `--steps` compares `steps.json` with SPEC.md. |
| `out/` | Render output (git-ignored). |

## Re-render and install

Needs Google Chrome, Node 22+, `ffmpeg` (with libx264) and `img2webp` (libwebp: `brew install webp`).

```sh
node guide/render.mjs            # ~2.5 min of filming plus a few minutes encoding the WebP -> guide/out/
python3 guide/install.py         # copy into the three apps
python3 guide/install.py --check # every app has the same video; steps.json still matches SPEC.md
```

- **Look at single moments without a full render:**
  `node guide/render.mjs --stills 10,24,47 --frames <dir>` writes PNGs to `<dir>`.
- **In a browser:** run `python3 -m http.server -d <repo root>`, then open
  `http://localhost:8000/guide/drive-guide.html?t=33` for one moment, or `?play` to watch it run.
- **Change the encoding without filming again:** `--keep --frames <dir>` keeps the frames, and
  `--encode-only --frames <dir>` encodes them again.

## Outputs

| File | Format | Goes to |
|---|---|---|
| `drive-guide.mp4` | 1280×720, H.264 Main 3.1, yuv420p, 24 fps, key frame every 2 s, `+faststart`, no audio, ~1.4 MB | Mac `mac-cleanup/ark_cleanup/web/static/guide/drive-guide.mp4`; Android `android-cleanup/android-app/app/src/main/res/raw/drive_guide.mp4` |
| `drive-guide.jpg` | 1280×720 poster (the title card) | Mac `…/static/guide/drive-guide.jpg` |
| `drive-guide.webp` | animated, 960×540, 12 fps, loops, near-lossless, ~2.3 MB | Windows `win-cleanup/src/ArkCleanup.App/Assets/Guide/drive-guide.webp` |

- **Why WebP for Windows:** Avalonia has no video player, but SkiaSharp (inside Avalonia) decodes animated WebP.
  Most stored frames are partial rectangles blended over the frame before them, and repeated frames are merged into
  longer durations, so a player must decode them in order: `SKCodec` frame `i` with `priorFrame = i - 1`, honouring
  `FrameInfo[i].RequiredFrame` and each frame's duration.
- **Why not lossy WebP:** libwebp's lossy sub-frames left blocky, pale rectangles even with `-exact`.

## Changing the words

The six steps belong to SPEC.md (they are also the apps' own text). Change them there first, then in `steps.json`,
then render and install again. `render.mjs` refuses to film while the two differ.
