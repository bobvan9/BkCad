/**
 * Drawing dimension recognition: the shape of a dimension row, the BKERP C PartQcDimension
 * payload, and the numbered copy of the drawing. The server returns normalized boxes in a
 * 0–1000 frame of the upright page; nothing here changes the open document.
 */
import { StandardFonts, degrees, rgb } from 'pdf-lib';
import { loadPdfDocument, savePdf } from './version.js';
import { uprightFrame } from './page-marks.js';

export const MAX_DIMENSION_IMAGE_BYTES = 24 * 1024 * 1024;

export const DIMENSION_TYPE_NAMES = Object.freeze([
  '材料型号',
  '表面粗糙度',
  '长度',
  '宽度',
  '高度',
  '外径',
  '内径',
  '壁厚',
  '厚度',
  '直径',
  '半径',
  '孔径',
  '孔距',
  '孔深',
  '深度',
  '台阶高度',
  '台阶直径',
  '槽宽',
  '槽深',
  '槽距',
  '倒角',
  '圆角',
  '角度',
  '锥度',
  '同心度',
  '同轴度',
  '圆度',
  '圆柱度',
  '平面度',
  '直线度',
  '平行度',
  '垂直度',
  '对称度',
  '位置度',
  '跳动',
  '全跳动',
  '螺纹底孔直径',
  '螺纹大径',
  '螺纹中径',
  '螺纹小径',
  '螺纹规格',
  '牙型角',
  '表面硬度',
  '表面处理',
  '镀层厚度',
]);

/** Types whose target is text rather than a measured number, matching the server's prompt. */
export const NON_NUMERIC_DIMENSION_TYPES = new Set([0, 1, 40, 42, 43]);

export const DIMENSION_IMPORTANCE = Object.freeze([
  { value: 0, label: '一般' },
  { value: 1, label: '重点' },
  { value: 2, label: '关键' },
]);

const DECIMAL_RX = /^[+-]?(?:\d+(?:\.\d*)?|\.\d+)$/;

export const dimensionTypeName = (type) => DIMENSION_TYPE_NAMES[type] ?? '';

export const isNumericDimensionType = (type) => !NON_NUMERIC_DIMENSION_TYPES.has(type);

/** Inspection tool implied by the type, as the server resolves it when recognizing. */
export function defaultInspectTool(type, isNumeric) {
  if (type === 1) return 502;
  if (type === 42) return 501;
  if (type === 44) return 505;
  return isNumeric ? 101 : 601;
}

const clamp = (value, min, max) => Math.min(max, Math.max(min, value));

function formatDecimal(value) {
  const num = Number(value ?? 0);
  if (!Number.isFinite(num)) return '0';
  let text = String(num);
  if (/e/i.test(text)) text = num.toFixed(10).replace(/\.?0+$/, '');
  return text;
}

/** Parse a decimal typed by the user; returns null when the text is not a number. */
export function parseDecimalInput(text) {
  const cleaned = String(text ?? '')
    .trim()
    .replace(/[−－]/g, '-')
    .replace(/＋/g, '+');
  if (!DECIMAL_RX.test(cleaned)) return null;
  const value = Number(cleaned);
  return Number.isFinite(value) ? value : null;
}

/** Set a row's type and the fields that follow from it (numeric mode, tool, nominal text). */
export function applyDimensionType(item, type) {
  const previous = item.type;
  item.type = type;
  item.isNumeric = isNumericDimensionType(type);
  item.inspectTool = defaultInspectTool(type, item.isNumeric);
  if (item.isNumeric) {
    item.nominalText = dimensionTypeName(type);
    if (item.nominalValue === '' || item.nominalValue == null) item.nominalValue = '0';
    if (item.upperTolerance === '' || item.upperTolerance == null) item.upperTolerance = '0';
    if (item.lowerTolerance === '' || item.lowerTolerance == null) item.lowerTolerance = '0';
  } else {
    item.nominalValue = '0';
    item.upperTolerance = '0';
    item.lowerTolerance = '0';
    const current = String(item.nominalText ?? '').trim();
    if (!current || current === dimensionTypeName(previous) || current === dimensionTypeName(type))
      item.nominalText = String(item.rawText ?? '').trim();
  }
  return item;
}

