/**
 * Drawing dimension recognition: the shape of a dimension row, the BKERP C PartQcDimension
 * payload, and the numbered copy of the drawing. The server returns normalized boxes in a
 * 0–1000 frame of the upright page; nothing here changes the open document.
 */
import { StandardFonts, degrees, rgb } from 'pdf-lib';
import { loadPdfDocument, savePdf } from './version.js';
import { uprightFrame } from './page-marks.js';

export const MAX_DIMENSION_IMAGE_BYTES = 24 * 1024 * 1024;
export const DIMENSION_UNIT_METRIC = 'metric';
export const DIMENSION_UNIT_INCH = 'inch';

/** The drawing unit reported by the server: only an explicit inch is imperial, anything else metric. */
export function normalizeDimensionUnit(unit) {
  return String(unit ?? '').trim().toLowerCase() === DIMENSION_UNIT_INCH
    ? DIMENSION_UNIT_INCH
    : DIMENSION_UNIT_METRIC;
}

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
  '数量',
]);

export const QUANTITY_DIMENSION_TYPE = 45;
export const QUANTITY_INSPECT_TOOL = 601;

/** Types whose target is text rather than a measured number, matching the server's prompt. */
export const NON_NUMERIC_DIMENSION_TYPES = new Set([0, 1, 40, 42, 43]);

/** First dimension number and step used by automatic numbering unless the user changes them. */
export const DEFAULT_START_NUMBER = 2;
export const MAX_START_NUMBER = 999;
export const DEFAULT_INCREMENT = 1;
export const MAX_INCREMENT = 10;
export const isValidStartNumber = (value) =>
  Number.isInteger(value) && value >= 1 && value <= MAX_START_NUMBER;
export const isValidIncrement = (value) =>
  Number.isInteger(value) && value >= 1 && value <= MAX_INCREMENT;
const resolveStartNumber = (value) =>
  isValidStartNumber(value) ? value : DEFAULT_START_NUMBER;
const resolveIncrement = (value) =>
  isValidIncrement(value) ? value : DEFAULT_INCREMENT;

const DIMENSION_CATEGORY_RANKS = new Map([
  [0, 0],
  [43, 1],
  [1, 2],
  ...[24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35].map((type) => [type, 3]),
  ...[6, 11, 12, 13, 14, 36, 37, 38, 39, 40].map((type) => [type, 4]),
  ...[5, 9, 10, 16].map((type) => [type, 5]),
  ...[2, 3, 4, 7, 8, 15, 17, 18, 19, 20, 21].map((type) => [type, 6]),
]);

/** Numbering group: material, post-processing, roughness, geometric, hole, shaft, length, other. */
export const dimensionCategoryRank = (type) => DIMENSION_CATEGORY_RANKS.get(type) ?? 7;

export const DIMENSION_IMPORTANCE = Object.freeze([
  { value: 0, label: '一般' },
  { value: 1, label: '重点' },
  { value: 2, label: '关键' },
]);

export const INSPECT_TOOL_NAMES = Object.freeze({
  101: '卡尺',
  102: '千分尺',
  103: '高度规',
  104: '卷尺',
  105: '激光测距仪',
  201: '影像测量仪',
  301: '三坐标测量',
  401: '针规',
  402: '螺纹环规',
  403: '螺纹塞规',
  404: '通止规',
  501: '洛氏硬度计',
  502: '粗糙度仪',
  503: '色差仪',
  504: '3D扫描仪',
  505: '膜厚测试仪',
  506: '金属成分分析仪',
  601: '目视检查',
  602: '磁铁',
  603: '盐雾',
  604: '内六角扳手',
  605: '角度规',
  606: '塞尺',
  607: '万用表',
  608: '扭矩扳手',
  609: '电子天平',
  701: '螺丝',
  901: '其他',
});

const DECIMAL_RX = /^[+-]?(?:\d+(?:\.\d*)?|\.\d+)$/;

export const dimensionTypeName = (type) => DIMENSION_TYPE_NAMES[type] ?? '';

export const inspectToolName = (tool) => INSPECT_TOOL_NAMES[tool] ?? INSPECT_TOOL_NAMES[901];

export const isNumericDimensionType = (type) => !NON_NUMERIC_DIMENSION_TYPES.has(type);

export const isQuantityDimensionType = (type) => type === QUANTITY_DIMENSION_TYPE;

/** Quantity rows are always numeric, visually inspected, and carry zero tolerance. */
export function applyQuantityDimensionDefaults(item) {
  if (!item || typeof item !== 'object') return item;
  item.isNumeric = true;
  item.nominalText = dimensionTypeName(QUANTITY_DIMENSION_TYPE);
  item.inspectTool = QUANTITY_INSPECT_TOOL;
  item.upperTolerance = '0';
  item.lowerTolerance = '0';
  if (item.nominalValue === '' || item.nominalValue == null) item.nominalValue = '0';
  return item;
}

