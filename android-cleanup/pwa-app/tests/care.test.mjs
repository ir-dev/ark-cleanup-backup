import test from "node:test";
import assert from "node:assert/strict";
import { findDuplicateContacts, maskNumber, levelDb, heardTone, SPEAKER_PROGRAM, SPEAKER_SECONDS, deviceName } from "../app/js/care.js";
import { human, ago, when, plural, compact, esc, hue, dateText } from "../app/js/format.js";

const c = (name, tel, email) => ({ name: name ? [name] : [], tel: tel ? [].concat(tel) : [], email: email ? [].concat(email) : [] });

test("contacts that share a number are one person, whatever the formatting", () => {
  const res = findDuplicateContacts([
    c("Asha", "+91 98400 12345"),
    c("Asha (work)", "098400-12345"),
    c("Ravi", "044 2345 6789"),
    c("Meena", "9840012345"),
  ]);
  assert.equal(res.checked, 4);
  assert.equal(res.groups.length, 1);
  assert.equal(res.groups[0].reason, "Same number or email");
  assert.deepEqual(res.groups[0].members.map((m) => m.name), ["Asha", "Asha (work)", "Meena"]);
});

test("contacts that share an email are one person, ignoring case", () => {
  const res = findDuplicateContacts([c("J Smith", null, "John.Smith@Example.com"), c("John", null, "john.smith@example.com"), c("Other", null, "x@example.com")]);
  assert.equal(res.groups.length, 1);
  assert.deepEqual(res.groups[0].members.map((m) => m.name), ["J Smith", "John"]);
});

test("links chain: A shares a number with B, B shares an email with C", () => {
  const res = findDuplicateContacts([c("A", "9000000001"), c("B", "9000000001", "b@x.com"), c("C", null, "b@x.com")]);
  assert.equal(res.groups.length, 1);
  assert.equal(res.groups[0].members.length, 3);
});

test("the same name with different details is listed separately, as a maybe", () => {
  const res = findDuplicateContacts([c("Priya  Kumar", "9000000001"), c("priya kumar", "9000000002"), c("Solo", "9000000003")]);
  assert.equal(res.groups.length, 1);
  assert.equal(res.groups[0].reason, "Same name, different details");
});

test("the same name is not reported twice when the numbers already matched", () => {
  const res = findDuplicateContacts([c("Sam", "9000000001"), c("Sam", "9000000001")]);
  assert.equal(res.groups.length, 1);
  assert.equal(res.groups[0].reason, "Same number or email");
});

test("short codes and empty entries never link people", () => {
  const res = findDuplicateContacts([c("Bank alerts", "121"), c("Operator", "121"), c("", ""), c("", "")]);
  assert.equal(res.groups.length, 0);
});

test("certain matches come before the maybes, and the result is stable", () => {
  const list = [c("Zed", "9000000009"), c("zed", "9000000008"), c("Amy", "9000000001"), c("Amy 2", "9000000001")];
  const a = findDuplicateContacts(list), b = findDuplicateContacts(list);
  assert.deepEqual(a, b);
  assert.deepEqual(a.groups.map((g) => g.reason), ["Same number or email", "Same name, different details"]);
});

test("nothing to check is not an error", () => {
  assert.deepEqual(findDuplicateContacts([]), { checked: 0, groups: [] });
  assert.deepEqual(findDuplicateContacts(undefined), { checked: 0, groups: [] });
});

test("numbers are masked on screen", () => {
  assert.equal(maskNumber("+91 98400 12345"), "•••• 2345");
  assert.equal(maskNumber("121"), "121");
});

test("loudness and the heard-the-tone verdict", () => {
  assert.equal(levelDb(new Float32Array(100)), -100);
  assert.ok(Math.abs(levelDb(new Float32Array(100).fill(1)) - 0) < 1e-9);
  assert.ok(Math.abs(levelDb(new Float32Array(100).fill(0.1)) + 20) < 1e-6);
  assert.deepEqual(heardTone(-80, -45), { heard: true, gain: 35 });
  assert.deepEqual(heardTone(-60, -55), { heard: false, gain: 5 });
});

test("the speaker programme stays in the low range and adds up to its stated length", () => {
  assert.equal(SPEAKER_SECONDS, SPEAKER_PROGRAM.reduce((a, s) => a + s[0], 0));
  assert.ok(SPEAKER_SECONDS >= 20 && SPEAKER_SECONDS <= 60);
  for (const [secs, from, to] of SPEAKER_PROGRAM) { assert.ok(secs > 0); assert.ok(from >= 80 && from <= 1000 && to >= 80 && to <= 1000, "tones stay between 80 and 1000 Hz"); }
});

test("the phone is named when the browser says what it is", async () => {
  const pixel = { navigator: { userAgentData: { getHighEntropyValues: async () => ({ model: "Pixel 8", platform: "Android", platformVersion: "15.0.0" }) } } };
  assert.deepEqual(await deviceName(pixel), { model: "Pixel 8", os: "Android 15", label: "Pixel 8" });
  assert.equal((await deviceName({ navigator: {} })).label, "this phone");
  assert.equal((await deviceName({ navigator: { userAgentData: { getHighEntropyValues: async () => ({ model: "" }) } } })).label, "this phone");
});

test("sizes, ages and counts read naturally", () => {
  assert.equal(human(0), "0 B");
  assert.equal(human(1023), "1023 B");
  assert.equal(human(1536), "1.5 KB");
  assert.equal(human(5 * 1024 * 1024), "5 MB");
  assert.equal(human(123.4 * 1024 * 1024 * 1024), "123 GB");
  assert.equal(ago(0), "from today");
  assert.equal(ago(1), "from yesterday");
  assert.equal(ago(12), "12 days old");
  assert.equal(ago(35), "1 month old");
  assert.equal(ago(200), "7 months old");
  assert.equal(ago(365), "1 year old");
  assert.equal(ago(800), "2.2 years old");
  assert.equal(plural(1, "item"), "1 item");
  assert.equal(plural(1234, "file"), "1,234 files");
  assert.equal(compact(950), "950");
  assert.equal(compact(1250), "1.3k");
  assert.equal(compact(48200), "48k");
  assert.equal(when(1000, 1000 + 3 * 86400000), "3 days ago");
  assert.equal(when(1000, 1000 + 30000), "just now");
  assert.equal(esc('<a href="x">&</a>'), "&lt;a href=&quot;x&quot;&gt;&amp;&lt;/a&gt;");
  assert.match(dateText(Date.UTC(2026, 10, 11, 12)), /^2026-11-1[12]$/);
});

test("app avatars get different colours", () => {
  const names = ["WhatsApp", "Downloads", "Telegram", "Instagram", "Camera", "Screenshots"];
  const hues = names.map(hue);
  for (const h of hues) assert.ok(h >= 0 && h < 360);
  assert.ok(new Set(hues.map((h) => Math.floor(h / 30))).size >= 4, "spread over the colour wheel: " + hues.join(", "));
  assert.equal(hue("WhatsApp"), hue("WhatsApp"));
});
