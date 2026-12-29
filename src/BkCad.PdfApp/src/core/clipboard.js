/**
 * Structured clipboard payloads for comments and native page text. A payload records the
 * source page's visible box and every item's page coordinates, so pasting into another PDF
 * can keep the same position when it fits and otherwise move the items to the nearest place
 * inside the target page. The same text objects and annotations are recreated on paste.
 */
import {
  LINE_ENDINGS,
  addCallout,
  addInkAnnotation,
  addShapeAnnotation,
  addTextBox,
} from './annotations.js';
import { addText, textVariant, visibleBox } from './document.js';
import { textColor } from './text-edit.js';

export const PDF_CLIPBOARD_APP = 'bkcad';
export const PDF_CLIPBOARD_KIND = 'pdf';
export const PDF_CLIPBOARD_VERSION = 1;

const finite = (value) => typeof value === 'number' && Number.isFinite(value);
const validBox = (box) =>
  box &&
  finite(box.x) &&
  finite(box.y) &&
  finite(box.width) &&
  finite(box.height) &&
  box.width > 0 &&
  box.height > 0;
const validRect = (rect) =>
  rect &&
  finite(rect.x) &&
  finite(rect.y) &&
  finite(rect.width) &&
  finite(rect.height) &&
  rect.width > 0 &&
  rect.height > 0;
const clonePoint = (point) =>
  point && finite(point.x) && finite(point.y) ? { x: point.x, y: point.y } : null;
const clonePoints = (points) => {
  if (!Array.isArray(points)) return null;
  const out = [];
  for (const point of points) {
    if (Array.isArray(point)) {
      const stroke = point.map(clonePoint);
      if (stroke.some((p) => !p)) return null;
      out.push(stroke);
    } else {
      const copy = clonePoint(point);
      if (!copy) return null;
      out.push(copy);
    }
  }
  return out;
};
const cloneRect = (rect) =>
  validRect(rect)
    ? { x: rect.x, y: rect.y, width: rect.width, height: rect.height }
    : null;
const translateRect = (rect, dx, dy) => ({
  x: rect.x + dx,
  y: rect.y + dy,
  width: rect.width,
  height: rect.height,
});
const translatePoints = (points, dx, dy) =>
  points.map((point) =>
    Array.isArray(point)
      ? point.map((p) => ({ x: p.x + dx, y: p.y + dy }))
      : { x: point.x + dx, y: point.y + dy },
  );

const SUPPORTED_ANNOTATIONS = new Set([
  'FreeText',
  'Square',
  'Circle',
  'Line',
  'PolyLine',
  'Polygon',
  'Ink',
]);
const TEXT_VARIANTS = new Set(['regular', 'bold', 'italic', 'boldItalic']);

function boundsOfRects(rects) {
  const valid = rects.filter(
    (rect) =>
      rect &&
      finite(rect.x) &&
      finite(rect.y) &&
      finite(rect.width) &&
      finite(rect.height),
  );
  if (!valid.length) return null;
  const left = Math.min(...valid.map((r) => Math.min(r.x, r.x + r.width)));
  const bottom = Math.min(...valid.map((r) => Math.min(r.y, r.y + r.height)));
  const right = Math.max(...valid.map((r) => Math.max(r.x, r.x + r.width)));
  const top = Math.max(...valid.map((r) => Math.max(r.y, r.y + r.height)));
  return { x: left, y: bottom, width: Math.max(0, right - left), height: Math.max(0, top - bottom) };
}

function pointBounds(point) {
  return { x: point.x, y: point.y, width: 0, height: 0 };
}

/** The bounding box of a copied annotation item in PDF page coordinates. */
export function annotationBounds(item) {
  if (!item) return null;
  const rects = [];
  if (validRect(item.rect)) rects.push(item.rect);
  if (validRect(item.box)) rects.push(item.box);
  const points = [];
  if (Array.isArray(item.points)) {
    for (const point of item.points) {
      if (Array.isArray(point)) {
        for (const p of point) if (clonePoint(p)) points.push(p);
      } else if (clonePoint(point)) {
        points.push(point);
      }
    }
  }
  for (const point of points) rects.push(pointBounds(point));
  return boundsOfRects(rects);
}

