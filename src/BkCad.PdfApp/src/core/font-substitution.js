/**
 * How PDF.js draws a font the file does not embed: it tries the `local(...)` faces in
 * `systemFontInfo.src` in order, then a bundled font's `url(...)`, then the browser's generic
 * family (`sans-serif`, `serif`, ...). The notice names the face that actually matches.
 */

const BUNDLED_FONTS = {
  'LiberationSans-Regular.ttf': 'Liberation Sans',
  'LiberationSans-Bold.ttf': 'Liberation Sans Bold',
  'LiberationSans-Italic.ttf': 'Liberation Sans Italic',
  'LiberationSans-BoldItalic.ttf': 'Liberation Sans Bold Italic',
  'NotoSansSC-Regular.ttf': 'Noto Sans SC',
};

const GENERIC_FAMILIES = new Set([
  'serif',
  'sans-serif',
  'monospace',
  'cursive',
  'fantasy',
  'system-ui',
  'ui-serif',
  'ui-sans-serif',
  'ui-monospace',
  'ui-rounded',
]);

// The same matching PDF.js uses: no subset prefix, `_`/`,` read as `-`, spaces dropped.
export function fontKey(name) {
  return String(name || '')
    .replace(/^[A-Z]{6}\+/, '')
    .replace(/[,_]/g, '-')
    .replace(/\s+/g, '')
    .toLowerCase();
}

// PDF's standard 14 fonts plus the names PDF.js maps onto them (Arial, TimesNewRoman, ...).
// Every reader supplies these itself, so a file that leaves them unembedded needs no notice.
const STANDARD_FONT_KEYS = new Set(
  [
    'Times-Roman', 'Times-Bold', 'Times-Italic', 'Times-BoldItalic',
    'Helvetica', 'Helvetica-Bold', 'Helvetica-Oblique', 'Helvetica-BoldOblique',
    'Helvetica-Italic', 'Helvetica-BoldItalic', 'HelveticaLTStd-Bold',
    'Courier', 'Courier-Bold', 'Courier-Oblique', 'Courier-BoldOblique',
    'Courier-Italic', 'Courier-BoldItalic',
    'Symbol', 'Symbol-Bold', 'Symbol-Italic', 'Symbol-BoldItalic',
    'ZapfDingbats',
    'Arial', 'Arial-Bold', 'Arial-Italic', 'Arial-BoldItalic',
    'ArialMT', 'Arial-BoldMT', 'Arial-ItalicMT', 'Arial-BoldItalicMT',
    'Arial-BoldMT-Bold', 'Arial-ItalicMT-Italic', 'Arial-BoldItalicMT-BoldItalic',
    'ArialNarrow', 'ArialNarrow-Bold', 'ArialNarrow-Italic', 'ArialNarrow-BoldItalic',
    'ArialBlack', 'ArialBlack-Bold', 'ArialBlack-Italic', 'ArialBlack-BoldItalic',
    'Arial-Black', 'Arial-Black-Bold', 'Arial-Black-Italic', 'Arial-Black-BoldItalic',
    'ArialUnicodeMS', 'ArialUnicodeMS-Bold', 'ArialUnicodeMS-Italic', 'ArialUnicodeMS-BoldItalic',
    'CourierNew', 'CourierNew-Bold', 'CourierNew-Italic', 'CourierNew-BoldItalic',
    'CourierNewPSMT', 'CourierNewPS-BoldMT', 'CourierNewPS-ItalicMT', 'CourierNewPS-BoldItalicMT',
    'TimesNewRoman', 'TimesNewRoman-Bold', 'TimesNewRoman-Italic', 'TimesNewRoman-BoldItalic',
    'TimesNewRomanPS', 'TimesNewRomanPS-Bold', 'TimesNewRomanPS-Italic', 'TimesNewRomanPS-BoldItalic',
    'TimesNewRomanPSMT', 'TimesNewRomanPSMT-Bold', 'TimesNewRomanPSMT-Italic',
    'TimesNewRomanPSMT-BoldItalic', 'TimesNewRomanPS-BoldMT', 'TimesNewRomanPS-BoldItalicMT',
    'TimesNewRomanPS-ItalicMT',
  ].map(fontKey),
);

export function isStandardFont(name) {
  return STANDARD_FONT_KEYS.has(fontKey(name));
}

export function localFontSources(src) {
  const sources = [];
  for (const match of String(src || '').matchAll(/local\(([^)]*)\)/g)) {
    const inner = match[1].trim();
    const name = inner.replace(/^(["'])(.+)\1$/, '$2');
    if (name) sources.push({ token: `local(${inner})`, name });
  }
  return sources;
}

export function bundledFontName(src) {
  const urls = [...String(src || '').matchAll(/url\(([^)]+)\)/g)];
  if (!urls.length) return null;
  const raw = urls.at(-1)[1].trim().replace(/^(["'])(.+)\1$/, '$2');
  let file = raw.split(/[\\/]/).pop() || '';
  try {
    file = decodeURIComponent(file);
  } catch {
    // Keep the raw file name if the URL carried malformed escapes.
  }
  return BUNDLED_FONTS[file] || file.replace(/\.[^.]+$/, '') || null;
}

export function genericFallback(css) {
  const last = String(css || '')
    .split(',')
    .at(-1)
    ?.trim()
    .replace(/^(["'])(.+)\1$/, '$2');
  return GENERIC_FAMILIES.has(last) ? last : null;
}

export function fontInfoByKey(commonObjs) {
  const infos = new Map();
  for (const [, data] of commonObjs || []) {
    const info = data?.systemFontInfo;
    if (!info) continue;
    for (const candidate of [data.name, info.baseFontName]) {
      const key = fontKey(candidate);
      if (key && !infos.has(key)) infos.set(key, info);
    }
  }
  return infos;
}

/** The PDF.js font object for a PDF font: its BaseFont, then its FontDescriptor name. */
export function findFontInfo(infos, names) {
  for (const name of names) {
    const info = infos.get(fontKey(name));
    if (info) return info;
  }
  return null;
}

const availability = new Map();
let probeCounter = 0;

export function localFontAvailable(token) {
  if (!availability.has(token)) {
    availability.set(
      token,
      (async () => {
        if (typeof FontFace !== 'function') return false;
        const face = new FontFace(`bkcad-font-probe-${++probeCounter}`, token);
        try {
          await face.load();
          return true;
        } catch {
          return false;
        }
      })(),
    );
  }
  return availability.get(token);
}

/** `{ kind: 'local' | 'bundled' | 'generic', name }` for what PDF.js falls back to, or null. */
export async function resolveFontSubstitution(info, available = localFontAvailable) {
  if (!info) return null;
  for (const source of localFontSources(info.src)) {
    if (await available(source.token)) return { kind: 'local', name: source.name };
  }
  const bundled = bundledFontName(info.src);
  if (bundled) return { kind: 'bundled', name: bundled };
  const generic = genericFallback(info.css);
  if (generic) return { kind: 'generic', name: generic };
  return null;
}