/** Format a local timestamp the same way BKERP C dimension change logs do. */
export function formatChangeLogTime(now = new Date()) {
  const date = now instanceof Date ? now : new Date(now);
  const valid = Number.isNaN(date.getTime()) ? new Date() : date;
  const pad = (part) => String(part).padStart(2, '0');
  return `${valid.getFullYear()}-${pad(valid.getMonth() + 1)}-${pad(valid.getDate())} ${pad(valid.getHours())}:${pad(valid.getMinutes())}:${pad(valid.getSeconds())}`;
}

const cleanLogUser = (user) => String(user ?? '').trim().slice(0, 128);

/** The first line of a per-dimension change log, matching BKERP C dimension change logs. */
export function newDimensionChangeLog(seqNo, user = '', now = new Date()) {
  const operator = cleanLogUser(user);
  return `${formatChangeLogTime(now)}${operator ? ` ${operator}` : ''} 新增尺寸${seqNo}`;
}

/** Append one edit line to a dimension's own change log; returns the updated text. */
export function appendDimensionChangeLog(item, user = '', now = new Date()) {
  if (!item || typeof item !== 'object') return '';
  const operator = cleanLogUser(user);
  const seqNo = Number.isInteger(item.seqNo) ? item.seqNo : 0;
  const entry = `${formatChangeLogTime(now)}${operator ? ` ${operator}` : ''} 编辑尺寸${seqNo}`;
  const existing = String(item.changeLog ?? '').trimEnd();
  item.changeLog = existing ? `${existing}\n${entry}` : entry;
  return item.changeLog;
}

/** Inspection tool implied by the type, as the server resolves it when recognizing. */
export function defaultInspectTool(type, isNumeric) {
  if (type === QUANTITY_DIMENSION_TYPE) return QUANTITY_INSPECT_TOOL;
  if (type === 1) return 502;
  if (type === 42) return 501;
  if (type === 44) return 505;
  return isNumeric ? 101 : 601;
}

const clamp = (value, min, max) => Math.min(max, Math.max(min, value));

const DUPLICATE_BOX_IOU = 0.8;
const OVERSIZED_BOX_SIDE = 350;
const OVERSIZED_BOX_AREA = 500000;

function boxIntersectionOverUnion(a, b) {
  const width = Math.min(a.right, b.right) - Math.max(a.left, b.left);
  const height = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top);
  if (width <= 0 || height <= 0) return 0;
  const intersection = width * height;
  const areaA = (a.right - a.left) * (a.bottom - a.top);
  const areaB = (b.right - b.left) * (b.bottom - b.top);
  return intersection / Math.max(1, areaA + areaB - intersection);
}