/** Turn one server response into editable rows, ordered by position and numbered from 1. */
export function normalizeRecognizedDimensions(list, { page = 1 } = {}) {
  const items = [];
  for (const raw of Array.isArray(list) ? list : []) {
    if (!raw || typeof raw !== 'object') continue;
    const box = ['left', 'top', 'right', 'bottom'].map((key) => Math.round(Number(raw[key])));
    if (!box.every(Number.isFinite)) continue;
    const [left, top, right, bottom] = box.map((value) => clamp(value, 0, 1000));
    if (right <= left || bottom <= top) continue;

    const type = Number.isInteger(raw.type) && DIMENSION_TYPE_NAMES[raw.type] ? raw.type : 2;
    const isNumeric =
      (raw.isNumeric == null ? isNumericDimensionType(type) : raw.isNumeric === true) &&
      isNumericDimensionType(type);
    const rawText = String(raw.rawText ?? '').trim();
    const nominalText = isNumeric
      ? dimensionTypeName(type)
      : String(raw.nominalText ?? '').trim() || rawText;
    const importance = Number.isInteger(raw.importance) ? clamp(raw.importance, 0, 2) : 0;
    const inspectTool = Number.isInteger(raw.inspectTool) && raw.inspectTool > 0
      ? raw.inspectTool
      : defaultInspectTool(type, isNumeric);

    items.push({
      id: items.length + 1,
      page: Number.isInteger(page) && page > 0 ? page : 1,
      left,
      top,
      right,
      bottom,
      type,
      isNumeric,
      nominalText,
      nominalValue: isNumeric ? formatDecimal(raw.nominalValue) : '0',
      upperTolerance: isNumeric
        ? formatDecimal(Math.abs(Number(raw.upperTolerance) || 0))
        : '0',
      lowerTolerance: isNumeric
        ? formatDecimal(Math.abs(Number(raw.lowerTolerance) || 0))
        : '0',
      inspectTool,
      importance,
      remarks: String(raw.remarks ?? '').trim(),
      rawText,
      included: true,
      seqNo: 0,
    });
  }
  return renumberDimensions(items);
}

/** Rows in drawing order: page, then top to bottom, then left to right. */
export function sortDimensions(items) {
  return [...items].sort(
    (a, b) =>
      a.page - b.page ||
      a.top - b.top ||
      a.left - b.left ||
      a.right - b.right ||
      a.id - b.id,
  );
}

export const orderedDimensions = (items) => sortDimensions(items).filter((item) => item.included);

/** Give included rows their numbers 1..N in drawing order; excluded rows carry no number. */
export function renumberDimensions(items) {
  for (const item of items) item.seqNo = 0;
  const ordered = orderedDimensions(items);
  ordered.forEach((item, index) => {
    item.seqNo = index + 1;
  });
  return ordered;
}

/** Fields that would stop a row from being exported; empty when every included row is valid. */
export function dimensionIssues(items) {
  const ordered = orderedDimensions(items);
  if (!ordered.length) return [{ id: null, field: 'selection' }];
  const issues = [];
  for (const item of ordered) {
    if (!item.isNumeric) {
      if (!String(item.nominalText ?? '').trim())
        issues.push({ id: item.id, field: 'nominalText' });
      continue;
    }
    for (const field of ['nominalValue', 'upperTolerance', 'lowerTolerance']) {
      if (parseDecimalInput(item[field]) === null) issues.push({ id: item.id, field });
    }
  }
  return issues;
}

/**
 * BKERP C PartQcDimension rows: camelCase fields with numeric enums, sequential SeqNo over the
 * included rows, tolerances as non-negative magnitudes, and no computed or timestamp fields.
 */
export function buildPartQcDimensions(items, partNumber) {
  const trimmedPart = String(partNumber ?? '').trim();
  if (!trimmedPart) throw new Error('Enter a part number.');
  if (dimensionIssues(items).length) throw new Error('Check the highlighted dimension fields.');
  return orderedDimensions(items).map((item, index) => {
    const isNumeric = item.isNumeric && isNumericDimensionType(item.type);
    const nominalValue = isNumeric ? parseDecimalInput(item.nominalValue) : 0;
    const upperTolerance = isNumeric ? Math.abs(parseDecimalInput(item.upperTolerance)) : 0;
    const lowerTolerance = isNumeric ? Math.abs(parseDecimalInput(item.lowerTolerance)) : 0;
    return {
      id: 0,
      partNumber: trimmedPart,
      seqNo: index + 1,
      type: item.type,
      isNumeric,
      nominalText: isNumeric ? dimensionTypeName(item.type) : String(item.nominalText ?? '').trim(),
      nominalValue,
      upperTolerance,
      lowerTolerance,
      inspectTool: item.inspectTool || defaultInspectTool(item.type, isNumeric),
      importance: item.importance,
      isActive: true,
      remarks: String(item.remarks ?? '').trim(),
      changeLog: '',
    };
  });
}

export function serializePartQcDimensions(items, partNumber) {
  return `${JSON.stringify(buildPartQcDimensions(items, partNumber), null, 2)}\n`;
}

const boxOf = (item, frame) => {
  const u0 = (clamp(item.left, 0, 1000) / 1000) * frame.width;
  const u1 = (clamp(item.right, 0, 1000) / 1000) * frame.width;
  const vTop = (1 - clamp(item.top, 0, 1000) / 1000) * frame.height;
  const vBottom = (1 - clamp(item.bottom, 0, 1000) / 1000) * frame.height;
  return { u0, u1, vBottom, vTop };
};

export function badgeRadius(frame) {
  return clamp(Math.min(frame.width, frame.height) * 0.016, 4, 15);
}

/**
 * Put a numbered badge beside a dimension's box, moving around badges already on the page.
 * Reader coordinates have their origin at the bottom left of the upright page.
 */