const isBoldRun = (run) =>
  /bold|[6-9]00/.test(String(run?.fontWeight ?? '')) ||
  /bold|black|heavy|semibold/i.test(run?.fontName || '');
const isItalicRun = (run) =>
  run?.fontStyle === 'italic' || /italic|oblique/i.test(run?.fontName || '');
function runStyleFlag(run, check) {
  const parts = (run?.parts || [run]).filter((part) => part?.text);
  return parts.length > 0 && parts.every(check);
}

function textBounds(run, item) {
  const t = run.transform;
  const fontSize = Math.hypot(t[2], t[3]) || run.state?.size || item.size || 16;
  const h1 = Math.hypot(t[0], t[1]);
  const h2 = Math.hypot(t[2], t[3]);
  const ux = h1 ? t[0] / h1 : 1;
  const uy = h1 ? t[1] / h1 : 0;
  const vx = h2 ? t[2] / h2 : 0;
  const vy = h2 ? t[3] / h2 : 1;
  const advance =
    finite(run.advance) && finite(run.state?.size) && run.state.size > 0
      ? (run.advance / run.state.size) * fontSize
      : 0;
  const lines = Math.max(1, String(item.text || '').split(/\r\n?|\n/).length);
  const width = Math.max(advance, fontSize * 0.5);
  const ascent = finite(run.ascent) ? run.ascent : 0.85;
  const descent = finite(run.descent) ? run.descent : -0.2;
  const leading = fontSize * 1.35;
  const top = ascent * fontSize;
  const bottom = descent * fontSize - (lines - 1) * leading;
  const corners = [];
  for (const s of [0, width]) {
    for (const v of [bottom, top]) {
      corners.push({
        x: t[4] + ux * s + vx * v,
        y: t[5] + uy * s + vy * v,
        width: 0,
        height: 0,
      });
    }
  }
  return boundsOfRects(corners);
}

/** Capture a native PDF text run as a clipboard item. */
export function captureText(doc, pageIndex, run) {
  if (!run || typeof run.text !== 'string' || !run.text.trim() || !Array.isArray(run.transform))
    return null;
  const page = doc.getPage(pageIndex);
  const t = run.transform;
  if (t.length !== 6 || !t.every(finite)) return null;
  const size = Math.hypot(t[2], t[3]);
  if (!(size > 0)) return null;
  const text = String(run.text);
  const bold = runStyleFlag(run, isBoldRun);
  const italic = runStyleFlag(run, isItalicRun);
  const item = {
    kind: 'text',
    text,
    x: t[4],
    y: t[5],
    size,
    rotation: (Math.atan2(t[1], t[0]) * 180) / Math.PI,
    hex: textColor(run) || '#111111',
    variant: textVariant(bold, italic),
    underline: Boolean(run.underline),
    strikethrough: Boolean(run.strikethrough),
  };
  const bounds = textBounds(run, item);
  if (bounds) item.bounds = bounds;
  return { type: 'text', page: visibleBox(page), items: [item] };
}

/** Whether a page comment can be copied as a native comment into another PDF. */
export function canCopyAnnotationEntry(entry) {
  return Boolean(
    entry &&
      SUPPORTED_ANNOTATIONS.has(entry.subtype) &&
      entry.editable &&
      !entry.group?.length &&
      validRect(entry.rect),
  );
}

