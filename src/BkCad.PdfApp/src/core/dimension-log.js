/**
 * The dedicated modification log segment (`log.json`) stored inside each `.bk2d` file.
 * It is append-only from file creation onward; each event records enough before/after state
 * to trace edits even after the item ids are renumbered on reopen.
 */
import { dimensionTypeName } from './dimension-recognition.js';

export const BK2D_LOG_ENTRY = 'log.json';
export const BK2D_LOG_FORMAT = 'bk2d-log';
export const BK2D_LOG_VERSION = 1;
export const MAX_DIMENSION_LOG_BYTES = 64 * 1024 * 1024;

const MAX_LOG_EVENTS = 500000;
const invalidFile = () => new Error('This is not a valid BkCad dimension file.');
const newerVersion = () =>
  new Error('The dimension file was created by a newer version of BkCad.');

function isoTime(value = new Date()) {
  if (value instanceof Date) return value.toISOString();
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? new Date().toISOString() : date.toISOString();
}

function cloneJson(value) {
  if (value == null) return null;
  try {
    return JSON.parse(JSON.stringify(value));
  } catch {
    return null;
  }
}

function boxCoord(value) {
  const number = Number(value);
  if (!Number.isFinite(number)) return 0;
  return Math.min(1000, Math.max(0, Math.round(number)));
}

/** A stable reference to a dimension across reopens, based on its page and box. */
export function dimensionItemKey(item) {
  const page = Number.isInteger(item?.page) && item.page > 0 ? item.page : 1;
  return `${page}:${boxCoord(item?.left)},${boxCoord(item?.top)},${boxCoord(item?.right)},${boxCoord(item?.bottom)}`;
}

function itemRef(item) {
  return {
    id: item.id,
    itemKey: dimensionItemKey(item),
    seqNo: Number.isInteger(item.seqNo) ? item.seqNo : 0,
    page: item.page,
    rawText: String(item.rawText ?? ''),
  };
}

export function emptyDimensionLog() {
  return {
    format: BK2D_LOG_FORMAT,
    version: BK2D_LOG_VERSION,
    createdAt: null,
    updatedAt: null,
    events: [],
  };
}

export function createDimensionLog({
  pageCount = 0,
  itemCount = 0,
  truncated = false,
  elapsedMs = 0,
  defaultTolerance = null,
  user = '',
  now = new Date(),
} = {}) {
  const time = isoTime(now);
  const event = {
    seq: 1,
    time,
    action: 'create',
    user: String(user ?? '').trim().slice(0, 128),
    pages: Math.max(0, Math.trunc(Number(pageCount) || 0)),
    dimensions: Math.max(0, Math.trunc(Number(itemCount) || 0)),
    truncated: !!truncated,
    elapsedMs: Math.max(0, Math.trunc(Number(elapsedMs) || 0)),
    defaultTolerance: cloneJson(defaultTolerance),
  };
  return {
    format: BK2D_LOG_FORMAT,
    version: BK2D_LOG_VERSION,
    createdAt: time,
    updatedAt: time,
    events: [event],
  };
}

export function appendDimensionLogEvent(log, event, now = new Date()) {
  if (!log || !Array.isArray(log.events) || !event || typeof event !== 'object')
    throw new Error('The dimension log is invalid.');
  const time = isoTime(now);
  const entry = { ...event, seq: log.events.length + 1, time };
  log.events.push(entry);
  log.updatedAt = time;
  return entry;
}

export function amendDimensionLogEvent(log, event, patch, now = new Date()) {
  if (!event || typeof event !== 'object') return event;
  Object.assign(event, patch);
  const time = isoTime(now);
  event.time = time;
  if (log) log.updatedAt = time;
  return event;
}

export function dimensionItemEditState(item) {
  return {
    type: item.type,
    typeName: dimensionTypeName(item.type),
    isNumeric: !!item.isNumeric,
    inspectTool: item.inspectTool,
    nominalText: String(item.nominalText ?? ''),
    nominalValue: String(item.nominalValue ?? ''),
    upperTolerance: String(item.upperTolerance ?? ''),
    lowerTolerance: String(item.lowerTolerance ?? ''),
  };
}

