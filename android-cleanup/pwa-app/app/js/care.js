/* ARK Cleanup for Android: the care tools' logic (no screens here; care-ui.js draws them).
 *
 *   duplicate contacts   pure function over what Android's contact picker hands back
 *   speaker clean        a low tone plus vibration to shake water and dust out of the speaker
 *   tone and listening   a test tone, and a meter that says whether the microphone heard it
 *   device facts         what the phone will say about itself without any permission
 */

// ------------------------------------------------------------------ duplicate contacts

function phoneKey(raw) {
  const digits = String(raw || "").replace(/\D/g, "");
  if (digits.length < 7) return "";
  return digits.length > 10 ? digits.slice(-10) : digits;   // ignore the country code and a leading 0
}
const emailKey = (raw) => String(raw || "").trim().toLowerCase();
const nameKey = (raw) => String(raw || "").trim().toLowerCase().replace(/\s+/g, " ");

/**
 * contacts: [{ name: [..], tel: [..], email: [..] }] as the Contact Picker returns them.
 * Returns { checked, groups: [{ reason, members: [{ name, tels, emails }] }] }.
 * Two contacts belong together when they share a phone number or an email address. Contacts that
 * only share a name are listed separately, because two people can have the same name.
 */
export function findDuplicateContacts(contacts) {
  const list = (contacts || []).map((c, i) => ({
    i,
    name: ((c.name || [])[0] || "").trim(),
    tels: Array.from(new Set((c.tel || []).map((t) => String(t).trim()).filter(Boolean))),
    emails: Array.from(new Set((c.email || []).map(emailKey).filter(Boolean))),
  }));
  const parent = list.map((_, i) => i);
  const find = (x) => { while (parent[x] !== x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; };
  const union = (a, b) => { const ra = find(a), rb = find(b); if (ra !== rb) parent[Math.max(ra, rb)] = Math.min(ra, rb); };

  const seen = new Map();
  for (const c of list) {
    const keys = c.tels.map((t) => { const k = phoneKey(t); return k ? "t:" + k : ""; }).concat(c.emails.map((e) => "e:" + e)).filter(Boolean);
    for (const k of keys) { if (seen.has(k)) union(seen.get(k), c.i); else seen.set(k, c.i); }
  }
  const byRoot = new Map();
  for (const c of list) { const r = find(c.i); if (!byRoot.has(r)) byRoot.set(r, []); byRoot.get(r).push(c); }

  const show = (c) => ({ name: c.name || "(no name)", tels: c.tels, emails: c.emails });
  const groups = [];
  for (const members of byRoot.values()) if (members.length > 1) groups.push({ reason: "Same number or email", members: members.map(show) });

  const byName = new Map();
  for (const c of list) { const k = nameKey(c.name); if (!k) continue; if (!byName.has(k)) byName.set(k, []); byName.get(k).push(c); }
  for (const members of byName.values()) {
    const roots = new Set(members.map((c) => find(c.i)));
    if (members.length > 1 && roots.size > 1) groups.push({ reason: "Same name, different details", members: members.map(show) });
  }
  groups.sort((a, b) => (a.reason < b.reason ? 1 : a.reason > b.reason ? -1 : 0) || (a.members[0].name.toLowerCase() < b.members[0].name.toLowerCase() ? -1 : 1));
  return { checked: list.length, groups };
}

/** Show a number without putting all of it on screen. */
export function maskNumber(tel) {
  const s = String(tel || "");
  const digits = s.replace(/\D/g, "");
  return digits.length <= 4 ? s : "•••• " + digits.slice(-4);
}

// ------------------------------------------------------------------ speaker clean

/** The tone programme, as [seconds, startHz, endHz]: a steady low note, then sweeps that reach the higher resonances. */
export const SPEAKER_PROGRAM = Object.freeze([
  [6, 165, 165], [5, 120, 420], [6, 165, 165], [5, 420, 120], [4, 165, 165], [4, 100, 800],
]);
export const SPEAKER_SECONDS = SPEAKER_PROGRAM.reduce((a, step) => a + step[0], 0);

/**
 * Plays the programme. Returns { stop() }. onTick(elapsedSeconds, totalSeconds) is called four
 * times a second and onDone(finished) once, with false when it was stopped early.
 */
export function startSpeakerClean(w, onTick, onDone) {
  const AC = w.AudioContext || w.webkitAudioContext;
  const ctx = new AC();
  const osc = ctx.createOscillator();
  const gain = ctx.createGain();
  osc.type = "sine";
  osc.connect(gain);
  gain.connect(ctx.destination);
  let t = ctx.currentTime + 0.05;
  const t0 = t;
  gain.gain.setValueAtTime(0.0001, t);
  gain.gain.exponentialRampToValueAtTime(1, t + 0.2);
  for (const [secs, from, to] of SPEAKER_PROGRAM) {
    osc.frequency.setValueAtTime(from, t);
    if (to !== from) osc.frequency.exponentialRampToValueAtTime(to, t + secs); else osc.frequency.setValueAtTime(to, t + secs);
    t += secs;
  }
  gain.gain.setValueAtTime(1, t - 0.2);
  gain.gain.exponentialRampToValueAtTime(0.0001, t);
  osc.start(t0);
  osc.stop(t);

  const canBuzz = typeof w.navigator.vibrate === "function";
  let over = false;
  const finish = (finished) => {
    if (over) return;
    over = true;
    w.clearInterval(timer);
    try { osc.stop(); } catch (e) { /* already stopped */ }
    if (canBuzz) w.navigator.vibrate(0);
    ctx.close().catch(() => {});
    if (onDone) onDone(finished);
  };
  const timer = w.setInterval(() => {
    const elapsed = ctx.currentTime - t0;
    if (canBuzz) w.navigator.vibrate([180, 70]);
    if (onTick) onTick(Math.min(SPEAKER_SECONDS, Math.max(0, elapsed)), SPEAKER_SECONDS);
    if (elapsed >= SPEAKER_SECONDS) finish(true);
  }, 250);
  if (ctx.state === "suspended") ctx.resume().catch(() => {});
  return { stop: () => finish(false) };
}

// ------------------------------------------------------------------ tone and listening

/** A short beep through the speaker. Returns a promise that resolves when it ends. */
export function beep(w, hz, seconds) {
  const AC = w.AudioContext || w.webkitAudioContext;
  const ctx = new AC();
  const osc = ctx.createOscillator();
  const gain = ctx.createGain();
  const dur = seconds || 0.6;
  osc.frequency.value = hz || 880;
  osc.connect(gain);
  gain.connect(ctx.destination);
  const t = ctx.currentTime + 0.03;
  gain.gain.setValueAtTime(0.0001, t);
  gain.gain.exponentialRampToValueAtTime(0.6, t + 0.03);
  gain.gain.setValueAtTime(0.6, t + dur - 0.05);
  gain.gain.exponentialRampToValueAtTime(0.0001, t + dur);
  osc.start(t);
  osc.stop(t + dur);
  if (ctx.state === "suspended") ctx.resume().catch(() => {});
  return new Promise((resolve) => { osc.onended = () => { ctx.close().catch(() => {}); resolve(); }; });
}

/** Loudness in decibels relative to full scale, from one block of samples (-100 for silence). */
export function levelDb(samples) {
  let sum = 0;
  for (let i = 0; i < samples.length; i++) sum += samples[i] * samples[i];
  const rms = Math.sqrt(sum / (samples.length || 1));
  return rms > 0 ? Math.max(-100, 20 * Math.log10(rms)) : -100;
}

/** Did the microphone hear the tone? Compares the tone's loudness with the room before it. */
export function heardTone(quietDb, toneDb) {
  const gain = toneDb - quietDb;
  return { heard: gain >= 10, gain: Math.round(gain) };
}

/**
 * Opens the microphone and reports its level. Returns { stop(), toneTest() }.
 * toneTest() measures the room, plays a 1 kHz tone and measures again at that pitch.
 */
export async function openMicrophone(w, onLevel) {
  const stream = await w.navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: false, noiseSuppression: false, autoGainControl: false } });
  const AC = w.AudioContext || w.webkitAudioContext;
  const ctx = new AC();
  const source = ctx.createMediaStreamSource(stream);
  const analyser = ctx.createAnalyser();
  analyser.fftSize = 2048;
  analyser.smoothingTimeConstant = 0.5;
  source.connect(analyser);
  const wave = new Float32Array(analyser.fftSize);
  const spectrum = new Float32Array(analyser.frequencyBinCount);
  const timer = w.setInterval(() => { analyser.getFloatTimeDomainData(wave); if (onLevel) onLevel(levelDb(wave)); }, 100);
  if (ctx.state === "suspended") ctx.resume().catch(() => {});

  const bandDb = (hz) => {
    analyser.getFloatFrequencyData(spectrum);
    const bin = Math.round(hz / (ctx.sampleRate / analyser.fftSize));
    let best = -200;
    for (let i = Math.max(0, bin - 2); i <= Math.min(spectrum.length - 1, bin + 2); i++) best = Math.max(best, spectrum[i]);
    return best;
  };
  const wait = (ms) => new Promise((r) => w.setTimeout(r, ms));
  return {
    stop() { w.clearInterval(timer); try { stream.getTracks().forEach((t) => t.stop()); } catch (e) { /* gone */ } ctx.close().catch(() => {}); },
    async toneTest() {
      await wait(400);
      const quiet = bandDb(1000);
      const playing = beep(w, 1000, 1.2);
      await wait(700);
      const loud = bandDb(1000);
      await playing;
      return heardTone(quiet, loud);
    },
  };
}