/** Capture one page comment for copying. Returns null when it cannot be redrawn elsewhere. */
export function captureAnnotation(doc, pageIndex, entry) {
  if (!canCopyAnnotationEntry(entry)) return null;
  const page = doc.getPage(pageIndex);
  const item = {
    kind: 'annotation',
    subtype: entry.subtype,
    intent: entry.intent || null,
    contents: typeof entry.contents === 'string' ? entry.contents : '',
    author: typeof entry.author === 'string' ? entry.author : '',
    subject: typeof entry.subject === 'string' ? entry.subject : null,
    rect: cloneRect(entry.rect),
    box: cloneRect(entry.box),
    points: clonePoints(entry.points),
    lineEndings: Array.isArray(entry.lineEndings)
      ? entry.lineEndings.map((value) => (typeof value === 'string' ? value : 'None'))
      : null,
    cloud: finite(entry.cloud) ? entry.cloud : null,
    color: typeof entry.color === 'string' ? entry.color : null,
    fill: typeof entry.fill === 'string' ? entry.fill : null,
    borderColor: typeof entry.borderColor === 'string' ? entry.borderColor : null,
    width: finite(entry.width) ? entry.width : 1,
    dash: Array.isArray(entry.dash)
      ? entry.dash.filter((value) => finite(value) && value >= 0)
      : null,
    opacity: finite(entry.opacity) ? entry.opacity : 1,
    fontSize: finite(entry.fontSize) ? entry.fontSize : null,
    align: typeof entry.align === 'string' ? entry.align : null,
    rotation: finite(entry.rotation) ? entry.rotation : 0,
  };
  if (item.points?.some((point) => Array.isArray(point) && point.length === 0)) item.points = null;
  const bounds = annotationBounds(item);
  if (bounds) item.bounds = bounds;
  return { type: 'annotations', page: visibleBox(page), items: [item] };
}

/** Serialize a payload into the shared clipboard envelope string. */
export function serializePdfClipboard(data) {
  return JSON.stringify({
    app: PDF_CLIPBOARD_APP,
    v: PDF_CLIPBOARD_VERSION,
    kind: PDF_CLIPBOARD_KIND,
    data,
  });
}

function normalizeClipboardData(data) {
  if (!data || typeof data !== 'object' || !validBox(data.page) || !Array.isArray(data.items))
    return null;
  if (data.type !== 'text' && data.type !== 'annotations') return null;
  const items = data.items.filter((item) => item && typeof item === 'object');
  if (!items.length) return null;
  return { type: data.type, page: data.page, items };
}

/** Parse a shared clipboard envelope, returning the PDF payload or null for other content. */
export function parsePdfClipboard(text) {
  if (typeof text !== 'string' || !text.trim()) return null;
  let value;
  try {
    value = JSON.parse(text);
  } catch {
    return null;
  }
  if (
    !value ||
    value.app !== PDF_CLIPBOARD_APP ||
    value.v !== PDF_CLIPBOARD_VERSION ||
    value.kind !== PDF_CLIPBOARD_KIND
  )
    return null;
  return normalizeClipboardData(value.data);
}

function itemBounds(item) {
  if (item.kind === 'text') {
    if (validRect(item.bounds)) return item.bounds;
    const size = finite(item.size) && item.size > 0 ? item.size : 16;
    const lines = Math.max(1, String(item.text || '').split(/\r\n?|\n/).length);
    const width =
      finite(item.width) && item.width > 0
        ? item.width
        : Math.max(size * 0.5, String(item.text || '').length * size * 0.5);
    return { x: item.x, y: item.y, width, height: size * 1.35 * lines };
  }
  if (validRect(item.bounds)) return item.bounds;
  return annotationBounds(item);
}

/**
 * Translation for a group of items copied from `sourceBox` onto `targetBox`. The items stay at
 * their source position when they fit; otherwise their union is moved just inside the nearest
 * target edge. An item larger than the target starts at the target's lower-left corner.
 */
export function placementDelta(sourceBox, targetBox, bounds) {
  const source = validBox(sourceBox) ? sourceBox : null;
  const target = validBox(targetBox) ? targetBox : source;
  if (!source || !target) return { dx: 0, dy: 0 };
  if (!bounds) return { dx: target.x - source.x, dy: target.y - source.y };
  const desiredLeft = target.x + (bounds.x - source.x);
  const desiredBottom = target.y + (bounds.y - source.y);
  const clamp = (value, low, high) => Math.min(Math.max(value, low), Math.max(high, low));
  const left =
    bounds.width <= target.width
      ? clamp(desiredLeft, target.x, target.x + target.width - bounds.width)
      : target.x;
  const bottom =
    bounds.height <= target.height
      ? clamp(desiredBottom, target.y, target.y + target.height - bounds.height)
      : target.y;
  return { dx: left - bounds.x, dy: bottom - bounds.y };
}

