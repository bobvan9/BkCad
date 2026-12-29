/**
 * Metric copies of imperial drawing pages: each copy sits right after its source page and
 * repeats the recognized dimension boxes with their metric values drawn in place.
 */
import { StandardFonts, degrees, rgb } from 'pdf-lib';
import { duplicatePages } from './document.js';
import { uprightFrame } from './page-marks.js';
import {
  QUANTITY_DIMENSION_TYPE,
  formatDecimal,
  isNumericDimensionType,
  parseDecimalInput,
} from './dimension-recognition.js';

export const METRIC_PAGE_NOTE = 'METRIC DRAWING (mm) | converted from inch (1 in = 25.4 mm)';

const DIAMETER_TYPES = new Set([5, 6, 9, 11, 16, 36, 37, 38, 39]);
const RADIUS_TYPES = new Set([10, 21]);
const DEPTH_TYPES = new Set([13, 14, 18]);
const SKIPPED_TYPES = new Set([22, 23, 41]);
const GEOMETRIC_PREFIXES = new Map([
  [24, 'CONC '],
  [25, 'COAX '],
  [26, 'ROUND '],
  [27, 'CYL '],
  [28, 'FLAT '],
  [29, 'STR '],
  [30, 'PAR '],
  [31, 'PERP '],
  [32, 'SYM '],
  [33, 'POS '],
  [34, 'RUNOUT '],
  [35, 'TOT RUNOUT '],
]);

const CAP_HEIGHT = 0.718;
const WHITE = rgb(1, 1, 1);
const BLACK = rgb(0, 0, 0);
const NOTE_INK = rgb(0.08, 0.27, 0.55);

function clamp(value, min, max) {
  return Math.min(max, Math.max(min, value));
}

function typePrefix(type) {
  if (DIAMETER_TYPES.has(type)) return 'Ø';
  if (RADIUS_TYPES.has(type)) return 'R';
  if (DEPTH_TYPES.has(type)) return 'DEPTH ';
  if (type === 20) return 'C';
  return GEOMETRIC_PREFIXES.get(type) ?? '';
}

/** The metric label drawn on the metric copy for one recognized dimension, or null to skip it. */
export function metricLabelOf(item) {
  if (!item || item.included === false) return null;
  const type = Number(item.type);
  if (!Number.isInteger(type) || !isNumericDimensionType(type)) return null;
  if (type === QUANTITY_DIMENSION_TYPE || SKIPPED_TYPES.has(type)) return null;
  if (item.isNumeric === false) return null;
  const nominal = parseDecimalInput(item.nominalValue);
  if (nominal === null) return null;
  const toleranceOf = (value) => {
    const parsed = parseDecimalInput(value);
    return parsed === null ? 0 : Math.abs(parsed);
  };
  const upper = toleranceOf(item.upperTolerance);
  const lower = toleranceOf(item.lowerTolerance);
  let tolerance = '';
  if (upper > 0 && lower > 0) {
    tolerance =
      upper === lower
        ? ` ±${formatDecimal(upper)}`
        : ` +${formatDecimal(upper)}/-${formatDecimal(lower)}`;
  } else if (upper > 0) {
    tolerance = ` +${formatDecimal(upper)}/0`;
  } else if (lower > 0) {
    tolerance = ` +0/-${formatDecimal(lower)}`;
  }
  return `${typePrefix(type)}${formatDecimal(nominal)}${tolerance}`;
}

function readerBoxOf(item, frame) {
  const left = clamp(Number(item.left) || 0, 0, 1000);
  const right = clamp(Number(item.right) || 0, 0, 1000);
  const top = clamp(Number(item.top) || 0, 0, 1000);
  const bottom = clamp(Number(item.bottom) || 0, 0, 1000);
  return {
    u0: (left / 1000) * frame.width,
    u1: (right / 1000) * frame.width,
    vTop: (1 - top / 1000) * frame.height,
    vBottom: (1 - bottom / 1000) * frame.height,
  };
}

function readerRectToPdf(frame, u0, v0, u1, v1) {
  const a = frame.toPdf(u0, v0);
  const b = frame.toPdf(u1, v1);
  return {
    x: Math.min(a.x, b.x),
    y: Math.min(a.y, b.y),
    width: Math.abs(b.x - a.x),
    height: Math.abs(b.y - a.y),
  };
}