// ------------------------------------------------------------------ device facts

/** The screen's refresh rate, by timing animation frames. Rounded to the rates phones actually use. */
export function measureRefreshRate(w) {
  return new Promise((resolve) => {
    if (!w.requestAnimationFrame) return resolve(0);
    const stamps = [];
    const frame = (t) => {
      stamps.push(t);
      if (stamps.length < 40) return w.requestAnimationFrame(frame);
      const gaps = [];
      for (let i = 1; i < stamps.length; i++) gaps.push(stamps[i] - stamps[i - 1]);
      gaps.sort((a, b) => a - b);
      const hz = 1000 / (gaps[Math.floor(gaps.length / 2)] || 16.7);
      const common = [30, 48, 60, 72, 90, 120, 144, 165];
      resolve(common.reduce((best, c) => (Math.abs(c - hz) < Math.abs(best - hz) ? c : best), 60));
    };
    w.requestAnimationFrame(frame);
    w.setTimeout(() => resolve(0), 3000);
  });
}

/** "Pixel 8, Android 15" when the browser will say; otherwise "this phone". */
export async function deviceName(w) {
  try {
    const uad = w.navigator.userAgentData;
    if (uad && uad.getHighEntropyValues) {
      const v = await uad.getHighEntropyValues(["model", "platformVersion"]);
      const model = (v.model || "").trim();
      const os = v.platform === "Android" && v.platformVersion ? "Android " + String(v.platformVersion).split(".")[0] : "";
      if (model) return { model, os, label: model };
    }
  } catch (e) { /* not offered */ }
  return { model: "", os: "", label: "this phone" };
}
