# ARK Harbour: the ARK house style

**ARK Harbour** is the visual style of the ARK apps. It has two themes, **Harbour Light** and **Harbour Night**, built
around the two-tone ARK mark: a calm harbour palette of sailcloth cream, deep harbour teal, seafoam and sage, with earthy
kelp, ochre and plum for meaning. ARK Cleanup is its first user: the Windows app, the Mac app, both Android apps and the
landing page all draw their colours, mark, icon and wordmark from this folder.

Open [`preview.html`](preview.html) to see it all on one page.

## Source of truth

| File | What it holds |
|---|---|
| `ark-harbour.json` | every colour (both themes), the icon tile, named swatches, type, shape, and the contrast floors |
| `mark.paths.json` | the ARK mark as vector paths on a 0..1000 grid: `hull` + `keel` (full mark), `glyph_hull` + `glyph_keel` (small sizes) |
| `make_brand.py` | writes everything below into each app; `--check` fails if any app has drifted from the tokens |
| `tools/trace_mark.py` | re-traces `mark.paths.json` from the master art, which is kept outside this repository (`python3 brand/tools/trace_mark.py <master.png>`); needs potrace |
| `mark.svg`, `mark-dark.svg`, `glyph.svg`, `app-icon.svg`, `app-icon.png`, `tokens.css` | ready-made exports for anything new |

```text
python3 brand/make_brand.py            # after changing ark-harbour.json or mark.paths.json (Pillow is the only dependency)
python3 brand/make_brand.py --check    # before committing: every generated text file must match the tokens
python3 brand/tools/trace_mark.py      # only when the master art changes, then make_brand.py
```

Never edit a generated block or file by hand: each one says it is generated. In stylesheets, XAML and Kotlin only the
lines between `ark-harbour:begin` and `ark-harbour:end` are generated; everything around them is the app's own.

## Colour

Named swatches (the names are for talking about colour; code uses the role tokens below):

| Name | Hex | Role |
|---|---|---|
| Sailcloth | `#f6f2ea` | Harbour Light page |
| Canvas | `#fffdf8` | Harbour Light card |
| Deep Harbour | `#142b33` | Harbour Light ink; the app-icon tile |
| Keel | `#193944` | the mark's deep half on light |
| Tide | `#2a5d66` | Harbour Light accent: primary buttons, links, "ARK" in the wordmark |
| Hull Sage | `#618f8b` | the mark's sage half on light |
| Seafoam | `#8fbfae` | Harbour Night accent; the mark's sage half on dark |
| Sand | `#eee8dc` | Harbour Night ink; the mark's deep half on dark |
| Night Water | `#0c1a1f` | Harbour Night page |
| Kelp | `#377d5e` / `#7cc79f` | **Safe to clean** (light / night) |
| Ochre | `#a2631a` / `#e2ac5f` | **Easy to get back** |
| Plum | `#7d4f78` / `#cf9fc8` | **Worth a look** |
| Rust | `#b8463c` / `#f08a80` | danger, warnings |
| Fathom | `#35648c` / `#8db7d9` | a fifth tone for what sits outside the three cards (Similar photos) |

Role tokens, the same names on every platform:

| Token | Harbour Light | Harbour Night | Used for |
|---|---|---|---|
| `bg` / `bg2` | `#f6f2ea` / `#efe9dd` | `#0c1a1f` / `#0f1f25` | page, alternate band |
| `card` | `#fffdf8` | `#12262d` | cards, sheets, bars |
| `ink` / `ink2` / `muted` | `#142b33` / `#2b4249` / `#5b6e6f` | `#eee8dc` / `#d4d0c4` / `#9aaeab` | text |
| `line` / `soft` | `#e5ded1` / `#eee8dc` | `#223a42` / `#1a3037` | hairlines; tracks, chips |
| `accent` / `accentInk` / `accentSoft` | `#2a5d66` / `#fbf8f1` / `#d6e5e0` | `#8fbfae` / `#0c1a1f` / `#1d3d3e` | primary action, its text, its tint |
| `green` `amber` `plum` (+ `…Soft`) | Kelp, Ochre, Plum | their night shades | the three cards, in that order |
| `red` / `fathom` (+ `…Soft`) | Rust, Fathom | night shades | danger; the fifth tone |
| `onTone` | `#ffffff` | `#0c1a1f` | text on a tone-coloured button |
| `deep` / `deepInk` | `#142b33` / `#f6f2ea` | `#07110f` / `#eee8dc` | dark bands on a page |
| `markHull` / `markKeel` | `#618f8b` / `#193944` | `#8fbfae` / `#eee8dc` | the mark's two halves |
| `scrim` | Deep Harbour at 40% | black at 60% | behind sheets and dialogs |

How each platform spells them: CSS `--accent-soft`; Avalonia `AccentSoftBrush` (plus `Tier1Brush`…`Tier3Brush`,
`WarnBrush` as aliases); Compose `LocalTones.current.accentSoft`; Android resources `@color/window`, `@color/mark_hull`.

