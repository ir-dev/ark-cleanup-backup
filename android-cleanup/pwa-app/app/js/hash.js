/* Content fingerprints for duplicate detection.
 *
 * WebCrypto has no streaming digest, and a phone cannot hold a 2 GB video in memory. So a large
 * file is hashed in 4 MB pieces and the fingerprint is the hash of the piece hashes. Equal bytes
 * always give equal fingerprints, and it stays collision-resistant.
 */

export const SAMPLE = 64 * 1024;
export const CHUNK = 4 * 1024 * 1024;

const subtle = globalThis.crypto.subtle;

function hex(buf) {
  const b = new Uint8Array(buf);
  let s = "";
  for (let i = 0; i < b.length; i++) s += b[i].toString(16).padStart(2, "0");
  return s;
}

/**
 * A cheap first pass: the first and last 64 KB. Files that differ here cannot be duplicates.
 * A file small enough to fit entirely gets a "w:" (whole) key, which is already final.
 */
export async function sampleKey(file) {
  if (file.size <= 2 * SAMPLE) return "w:" + hex(await subtle.digest("SHA-256", await file.arrayBuffer()));
  const head = new Uint8Array(await file.slice(0, SAMPLE).arrayBuffer());
  const tail = new Uint8Array(await file.slice(file.size - SAMPLE).arrayBuffer());
  const both = new Uint8Array(head.length + tail.length);
  both.set(head, 0);
  both.set(tail, head.length);
  return "s:" + hex(await subtle.digest("SHA-256", both));
}

/** The whole file, piece by piece. `check` may throw to stop early; `onBytes` reports progress. */
export async function fullKey(file, check, onBytes) {
  const pieces = [];
  for (let off = 0; off < file.size; off += CHUNK) {
    if (check) check();
    const buf = await file.slice(off, Math.min(file.size, off + CHUNK)).arrayBuffer();
    pieces.push(new Uint8Array(await subtle.digest("SHA-256", buf)));
    if (onBytes) onBytes(buf.byteLength);
  }
  const all = new Uint8Array(pieces.length * 32);
  pieces.forEach((p, i) => all.set(p, i * 32));
  return "f:" + hex(await subtle.digest("SHA-256", all));
}
