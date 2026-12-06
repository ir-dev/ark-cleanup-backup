/* ARK Cleanup landing page: theme, navigation, tabs, lightbox, and the download list built from dist/downloads.js
   (written by build.sh). Works from file:// as well as from a web server; uses nothing from other sites. */
(function () {
  "use strict";
  var $ = function (sel, root) { return (root || document).querySelector(sel); };
  var $$ = function (sel, root) { return Array.prototype.slice.call((root || document).querySelectorAll(sel)); };
  var root = document.documentElement;
  var reduceMotion = window.matchMedia && matchMedia("(prefers-reduced-motion: reduce)").matches;

  // ------------------------------------------------------------------ theme
  function savedTheme() { try { return localStorage.getItem("ark-cleanup-theme"); } catch (e) { return null; } }
  $("#themeBtn").addEventListener("click", function () {
    var next = root.dataset.theme === "dark" ? "light" : "dark";
    root.dataset.theme = next;
    try { localStorage.setItem("ark-cleanup-theme", next); } catch (e) {}
  });
  if (window.matchMedia) {
    var mq = matchMedia("(prefers-color-scheme: dark)");
    var follow = function (e) { if (!savedTheme()) root.dataset.theme = e.matches ? "dark" : "light"; };
    if (mq.addEventListener) mq.addEventListener("change", follow); else if (mq.addListener) mq.addListener(follow);
  }

  // ------------------------------------------------------------------ header, menu, current section
  var top = $("#top");
  var onScroll = function () { top.classList.toggle("scrolled", window.scrollY > 8); };
  window.addEventListener("scroll", onScroll, { passive: true }); onScroll();
  var menuBtn = $("#menuBtn");
  menuBtn.addEventListener("click", function () {
    var open = !top.classList.contains("open");
    top.classList.toggle("open", open); menuBtn.setAttribute("aria-expanded", String(open));
  });
  $$("#nav a").forEach(function (a) { a.addEventListener("click", function () { top.classList.remove("open"); menuBtn.setAttribute("aria-expanded", "false"); }); });
  if ("IntersectionObserver" in window) {
    var links = {}; $$("#nav a").forEach(function (a) { links[a.getAttribute("href").slice(1)] = a; });
    var spy = new IntersectionObserver(function (entries) {
      entries.forEach(function (e) {
        if (e.isIntersecting && links[e.target.id]) {
          Object.keys(links).forEach(function (k) { links[k].removeAttribute("aria-current"); });
          links[e.target.id].setAttribute("aria-current", "true");
        }
      });
    }, { rootMargin: "-45% 0px -50% 0px" });
    Object.keys(links).forEach(function (id) { var s = document.getElementById(id); if (s) spy.observe(s); });
  }

  // ------------------------------------------------------------------ reveal on scroll
  var revealables = $$(".reveal, .tier");
  if ("IntersectionObserver" in window && !reduceMotion) {
    var io = new IntersectionObserver(function (entries) {
      entries.forEach(function (e) { if (e.isIntersecting) { e.target.classList.add("in"); io.unobserve(e.target); } });
    }, { threshold: 0.12, rootMargin: "0px 0px -6% 0px" });
    revealables.forEach(function (el) { io.observe(el); });
  } else {
    revealables.forEach(function (el) { el.classList.add("in"); });
  }

  // ------------------------------------------------------------------ platform tabs (WAI-ARIA tabs pattern)
  var tabs = $$('[role="tab"]');
  function selectTab(tab, focus) {
    tabs.forEach(function (t) {
      var on = t === tab;
      t.setAttribute("aria-selected", String(on)); t.tabIndex = on ? 0 : -1;
      document.getElementById(t.getAttribute("aria-controls")).hidden = !on;
    });
    if (focus) tab.focus();
  }
  tabs.forEach(function (tab, i) {
    tab.addEventListener("click", function () { selectTab(tab, false); });
    tab.addEventListener("keydown", function (e) {
      var j = null;
      if (e.key === "ArrowRight") j = (i + 1) % tabs.length;
      if (e.key === "ArrowLeft") j = (i - 1 + tabs.length) % tabs.length;
      if (e.key === "Home") j = 0;
      if (e.key === "End") j = tabs.length - 1;
      if (j !== null) { e.preventDefault(); selectTab(tabs[j], true); }
    });
  });

  // ------------------------------------------------------------------ lightbox
  var box = $("#lightbox"), boxImg = $("#lightboxImg"), boxCap = $("#lightboxCap");
  $$(".shot").forEach(function (fig) {
    fig.tabIndex = 0; fig.setAttribute("role", "button");
    var open = function () {
      var img = $$("img", fig).filter(function (i) { return i.offsetParent !== null; })[0] || $("img", fig);
      boxImg.src = img.currentSrc || img.src; boxImg.alt = img.alt;
      var cap = $("figcaption", fig); boxCap.textContent = cap ? cap.textContent : img.alt;
      fig.setAttribute("aria-label", "Enlarge: " + (cap ? cap.textContent : img.alt));
      if (box.showModal) box.showModal(); else window.open(boxImg.src, "_blank");
    };
    fig.addEventListener("click", open);
    fig.addEventListener("keydown", function (e) { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); open(); } });
  });
  $("#lightboxClose").addEventListener("click", function () { box.close(); });
  box.addEventListener("click", function (e) { if (e.target === box) box.close(); });

  // ------------------------------------------------------------------ toast
  var toastEl = $("#toast"), toastTimer;
  function toast(msg) {
    toastEl.textContent = msg; toastEl.classList.add("show");
    clearTimeout(toastTimer); toastTimer = setTimeout(function () { toastEl.classList.remove("show"); }, 2600);
  }

  // ------------------------------------------------------------------ which device is this?
  function detectOS() {
    var ua = navigator.userAgent || "";
    var p = (navigator.userAgentData && navigator.userAgentData.platform) || navigator.platform || "";
    if (/android/i.test(ua)) return "android";
    if (/iphone|ipad|ipod/i.test(ua) || (/mac/i.test(p) && navigator.maxTouchPoints > 1)) return "ios";
    if (/win/i.test(p) || /windows/i.test(ua)) return "windows";
    if (/mac/i.test(p) || /mac os x/i.test(ua)) return "macos";
    if (/linux|cros|x11/i.test(p + " " + ua)) return "linux";
    return "other";
  }

  // ------------------------------------------------------------------ downloads
  var KIND = {
    windows: [
      { kind: "msi", name: "Installer (MSI)", desc: "Installs for everyone on the PC, with a Start menu shortcut. Silent install: msiexec /i … /qn" },
      { kind: "portable", name: "Portable (zip)", desc: "No install: unzip anywhere and run ArkCleanup.exe. Includes ark-cleanup-cli.exe for scripts." },
      { kind: "msix", group: "For organisations", name: "Organisation MSIX", desc: "For Intune or App Installer. Windows installs it only once it trusts the signing certificate." },
      { kind: "test-cert", group: "For organisations", name: "Test signing certificate", desc: "Trust this on a test PC to sideload the MSIX (Local Machine › Trusted People)." }
    ],
    macos: [
      { kind: "dmg", name: "ARK Cleanup for Mac (.dmg)", desc: "Open it and drag ARK Cleanup to Applications. Double-click, and the screen opens in your browser." },
      { kind: "app-zip", name: "ARK Cleanup.app (.zip)", desc: "The same app, zipped: unzip it and move it to Applications." }
    ],
    android: [
      { kind: "apk", name: "Android app (APK)", desc: "The full app. Turn on “All files access” to check the whole storage and use the 30-day bin." },
      { kind: "apk-without-all-files", name: "Android app, folders only (APK)", desc: "The same app without the All files access permission: you add folders one at a time instead." },
      { kind: "web-app-zip", group: "Web app", name: "Web app, to host yourself (zip)", desc: "Static files with no server code. Put them on any HTTPS address, including Windows (IIS) hosting." }
    ]
  };
  var ARCH = {
    windows: { x64: "x64 (Intel/AMD)", arm64: "ARM64" },
    macos: { arm64: "Apple silicon", x86_64: "Intel", universal2: "Apple silicon and Intel" }
  };
  function archName(platform, arch) { return (ARCH[platform] && ARCH[platform][arch]) || arch; }
  var SIGN = {
    windows: { test: ["test-signed preview", "warn"], signed: ["signed", ""], unsigned: ["unsigned preview", "warn"] },
    macos: { "ad-hoc": ["preview, not notarised", "warn"], "developer-id": ["signed", ""], unknown: ["preview", "warn"] },
    android: { "upload-key": ["signed", ""] }
  };
  function mb(bytes) {
    if (bytes < 1048576) return Math.max(1, Math.round(bytes / 1024)) + " KB";
    var v = bytes / 1048576; return (v < 10 ? v.toFixed(1) : Math.round(v)) + " MB";
  }
  function el(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; }

  function copy(text) {
    var done = function () { toast("SHA-256 copied"); };
    if (navigator.clipboard && window.isSecureContext) { navigator.clipboard.writeText(text).then(done, function () { fallback(); }); }
    else fallback();
    function fallback() {
      var t = el("textarea"); t.value = text; t.setAttribute("readonly", ""); t.style.position = "fixed"; t.style.opacity = "0";
      document.body.appendChild(t); t.select();
      try { document.execCommand("copy"); done(); } catch (e) { toast(text); }
      document.body.removeChild(t);
    }
  }

  function item(f, spec, primary) {
    var li = el("li", "dl-item" + (primary ? " primary" : ""));
    var head = el("div");
    head.appendChild(el("div", "name", spec.name + (f.arch && spec.kind !== "test-cert" ? " · " + archName(f.platform, f.arch) : "")));
    li.appendChild(head);
    var a = el("a", "btn" + (primary ? "" : " ghost"));
    a.href = f.href; a.setAttribute("download", ""); a.innerHTML = '<svg><use href="#i-download"/></svg>';
    a.appendChild(document.createTextNode(spec.kind === "test-cert" ? "Get" : "Download"));
    a.setAttribute("aria-label", "Download " + f.file + ", " + mb(f.bytes));
    li.appendChild(a);
    li.appendChild(el("p", "desc", spec.desc));
    var facts = el("div", "facts-row");
    facts.appendChild(el("span", null, f.file));
    facts.appendChild(el("span", null, mb(f.bytes)));
    if (f.version) facts.appendChild(el("span", null, "v" + f.version));
    var sha = el("button", "sha", "SHA-256 " + f.sha256.slice(0, 12) + "…");
    sha.type = "button"; sha.title = "Copy the full SHA-256: " + f.sha256;
    sha.addEventListener("click", function () { copy(f.sha256); });
    facts.appendChild(sha);
    li.appendChild(facts);
    return li;
  }

  function render(dist, os, winArch) {
    var files = dist.files || [];
    var best = null;
    ["windows", "macos", "android"].forEach(function (platform) {
      var list = $('[data-list="' + platform + '"]');
      var mine = files.filter(function (f) { return f.platform === platform; });
      var app = (dist.apps || {})[platform];
      var badge = document.getElementById("sign-" + platform);
      if (app && badge && SIGN[platform][app.signing]) { badge.textContent = SIGN[platform][app.signing][0]; badge.className = "tag " + SIGN[platform][app.signing][1]; }
      if (!mine.length) return;
      list.innerHTML = "";
      var first = true, group = null;
      KIND[platform].forEach(function (spec) {
        var some = mine.filter(function (f) { return f.kind === spec.kind; });
        if (some.length && spec.group && spec.group !== group) { group = spec.group; list.appendChild(el("li", "dl-group", group)); }
        some
          .sort(function (a, b) { return (a.arch === "x64" ? 0 : 1) - (b.arch === "x64" ? 0 : 1); })
          .forEach(function (f) {
            var primary = false;
            if (platform === "windows") primary = spec.kind === "msi" && f.arch === (winArch || "x64");
            else primary = first;
            first = false;
            if (primary && platform === os) best = { f: f, spec: spec };
            list.appendChild(item(f, spec, primary));
          });
      });
      if (platform === os) $('[data-platform="' + platform + '"]').classList.add("recommended");
    });
    var gen = (dist.generated || "").slice(0, 10);
    var rel = dist.release || {};   /* set when the list comes from a GitHub release (publish-site.yml) */
    $("#dlMeta").innerHTML = "";
    if (rel.tag) {
      if (rel.url) { var r = el("a", null, "Release " + rel.tag); r.href = rel.url; $("#dlMeta").appendChild(r); }
      else $("#dlMeta").appendChild(document.createTextNode("Release " + rel.tag));
      $("#dlMeta").appendChild(document.createTextNode(" · "));
    }
    $("#dlMeta").appendChild(document.createTextNode("Built " + gen + " · "));
    var sums = el("a", null, "SHA256SUMS.txt"); sums.href = rel.sums || "dist/SHA256SUMS.txt"; $("#dlMeta").appendChild(sums);
    return best;
  }

  function heroCta(best, os) {
    var names = { windows: "Windows", macos: "Mac", android: "Android" };
    var note = $("#heroNote");
    if (best) {
      var cta = $("#heroCta");
      cta.href = best.f.href; cta.setAttribute("download", "");
      $("#heroCtaText").textContent = "Download for " + names[os];
      $("#heroCtaSub").textContent = (best.f.arch ? archName(best.f.platform, best.f.arch) + " · " : "") + mb(best.f.bytes) + (best.f.version ? " · v" + best.f.version : "");
      note.innerHTML = 'Not on ' + names[os] + '? <a href="#download">All downloads</a> for Windows, macOS and Android.';
      if (os === "macos" && best.f.arch === "arm64") note.innerHTML += " This build is for Apple silicon.";
    } else if (os === "ios") {
      note.textContent = "No iPhone version yet. ARK Cleanup is for Windows, macOS and Android.";
    } else if (os === "linux") {
      note.innerHTML = 'On Linux, run the Python version: <code>uv tool install .</code> in mac-cleanup/, then <code>ark-cleanup-app</code>.';
    }
  }

  function start() {
    var os = detectOS();
    var dist = window.ARK_CLEANUP_DIST;
    if (!dist || !dist.files || !dist.files.length) { $("#dlMissing").hidden = false; heroCta(null, os); return; }
    var go = function (arch) { heroCta(render(dist, os, arch), os); };
    var uad = navigator.userAgentData;
    if (os === "windows" && uad && uad.getHighEntropyValues) {
      uad.getHighEntropyValues(["architecture"]).then(function (v) { go(v.architecture === "arm" ? "arm64" : "x64"); }, function () { go("x64"); });
    } else go("x64");
  }
  start();
})();