export function placeBadge(box, radius, frame, placed = []) {
  const gap = Math.max(2, radius * 0.45);
  const margin = Math.min(radius + 2, frame.width / 2, frame.height / 2);
  const midU = (box.u0 + box.u1) / 2;
  const midV = (box.vBottom + box.vTop) / 2;
  const candidates = [
    [box.u0 - radius - gap, box.vTop + radius + gap],
    [box.u1 + radius + gap, box.vTop + radius + gap],
    [box.u0 - radius - gap, box.vBottom - radius - gap],
    [box.u1 + radius + gap, box.vBottom - radius - gap],
    [box.u0 - radius - gap, midV],
    [box.u1 + radius + gap, midV],
    [midU, box.vTop + radius + gap],
    [midU, box.vBottom - radius - gap],
  ].map(([u, v]) => ({
    u: clamp(u, margin, Math.max(margin, frame.width - margin)),
    v: clamp(v, margin, Math.max(margin, frame.height - margin)),
  }));
  const clear = (candidate) =>
    placed.every((other) => Math.hypot(candidate.u - other.u, candidate.v - other.v) >= radius * 2 + 1);
  const besideBox = (candidate) =>
    candidate.u + radius <= box.u0 ||
    candidate.u - radius >= box.u1 ||
    candidate.v + radius <= box.vBottom ||
    candidate.v - radius >= box.vTop;
  const chosen =
    candidates.find((candidate) => clear(candidate) && besideBox(candidate)) ??
    candidates.find(clear) ??
    candidates[0];
  return {
    u: chosen.u,
    v: chosen.v,
    targetU: clamp(chosen.u, box.u0, box.u1),
    targetV: clamp(chosen.v, box.vBottom, box.vTop),
  };
}

/**
 * Badge, leader line and box for every included row, sharing the same layout between the
 * dialog preview and the numbered PDF. `frames` is a frame or a function mapping a page
 * number (1-based) to its upright frame.
 */
export function layoutBadges(ordered, frames) {
  const frameFor = typeof frames === 'function' ? frames : () => frames;
  const placedByPage = new Map();
  return ordered.map((item, index) => {
    const frame = frameFor(item.page);
    const box = boxOf(item, frame);
    const radius = badgeRadius(frame);
    const placed = placedByPage.get(item.page) ?? [];
    const spot = placeBadge(box, radius, frame, placed);
    placed.push({ u: spot.u, v: spot.v });
    placedByPage.set(item.page, placed);
    return { item, seqNo: index + 1, frame, box, radius, ...spot };
  });
}

const MARK_RED = rgb(0.86, 0.13, 0.13);
const MARK_WHITE = rgb(1, 1, 1);

function drawBadge(page, marker, font) {
  const { frame, radius, u, v, targetU, targetV, seqNo } = marker;
  const center = frame.toPdf(u, v);
  const target = frame.toPdf(targetU, targetV);
  page.drawLine({
    start: { x: center.x, y: center.y },
    end: { x: target.x, y: target.y },
    thickness: clamp(radius * 0.11, 0.5, 1.2),
    color: MARK_RED,
  });
  page.drawCircle({
    x: center.x,
    y: center.y,
    size: radius,
    color: MARK_RED,
    borderColor: MARK_WHITE,
    borderWidth: clamp(radius * 0.13, 0.5, 1.6),
  });
  const label = String(seqNo);
  const scale = label.length <= 2 ? 1.12 : label.length === 3 ? 0.9 : 0.62;
  const fontSize = radius * scale;
  const textWidth = font.widthOfTextAtSize(label, fontSize);
  const capHeight = fontSize * 0.718;
  const baseline = frame.toPdf(u - textWidth / 2, v - capHeight / 2);
  page.drawText(label, {
    x: baseline.x,
    y: baseline.y,
    size: fontSize,
    font,
    color: MARK_WHITE,
    rotate: degrees(frame.rotation),
  });
}

/**
 * Return a new PDF with numbered badges and leader lines drawn on the included dimensions;
 * the source bytes and the open document stay as they were.
 */
export async function annotateDimensions(sourceBytes, items) {
  const ordered = orderedDimensions(items);
  if (!ordered.length) throw new Error('Select at least one dimension.');
  const doc = await loadPdfDocument(sourceBytes.slice());
  const font = await doc.embedFont(StandardFonts.HelveticaBold);
  const frameCache = new Map();
  const frameFor = (pageNumber) => {
    if (!frameCache.has(pageNumber)) {
      if (pageNumber < 1 || pageNumber > doc.getPageCount())
        throw new Error('A dimension points at a missing page.');
      frameCache.set(pageNumber, uprightFrame(doc.getPage(pageNumber - 1)));
    }
    return frameCache.get(pageNumber);
  };
  const markers = layoutBadges(ordered, frameFor);
  for (const marker of markers) drawBadge(doc.getPage(marker.item.page - 1), marker, font);
  return savePdf(doc);
}