function drawLabel(page, frame, font, box, text) {
  const boxWidth = Math.max(0, box.u1 - box.u0);
  const boxHeight = Math.max(0, box.vTop - box.vBottom);
  const vertical = boxHeight > boxWidth * 1.15;
  const fitWidth = vertical ? boxHeight : boxWidth;
  const fitHeight = vertical ? boxWidth : boxHeight;
  if (fitWidth <= 0 || fitHeight <= 0) return;
  const unitWidth = font.widthOfTextAtSize(text, 1);
  if (!(unitWidth > 0)) return;
  const fontSize = Math.min(fitWidth / unitWidth, fitHeight / CAP_HEIGHT);
  if (!(fontSize > 0)) return;
  const textWidth = unitWidth * fontSize;
  const capHeight = fontSize * CAP_HEIGHT;
  const centerU = (box.u0 + box.u1) / 2;
  const centerV = (box.vBottom + box.vTop) / 2;
  const baselineU = vertical ? centerU + capHeight / 2 : centerU - textWidth / 2;
  const baselineV = vertical ? centerV - textWidth / 2 : centerV - capHeight / 2;
  const point = frame.toPdf(baselineU, baselineV);
  page.drawText(text, {
    x: point.x,
    y: point.y,
    size: fontSize,
    font,
    color: BLACK,
    rotate: degrees(frame.rotation + (vertical ? 90 : 0)),
  });
}

function drawNote(page, frame, font) {
  const margin = clamp(Math.min(frame.width, frame.height) * 0.015, 4, 10);
  const padding = clamp(Math.min(frame.width, frame.height) * 0.008, 2, 5);
  const preferred = clamp(Math.min(frame.width, frame.height) * 0.013, 5.5, 10);
  const unitWidth = font.widthOfTextAtSize(METRIC_PAGE_NOTE, 1);
  const available = Math.max(12, frame.width - margin * 2 - padding * 2);
  const fontSize = Math.max(1, Math.min(preferred, available / unitWidth));
  const textWidth = unitWidth * fontSize;
  const capHeight = fontSize * CAP_HEIGHT;
  const left = margin;
  const right = Math.min(frame.width, margin + textWidth + padding * 2);
  const top = frame.height - margin;
  const bottom = Math.max(0, top - capHeight - padding * 2);
  const rect = readerRectToPdf(frame, left, bottom, right, top);
  page.drawRectangle({
    ...rect,
    color: WHITE,
    borderColor: NOTE_INK,
    borderWidth: Math.max(0.5, fontSize * 0.06),
  });
  const point = frame.toPdf(left + padding, bottom + padding);
  page.drawText(METRIC_PAGE_NOTE, {
    x: point.x,
    y: point.y,
    size: fontSize,
    font,
    color: NOTE_INK,
    rotate: degrees(frame.rotation),
  });
}

function drawMetricCopy(page, frame, font, items) {
  const entries = [];
  for (const item of items) {
    const text = metricLabelOf(item);
    if (!text) continue;
    const box = readerBoxOf(item, frame);
    const boxWidth = Math.max(0, box.u1 - box.u0);
    const boxHeight = Math.max(0, box.vTop - box.vBottom);
    const pad = clamp(Math.min(boxWidth, boxHeight) * 0.08, 0.8, 2.5);
    const rect = readerRectToPdf(
      frame,
      clamp(box.u0 - pad, 0, frame.width),
      clamp(box.vBottom - pad, 0, frame.height),
      clamp(box.u1 + pad, 0, frame.width),
      clamp(box.vTop + pad, 0, frame.height),
    );
    if (rect.width <= 0 || rect.height <= 0) continue;
    entries.push({ box, rect, text });
  }
  for (const { rect } of entries) {
    page.drawRectangle({ ...rect, color: WHITE, borderWidth: 0 });
  }
  for (const { box, text } of entries) drawLabel(page, frame, font, box, text);
  drawNote(page, frame, font);
}

/**
 * Duplicate each listed imperial page right after itself and draw the metric labels on the
 * copies. `entries` are `{ page, items }` with 1-based source page numbers. Returns the
 * `{ sourcePage, copyPage }` positions (both 1-based) of the inserted metric pages.
 */
export async function appendMetricDrawingPages(doc, entries) {
  const pageCount = doc.getPageCount();
  const byPage = new Map();
  for (const entry of Array.isArray(entries) ? entries : []) {
    const page = Number(entry?.page);
    if (!Number.isInteger(page) || page < 1 || page > pageCount) continue;
    if (!byPage.has(page)) byPage.set(page, []);
    if (Array.isArray(entry.items)) byPage.get(page).push(...entry.items);
  }
  const sourcePages = [...byPage.keys()].sort((a, b) => a - b);
  if (!sourcePages.length) return [];
  await duplicatePages(
    doc,
    sourcePages.map((page) => page - 1),
  );
  const font = await doc.embedFont(StandardFonts.Helvetica);
  const inserted = [];
  sourcePages.forEach((sourcePage, rank) => {
    const copyIndex = sourcePage - 1 + 1 + rank;
    const page = doc.getPage(copyIndex);
    drawMetricCopy(page, uprightFrame(page), font, byPage.get(sourcePage));
    inserted.push({ sourcePage, copyPage: copyIndex + 1 });
  });
  return inserted;
}
