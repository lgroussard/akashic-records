// Lowers the circumflex of â ê î ô û (and the combining U+0302) in a TrueType font, in place.
//
// Why: Cormorant Garamond (Poésie, « Encre de nuit ») draws its circumflex as a tall, hairline chevron set high
// above the x-height (bottom 77 units over « u » at 1000 UPM); at title size on the phone « Août » reads as a
// circumflex floating apart from its letter. Lowering it by [dy] units keeps the design and closes the gap (65: the
// chevron then stops 10-20 units over the x-height; its hairline tips just clear the letter).
// Every glyph outline is untouched otherwise: the accent is a contour of its own in these simple glyphs, and since
// TrueType stores points as deltas, moving the whole last contour only changes the delta of its first point (plus
// the glyph's yMax). Nothing changes size, so loca and the other tables stay as they are. The table checksum and
// head.checkSumAdjustment are recomputed.
//
// Usage: node lower-circumflex.js <font.ttf> [dy=65]      (run once per file: it refuses a file already patched)
// OFL 1.1 allows modified versions; Cormorant has no Reserved Font Name.
const fs = require('fs');
const file = process.argv[2];
const dy = +(process.argv[3] || 65);
const b = fs.readFileSync(file);
const tables = {};
const numTables = b.readUInt16BE(4);
for (let i = 0; i < numTables; i++) {
  const o = 12 + 16 * i;
  tables[b.toString('ascii', o, o + 4)] = { rec: o, off: b.readUInt32BE(o + 8), len: b.readUInt32BE(o + 12) };
}
const longLoca = b.readInt16BE(tables.head.off + 50) !== 0;
const loca = (i) => (longLoca ? b.readUInt32BE(tables.loca.off + 4 * i) : 2 * b.readUInt16BE(tables.loca.off + 2 * i));

function glyphOf(cp) {
  const c = tables.cmap.off;
  const n = b.readUInt16BE(c + 2);
  for (let i = 0; i < n; i++) {
    const pid = b.readUInt16BE(c + 4 + 8 * i), eid = b.readUInt16BE(c + 6 + 8 * i), off = c + b.readUInt32BE(c + 8 + 8 * i);
    if (pid !== 3 || eid !== 1 || b.readUInt16BE(off) !== 4) continue;
    const segX2 = b.readUInt16BE(off + 6), ends = off + 14, starts = ends + segX2 + 2, deltas = starts + segX2, ros = deltas + segX2;
    for (let s = 0; s < segX2 / 2; s++) {
      if (cp > b.readUInt16BE(ends + 2 * s)) continue;
      const start = b.readUInt16BE(starts + 2 * s);
      if (cp < start) return 0;
      const d = b.readInt16BE(deltas + 2 * s), ro = b.readUInt16BE(ros + 2 * s);
      if (ro === 0) return (cp + d) & 0xffff;
      const g = b.readUInt16BE(ros + 2 * s + ro + 2 * (cp - start));
      return g ? (g + d) & 0xffff : 0;
    }
  }
  return 0;
}

function lower(gid, label) {
  const s = tables.glyf.off + loca(gid);
  const nc = b.readInt16BE(s);
  if (nc <= 0) throw new Error(`${label}: not a simple glyph`);
  const ends = []; for (let i = 0; i < nc; i++) ends.push(b.readUInt16BE(s + 10 + 2 * i));
  const np = ends[nc - 1] + 1;
  let o = s + 10 + 2 * nc; o += 2 + b.readUInt16BE(o);
  const flags = []; const flagAt = [];
  while (flags.length < np) { const at = o; const f = b[o++]; flags.push(f); flagAt.push(at); if (f & 8) { let r = b[o++]; while (r--) { flags.push(f); flagAt.push(at); } } }
  for (const f of flags) { if (f & 2) o += 1; else if (!(f & 16)) o += 2; } // x coordinates
  // y coordinates: absolute values, and where each point's delta is stored.
  const ys = []; const yAt = []; let v = 0;
  for (const f of flags) {
    yAt.push(o);
    if (f & 4) { const d = b[o++]; v += (f & 32) ? d : -d; } else if (!(f & 32)) { v += b.readInt16BE(o); o += 2; }
    ys.push(v);
  }
  const first = nc === 1 ? 0 : ends[nc - 2] + 1; // the accent: the last contour
  const accentMin = Math.min(...ys.slice(first));
  if (accentMin < 430) throw new Error(`${label}: last contour starts at y=${accentMin}, already lowered or not an accent`);
  const f = flags[first];
  if (f & 4) {
    // One byte and a sign flag: patchable while the delta keeps its sign and the flag is not shared by a repeat run.
    const d = (f & 32) ? b[yAt[first]] : -b[yAt[first]];
    const nd = d - dy;
    if (nd < 0 || nd > 255 || (f & 8) || (first > 0 && flagAt[first] === flagAt[first - 1])) throw new Error(`${label}: short delta ${d}, cannot patch in place`);
    b[yAt[first]] = nd;
  } else if (!(f & 32)) {
    b.writeInt16BE(b.readInt16BE(yAt[first]) - dy, yAt[first]);
  } else throw new Error(`${label}: zero delta, cannot patch in place`);
  // The point after the contour (none: it is the last one) needs no change; yMax follows the new top.
  const top = Math.max(...ys.slice(0, first), ...ys.slice(first).map((y) => y - dy));
  b.writeInt16BE(top, s + 8);
  console.log(`${label} (glyph ${gid}): accent ${accentMin}..${Math.max(...ys.slice(first))} -> ${accentMin - dy}..${Math.max(...ys.slice(first)) - dy}`);
}

for (const [cp, label] of [[0xe2, 'â'], [0xea, 'ê'], [0xee, 'î'], [0xf4, 'ô'], [0xfb, 'û'], [0x302, 'U+0302']]) {
  const g = glyphOf(cp);
  if (!g) { console.log(`${label}: not in the font, skipped`); continue; }
  lower(g, label);
}

// Checksums: the glyf table's, then the whole file's (head.checkSumAdjustment = 0xB1B0AFBA - sum).
function sum(off, len) { let t = 0; for (let i = 0; i < len; i += 4) t = (t + (i + 4 <= len ? b.readUInt32BE(off + i) : Buffer.concat([b.subarray(off + i, off + len), Buffer.alloc(4)]).readUInt32BE(0))) >>> 0; return t; }
b.writeUInt32BE(sum(tables.glyf.off, tables.glyf.len), tables.glyf.rec + 4);
b.writeUInt32BE(0, tables.head.off + 8);
b.writeUInt32BE(sum(tables.head.off, tables.head.len), tables.head.rec + 4);
b.writeUInt32BE((0xb1b0afba - sum(0, b.length)) >>> 0, tables.head.off + 8);
fs.writeFileSync(file, b);
