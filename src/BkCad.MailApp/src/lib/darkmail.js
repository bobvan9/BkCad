/**
 * Dark-theme rendering for HTML mail.
 *
 * Mail is written for a white page: an uncoloured message inherits black ink
 * on white, and a designed one paints its own backgrounds and text. In dark
 * mode the frame supplies a dark canvas instead, so the sender's colours are
 * mapped onto it:
 *
 *  - near-white, neutral backgrounds become the workspace's dark surface;
 *  - dark text becomes light, keeping its hue and its place in the hierarchy;
 *  - anything the sender painted a real colour keeps both its background and
 *    the text drawn on it -- the design stays as it was drawn;
 *  - images, and backgrounds that carry an image or gradient, are left alone.
 *
 * The result is still plain markup for the sandboxed frame: no scripts, and
 * nothing here touches the network or the DOM the app lives in.
 */

const SURFACE = '#1e1f20';

// CSS named colours a mail body realistically uses. The full table is not
// needed: anything unknown is left as it was.
const NAMED = {
  transparent: [0, 0, 0, 0],
  black: [0, 0, 0], white: [255, 255, 255],
  red: [255, 0, 0], green: [0, 128, 0], blue: [0, 0, 255],
  yellow: [255, 255, 0], gray: [128, 128, 128], grey: [128, 128, 128],
  silver: [192, 192, 192], maroon: [128, 0, 0], navy: [0, 0, 128],
  olive: [128, 128, 0], lime: [0, 255, 0], aqua: [0, 255, 255],
  teal: [0, 128, 128], fuchsia: [255, 0, 255], purple: [128, 0, 128],
  orange: [255, 165, 0], pink: [255, 192, 203], brown: [165, 42, 42],
  gold: [255, 215, 0], ivory: [255, 255, 240], beige: [245, 245, 220],
};

const clamp = (value, low, high) => Math.min(high, Math.max(low, value));

const hslToRgb = (h, s, l) => {
  if (s === 0) {
    const value = Math.round(l * 255);
    return { r: value, g: value, b: value };
  }
  const hue = (((h % 360) + 360) % 360) / 360;
  const q = l < 0.5 ? l * (1 + s) : l + s - l * s;
  const p = 2 * l - q;
  const channel = (t) => {
    let x = t;
    if (x < 0) x += 1;
    if (x > 1) x -= 1;
    if (x < 1 / 6) return p + (q - p) * 6 * x;
    if (x < 1 / 2) return q;
    if (x < 2 / 3) return p + (q - p) * (2 / 3 - x) * 6;
    return p;
  };
  return {
    r: Math.round(channel(hue + 1 / 3) * 255),
    g: Math.round(channel(hue) * 255),
    b: Math.round(channel(hue - 1 / 3) * 255),
  };
};

const rgbToHsl = ({ r, g, b }) => {
  const rn = r / 255;
  const gn = g / 255;
  const bn = b / 255;
  const max = Math.max(rn, gn, bn);
  const min = Math.min(rn, gn, bn);
  const l = (max + min) / 2;
  const d = max - min;
  if (d === 0) return { h: 0, s: 0, l };
  const s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
  let h;
  if (max === rn) h = (gn - bn) / d + (gn < bn ? 6 : 0);
  else if (max === gn) h = (bn - rn) / d + 2;
  else h = (rn - gn) / d + 4;
  return { h: h * 60, s, l };
};

const alphaOf = (part) => {
  if (part == null || part === '') return 1;
  const value = part.endsWith('%')
    ? Number.parseFloat(part) / 100
    : Number.parseFloat(part);
  return Number.isFinite(value) ? clamp(value, 0, 1) : null;
};