Every text pair in `ark-harbour.json` → `contrast` is checked against its WCAG floor on each run (body text 4.5:1,
ink 7:1); the generator refuses to write anything if one fails. Data colours (a chart's categories) are not brand tones
and live with the chart, as the Android storage breakdown does.

## The mark

The ARK mark is an ark seen head-on: a roof over an open book, a hull of circuit lines split down the middle, and a
check mark. It is always **two-tone**: the sage half (`hull`, which includes the check) and the deep half (`keel`), with
the white lines between them being gaps, never strokes.

* **Full mark** from 28 px up (headers, splash, store art). **Glyph** below that (favicons, the status bar, themed
  icons, icon sizes under 40 px): roof, solid hull halves and check, without the book and the circuit lines.
* On light backgrounds: Hull Sage + Keel. On dark: Seafoam + Sand. No other colourings; in one colour only where the
  platform demands it (Android's themed and status-bar icons).
* Keep clear space of a quarter of the mark's width around it. Do not outline it, add shadows, rotate it, or set it on a
  photo.

**The app icon** is always the full mark in Harbour Night colours on a Deep Harbour (`#142b33`) tile, about 70% of the
tile, in both themes. Each platform rounds it its own way (macOS grid, Windows 11 corners, Android adaptive mask).

## The wordmark

Always live text next to the mark, never a picture of text:

* **ARK**: weight 800, tracking +0.04 em, in `accent`.
* **the product name** ("Cleanup"): weight 700, tracking −0.01 em, in `ink`, after a normal space.
* The mark is about 1.45 × the text size (32 px beside 22 px) with a 10 px gap.

In HTML: `<span class="mark"></span><span class="wordmark"><b>ARK</b> Cleanup</span>`; the `.wordmark` rule comes with
the generated CSS block. In XAML and Compose it is two runs with the same weights and colours.

Product names: **ARK Cleanup**, and per platform **ARK Cleanup & Backup** (Windows; wordmark **ARK** Cleanup & Backup), **ARK Cleanup for Mac**,
**for Android**. In running text the Windows app may say "ARK Cleanup" for short.
Identifiers: `ArkCleanup` (.NET, Kotlin classes), `ark-cleanup` (commands, files, caches), `ark_cleanup` (Python),
`co.immanuel.arkcleanup` (Android and macOS bundle IDs).

## Type, shape, words

* **Type**: the platform's own sans (`-apple-system, "Segoe UI Variable", Roboto, …`) on the web and Android; Inter in
  the Windows app (bundled with Avalonia, so screenshots made on a Mac match Windows). Scale: big numbers 30/800,
  h1 28/700, h2 19/600, h3 16/600, body 16 (15 on desktop), small 13, buttons 15/600.
* **Shape**: cards 18 px radius, controls 12 (small 10), sheets 22, pills fully round. A tone card has a 5 px stripe
  of its tone along the top. Focus ring 3 px in `accentSoft`.
* **Words**: plain and short. The three cards are always **Safe to clean**, **Easy to get back**, **Worth a look**,
  in Kelp, Ochre and Plum, in that order, on every platform.

## Where `make_brand.py` writes

| App | Generated |
|---|---|
| Windows (`win-cleanup/`) | theme dictionaries + Fluent palette in `src/ArkCleanup.App/App.axaml`; `Styles/ArkMark.axaml` (mark geometry); `packaging/brand/app-icon*.png` masters → `tools/make_assets.py` makes the .ico, MSIX tiles and store logo |
| macOS (`mac-cleanup/`) | token block in both screens' CSS; `mark.svg`, `mark-dark.svg`, `favicon.png` in both `static/` folders; theme-color tags; `packaging/brand/app-icon*.png` masters → `packaging/macos/make_icon.py` makes the .icns at build time |
| Android app (`android-cleanup/android-app/`) | `Tones` palettes in `ui/Theme.kt`; `values*/colors.xml`; `ark_mark.xml`, launcher foreground and monochrome, `ic_stat_ark.xml`; shortcut icon colours; `store/graphics/icon-512.png`, `feature-1024x500.png` |
| Android web app (`android-cleanup/pwa-app/`) | token block in `app/css/app.css` and `app/privacy.html`; `app/icons/*` (all icons and both marks); manifest and theme-color colours |
| Landing page | token block in `assets/site.css`; `assets/mark*.svg`, `app-icon.png`, `apple-touch-icon.png`, `favicon.png`; theme-color tags |

After changing the brand: run `make_brand.py`, then `win-cleanup/tools/make_assets.py`, bump the web app's version
(`app/js/version.js`, `app/sw.js`, `package.json`) so installed copies fetch the new icons, and rebuild with `./build.sh`.

## Using ARK Harbour in another app

1. Take `tokens.css` (web) or the values in `ark-harbour.json`, and `mark.svg` / `mark-dark.svg` / `app-icon.png`.
2. Name it **ARK _Product_** and set the wordmark as above.
3. If the app lives in this repository, add its files to `text_targets()` / `image_targets()` in `make_brand.py`, put
   `ark-harbour:begin` / `ark-harbour:end` markers where its tokens go, and let `--check` guard it.