export function dimensionItemSnapshot(item) {
  const snapshot = {
    id: item.id,
    itemKey: dimensionItemKey(item),
    seqNo: Number.isInteger(item.seqNo) ? item.seqNo : 0,
    page: item.page,
    left: boxCoord(item.left),
    top: boxCoord(item.top),
    right: boxCoord(item.right),
    bottom: boxCoord(item.bottom),
    type: item.type,
    typeName: dimensionTypeName(item.type),
    isNumeric: !!item.isNumeric,
    nominalText: String(item.nominalText ?? ''),
    nominalValue: String(item.nominalValue ?? ''),
    upperTolerance: String(item.upperTolerance ?? ''),
    lowerTolerance: String(item.lowerTolerance ?? ''),
    inspectTool: Number.isInteger(item.inspectTool) ? item.inspectTool : 0,
    importance: [0, 1, 2].includes(item.importance) ? item.importance : 0,
    remarks: String(item.remarks ?? ''),
    rawText: String(item.rawText ?? ''),
    included: !!item.included,
  };
  if (Number.isFinite(item.badgeU) && Number.isFinite(item.badgeV)) {
    snapshot.badgeU = item.badgeU;
    snapshot.badgeV = item.badgeV;
  }
  return snapshot;
}

export function logFieldUpdate(log, item, field, from, to, now = new Date()) {
  return appendDimensionLogEvent(
    log,
    {
      action: 'update',
      ...itemRef(item),
      field,
      from,
      to,
    },
    now,
  );
}

export function logTypeChange(log, item, before, now = new Date()) {
  if (!before || typeof before !== 'object') return null;
  const after = dimensionItemEditState(item);
  if (JSON.stringify(before) === JSON.stringify(after)) return null;
  return appendDimensionLogEvent(
    log,
    {
      action: 'set-type',
      ...itemRef(item),
      from: before,
      to: after,
    },
    now,
  );
}

export function logBadgeMove(log, item, { from = null, to, event = null, now = new Date() } = {}) {
  if (!to || !Number.isFinite(to.u) || !Number.isFinite(to.v)) return event;
  const position = { u: to.u, v: to.v };
  if (event) {
    if (event.to?.u === position.u && event.to?.v === position.v) return event;
    return amendDimensionLogEvent(log, event, { to: position }, now);
  }
  const previous =
    from && Number.isFinite(from.u) && Number.isFinite(from.v)
      ? { u: from.u, v: from.v }
      : null;
  return appendDimensionLogEvent(
    log,
    {
      action: 'move-badge',
      ...itemRef(item),
      from: previous,
      to: position,
    },
    now,
  );
}

export function logAdd(log, item, now = new Date()) {
  return appendDimensionLogEvent(
    log,
    {
      action: 'add',
      ...itemRef(item),
      item: dimensionItemSnapshot(item),
    },
    now,
  );
}

export function logDelete(log, item, now = new Date()) {
  return appendDimensionLogEvent(
    log,
    {
      action: 'delete',
      ...itemRef(item),
      item: dimensionItemSnapshot(item),
    },
    now,
  );
}

function normalizeEvents(events, fail) {
  if (!Array.isArray(events) || events.length > MAX_LOG_EVENTS) throw fail();
  return events.map((event, index) => {
    if (!event || typeof event !== 'object' || Array.isArray(event)) throw fail();
    if (typeof event.time !== 'string' || !event.time) throw fail();
    if (typeof event.action !== 'string' || !event.action) throw fail();
    return { ...event, seq: index + 1 };
  });
}

/** Validate and clean a log read from `.bk2d`. */
export function parseDimensionLog(raw) {
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) throw invalidFile();
  if (raw.format !== BK2D_LOG_FORMAT) throw invalidFile();
  if (!Number.isInteger(raw.version) || raw.version < 1) throw invalidFile();
  if (raw.version > BK2D_LOG_VERSION) throw newerVersion();
  const events = normalizeEvents(raw.events, invalidFile);
  return {
    format: BK2D_LOG_FORMAT,
    version: BK2D_LOG_VERSION,
    createdAt: typeof raw.createdAt === 'string' ? raw.createdAt : null,
    updatedAt: typeof raw.updatedAt === 'string' ? raw.updatedAt : null,
    events,
  };
}

/** Validate a log before writing it into a `.bk2d` archive. */
export function normalizeDimensionLog(log) {
  const fail = () => new Error('The dimension log could not be written.');
  if (!log || typeof log !== 'object' || Array.isArray(log)) throw fail();
  if (log.format !== BK2D_LOG_FORMAT || log.version !== BK2D_LOG_VERSION) throw fail();
  const events = normalizeEvents(log.events, fail);
  return {
    format: BK2D_LOG_FORMAT,
    version: BK2D_LOG_VERSION,
    createdAt: typeof log.createdAt === 'string' ? log.createdAt : null,
    updatedAt: typeof log.updatedAt === 'string' ? log.updatedAt : null,
    events,
  };
}