function normalizeDash(dash) {
  if (!Array.isArray(dash)) return null;
  const values = dash.filter((value) => finite(value) && value >= 0);
  return values.length && values.some((value) => value > 0) ? values : null;
}
function normalizeEnding(ending, fallback = 'None') {
  return LINE_ENDINGS.includes(ending) ? ending : fallback;
}
function normalizeLineEndings(endings, fallback) {
  return Array.isArray(endings) && endings.length === 2
    ? [normalizeEnding(endings[0], fallback[0]), normalizeEnding(endings[1], fallback[1])]
    : fallback;
}
function normalizeWidth(width) {
  return finite(width) && width >= 0 && width <= 72 ? width : 1;
}
function normalizeOpacity(opacity) {
  return finite(opacity) && opacity >= 0 && opacity <= 1 ? opacity : 1;
}

function rectCorners(rect) {
  return [
    { x: rect.x, y: rect.y },
    { x: rect.x + rect.width, y: rect.y },
    { x: rect.x + rect.width, y: rect.y + rect.height },
    { x: rect.x, y: rect.y + rect.height },
  ];
}

async function pasteTextItem(doc, pageIndex, item, dx, dy) {
  if (typeof item.text !== 'string' || !item.text.trim() || item.text.length > 5000) return false;
  if (!finite(item.x) || !finite(item.y) || !finite(item.size) || item.size <= 0) return false;
  const hex = /^#[0-9a-f]{6}$/i.test(item.hex || '') ? item.hex : '#111111';
  const variant = TEXT_VARIANTS.has(item.variant) ? item.variant : 'regular';
  await addText(doc, pageIndex, {
    text: item.text,
    x: item.x + dx,
    y: item.y + dy,
    size: item.size,
    hex,
    rotation: finite(item.rotation) ? item.rotation : 0,
    variant,
    underline: Boolean(item.underline),
    strikethrough: Boolean(item.strikethrough),
  });
  return true;
}