export function formatDecimal(value) {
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
  if (isQuantityDimensionType(type)) return applyQuantityDimensionDefaults(item);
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

/**
 * Create an editable dimension targeting a clicked point of a page (normalized 0-1000,
 * top-left origin). The badge sits up-right of the click so the arrow and leader stay
 * visible, flipping toward the page interior near edges.
 */
export function createManualDimension({ id, page, x, y }) {
  const size = 10;
  const badgeOffset = 25;
  const edgeReserve = 25;
  const centerX = clamp(Number.isFinite(x) ? x : 500, 0, 1000);
  const centerY = clamp(Number.isFinite(y) ? y : 500, 0, 1000);
  const left = Math.round(clamp(centerX - size / 2, 0, 1000 - size));
  const top = Math.round(clamp(centerY - size / 2, 0, 1000 - size));
  const badgeX =
    centerX <= 1000 - edgeReserve - badgeOffset
      ? centerX + badgeOffset
      : centerX >= edgeReserve + badgeOffset
        ? centerX - badgeOffset
        : centerX;
  const badgeY =
    centerY >= edgeReserve + badgeOffset
      ? centerY - badgeOffset
      : centerY <= 1000 - edgeReserve - badgeOffset
        ? centerY + badgeOffset
        : centerY;
  const round = (value) => Math.round(value * 1000) / 1000;
  const item = {
    id: Number.isInteger(id) && id > 0 ? id : 1,
    page: Number.isInteger(page) && page > 0 ? page : 1,
    left,
    top,
    right: left + size,
    bottom: top + size,
    type: 2,
    isNumeric: true,
    nominalText: '',
    nominalValue: '',
    upperTolerance: '',
    lowerTolerance: '',
    inspectTool: 0,
    importance: 0,
    isActive: true,
    remarks: '',
    changeLog: '',
    rawText: '',
    included: true,
    seqNo: 0,
    badgeU: round(badgeX),
    badgeV: round(1000 - badgeY),
  };
  return applyDimensionType(item, item.type);
}

/** Turn one server response into editable rows in numbering order, starting at startNumber. */
export function normalizeRecognizedDimensions(
  list,
  { page = 1, startNumber = DEFAULT_START_NUMBER, increment = DEFAULT_INCREMENT } = {},
) {
  const items = [];
  for (const raw of Array.isArray(list) ? list : []) {
    if (!raw || typeof raw !== 'object') continue;
    const coords = ['left', 'top', 'right', 'bottom'].map((key) => Math.round(Number(raw[key])));
    if (!coords.every(Number.isFinite)) continue;
    const [left, top, right, bottom] = coords.map((value) => clamp(value, 0, 1000));
    if (right <= left || bottom <= top) continue;
    const width = right - left;
    const height = bottom - top;
    if (width > OVERSIZED_BOX_SIDE && height > OVERSIZED_BOX_SIDE && width * height > OVERSIZED_BOX_AREA)
      continue;

    const type = Number.isInteger(raw.type) && DIMENSION_TYPE_NAMES[raw.type] ? raw.type : 2;
    const quantity = isQuantityDimensionType(type);
    const isNumeric =
      quantity ||
      ((raw.isNumeric == null ? isNumericDimensionType(type) : raw.isNumeric === true) &&
        isNumericDimensionType(type));
    const rawText = String(raw.rawText ?? '').trim();
    const nominalText = isNumeric
      ? dimensionTypeName(type)
      : String(raw.nominalText ?? '').trim() || rawText;
    const importance = Number.isInteger(raw.importance) ? clamp(raw.importance, 0, 2) : 0;
    const inspectTool = quantity
      ? QUANTITY_INSPECT_TOOL
      : Number.isInteger(raw.inspectTool) && raw.inspectTool > 0
        ? raw.inspectTool
        : defaultInspectTool(type, isNumeric);
    const nominalValue = isNumeric ? formatDecimal(raw.nominalValue) : '0';
    const upperTolerance = quantity
      ? '0'
      : isNumeric
        ? formatDecimal(Math.abs(Number(raw.upperTolerance) || 0))
        : '0';
    const lowerTolerance = quantity
      ? '0'
      : isNumeric
        ? formatDecimal(Math.abs(Number(raw.lowerTolerance) || 0))
        : '0';
    const candidateBox = { left, top, right, bottom };
    if (
      items.some(
        (entry) =>
          entry.type === type &&
          entry.nominalValue === nominalValue &&
          entry.nominalText === nominalText &&
          boxIntersectionOverUnion(entry, candidateBox) >= DUPLICATE_BOX_IOU,
      )
    )
      continue;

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
      nominalValue,
      upperTolerance,
      lowerTolerance,
      inspectTool,
      importance,
      isActive: true,
      remarks: String(raw.remarks ?? '').trim(),
      changeLog: '',
      rawText,
      included: true,
      seqNo: 0,
    });
  }
  return renumberDimensions(items, startNumber, increment);
}

/** Format a wait duration as mm:ss for the recognition progress dialog timer. */
export function formatElapsedTime(elapsedMs) {
  const totalSeconds = Math.max(0, Math.floor((Number(elapsedMs) || 0) / 1000));
  const minutes = Math.floor(totalSeconds / 60);
  const seconds = totalSeconds % 60;
  return `${String(minutes).padStart(2, '0')}:${String(seconds).padStart(2, '0')}`;
}

/** Combine per-page recognition results into one continuous list numbered across pages. */
export function combineRecognizedDimensions(
  pages,
  { startNumber = DEFAULT_START_NUMBER, increment = DEFAULT_INCREMENT } = {},
) {
  const start = resolveStartNumber(startNumber);
  const step = resolveIncrement(increment);
  const items = [];
  let truncated = false;
  let elapsedMs = 0;
  const tolerances = [];
  const pageUnits = [];
  const imperialPages = [];
  for (const { page, result } of Array.isArray(pages) ? pages : []) {
    const pageNumber = Number.isInteger(page) && page > 0 ? page : 1;
    const unit = normalizeDimensionUnit(result?.unit);
    pageUnits.push({ page: pageNumber, unit });
    if (unit === DIMENSION_UNIT_INCH && !imperialPages.includes(pageNumber))
      imperialPages.push(pageNumber);
    const normalized = normalizeRecognizedDimensions(result?.dimensions, {
      page: pageNumber,
      startNumber: start,
      increment: step,
    });
    for (const item of normalized) {
      item.id = items.length + 1;
      items.push(item);
    }
    truncated ||= !!result?.truncated;
    elapsedMs += Number(result?.elapsedMs) || 0;
    if (result?.defaultTolerance && typeof result.defaultTolerance === 'object')
      tolerances.push(result.defaultTolerance);
  }
  const ordered = renumberDimensions(items, start, step);
  ordered.forEach((item, index) => {
    item.id = index + 1;
  });
  return {
    items: ordered,
    truncated,
    elapsedMs,
    defaultTolerance: combineDefaultTolerances(tolerances),
    startNumber: start,
    increment: step,
    pageUnits,
    imperialPages,
  };
}