/** Parses a CSS colour into `{ r, g, b, a }`, or null when it is not one. */
const parseColor = (raw) => {
  const text = String(raw ?? '').trim().toLowerCase();
  if (!text) return null;
  if (/^[a-z]+$/.test(text)) {
    const named = NAMED[text];
    return named ? { r: named[0], g: named[1], b: named[2], a: named[3] ?? 1 } : null;
  }
  if (text.startsWith('#')) {
    const hex = text.slice(1);
    if (![3, 4, 6, 8].includes(hex.length) || !/^[0-9a-f]+$/.test(hex)) return null;
    const size = hex.length <= 4 ? 1 : 2;
    const parts = [];
    for (let i = 0; i < hex.length; i += size) {
      const piece = hex.slice(i, i + size);
      parts.push(Number.parseInt(size === 1 ? piece + piece : piece, 16));
    }
    return {
      r: parts[0], g: parts[1], b: parts[2],
      a: parts.length === 4 ? parts[3] / 255 : 1,
    };
  }
  const fn = /^(rgba?|hsla?)\(([^)]*)\)$/.exec(text);
  if (!fn) return null;
  const body = fn[2].trim();
  const [main, slash] = body.split('/').map((part) => part.trim());
  const parts = main.split(/[\s,]+/).filter(Boolean);
  if (parts.length < 3) return null;
  const alpha = alphaOf(slash ?? parts[3]);
  if (alpha == null) return null;
  if (fn[1].startsWith('rgb')) {
    const channel = (part) => {
      const value = part.endsWith('%')
        ? Number.parseFloat(part) * 2.55
        : Number.parseFloat(part);
      return Number.isFinite(value) ? clamp(Math.round(value), 0, 255) : null;
    };
    const [r, g, b] = parts.slice(0, 3).map(channel);
    if (r == null || g == null || b == null) return null;
    return { r, g, b, a: alpha };
  }
  if (!parts[1].endsWith('%') || !parts[2].endsWith('%')) return null;
  const h = Number.parseFloat(parts[0]);
  const s = Number.parseFloat(parts[1]) / 100;
  const l = Number.parseFloat(parts[2]) / 100;
  if (![h, s, l].every(Number.isFinite)) return null;
  return { ...hslToRgb(h, clamp(s, 0, 1), clamp(l, 0, 1)), a: alpha };
};

const linear = (channel) => {
  const value = channel / 255;
  return value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
};

const luminance = ({ r, g, b }) => 0.2126 * linear(r) + 0.7152 * linear(g) + 0.0722 * linear(b);
const chroma = ({ r, g, b }) => (Math.max(r, g, b) - Math.min(r, g, b)) / 255;

// A surface that reads as white (or a light neutral grey) on a white page.
const isLightNeutral = (color) =>
  color.a > 0 && luminance(color) >= 0.55 && chroma(color) <= 0.10;

// Ink dark enough to vanish on the dark surface.
const isDarkInk = (color) => color.a > 0 && luminance(color) < 0.22;

const channelHex = (value) => clamp(Math.round(value), 0, 255).toString(16).padStart(2, '0');

const cssColor = ({ r, g, b, a = 1 }) => {
  if (a >= 1) return `#${channelHex(r)}${channelHex(g)}${channelHex(b)}`;
  const alpha = Math.round(a * 1000) / 1000;
  return `rgba(${Math.round(r)}, ${Math.round(g)}, ${Math.round(b)}, ${alpha})`;
};

// Dark ink becomes light, darker ink a little brighter still, so headings and
// body copy keep their order. Neutrals land on the ink token; hued colours keep
// their hue and saturation and only change lightness.
const lighten = (color) => {
  if (!isDarkInk(color)) return null;
  const { h, s, l } = rgbToHsl(color);
  const nextL = clamp(0.89 - 0.30 * l, 0.62, 0.89);
  const rgb = chroma(color) <= 0.07
    ? hslToRgb(h, 0, nextL)
    : hslToRgb(h, s, Math.min(0.84, nextL));
  return { ...rgb, a: color.a };
};

const splitImportant = (value) => {
  const text = String(value ?? '').trim();
  const match = /\s*!\s*important\s*$/i.exec(text);
  return match ? [text.slice(0, match.index).trim(), true] : [text, false];
};

const withImportant = (value, important) => (important ? `${value} !important` : value);

/** A `color` value as it should read on the dark canvas, or null if it is fine. */
const adaptInk = (value) => {
  const [core, important] = splitImportant(value);
  const color = parseColor(core);
  if (!color) return null;
  const next = lighten(color);
  return next ? withImportant(cssColor(next), important) : null;
};

