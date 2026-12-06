/* ARK Cleanup for Android: the Access screen.
 *
 * Lists every kind of device access from access.js with its current state and a button to ask.
 * "Go through them" walks the ones that can still be asked, one tap each: browsers only show a
 * permission prompt in answer to a tap, and stacking prompts gets a site blocked.
 */
import { esc } from "./format.js";
import { $, icon, toast, openSheet, setSheet, closeSheet } from "./ui.js";
import { CAPS, GROUPS, STATE_TEXT, statesOf, stateOf, requestCap, askable, summary } from "./access.js";

export function initAccess(ctx) {
  let states = {};
  const details = {};   // what the last request said, kept for this visit

  async function refresh() {
    states = await statesOf(window, ctx);
    // A chooser grant (Bluetooth, USB) is not remembered by the browser's own state: keep ours for the visit.
    for (const id of Object.keys(details)) if (details[id].state === "granted" && (states[id] === "each" || states[id] === "unknown" || states[id] === "prompt")) states[id] = "granted";
    draw();
  }

  function draw() {
    const count = summary(states);
    const yes = count.granted + count.ready;
    const left = CAPS.filter((c) => askable(c, states[c.id])).length;
    $("accessSummary").textContent = yes + " of " + (CAPS.length - count.unsupported) + " are ready to use";
    $("accessSub").textContent = (left ? left + " can still be asked. " : "Nothing left to ask. ") + (count.denied ? count.denied + " blocked. " : "") + (count.unsupported ? count.unsupported + " not offered by this phone or browser." : "");
    $("allowAll").disabled = !left;
    $("installCard").hidden = !ctx.install.available();

    $("capGroups").innerHTML = GROUPS.map((g) => {
      const rows = CAPS.filter((c) => c.group === g.id).map((c) => {
        const st = states[c.id] || "unknown";
        const d = details[c.id];
        const canAsk = c.ask && st !== "unsupported" && st !== "granted" && !(st === "ready" && !c.tool && c.ask !== "Try it");
        return '<div class="cap' + (st === "unsupported" ? " na" : "") + '" data-cap="' + c.id + '"><div class="cIcon">' + icon(c.icon, 20) + "</div>" +
          '<div class="cBody"><div class="cTop"><b>' + esc(c.title) + '</b><span class="state ' + st + '">' + STATE_TEXT[st] + "</span></div>" +
          "<p>" + esc(c.why) + "</p>" + (d && d.detail ? '<div class="cDetail">' + esc(d.detail) + "</div>" : "") +
          (canAsk ? '<button class="btn small" type="button" data-act="ask">' + esc(st === "denied" ? "Try again" : c.ask) + "</button>" : "") + "</div></div>";
      }).join("");
      return '<section class="capGroup"><h2>' + esc(g.title) + '</h2><p class="sub">' + esc(g.sub) + '</p><div class="card rows">' + rows + "</div></section>";
    }).join("");
  }

  async function ask(cap) {
    if (cap.tool) { ctx.openTool(cap.tool); return null; }
    const res = await requestCap(cap, window, ctx);
    details[cap.id] = res;
    states[cap.id] = res.state;
    return res;
  }

  // ---------------------------------------------------------------- one by one
  async function walk() {
    const steps = CAPS.filter((c) => askable(c, states[c.id]));
    if (!steps.length) { toast("Nothing is left to ask."); return; }
    const outcome = steps.map(() => "");
    let i = 0;

    const dots = () => '<div class="stepDots">' + steps.map((_, k) => '<i class="' + (k === i ? "now" : outcome[k] === "yes" ? "done" : outcome[k] === "no" ? "no" : "") + '"></i>').join("") + "</div>";
    const finish = () => {
      const yes = outcome.filter((o) => o === "yes").length;
      setSheet('<div class="center"><div class="checkMark">' + icon("check", 34) + "</div><h2>" + yes + " of " + steps.length + " allowed</h2>" +
        '<p class="sub">You can change any of these later, here or in the phone\'s settings.</p>' +
        '<div class="sheetActions center"><button class="btn primary" type="button" data-act="close" data-focus>Done</button></div></div>', { on: { close: () => closeSheet() } });
      refresh();
    };
    const next = () => { i++; if (i >= steps.length) finish(); else show(); };
    const show = (result) => {
      const cap = steps[i];
      setSheet(dots() +
        '<div class="center"><div class="stepIcon">' + icon(cap.icon, 30) + "</div>" +
        "<h2>" + esc(cap.title) + "</h2>" +
        '<p class="sub">' + esc(cap.why) + "</p>" +
        (result ? '<p class="info"><b>' + STATE_TEXT[result.state] + "</b>" + (result.detail ? ". " + esc(result.detail) : "") + "</p>" : "") +
        '<div class="sheetActions center">' +
        (result ? '<button class="btn primary bigBtn" type="button" data-act="next" data-focus>' + (i + 1 < steps.length ? "Next" : "Finish") + "</button>"
          : '<button class="btn ghost" type="button" data-act="skip">Skip</button><button class="btn primary bigBtn" type="button" data-act="allow" data-focus>' + esc(cap.ask) + "</button>") +
        '</div><p class="hint">' + (i + 1) + " of " + steps.length + "</p></div>",
        {
          on: {
            skip: next,
            next,
            allow: async (btn) => {
              btn.disabled = true;
              const res = await ask(cap);
              outcome[i] = res && (res.state === "granted" || res.state === "ready") ? "yes" : "no";
              show(res || { state: "unknown", detail: "" });
            },
          },
        });
    };
    openSheet("", { onClose: () => refresh() });
    show();
  }

  $("capGroups").addEventListener("click", async (e) => {
    const b = e.target.closest('button[data-act="ask"]');
    if (!b) return;
    const cap = CAPS.find((c) => c.id === b.closest(".cap").dataset.cap);
    if (!cap) return;
    b.disabled = true;
    const res = await ask(cap);
    if (res) {
      if (res.state === "denied" && !res.detail) toast("Blocked. See the note at the bottom of this page for how to change it.", 5000);
      else if (res.detail) toast(res.detail, 5000);
      await refresh();
    }
  });
  $("allowAll").addEventListener("click", walk);
  $("installBtn").addEventListener("click", async () => {
    const ok = await ctx.install.prompt();
    if (ok) toast("Installing…");
    draw();
  });

  return {
    render() { refresh(); },
    stateOfCap: (id) => stateOf(CAPS.find((c) => c.id === id), window, ctx),
  };
}
