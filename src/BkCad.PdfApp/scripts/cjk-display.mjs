/**
 * Builds vendor/cjk-display/NotoSansSC-Regular.ttf, the face PDF.js uses to draw text whose
 * PDF asks for an unembedded Chinese, Japanese or Korean standard font (SimSun, 宋体, STSong,
 * MSung, ...) when the reader's machine has none of the named local fonts.
 *
 * The glyphs come from the slices the app already ships in public/fonts/cjk (Noto Sans CJK
 * Sans2.004, wght=400), assembled by the same TrueType writer that embeds them in exports.
 * The character set covers ASCII, Latin-1, punctuation, symbols, kana, the GBK zone and the
 * Big5 zone (simplified and traditional Chinese). Bold text is synthesized by the browser
 * from this single face.
 *
 * Run from the repository root with: node scripts/cjk-display.mjs
 */
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { trueType } from '../src/core/cjk-fonts.js';

const ROOT = fileURLToPath(new URL('..', import.meta.url));
const SLICES = `${ROOT}public/fonts/cjk`;
export const DISPLAY_FONT_PATH = `${ROOT}vendor/cjk-display/NotoSansSC-Regular.ttf`;

const REGIONS = ['sc', 'tc', 'jp', 'kr'];
const UNICODE_RANGES = [
  [0xa0, 0xff],
  [0x100, 0x17f],
  [0x2000, 0x206f],
  [0x2070, 0x209f],
  [0x20a0, 0x20cf],
  [0x2100, 0x214f],
  [0x2150, 0x218f],
  [0x2190, 0x21ff],
  [0x2200, 0x22ff],
  [0x2460, 0x24ff],
  [0x2500, 0x257f],
  [0x25a0, 0x25ff],
  [0x2600, 0x26ff],
  [0x3000, 0x303f],
  [0x3040, 0x30ff],
  [0x3100, 0x312f],
  [0x3130, 0x318f],
  [0x3200, 0x33ff],
  [0xfe10, 0xfe1f],
  [0xfe30, 0xfe4f],
  [0xff00, 0xffef],
];

export function buildDisplayCharset() {
  const cps = new Set();
  for (let i = 0x20; i <= 0x7e; i++) cps.add(i);
  const decoders = { gbk: new TextDecoder('gbk', { fatal: true }), big5: new TextDecoder('big5', { fatal: true }) };
  const decode = (encoding, lead, trail) => {
    try {
      const s = decoders[encoding].decode(Uint8Array.of(lead, trail));
      if (s.length === 1 && s !== '\ufffd') cps.add(s.codePointAt(0));
    } catch {
      // Unassigned double-byte code.
    }
  };
  // GBK (GB2312 and its extensions) and the Big5 zone (traditional Chinese).
  for (let lead = 0xa1; lead <= 0xf7; lead++) for (let trail = 0xa1; trail <= 0xfe; trail++) decode('gbk', lead, trail);
  const big5Trails = [];
  for (let trail = 0x40; trail <= 0x7e; trail++) big5Trails.push(trail);
  for (let trail = 0xa1; trail <= 0xfe; trail++) big5Trails.push(trail);
  for (let lead = 0xa1; lead <= 0xf9; lead++) for (const trail of big5Trails) decode('big5', lead, trail);
  for (const [a, b] of UNICODE_RANGES) for (let cp = a; cp <= b; cp++) cps.add(cp);
  return cps;
}

function parseIndex(buf) {
  const bytes = new Uint8Array(buf);
  let at = 0;
  const leb = () => {
    let value = 0,
      shift = 0,
      byte;
    do {
      byte = bytes[at++];
      value += (byte & 0x7f) * 2 ** shift;
      shift += 7;
    } while (byte & 0x80);
    return value;
  };
  const ranges = [];
  let end = 0;
  for (let n = leb(); n > 0; n--) {
    const start = end + leb(),
      length = leb();
    ranges.push([start, length]);
    end = start + length;
  }
  const view = new DataView(buf.buffer, buf.byteOffset + at);
  const slices = new Map();
  let i = 0;
  for (const [start, length] of ranges) for (let cp = start; cp < start + length; cp++) slices.set(cp, view.getUint16(2 * i++));
  return slices;
}

function parseSlice(buf) {
  const view = new DataView(buf.buffer, buf.byteOffset, buf.byteLength);
  const count = view.getUint16(0);
  const glyphs = [];
  let data = 2 + count * 6;
  for (let i = 0; i < count; i++) {
    const at = 2 + i * 6,
      length = view.getUint16(at + 4);
    glyphs.push({
      advance: view.getUint16(at),
      bearing: view.getInt16(at + 2),
      data: new Uint8Array(buf.buffer, buf.byteOffset + data, length),
    });
    data += length;
  }
  const maps = new Map();
  for (const region of REGIONS) {
    const map = new Map();
    const entries = view.getUint16(data);
    data += 2;
    for (let k = 0; k < entries; k++, data += 6) map.set(view.getUint32(data), view.getUint16(data + 4));
    maps.set(region, map);
  }
  return { glyphs, maps };
}

/** The display face as a TrueType file, built from the Simplified Chinese slices. */
export function buildDisplayFont() {
  const meta = JSON.parse(readFileSync(`${SLICES}/meta.json`, 'utf8'));
  const tables = Object.fromEntries(
    Object.entries(meta.weights.regular).map(([tag, base64]) => [tag, Uint8Array.from(Buffer.from(base64, 'base64'))]),
  );
  const index = parseIndex(readFileSync(`${SLICES}/sc.bin`));
  const sliceCache = new Map();
  const glyphs = [];
  const keys = new Map();
  const characters = new Map();
  for (const cp of [...buildDisplayCharset()].filter((c) => c > 31).sort((a, b) => a - b)) {
    const number = index.get(cp);
    if (number === undefined || number >= meta.slices) continue;
    if (!sliceCache.has(number)) sliceCache.set(number, parseSlice(readFileSync(`${SLICES}/regular/${number}.bin`)));
    const slice = sliceCache.get(number);
    const gi = slice.maps.get('sc').get(cp);
    if (gi === undefined) continue;
    const key = `${number}:${gi}`;
    if (!keys.has(key)) {
      glyphs.push(slice.glyphs[gi]);
      keys.set(key, glyphs.length);
    }
    characters.set(cp, keys.get(key));
  }
  return trueType({
    tables,
    glyphs,
    characters,
    names: { 1: 'Noto Sans SC', 2: 'Regular', 4: 'Noto Sans SC', 6: 'NotoSansSC-Regular' },
  });
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const font = buildDisplayFont();
  mkdirSync(`${ROOT}vendor/cjk-display`, { recursive: true });
  writeFileSync(DISPLAY_FONT_PATH, font);
  console.log(`wrote ${DISPLAY_FONT_PATH} (${font.length} bytes)`);
}