async function pasteAnnotationItem(doc, pageIndex, item, dx, dy) {
  if (!SUPPORTED_ANNOTATIONS.has(item.subtype)) return false;
  const rect = validRect(item.rect) ? translateRect(item.rect, dx, dy) : null;
  const box = validRect(item.box) ? translateRect(item.box, dx, dy) : rect;
  const points = Array.isArray(item.points) ? translatePoints(item.points, dx, dy) : null;
  const author = typeof item.author === 'string' ? item.author : '';
  const contents = typeof item.contents === 'string' ? item.contents : '';
  const width = normalizeWidth(item.width);
  const opacity = normalizeOpacity(item.opacity);
  const dash = normalizeDash(item.dash);
  const color = typeof item.color === 'string' ? item.color : null;
  const fill = typeof item.fill === 'string' ? item.fill : null;

  if (item.subtype === 'FreeText') {
    if (!box || !finite(item.fontSize) || item.fontSize <= 0) return false;
    const style = {
      text: contents,
      author,
      fontSize: item.fontSize,
      color: color || '#000000',
      fill,
      borderColor: typeof item.borderColor === 'string' ? item.borderColor : null,
      borderWidth: width,
      dash,
      align: ['left', 'center', 'right'].includes(item.align) ? item.align : 'left',
      opacity,
      fit: false,
    };
    // A callout stores its leader points; the first is the pointing anchor.
    if (Array.isArray(points) && points.length >= 2 && points[0]) {
      const ending = normalizeEnding(item.lineEndings?.[0], 'OpenArrow');
      await addCallout(doc, pageIndex, { ...style, rect: box, anchor: points[0], ending });
      return true;
    }
    await addTextBox(doc, pageIndex, { ...style, rect: box });
    return true;
  }

  const stroked = ['Line', 'PolyLine', 'Ink'].includes(item.subtype);
  const base = {
    color: color || (stroked ? (item.subtype === 'Ink' ? '#1a5fb4' : '#e5322d') : null),
    fill,
    width,
    opacity,
    dash,
    author,
    text: contents,
  };
  if (item.subtype === 'Square' || item.subtype === 'Circle') {
    if (!rect) return false;
    await addShapeAnnotation(doc, pageIndex, {
      ...base,
      kind: item.subtype === 'Square' ? 'square' : 'circle',
      rect,
    });
    return true;
  }
  if (item.subtype === 'Line') {
    if (!Array.isArray(points) || points.length !== 2) return false;
    const arrow =
      item.intent === 'LineArrow' ||
      (item.lineEndings || []).some((ending) => /Arrow/.test(ending || ''));
    const endings = normalizeLineEndings(
      item.lineEndings,
      ['None', arrow ? 'OpenArrow' : 'None'],
    );
    await addShapeAnnotation(doc, pageIndex, {
      ...base,
      kind: arrow ? 'arrow' : 'line',
      points,
      lineEndings: endings,
    });
    return true;
  }
  if (item.subtype === 'PolyLine') {
    if (!Array.isArray(points) || points.length < 2) return false;
    await addShapeAnnotation(doc, pageIndex, {
      ...base,
      kind: 'polyline',
      points,
      lineEndings: normalizeLineEndings(item.lineEndings, ['None', 'None']),
    });
    return true;
  }
  if (item.subtype === 'Polygon') {
    const cloud = item.intent === 'PolygonCloud' || finite(item.cloud);
    let vertices = Array.isArray(points) ? points : null;
    if ((!vertices || vertices.length < 3) && rect) vertices = rectCorners(rect);
    if (!vertices || vertices.length < 3) return false;
    await addShapeAnnotation(doc, pageIndex, {
      ...base,
      kind: cloud ? 'cloud' : 'polygon',
      points: vertices,
      ...(cloud && {
        intensity: finite(item.cloud) && item.cloud >= 0 && item.cloud <= 2 ? item.cloud : 1,
      }),
    });
    return true;
  }
  if (item.subtype === 'Ink') {
    if (!Array.isArray(points) || !points.length) return false;
    const strokes = points.filter((stroke) => Array.isArray(stroke) && stroke.length > 0);
    if (!strokes.length) return false;
    await addInkAnnotation(doc, pageIndex, {
      strokes,
      color: base.color,
      width,
      opacity,
      author,
      text: contents,
    });
    return true;
  }
  return false;
}

/**
 * Recreate a PDF clipboard payload's items on a page, translated from the source page's
 * visible box to the target page's box. Returns `{ count, dx, dy }`.
 */
export async function pastePdfClipboard(doc, pageIndex, data) {
  const payload = normalizeClipboardData(data);
  if (!payload) return { count: 0, dx: 0, dy: 0 };
  if (payload.type === 'annotations' && payload.items.some((item) => item.kind !== 'annotation'))
    return { count: 0, dx: 0, dy: 0 };
  if (payload.type === 'text' && payload.items.some((item) => item.kind !== 'text'))
    return { count: 0, dx: 0, dy: 0 };
  const page = doc.getPage(pageIndex);
  const targetBox = visibleBox(page);
  const items = payload.items.filter((item) =>
    payload.type === 'text'
      ? item.kind === 'text' && typeof item.text === 'string' && item.text.trim()
      : item.kind === 'annotation' && SUPPORTED_ANNOTATIONS.has(item.subtype),
  );
  if (!items.length) return { count: 0, dx: 0, dy: 0 };
  const bounds = boundsOfRects(items.map(itemBounds).filter(Boolean));
  const { dx, dy } = placementDelta(payload.page, targetBox, bounds);
  let count = 0;
  for (const item of items) {
    try {
      const pasted =
        payload.type === 'text'
          ? await pasteTextItem(doc, pageIndex, item, dx, dy)
          : await pasteAnnotationItem(doc, pageIndex, item, dx, dy);
      if (pasted) count += 1;
    } catch {
      // One malformed item must not discard the other items on the clipboard.
    }
  }
  return { count, dx, dy };
}