/** Summarize the default tolerance reported by each page, preferring a drawing declaration. */
function combineDefaultTolerances(list) {
  const valid = (Array.isArray(list) ? list : []).filter(
    (entry) => entry && typeof entry === 'object' && String(entry.kind ?? '').trim(),
  );
  if (!valid.length) return null;
  const isFallback = (entry) => String(entry.source ?? '').toLowerCase() === 'iso2768f';
  const primary = valid.find((entry) => !isFallback(entry)) ?? valid[0];
  const appliedCount = valid.reduce(
    (sum, entry) => sum + Math.max(0, Math.trunc(Number(entry.appliedCount) || 0)),
    0,
  );
  return {
    ...primary,
    appliedCount,
  };
}

/**
 * Rows in numbering order: material and post-processing first, then roughness, geometric
 * tolerances, holes, shafts, lengths and other types. Returned order is kept within a group.
 */
export function sortDimensions(items) {
  return [...items].sort((a, b) => {
    const rank = dimensionCategoryRank(a.type) - dimensionCategoryRank(b.type);
    if (rank) return rank;
    const leftId = Number.isFinite(a.id) ? a.id : 0;
    const rightId = Number.isFinite(b.id) ? b.id : 0;
    return leftId - rightId;
  });
}

export const orderedDimensions = (items) => sortDimensions(items).filter((item) => item.included);

/** Give included rows numbers from startNumber with the given increment; excluded rows carry no number. */
export function renumberDimensions(
  items,
  startNumber = DEFAULT_START_NUMBER,
  increment = DEFAULT_INCREMENT,
) {
  const start = resolveStartNumber(startNumber);
  const step = resolveIncrement(increment);
  for (const item of items) item.seqNo = 0;
  const ordered = orderedDimensions(items);
  ordered.forEach((item, index) => {
    item.seqNo = start + index * step;
  });
  return ordered;
}

/** Next number after the current maximum using the increment, never below the configured start. */
export function nextDimensionNumber(
  items,
  startNumber = DEFAULT_START_NUMBER,
  increment = DEFAULT_INCREMENT,
) {
  const start = resolveStartNumber(startNumber);
  const step = resolveIncrement(increment);
  let max = 0;
  for (const item of items) {
    if (Number.isInteger(item.seqNo) && item.seqNo > max) max = item.seqNo;
  }
  return Math.max(max + step, start);
}

/**
 * Keep valid manual numbers and fill missing or duplicate included rows with fresh numbers.
 * Excluded rows retain their stored number so re-including them can restore it.
 */
export function normalizeManualDimensionNumbers(
  items,
  startNumber = DEFAULT_START_NUMBER,
  increment = DEFAULT_INCREMENT,
) {
  const start = resolveStartNumber(startNumber);
  const step = resolveIncrement(increment);
  let max = start - step;
  for (const item of items) {
    if (Number.isInteger(item.seqNo) && item.seqNo > max) max = item.seqNo;
  }
  const allocate = () => {
    max = max < start ? start : max + step;
    return max;
  };
  const used = new Set();
  for (const item of sortDimensions(items)) {
    if (!item.included) {
      if (!Number.isInteger(item.seqNo) || item.seqNo <= 0) item.seqNo = 0;
      continue;
    }
    if (Number.isInteger(item.seqNo) && item.seqNo > 0 && !used.has(item.seqNo)) {
      used.add(item.seqNo);
    } else {
      item.seqNo = allocate();
      used.add(item.seqNo);
    }
  }
  return orderedDimensions(items);
}