const IMAGE_BG = /url\s*\(|gradient\s*\(|image-set\s*\(/i;

/**
 * A background value: rewritten when it is a light neutral surface, and
 * reported as painted when it is a colour (or image) that must stay as sent.
 */
const adaptBackdrop = (value) => {
  const [core, important] = splitImportant(value);
  if (!core) return { tone: null, value: null };
  if (IMAGE_BG.test(core)) return { tone: 'painted', value: null };
  const solid = parseColor(core);
  if (solid) {
    if (solid.a === 0) return { tone: null, value: null };
    if (isLightNeutral(solid)) return { tone: 'canvas', value: withImportant(SURFACE, important) };
    return { tone: 'painted', value: null };
  }
  // The `background` shorthand can carry a colour among other tokens, e.g.
  // "#fff no-repeat center". It is only rewritten when the colour is found;
  // a shorthand that paints a real colour keeps its whole value.
  const tokens = splitTokens(core);
  let tone = null;
  let changed = false;
  const next = tokens.map((token) => {
    const color = parseColor(token);
    if (!color || color.a === 0) return token;
    if (isLightNeutral(color)) {
      changed = true;
      tone = 'canvas';
      return SURFACE;
    }
    tone = 'painted';
    return token;
  });
  if (tone === 'painted') return { tone: 'painted', value: null };
  if (!changed) return { tone: null, value: null };
  return { tone: 'canvas', value: withImportant(next.join(' '), important) };
};

// Splits `background` shorthand on top-level whitespace; colour functions such
// as rgb(0, 0, 0) stay one token.
const splitTokens = (text) => {
  const tokens = [];
  let depth = 0;
  let current = '';
  for (const ch of text) {
    if (ch === '(') depth++;
    else if (ch === ')') depth = Math.max(0, depth - 1);
    if (depth === 0 && /\s/.test(ch)) {
      if (current) tokens.push(current);
      current = '';
      continue;
    }
    current += ch;
  }
  if (current) tokens.push(current);
  return tokens;
};

// Splits declarations on top-level semicolons; `url(data:...;base64,...)` and
// quoted strings stay whole.
const splitDeclarations = (text) => {
  const parts = [];
  let depth = 0;
  let quote = '';
  let start = 0;
  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (quote) {
      if (ch === quote) quote = '';
      continue;
    }
    if (ch === '"' || ch === "'") { quote = ch; continue; }
    if (ch === '(') depth++;
    else if (ch === ')') depth = Math.max(0, depth - 1);
    else if (ch === ';' && depth === 0) {
      parts.push(text.slice(start, i));
      start = i + 1;
    }
  }
  parts.push(text.slice(start));
  return parts;
};

const parseDecl = (raw) => {
  const colon = raw.indexOf(':');
  if (colon < 0) return null;
  const prop = raw.slice(0, colon).trim().toLowerCase();
  const value = raw.slice(colon + 1).trim();
  if (!prop || !value) return null;
  return { prop, value, raw: raw.trim() };
};

const adaptElement = (el, inheritedPainted) => {
  const styleText = el.getAttribute('style');
  const decls = styleText ? splitDeclarations(styleText).map(parseDecl) : [];
  let tone = null;

  const bgAttr = el.getAttribute('bgcolor');
  if (bgAttr) {
    const color = parseColor(bgAttr);
    if (color && color.a > 0) {
      if (isLightNeutral(color)) {
        el.setAttribute('bgcolor', SURFACE);
        tone = 'canvas';
      } else {
        tone = 'painted';
      }
    }
  }

  let styleChanged = false;
  for (const decl of decls) {
    if (!decl || (decl.prop !== 'background'
      && decl.prop !== 'background-color'
      && decl.prop !== 'background-image')) continue;
    const result = adaptBackdrop(decl.value);
    if (result.tone) tone = result.tone;
    if (result.value != null) {
      decl.value = result.value;
      decl.raw = `${decl.prop}: ${result.value}`;
      styleChanged = true;
    }
  }

  let painted = inheritedPainted;
  if (tone === 'painted') painted = true;
  else if (tone === 'canvas') painted = false;

  if (!painted) {
    for (const decl of decls) {
      if (!decl || decl.prop !== 'color') continue;
      const next = adaptInk(decl.value);
      if (next != null) {
        decl.value = next;
        decl.raw = `${decl.prop}: ${next}`;
        styleChanged = true;
      }
    }
    if (el.tagName === 'FONT' && el.hasAttribute('color')) {
      const next = adaptInk(el.getAttribute('color'));
      if (next != null) el.setAttribute('color', next);
    }
  }

  if (styleChanged) {
    el.setAttribute('style', decls.filter(Boolean).map((decl) => decl.raw).join('; '));
  }
  return painted;
};

// Style sheets cannot be walked with an element context, so declarations are
// adapted as they would read on the dark canvas. Shorthands carrying images
// and coloured backgrounds are left alone.
const adaptCss = (css) => String(css ?? '')
  .replace(/(^|[;{}])(\s*)(background(?:-color)?)(\s*:\s*)([^;{}]+)/gi,
    (match, lead, gap, prop, colon, value) => {
      const result = adaptBackdrop(value);
      return result.value == null ? match : `${lead}${gap}${prop}${colon}${result.value}`;
    })
  .replace(/(^|[;{}])(\s*)color(\s*:\s*)([^;{}]+)/gi,
    (match, lead, gap, colon, value) => {
      const next = adaptInk(value);
      return next == null ? match : `${lead}${gap}color${colon}${next}`;
    });

/**
 * adaptHtmlForDark(html)
 *
 * Rewrites sanitized message markup for the dark canvas. Idempotent enough for
 * a frame rebuild: the values it produces are already dark-canvas values.
 */
export function adaptHtmlForDark(html) {
  if (html == null || html === '') return html ?? '';
  const doc = new DOMParser().parseFromString(String(html), 'text/html');
  const body = doc.body;
  if (!body) return String(html);
  for (const style of body.querySelectorAll('style')) {
    style.textContent = adaptCss(style.textContent || '');
  }
  const walk = (root, painted) => {
    for (const el of root.children) {
      walk(el, adaptElement(el, painted));
    }
  };
  walk(body, false);
  return body.innerHTML;
}

/**
 * stripUnpaintedDarkInk(html)
 *
 * Drops sender-specified dark ink that would disappear on a dark compose
 * surface, unless the sender painted a background under it. Quoted mail
 * inherits the composer's text colour: keeping an inline black would show
 * black on the dark editor, while rewriting it to a light colour would send
 * that light colour to recipients reading on a white page. Where an unpainted
 * ancestor supplied the ink for a later painted block, the declaration moves
 * onto that block so its design still stands.
 */
export function stripUnpaintedDarkInk(html) {
  if (html == null || html === '') return html ?? '';
  const doc = new DOMParser().parseFromString(String(html), 'text/html');
  const body = doc.body;
  if (!body) return String(html);

  const paints = (value) => {
    if (IMAGE_BG.test(value)) return true;
    const color = parseColor(value);
    if (color) return color.a > 0;
    return !/^transparent$/i.test(String(value ?? '').trim());
  };

  const walk = (root, inheritedPainted, inheritedColor, inheritedRetained) => {
    for (const el of root.children) {
      const styleText = el.getAttribute('style');
      const decls = styleText ? splitDeclarations(styleText).map(parseDecl).filter(Boolean) : [];
      let localPainted = false;
      for (const decl of decls) {
        if (decl.prop === 'background' || decl.prop === 'background-color') {
          localPainted = paints(decl.value);
        }
      }
      const painted = inheritedPainted || localPainted;

      let lastColor = null;
      for (const decl of decls) if (decl.prop === 'color') lastColor = decl;

      let colorValue = inheritedColor;
      let colorRetained = inheritedRetained;
      let styleChanged = false;

      if (lastColor) {
        colorValue = lastColor.value;
        colorRetained = true;
        const parsed = parseColor(lastColor.value);
        if (!painted && parsed && isDarkInk(parsed)) {
          for (let i = decls.length - 1; i >= 0; i--) {
            if (decls[i].prop === 'color') {
              decls.splice(i, 1);
              styleChanged = true;
            }
          }
          colorRetained = false;
        }
      } else if (painted && inheritedColor && !inheritedRetained) {
        decls.push({ prop: 'color', value: inheritedColor, raw: `color: ${inheritedColor}` });
        styleChanged = true;
        colorValue = inheritedColor;
        colorRetained = true;
      }

      if (styleChanged) {
        const style = decls.map((decl) => `${decl.prop}: ${decl.value}`).join('; ');
        if (style) el.setAttribute('style', style);
        else el.removeAttribute('style');
      }
      walk(el, painted, colorValue, colorRetained);
    }
  };
  walk(body, false, null, false);
  return body.innerHTML;
}