/** Fields that would stop a row from being exported; empty when every included row is valid. */
export function dimensionIssues(items) {
  const ordered = orderedDimensions(items);
  if (!ordered.length) return [{ id: null, field: 'selection' }];
  const issues = [];
  for (const item of ordered) {
    if (isQuantityDimensionType(item.type)) {
      if (parseDecimalInput(item.nominalValue) === null)
        issues.push({ id: item.id, field: 'nominalValue' });
      continue;
    }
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
 * included rows, tolerances as non-negative magnitudes, and no part number or computed fields.
 */
export function buildPartQcDimensions(
  items,
  startNumber = DEFAULT_START_NUMBER,
  increment = DEFAULT_INCREMENT,
) {
  if (dimensionIssues(items).length) throw new Error('Check the highlighted dimension fields.');
  const start = resolveStartNumber(startNumber);
  const step = resolveIncrement(increment);
  return orderedDimensions(items).map((item, index) => {
    const quantity = isQuantityDimensionType(item.type);
    const isNumeric = quantity || !!item.isNumeric;
    const nominalValue = isNumeric ? parseDecimalInput(item.nominalValue) : 0;
    const upperTolerance =
      isNumeric && !quantity ? Math.abs(parseDecimalInput(item.upperTolerance)) : 0;
    const lowerTolerance =
      isNumeric && !quantity ? Math.abs(parseDecimalInput(item.lowerTolerance)) : 0;
    return {
      id: 0,
      seqNo:
        Number.isInteger(item.seqNo) && item.seqNo > 0
          ? item.seqNo
          : start + index * step,
      type: item.type,
      isNumeric,
      nominalText: isNumeric ? dimensionTypeName(item.type) : String(item.nominalText ?? '').trim(),
      nominalValue,
      upperTolerance,
      lowerTolerance,
      inspectTool: quantity
        ? QUANTITY_INSPECT_TOOL
        : item.inspectTool || defaultInspectTool(item.type, isNumeric),
      importance: item.importance,
      isActive: item.isActive !== false,
      remarks: String(item.remarks ?? '').trim(),
      changeLog: String(item.changeLog ?? '').trim(),
    };
  });
}

const boxOf = (item, frame) => {
  const u0 = (clamp(item.left, 0, 1000) / 1000) * frame.width;
  const u1 = (clamp(item.right, 0, 1000) / 1000) * frame.width;
  const vTop = (1 - clamp(item.top, 0, 1000) / 1000) * frame.height;
  const vBottom = (1 - clamp(item.bottom, 0, 1000) / 1000) * frame.height;
  return { u0, u1, vBottom, vTop };
};

export function badgeRadius(frame) {
  return clamp(Math.min(frame.width, frame.height) * 0.0115, 3.5, 10);
}

/** Font size used for the sequence number inside a badge of the given radius. */
export function badgeLabelFontSize(radius, label = '') {
  const digits = String(label ?? '').length;
  const scale = digits <= 2 ? 1 : digits === 3 ? 0.84 : 0.6;
  return radius * scale;
}

/** Arrowhead dimensions for a leader from a badge of `radius` to a target `distance` away. */
export function badgeArrowShape(radius, distance) {
  const leader = Math.max(0, distance - radius);
  const arrowLength = Math.min(
    Math.max(radius * 0.62, 2.6),
    distance * 0.38,
    leader * 0.55,
  );
  return { arrowLength, arrowWidth: arrowLength * 0.46 };
}

/** Point inside a dimension box where its numeric value starts (reading direction aware). */
function valueAnchorOf(box, item = null) {
  const text =
    [item?.rawText, item?.nominalText, item?.nominalValue]
      .map((value) => String(value ?? '').trim())
      .find((value) => /\d/.test(value)) ?? '';
  const width = box.u1 - box.u0;
  const height = box.vTop - box.vBottom;
  const digit = text.match(/\d/);
  const progress = digit ? clamp((digit.index + 0.5) / text.length, 0.03, 0.97) : 0.5;
  if (height > width * 1.15) {
    return { u: (box.u0 + box.u1) / 2, v: box.vBottom + progress * height };
  }
  return { u: box.u0 + progress * width, v: (box.vBottom + box.vTop) / 2 };
}

function boxExitPoint(box, anchor, badgeU, badgeV, clearance) {
  const uMin = box.u0 - clearance;
  const uMax = box.u1 + clearance;
  const vMin = box.vBottom - clearance;
  const vMax = box.vTop + clearance;
  if (badgeU >= uMin && badgeU <= uMax && badgeV >= vMin && badgeV <= vMax) return null;
  const dx = badgeU - anchor.u;
  const dy = badgeV - anchor.v;
  if (Math.abs(dx) < 1e-9 && Math.abs(dy) < 1e-9) return null;
  let t = Infinity;
  if (dx > 1e-9) t = Math.min(t, (uMax - anchor.u) / dx);
  else if (dx < -1e-9) t = Math.min(t, (uMin - anchor.u) / dx);
  if (dy > 1e-9) t = Math.min(t, (vMax - anchor.v) / dy);
  else if (dy < -1e-9) t = Math.min(t, (vMin - anchor.v) / dy);
  if (!Number.isFinite(t) || t < 0 || t > 1) return null;
  return { u: anchor.u + dx * t, v: anchor.v + dy * t };
}

/** Stop the arrow outside the text box; only an arrow inside the text itself may overlap it. */
function arrowTargetOf(box, anchor, badgeU, badgeV, radius) {
  const clearance = Math.max(1, radius * 0.3);
  const outside =
    boxExitPoint(box, anchor, badgeU, badgeV, clearance) ??
    boxExitPoint(box, anchor, badgeU, badgeV, 0);
  if (outside) return { targetU: outside.u, targetV: outside.v };
  return { targetU: anchor.u, targetV: anchor.v };
}

/**
 * Occupancy map sampled from a rendered page image (top-left origin, matching the preview).
 * Any visible ink pixel marks its cell; an integral image keeps blank-area queries O(1).
 * The paper background is estimated from the bright end of the luminance histogram so gray
 * scans do not turn the whole page into content; pass `threshold` to force a fixed cutoff.
 * Returns null when too much of the page is marked to be a useful whitespace guide.
 */
const CONTENT_BACKGROUND_PERCENTILE = 0.95;
const CONTENT_MIN_CONTRAST = 24;
export const MAX_CONTENT_MAP_OCCUPANCY = 0.6;

export function buildContentMap(
  imageData,
  frame,
  {
    threshold = null,
    minContrast = CONTENT_MIN_CONTRAST,
    maxOccupancy = MAX_CONTENT_MAP_OCCUPANCY,
  } = {},
) {
  const data = imageData?.data;
  const cols = Math.floor(imageData?.width ?? 0);
  const rows = Math.floor(imageData?.height ?? 0);
  if (!data || cols <= 0 || rows <= 0) throw new Error('Missing page image pixels.');
  const histogram = new Uint32Array(256);
  let opaquePixels = 0;
  for (let i = 0; i < cols * rows * 4; i += 4) {
    const alpha = data[i + 3] ?? 255;
    if (alpha <= 16) continue;
    const luminance = data[i] * 0.299 + data[i + 1] * 0.587 + data[i + 2] * 0.114;
    histogram[clamp(Math.round(luminance), 0, 255)]++;
    opaquePixels++;
  }
  let inkThreshold = threshold != null && Number.isFinite(Number(threshold))
    ? Number(threshold)
    : null;
  if (inkThreshold == null) {
    let background = 255;
    if (opaquePixels > 0) {
      const target = Math.max(1, Math.ceil(opaquePixels * CONTENT_BACKGROUND_PERCENTILE));
      let cumulative = 0;
      for (let value = 0; value < 256; value++) {
        cumulative += histogram[value];
        if (cumulative >= target) {
          background = value;
          break;
        }
      }
    }
    const contrast = Number.isFinite(Number(minContrast))
      ? Math.max(0, Number(minContrast))
      : CONTENT_MIN_CONTRAST;
    inkThreshold = Math.max(0, background - contrast);
  }
  const stride = cols + 1;
  const sums = new Uint32Array(stride * (rows + 1));
  for (let y = 0; y < rows; y++) {
    let rowOccupied = 0;
    const rowBase = (y + 1) * stride;
    const previousBase = y * stride;
    for (let x = 0; x < cols; x++) {
      const i = (y * cols + x) * 4;
      const alpha = data[i + 3] ?? 255;
      const luminance =
        data[i] * 0.299 + data[i + 1] * 0.587 + data[i + 2] * 0.114;
      if (alpha > 16 && luminance < inkThreshold) rowOccupied++;
      sums[rowBase + x + 1] = sums[previousBase + x + 1] + rowOccupied;
    }
  }
  const occupied = sums[sums.length - 1];
  const occupancyLimit = Number.isFinite(Number(maxOccupancy))
    ? Number(maxOccupancy)
    : MAX_CONTENT_MAP_OCCUPANCY;
  if (occupied / (cols * rows) > occupancyLimit) return null;
  return { cols, rows, frame: { width: frame.width, height: frame.height }, sums };
}

function occupiedCells(map, u0, u1, v0, v1) {
  if (!map) return 0;
  const { cols, rows, frame, sums } = map;
  const width = frame?.width;
  const height = frame?.height;
  if (!(width > 0) || !(height > 0)) return 0;
  const c0 = clamp(Math.floor((u0 / width) * cols), 0, cols - 1);
  const c1 = clamp(Math.ceil((u1 / width) * cols) - 1, 0, cols - 1);
  const r0 = clamp(Math.floor(((height - v1) / height) * rows), 0, rows - 1);
  const r1 = clamp(Math.ceil(((height - v0) / height) * rows) - 1, 0, rows - 1);
  if (c1 < c0 || r1 < r0) return 0;
  const stride = cols + 1;
  return (
    sums[(r1 + 1) * stride + c1 + 1] -
    sums[r0 * stride + c1 + 1] -
    sums[(r1 + 1) * stride + c0] +
    sums[r0 * stride + c0]
  );
}

function candidateSamples(start, end, step) {
  const count = Math.max(1, Math.ceil(Math.abs(end - start) / step));
  const values = [];
  for (let i = 0; i <= count; i++) values.push(start + ((end - start) * i) / count);
  return values;
}

/**
 * Put a numbered badge beside a dimension's box, moving around badges already on the page.
 * With an occupancy map the circle always lands in whitespace clear of drawing text and
 * graphics. Reader coordinates have their origin at the bottom left of the upright page.
 */
export function placeBadge(box, radius, frame, placed = [], occupancy = null, target = null) {
  const gap = Math.max(4.5, radius * 1.15);
  const margin = Math.min(radius + 2, frame.width / 2, frame.height / 2);
  const clearance = Math.max(0.75, radius * 0.12);
  const midU = (box.u0 + box.u1) / 2;
  const midV = (box.vBottom + box.vTop) / 2;
  const minU = margin;
  const maxU = Math.max(minU, frame.width - margin);
  const minV = margin;
  const maxV = Math.max(minV, frame.height - margin);
  const clampSpot = (u, v) => ({
    u: clamp(u, minU, maxU),
    v: clamp(v, minV, maxV),
  });
  const clear = (candidate) =>
    placed.every(
      (other) => Math.hypot(candidate.u - other.u, candidate.v - other.v) >= radius * 2 + 1,
    );
  const besideBox = (candidate) =>
    candidate.u + radius <= box.u0 ||
    candidate.u - radius >= box.u1 ||
    candidate.v + radius <= box.vBottom ||
    candidate.v - radius >= box.vTop;
  const anchor = target
    ? {
        u: clamp(target.u, box.u0, box.u1),
        v: clamp(target.v, box.vBottom, box.vTop),
      }
    : null;
  const focusOf = (candidate) =>
    anchor ?? {
      u: clamp(candidate.u, box.u0, box.u1),
      v: clamp(candidate.v, box.vBottom, box.vTop),
    };
  const targetOf = (candidate) =>
    arrowTargetOf(box, focusOf(candidate), candidate.u, candidate.v, radius);
  const overlapOf = (candidate) =>
    occupiedCells(
      occupancy,
      candidate.u - radius - clearance,
      candidate.u + radius + clearance,
      candidate.v - radius - clearance,
      candidate.v + radius + clearance,
    );
  const distanceOf = (candidate) => {
    const focus = focusOf(candidate);
    return Math.hypot(candidate.u - focus.u, candidate.v - focus.v);
  };
  const finish = (candidate) => ({
    u: candidate.u,
    v: candidate.v,
    ...targetOf(candidate),
  });

  const pickBlank = (rawCandidates) => {
    let best = null;
    let bestDistance = Infinity;
    for (const raw of rawCandidates) {
      const candidate = clampSpot(raw.u, raw.v);
      if (!besideBox(candidate) || !clear(candidate) || overlapOf(candidate) !== 0) continue;
      const distance = distanceOf(candidate);
      if (distance < bestDistance - 1e-9) {
        best = candidate;
        bestDistance = distance;
      }
    }
    return best;
  };

  const step = Math.max(radius * 0.5, 2);
  const maxOffset = Math.hypot(frame.width, frame.height);
  let fallback = null;
  let fallbackOverlap = Infinity;
  let fallbackDistance = Infinity;
  const considerFallback = (candidate) => {
    const overlap = overlapOf(candidate);
    const distance = distanceOf(candidate);
    if (
      overlap < fallbackOverlap ||
      (overlap === fallbackOverlap && distance < fallbackDistance - 1e-9)
    ) {
      fallback = candidate;
      fallbackOverlap = overlap;
      fallbackDistance = distance;
    }
  };

  for (let offset = radius + gap; offset <= maxOffset + radius; offset += step) {
    const left = box.u0 - offset;
    const right = box.u1 + offset;
    const bottom = box.vBottom - offset;
    const top = box.vTop + offset;
    const horizontal = candidateSamples(left, right, step);
    const vertical = candidateSamples(bottom, top, step);
    const ring = [];
    for (const u of horizontal) ring.push({ u, v: top }, { u, v: bottom });
    for (const v of vertical) ring.push({ u: left, v }, { u: right, v });
    const chosen = pickBlank(ring);
    if (chosen) return finish(chosen);
    if (fallback) continue;
    let ringFallback = null;
    let ringOverlap = Infinity;
    let ringDistance = Infinity;
    for (const raw of ring) {
      const candidate = clampSpot(raw.u, raw.v);
      if (!besideBox(candidate) || !clear(candidate)) continue;
      const overlap = overlapOf(candidate);
      const distance = distanceOf(candidate);
      if (
        overlap < ringOverlap ||
        (overlap === ringOverlap && distance < ringDistance - 1e-9)
      ) {
        ringFallback = candidate;
        ringOverlap = overlap;
        ringDistance = distance;
      }
    }
    if (ringFallback) {
      fallback = ringFallback;
      fallbackOverlap = ringOverlap;
      fallbackDistance = ringDistance;
    }
  }

  if (fallback) return finish(fallback);
  const base = [
    [box.u0 - radius - gap, box.vTop + radius + gap],
    [box.u1 + radius + gap, box.vTop + radius + gap],
    [box.u0 - radius - gap, box.vBottom - radius - gap],
    [box.u1 + radius + gap, box.vBottom - radius - gap],
    [box.u0 - radius - gap, midV],
    [box.u1 + radius + gap, midV],
    [midU, box.vTop + radius + gap],
    [midU, box.vBottom - radius - gap],
  ].map(([u, v]) => clampSpot(u, v));
  for (const candidate of base) {
    if (besideBox(candidate) && clear(candidate)) considerFallback(candidate);
  }
  const chosen =
    fallback ?? base.find((candidate) => besideBox(candidate) && clear(candidate)) ?? base[0];
  return finish(chosen);
}

/** A manually dragged badge position (normalized 0-1000, reader coordinates) on the page. */
export function manualBadgeSpot(box, radius, frame, badgeU, badgeV, target = null) {
  const margin = Math.min(radius + 2, frame.width / 2, frame.height / 2);
  const u = clamp((clamp(badgeU, 0, 1000) / 1000) * frame.width, margin, Math.max(margin, frame.width - margin));
  const v = clamp((clamp(badgeV, 0, 1000) / 1000) * frame.height, margin, Math.max(margin, frame.height - margin));
  const anchor = target
    ? {
        u: clamp(target.u, box.u0, box.u1),
        v: clamp(target.v, box.vBottom, box.vTop),
      }
    : {
        u: clamp(u, box.u0, box.u1),
        v: clamp(v, box.vBottom, box.vTop),
      };
  return {
    u,
    v,
    ...arrowTargetOf(box, anchor, u, v, radius),
  };
}

/** Move a normalized dimension target range without resizing it, keeping its edges inside 0-1000. */
export function moveDimensionBox(box, deltaX, deltaY) {
  const shiftX = clamp(Math.round(Number(deltaX) || 0), -box.left, 1000 - box.right);
  const shiftY = clamp(Math.round(Number(deltaY) || 0), -box.top, 1000 - box.bottom);
  return {
    left: box.left + shiftX,
    top: box.top + shiftY,
    right: box.right + shiftX,
    bottom: box.bottom + shiftY,
  };
}

/**
 * Badge, leader line and box for every included row, sharing the same layout between the
 * dialog preview and the numbered PDF. `frames` is a frame or a function mapping a page
 * number (1-based) to its upright frame; `occupancy` is an optional content map or a function
 * mapping a page number to one. Rows with `badgeU`/`badgeV` keep the position dragged by hand.
 */
export function layoutBadges(ordered, frames, occupancy = null) {
  const frameFor = typeof frames === 'function' ? frames : () => frames;
  const occupancyFor = typeof occupancy === 'function' ? occupancy : () => occupancy;
  const placedByPage = new Map();
  return ordered.map((item, index) => {
    const frame = frameFor(item.page);
    const box = boxOf(item, frame);
    const radius = badgeRadius(frame);
    const placed = placedByPage.get(item.page) ?? [];
    const manual = Number.isFinite(item.badgeU) && Number.isFinite(item.badgeV);
    const target = valueAnchorOf(box, item);
    const spot = manual
      ? manualBadgeSpot(box, radius, frame, item.badgeU, item.badgeV, target)
      : placeBadge(box, radius, frame, placed, occupancyFor(item.page), target);
    placed.push({ u: spot.u, v: spot.v });
    placedByPage.set(item.page, placed);
    const seqNo =
      Number.isInteger(item.seqNo) && item.seqNo > 0
        ? item.seqNo
        : DEFAULT_START_NUMBER + index;
    return { item, seqNo, frame, box, radius, ...spot };
  });
}

const MARK_RED = rgb(0.86, 0.13, 0.13);

function drawBadge(page, marker, font) {
  const { frame, radius, u, v, targetU, targetV, seqNo } = marker;
  const center = frame.toPdf(u, v);
  const target = frame.toPdf(targetU, targetV);
  const dx = targetU - u;
  const dy = targetV - v;
  const distance = Math.hypot(dx, dy);
  if (distance > radius) {
    const start = frame.toPdf(
      u + (dx / distance) * radius,
      v + (dy / distance) * radius,
    );
    const strokeWidth = clamp(radius * 0.11, 0.5, 1.2);
    page.drawLine({
      start,
      end: target,
      thickness: strokeWidth,
      color: MARK_RED,
    });
    const { arrowLength, arrowWidth } = badgeArrowShape(radius, distance);
    const baseU = targetU - (dx / distance) * arrowLength;
    const baseV = targetV - (dy / distance) * arrowLength;
    const perpU = (-dy / distance) * arrowWidth;
    const perpV = (dx / distance) * arrowWidth;
    for (const side of [-1, 1]) {
      page.drawLine({
        start: target,
        end: frame.toPdf(baseU + perpU * side, baseV + perpV * side),
        thickness: strokeWidth,
        color: MARK_RED,
      });
    }
  }
  page.drawCircle({
    x: center.x,
    y: center.y,
    size: radius,
    borderColor: MARK_RED,
    borderWidth: clamp(radius * 0.13, 0.5, 1.6),
  });
  const label = String(seqNo);
  const fontSize = badgeLabelFontSize(radius, label);
  const textWidth = font.widthOfTextAtSize(label, fontSize);
  const capHeight = fontSize * 0.718;
  const baseline = frame.toPdf(u - textWidth / 2, v - capHeight / 2);
  page.drawText(label, {
    x: baseline.x,
    y: baseline.y,
    size: fontSize,
    font,
    color: MARK_RED,
    rotate: degrees(frame.rotation),
  });
}

/**
 * Return a new PDF with numbered badges and leader lines drawn on the included dimensions;
 * the source bytes and the open document stay as they were. `occupancy` is an optional page
 * content map (or a function returning one per page) used to keep badges in blank space.
 */
export async function annotateDimensions(sourceBytes, items, { occupancy = null } = {}) {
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
  const markers = layoutBadges(ordered, frameFor, occupancy);
  for (const marker of markers) drawBadge(doc.getPage(marker.item.page - 1), marker, font);
  return savePdf(doc);
}
