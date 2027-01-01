/**
 * The recognized-dimensions editor, shown in its own desktop window. Edits are saved into a
 * `.bk2d` file: the page preview is the bottom image and the markers are redrawn from `items`.
 */
import { button, el, icon, iconButton, modal, toast as uiToast } from './lib/ui.js';
import { t } from './lib/i18n.js';
import {
  DEFAULT_SHORTCUTS,
  keyFromEvent,
  matchShortcut,
  normalizeShortcuts,
} from './lib/shortcuts.js';
import {
  DEFAULT_INCREMENT,
  DEFAULT_START_NUMBER,
  DIMENSION_IMPORTANCE,
  DIMENSION_TYPE_NAMES,
  INSPECT_TOOL_NAMES,
  MAX_INCREMENT,
  MAX_START_NUMBER,
  QUANTITY_INSPECT_TOOL,
  appendDimensionChangeLog,
  applyDimensionType,
  applyQuantityDimensionDefaults,
  badgeArrowShape,
  badgeLabelFontSize,
  buildContentMap,
  createManualDimension,
  defaultInspectTool,
  dimensionTypeName,
  formatDecimal,
  isNumericDimensionType,
  isQuantityDimensionType,
  isValidIncrement,
  isValidStartNumber,
  layoutBadges,
  moveDimensionBox,
  newDimensionChangeLog,
  nextDimensionNumber,
  normalizeManualDimensionNumbers,
  orderedDimensions,
  parseDecimalInput,
  renumberDimensions,
  sortDimensions,
} from './core/dimension-recognition.js';
import {
  BK2D_MIME,
  buildDimensionFileBytes,
  dimensionFileName,
  readDefaultTolerance,
} from './core/dimension-file.js';
import {
  createDimensionLog,
  emptyDimensionLog,
  logAdd,
  logDelete,
} from './core/dimension-log.js';

const SVG_NS = 'http://www.w3.org/2000/svg';
function svgEl(tag, attrs = {}) {
  const node = document.createElementNS(SVG_NS, tag);
  for (const [key, value] of Object.entries(attrs))
    if (value != null) node.setAttribute(key, String(value));
  return node;
}

function selectInput(id, options, value) {
  return el(
    'select',
    { id, class: 'input' },
    ...options.map(([key, label]) =>
      el('option', { value: key, selected: key === value }, label),
    ),
  );
}

/** Sample the rendered page so badge placement can keep labels off drawing content. */
export async function previewContentMap(blob, frame) {
  if (typeof createImageBitmap !== 'function' || typeof document === 'undefined') return null;
  const bitmap = await createImageBitmap(blob);
  try {
    const scale = Math.min(1, 900 / Math.max(bitmap.width, bitmap.height));
    const width = Math.max(1, Math.round(bitmap.width * scale));
    const height = Math.max(1, Math.round(bitmap.height * scale));
    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const context = canvas.getContext('2d', { willReadFrequently: true });
    if (!context) return null;
    context.fillStyle = '#ffffff';
    context.fillRect(0, 0, width, height);
    context.drawImage(bitmap, 0, 0, width, height);
    return buildContentMap(context.getImageData(0, 0, width, height), frame);
  } finally {
    bitmap.close?.();
  }
}

const ZOOM_LEVELS = [0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4];
const MAX_HISTORY = 100;

const DEFAULT_TOLERANCE_KIND_LABELS = Object.freeze({
  ISO2768F: 'ISO 2768-F',
  ISO2768M: 'ISO 2768-M',
  IT10: 'IT10',
  IT11: 'IT11',
  IT12: 'IT12',
});

const LOG_IMPORTANCE_LABELS = Object.freeze(['General', 'Major', 'Critical']);

function defaultToleranceDetail(info) {
  if (!info || typeof info !== 'object') return '';
  const kind = String(info.kind ?? '').trim();
  if (!kind) return '';
  const count = Math.max(0, Math.trunc(Number(info.appliedCount) || 0));
  const source = String(info.source ?? '').trim();
  if (source === 'iso2768F' || source.toLowerCase() === 'iso2768f') {
    return t(`Not specified on drawing · ISO 2768-F · ${count} dimensions filled`);
  }
  const detail = String(info.rawText ?? '').trim() || DEFAULT_TOLERANCE_KIND_LABELS[kind] || kind;
  return t(`${detail} · ${count} dimensions filled`);
}

function defaultToleranceName(info) {
  if (!info || typeof info !== 'object') return '';
  const kind = String(info.kind ?? '').trim();
  if (!kind) return '';
  const source = String(info.source ?? '').trim();
  if (source === 'iso2768F' || source.toLowerCase() === 'iso2768f') {
    return t('ISO 2768-F (not specified on drawing)');
  }
  return String(info.rawText ?? '').trim() || DEFAULT_TOLERANCE_KIND_LABELS[kind] || kind;
}

/** Banner text explaining which default tolerance filled the rows and how many were filled. */
export function defaultToleranceMessage(info) {
  const detail = defaultToleranceDetail(info);
  return detail ? t(`Default tolerance: ${detail}`) : '';
}

function drawingToleranceDeclaration(value) {
  if (!value || typeof value !== 'object') return null;
  const kind = typeof value.kind === 'string' ? value.kind.trim() : '';
  const source = typeof value.source === 'string' ? value.source.trim().toLowerCase() : '';
  if (!kind || kind.toUpperCase() === 'NONE' || source !== 'drawing') return null;
  return {
    kind,
    source: 'drawing',
    rawText: typeof value.rawText === 'string' ? value.rawText.trim() : '',
    ranges: Array.isArray(value.ranges)
      ? value.ranges.filter((range) => range && typeof range === 'object')
      : [],
  };
}

/** Build the request payload for recalculating all dimension tolerances through the API. */
export function buildToleranceRecalcRequest(items, defaultTolerance = null) {
  const dimensions = (Array.isArray(items) ? items : []).map((item, index) => {
    const type = Number.isInteger(item?.type) ? item.type : Number(item?.type) || 0;
    const quantity = isQuantityDimensionType(type);
    const isNumeric = quantity
      ? true
      : typeof item?.isNumeric === 'boolean'
        ? item.isNumeric
        : isNumericDimensionType(type);
    return {
      index,
      type,
      isNumeric,
      nominalValue: parseDecimalInput(item?.nominalValue) ?? 0,
      upperTolerance: quantity
        ? 0
        : Math.abs(parseDecimalInput(item?.upperTolerance) ?? 0),
      lowerTolerance: quantity
        ? 0
        : Math.abs(parseDecimalInput(item?.lowerTolerance) ?? 0),
    };
  });
  const request = { dimensions };
  const declaration = drawingToleranceDeclaration(defaultTolerance);
  if (declaration) {
    request.drawingDefaultTolerance = {
      kind: declaration.kind,
      rawText: declaration.rawText,
      ranges: declaration.ranges.map((range) => {
        const max = range.maxSize;
        const maxSize =
          max == null || max === '' || !Number.isFinite(Number(max)) ? null : Number(max);
        return {
          minSize: Math.max(0, Number(range.minSize) || 0),
          maxSize,
          upperTolerance: Math.abs(Number(range.upperTolerance) || 0),
          lowerTolerance: Math.abs(Number(range.lowerTolerance) || 0),
        };
      }),
    };
  }
  return request;
}

/** Apply recalculated tolerances to matching numeric rows; returns how many rows changed. */
export function applyRecalculatedTolerances(items, result, user = '', now = new Date()) {
  if (!Array.isArray(items)) return 0;
  const rows = Array.isArray(result?.tolerances) ? result.tolerances : [];
  let changedCount = 0;
  for (const row of rows) {
    if (!row || typeof row !== 'object') continue;
    const index = Number(row.index);
    if (!Number.isInteger(index) || index < 0 || index >= items.length) continue;
    const item = items[index];
    if (!item || typeof item !== 'object') continue;
    const quantity = isQuantityDimensionType(Number(item.type));
    const isNumeric =
      quantity ||
      (typeof item.isNumeric === 'boolean'
        ? item.isNumeric
        : isNumericDimensionType(Number(item.type)));
    if (!isNumeric) continue;
    const upperValue = Number(row.upperTolerance);
    const lowerValue = Number(row.lowerTolerance);
    if (!Number.isFinite(upperValue) || !Number.isFinite(lowerValue)) continue;
    if (quantity) {
      if (item.upperTolerance === '0' && item.lowerTolerance === '0') continue;
      item.upperTolerance = '0';
      item.lowerTolerance = '0';
      appendDimensionChangeLog(item, user, now);
      changedCount += 1;
      continue;
    }
    if (upperValue === 0 && lowerValue === 0) continue;
    const currentUpper = Math.abs(parseDecimalInput(item.upperTolerance) ?? 0);
    const currentLower = Math.abs(parseDecimalInput(item.lowerTolerance) ?? 0);
    if (
      formatDecimal(currentUpper) === formatDecimal(Math.abs(upperValue)) &&
      formatDecimal(currentLower) === formatDecimal(Math.abs(lowerValue))
    ) {
      continue;
    }
    item.upperTolerance = formatDecimal(Math.abs(upperValue));
    item.lowerTolerance = formatDecimal(Math.abs(lowerValue));
    appendDimensionChangeLog(item, user, now);
    changedCount += 1;
  }
  return changedCount;
}

function formatLogTime(value) {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '—';
  const pad = (part) => String(part).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())} ${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`;
}

const FILE_LOG_ACTIONS = new Set(['create', 'create-manual', 'add', 'delete']);

/** Human-readable description of a file-level event from the `.bk2d` modification log. */
export function dimensionLogDescription(event) {
  if (!event || typeof event !== 'object') return '';
  const seqNo = Number.isInteger(event.seqNo)
    ? event.seqNo
    : Number.isInteger(event.item?.seqNo)
      ? event.item.seqNo
      : 0;
  const number = seqNo > 0 ? seqNo : null;
  switch (event.action) {
    case 'create': {
      const pages = Math.max(0, Math.trunc(Number(event.pages) || 0));
      const dimensions = Math.max(0, Math.trunc(Number(event.dimensions) || 0));
      const user = String(event.user ?? '').trim().slice(0, 128) || t('Unknown user');
      const tolerance = defaultToleranceName(event.defaultTolerance) || t('Not recognized');
      const filled = Math.max(
        0,
        Math.trunc(Number(event.defaultTolerance?.appliedCount) || 0),
      );
      return pages > 1
        ? t(
            `User ${user} called dimension recognition: ${pages} pages, ${dimensions} dimensions recognized. Default drawing tolerance: ${tolerance}, ${filled} items filled.`,
          )
        : t(
            `User ${user} called dimension recognition: page 1, ${dimensions} dimensions recognized. Default drawing tolerance: ${tolerance}, ${filled} items filled.`,
          );
    }
    case 'create-manual': {
      const pages = Math.max(0, Math.trunc(Number(event.pages) || 0));
      const user = String(event.user ?? '').trim().slice(0, 128) || t('Unknown user');
      return pages > 1
        ? t(
            `User ${user} opened the dimension editor: ${pages} pages, all dimensions placed by hand.`,
          )
        : t(`User ${user} opened the dimension editor: page 1, all dimensions placed by hand.`);
    }
    case 'add':
      return number == null ? t('Added number') : t(`Added number #${number}`);
    case 'delete':
      return number == null ? t('Deleted number') : t(`Deleted number #${number}`);
    default:
      return String(event.action ?? '');
  }
}

export function openDimensionResultsDialog({
  name,
  pageNumber,
  frame,
  previewBlob,
  contentMap,
  pages: inputPages,
  initialItems,
  truncated,
  elapsedMs,
  defaultTolerance: inputDefaultTolerance = null,
  autoNumber: initialAutoNumber = true,
  startNumber: initialStartNumber = DEFAULT_START_NUMBER,
  increment: initialIncrement = DEFAULT_INCREMENT,
  user = '',
  manual = false,
  log: inputLog = null,
  savedPath: initialSavedPath = null,
  savedName: initialSavedName = null,
  sourcePath = null,
  writeFile,
  toast = uiToast,
  isAlive = () => true,
  dialogOptions = {},
  onClosed = null,
  onDirtyChange = null,
  onStateChange = null,
  shortcuts: inputShortcuts = null,
  openFile = null,
  recalculateTolerance = null,
}) {
  let items = initialItems;
  let activeId = null;
  let addingNumber = false;
  let autoNumber = initialAutoNumber !== false;
  let startNumber = isValidStartNumber(initialStartNumber)
    ? initialStartNumber
    : DEFAULT_START_NUMBER;
  let increment = isValidIncrement(initialIncrement) ? initialIncrement : DEFAULT_INCREMENT;
  let logRendered = false;
  let working = false;
  let workingMessage = 'Saving…';
  let defaultTolerance = readDefaultTolerance(inputDefaultTolerance);
  let drawingDefaultTolerance = drawingToleranceDeclaration(defaultTolerance);
  let picker = null;
  let dialog = null;
  let closingPrompt = false;
  let savedPath = initialSavedPath || null;
  let savedName = initialSavedName || null;
  const openedAt = new Date();
  items = (Array.isArray(initialItems) ? initialItems : [])
    .filter((entry) => entry && typeof entry === 'object')
    .map((entry) => {
      const item = { ...entry };
      if (typeof item.isNumeric !== 'boolean')
        item.isNumeric = isNumericDimensionType(item.type);
      if (typeof item.isActive !== 'boolean') item.isActive = true;
      item.changeLog = String(item.changeLog ?? '');
      if (!Number.isInteger(item.inspectTool) || !INSPECT_TOOL_NAMES[item.inspectTool])
        item.inspectTool = defaultInspectTool(item.type, item.isNumeric);
      if (isQuantityDimensionType(item.type)) applyQuantityDimensionDefaults(item);
      return item;
    });
  if (autoNumber) renumberDimensions(items, startNumber, increment);
  else normalizeManualDimensionNumbers(items, startNumber, increment);
  if (!savedPath) {
    for (const item of items) {
      if (!item.changeLog.trim())
        item.changeLog = newDimensionChangeLog(item.seqNo, user, openedAt);
    }
  }
  let dirty = !savedPath;
  let statusMessage = '';
  let statusTimer = null;
  let activeShortcuts = normalizeShortcuts(inputShortcuts);
  const undoStack = [];
  const redoStack = [];
  let typingKey = null;
  const pages =
    Array.isArray(inputPages) && inputPages.length
      ? inputPages.map((page, index) => ({
          pageNumber:
            Number.isInteger(page?.pageNumber) && page.pageNumber > 0
              ? page.pageNumber
              : index + 1,
          frame: page.frame,
          previewBlob: page.previewBlob,
          contentMap: page.contentMap ?? null,
        }))
      : [
          {
            pageNumber: Number.isInteger(pageNumber) && pageNumber > 0 ? pageNumber : 1,
            frame,
            previewBlob,
            contentMap: contentMap ?? null,
          },
        ];
  let log =
    inputLog && typeof inputLog === 'object'
      ? inputLog
      : savedPath
        ? emptyDimensionLog()
        : createDimensionLog({
            pageCount: pages.length,
            itemCount: items.length,
            truncated,
            elapsedMs,
            defaultTolerance,
            user,
            manual,
          });
  const stateSnapshot = () =>
    JSON.stringify({
      items,
      log,
      defaultTolerance,
      drawingDefaultTolerance,
      autoNumber,
      startNumber,
      increment,
    });
  let savedStateKey = stateSnapshot();
  const previewUrls = pages.map((page) => URL.createObjectURL(page.previewBlob));
  const pageByNumber = new Map(pages.map((page) => [page.pageNumber, page]));
  const frameForPage = (page) => pageByNumber.get(page)?.frame ?? pages[0].frame;
  const occupancyForPage = (page) => pageByNumber.get(page)?.contentMap ?? null;
  const multiPage = pages.length > 1;

  const pageViews = pages.map((page, index) => {
    const img = el('img', { src: previewUrls[index], draggable: 'false' });
    img.alt = t('Drawing preview');
    const overlay = svgEl('svg', {
      class: 'dimension-overlay',
      viewBox: `0 0 ${page.frame.width} ${page.frame.height}`,
      preserveAspectRatio: 'none',
      'aria-hidden': 'true',
    });
    const element = el(
      'div',
      { class: 'dimension-preview-page', 'data-page': String(page.pageNumber) },
      img,
      overlay,
      multiPage
        ? el('span', { class: 'dimension-preview-page-label' }, `Page ${page.pageNumber}`)
        : null,
    );
    return { ...page, img, overlay, element };
  });
  const preview = el(
    'div',
    { class: 'dimension-preview' },
    ...pageViews.map((view) => view.element),
  );
  const previewScroll = el('div', { class: 'dimension-preview-scroll' }, preview);
  let zoomLevel = 1;
  let pan = null;
  let badgeDrag = null;
  let lastStateJson = '';
  const lifecycle = new AbortController();
  const zoomStatus = el('span', { class: 'dimension-zoom-status' });
  const addHint = el(
    'p',
    { class: 'dimension-add-hint', role: 'status', hidden: true },
    'Click a page to place a new number. Press Esc to cancel.',
  );
  const previewPane = el(
    'section',
    { class: 'dimension-pane' },
    el(
      'div',
      { class: 'dimension-pane-head' },
      el('span', { class: 'dimension-pane-title' }, 'Drawing preview'),
      zoomStatus,
    ),
    addHint,
    previewScroll,
  );

  const list = el('div', { class: 'dimension-list' });
  const listPane = el(
    'section',
    { class: 'dimension-pane' },
    el(
      'div',
      { class: 'dimension-pane-head' },
      el('span', { class: 'dimension-pane-title' }, 'Dimensions'),
    ),
    list,
  );

  const warning = truncated
    ? el(
        'p',
        { class: 'dimension-warning', role: 'status' },
        'The model reached its output limit, so some dimensions may be missing from this list.',
      )
    : null;
  const defaultToleranceNote = el('p', {
    class: 'dimension-default-tolerance',
    role: 'status',
  });
  function renderDefaultTolerance() {
    const text = defaultToleranceDetail(defaultTolerance);
    defaultToleranceNote.textContent = text || t('No default tolerance');
    defaultToleranceNote.classList.toggle('is-empty', !text);
  }
  renderDefaultTolerance();
  const startNumberInput = el('input', {
    type: 'text',
    class: 'input dimension-numbering-input',
    inputmode: 'numeric',
    maxlength: String(MAX_START_NUMBER).length,
    autocomplete: 'off',
    spellcheck: 'false',
    'aria-label': 'Start number',
    value: String(startNumber),
  });
  const incrementInput = el('input', {
    type: 'text',
    class: 'input dimension-numbering-input',
    inputmode: 'numeric',
    maxlength: String(MAX_INCREMENT).length,
    autocomplete: 'off',
    spellcheck: 'false',
    'aria-label': 'Increment',
    value: String(increment),
  });
  const logCount = el('span', { class: 'dimension-log-count' });
  const logList = el('ol', {
    class: 'dimension-log-list',
    'aria-label': 'Modification log',
  });
  const sidebar = el(
    'aside',
    { class: 'dimension-sidebar' },
    el(
      'section',
      { class: 'dimension-sidebar-section dimension-default-tolerance-card' },
      el('h3', { class: 'dimension-sidebar-title' }, 'Default tolerance'),
      defaultToleranceNote,
    ),
    el(
      'section',
      { class: 'dimension-sidebar-section dimension-numbering-card' },
      el('h3', { class: 'dimension-sidebar-title' }, 'Numbering'),
      el(
        'div',
        { class: 'dimension-numbering-fields' },
        el(
          'label',
          { class: 'dimension-numbering-field' },
          el('span', { class: 'dimension-numbering-label' }, 'Start number'),
          startNumberInput,
        ),
        el(
          'label',
          { class: 'dimension-numbering-field' },
          el('span', { class: 'dimension-numbering-label' }, 'Increment'),
          incrementInput,
        ),
      ),
      el(
        'p',
        { class: 'dimension-numbering-hint' },
        'Start (1-999) and increment (1-10) used by automatic numbering.',
      ),
    ),
    el(
      'section',
      { class: 'dimension-sidebar-section dimension-log-section' },
      el(
        'div',
        { class: 'dimension-sidebar-head' },
        el('h3', { class: 'dimension-sidebar-title' }, 'Modification log'),
        logCount,
      ),
      logList,
    ),
  );
  const columns = el(
    'div',
    { class: 'dimension-columns' },
    sidebar,
    previewPane,
    listPane,
  );
  const body = el(
    'div',
    { class: 'dimension-dialog-body' },
    warning,
    columns,
  );

  const summary = el('span', { class: 'dimension-summary', role: 'status' });
  const actions = el('div', { class: 'dimension-actions-inner' }, summary);

  // The window is also opened straight from a PDF, with nothing recognized: then it is a plain
  // dimension editor and every number is placed by hand.
  const dialogTitle = manual ? 'Dimension editor' : 'Confirm recognized dimensions';
  dialog = modal(dialogTitle, body, [actions], dialogOptions);
  dialog.classList.add('dimension-dialog');
  const closeBtn = dialog.querySelector('.dialog-head .icon-btn');

  dialog.addEventListener(
    'cancel',
    (event) => {
      if (working) {
        event.preventDefault();
        return;
      }
      if (picker) {
        event.preventDefault();
        closePicker(true);
        return;
      }
      if (addingNumber) {
        event.preventDefault();
        setAddMode(false);
        return;
      }
      event.preventDefault();
      void requestClose();
    },
  );
  const blockWhileWorking = (event) => {
    if (!working) return;
    event.preventDefault();
    event.stopImmediatePropagation();
  };
  dialog.addEventListener('pointerdown', blockWhileWorking, true);
  dialog.addEventListener('click', blockWhileWorking, true);
  dialog.addEventListener(
    'click',
    (event) => {
      const target = event.target instanceof Element ? event.target : null;
      const closeControl = target?.closest('.dialog-head .icon-btn');
      const backdrop = event.target === dialog && isOutsideDialog(event);
      if (!closeControl && !backdrop) return;
      event.preventDefault();
      event.stopImmediatePropagation();
      void requestClose();
    },
    true,
  );
  dialog.addEventListener(
    'close',
    () => {
      if (statusTimer) {
        clearTimeout(statusTimer);
        statusTimer = null;
      }
      closePicker(false);
      lifecycle.abort();
      for (const url of previewUrls) URL.revokeObjectURL(url);
      onClosed?.();
    },
    { once: true },
  );

  function isOutsideDialog(event) {
    const rect = dialog.getBoundingClientRect();
    return (
      event.clientX < rect.left ||
      event.clientX > rect.right ||
      event.clientY < rect.top ||
      event.clientY > rect.bottom
    );
  }

  function clearFeedback() {
    const feedback = dialog.querySelector('.dialog-error');
    if (!feedback) return;
    feedback.hidden = true;
    feedback.textContent = '';
  }

  function showFeedback(message) {
    const feedback = dialog.querySelector('.dialog-error');
    if (!feedback) return;
    feedback.textContent = t(message);
    feedback.hidden = false;
    feedback.scrollIntoView({ block: 'nearest' });
  }

  function updateTitle() {
    if (!dialog) return;
    const heading = dialog.querySelector('.dialog-head h2');
    if (heading) heading.textContent = savedName || t(dialogTitle);
    const base = savedName || dimensionFileName(name);
    document.title = `${dirty ? '* ' : ''}${base}`;
  }

  function emitState() {
    if (!onStateChange) return;
    const total = items.length;
    const selected = items.filter((item) => item.included).length;
    const state = {
      title: savedName || dimensionFileName(name),
      dirty,
      saved: !!savedPath,
      busy: working,
      addingNumber,
      autoNumber,
      startNumber,
      increment,
      total,
      selected,
      allSelected: total > 0 && selected === total,
      canUndo: !working && undoStack.length > 0,
      canRedo: !working && redoStack.length > 0,
      zoomLevel,
      canZoomIn: !working && zoomLevel < ZOOM_LEVELS[ZOOM_LEVELS.length - 1] - 1e-6,
      canZoomOut: !working && zoomLevel > ZOOM_LEVELS[0] + 1e-6,
      canFitWidth: !working && Math.abs(zoomLevel - 1) > 1e-6,
    };
    const json = JSON.stringify(state);
    if (json === lastStateJson) return;
    lastStateJson = json;
    onStateChange(state);
  }

  function setDirty(value) {
    const next = !!value;
    if (dirty !== next) {
      dirty = next;
      updateTitle();
      onDirtyChange?.(dirty);
    }
    emitState();
  }

  function markDirty() {
    clearStatus();
    clearFeedback();
    setDirty(true);
  }

  function pushHistory(stack, snapshot) {
    stack.push(snapshot);
    if (stack.length > MAX_HISTORY) stack.shift();
  }

  function recordHistory(nextTypingKey = null) {
    pushHistory(undoStack, stateSnapshot());
    redoStack.length = 0;
    typingKey = nextTypingKey;
  }

  function restoreSnapshot(snapshot) {
    const parsed = JSON.parse(snapshot);
    if (badgeDrag) {
      const drag = badgeDrag;
      badgeDrag = null;
      try {
        preview.releasePointerCapture?.(drag.pointerId);
      } catch {}
    }
    if (pan) endPan({});
    closePicker(false);
    setAddMode(false);
    typingKey = null;
    items = Array.isArray(parsed.items) ? parsed.items : [];
    autoNumber =
      typeof parsed.autoNumber === 'boolean' ? parsed.autoNumber : initialAutoNumber !== false;
    startNumber = isValidStartNumber(parsed.startNumber)
      ? parsed.startNumber
      : DEFAULT_START_NUMBER;
    increment = isValidIncrement(parsed.increment) ? parsed.increment : DEFAULT_INCREMENT;
    startNumberInput.value = String(startNumber);
    startNumberInput.removeAttribute('aria-invalid');
    incrementInput.value = String(increment);
    incrementInput.removeAttribute('aria-invalid');
    defaultTolerance = readDefaultTolerance(parsed.defaultTolerance);
    drawingDefaultTolerance =
      drawingToleranceDeclaration(parsed.drawingDefaultTolerance) ??
      drawingToleranceDeclaration(defaultTolerance);
    log =
      parsed.log && typeof parsed.log === 'object' ? parsed.log : emptyDimensionLog();
    if (!items.some((item) => item.id === activeId)) activeId = null;
    markerKey = '';
    clearStatus();
    clearFeedback();
    const nextDirty = !savedPath || stateSnapshot() !== savedStateKey;
    if (dirty !== nextDirty) {
      dirty = nextDirty;
      updateTitle();
      onDirtyChange?.(dirty);
    }
    renderDefaultTolerance();
    renderList();
    renderLog();
    emitState();
  }

  function undo() {
    if (working || !undoStack.length) return;
    pushHistory(redoStack, stateSnapshot());
    restoreSnapshot(undoStack.pop());
  }

  function redo() {
    if (working || !redoStack.length) return;
    pushHistory(undoStack, stateSnapshot());
    restoreSnapshot(redoStack.pop());
  }

  function clearStatus() {
    if (statusTimer) {
      clearTimeout(statusTimer);
      statusTimer = null;
    }
    statusMessage = '';
  }

  function showStatus(message) {
    if (statusTimer) clearTimeout(statusTimer);
    statusMessage = message;
    updateSummary();
    statusTimer = setTimeout(() => {
      statusTimer = null;
      statusMessage = '';
      if (dialog?.open) updateSummary();
    }, 4000);
  }

  function updateSummary() {
    if (statusMessage) {
      summary.textContent = statusMessage;
      return;
    }
    if (working) {
      summary.textContent = t(workingMessage);
      return;
    }
    const total = items.length;
    const selected = items.filter((item) => item.included).length;
    summary.textContent = t(`${selected} of ${total} selected`);
  }

  function updateAddMode() {
    addHint.hidden = !addingNumber;
    previewScroll.classList.toggle('dimension-adding', addingNumber);
    emitState();
  }

  function setAddMode(on) {
    const next = !!on;
    if (addingNumber === next) return;
    addingNumber = next;
    if (addingNumber) {
      if (picker) closePicker(false);
      if (pan) endPan({});
    }
    updateAddMode();
  }

  function updateZoomControls() {
    zoomStatus.textContent = `${Math.round(zoomLevel * 100)}%`;
    emitState();
  }

  /** Change the zoom while keeping a focal point (or the viewport centre) in place. */
  function applyZoom({ preserve = false, focal = null } = {}) {
    const rect = previewScroll.getBoundingClientRect();
    const oldWidth = previewScroll.scrollWidth;
    const oldHeight = previewScroll.scrollHeight;
    let viewX = 0;
    let viewY = 0;
    let anchorX = null;
    let anchorY = null;
    if (focal) {
      viewX = focal.x - rect.left;
      viewY = focal.y - rect.top;
      anchorX = (previewScroll.scrollLeft + viewX) / Math.max(1, oldWidth);
      anchorY = (previewScroll.scrollTop + viewY) / Math.max(1, oldHeight);
    } else if (preserve && oldWidth > 0 && oldHeight > 0) {
      viewX = previewScroll.clientWidth / 2;
      viewY = previewScroll.clientHeight / 2;
      anchorX = (previewScroll.scrollLeft + viewX) / oldWidth;
      anchorY = (previewScroll.scrollTop + viewY) / oldHeight;
    }
    const zoomed = zoomLevel > 1;
    previewScroll.classList.toggle('dimension-zoomed', zoomed);
    preview.style.width = zoomLevel === 1 ? '' : `${zoomLevel * 100}%`;
    if (anchorX != null) {
      previewScroll.scrollLeft = Math.max(
        0,
        anchorX * previewScroll.scrollWidth - viewX,
      );
      previewScroll.scrollTop = Math.max(0, anchorY * previewScroll.scrollHeight - viewY);
    } else if (!zoomed) {
      previewScroll.scrollLeft = 0;
      previewScroll.scrollTop = 0;
    }
    updateZoomControls();
  }

  function zoomBy(direction, focal = null) {
    if (working) return;
    const next =
      direction > 0
        ? ZOOM_LEVELS.find((level) => level > zoomLevel + 1e-6)
        : [...ZOOM_LEVELS].reverse().find((level) => level < zoomLevel - 1e-6);
    if (next == null) return;
    zoomLevel = next;
    applyZoom(focal ? { focal } : { preserve: true });
  }

  function stepZoom(direction) {
    zoomBy(direction);
  }

  function resetZoom() {
    if (working) return;
    zoomLevel = 1;
    applyZoom();
  }

  previewScroll.addEventListener(
    'wheel',
    (event) => {
      if (working || !(event.ctrlKey || event.metaKey)) return;
      event.preventDefault();
      if (!event.deltaY) return;
      zoomBy(event.deltaY < 0 ? 1 : -1, { x: event.clientX, y: event.clientY });
    },
    { passive: false },
  );

  window.addEventListener(
    'keydown',
    (event) => {
      if (working || closingPrompt || !dialog?.open) return;
      const action = matchShortcut(event, activeShortcuts);
      if (action === 'undo') {
        event.preventDefault();
        undo();
        return;
      }
      if (action === 'redo') {
        event.preventDefault();
        redo();
        return;
      }
      if (action === 'save' || action === 'saveAs') {
        event.preventDefault();
        void saveDimensionFile({ saveAs: action === 'saveAs' });
        return;
      }
      if (
        !action &&
        activeShortcuts.redo === DEFAULT_SHORTCUTS.redo &&
        (event.ctrlKey || event.metaKey) &&
        !event.altKey &&
        event.shiftKey &&
        keyFromEvent(event) === 'Z'
      ) {
        event.preventDefault();
        redo();
        return;
      }
      if (event.altKey) return;
      const ctrl = event.ctrlKey || event.metaKey;
      if (ctrl && !event.shiftKey && keyFromEvent(event) === 'O') {
        if (openFile) {
          event.preventDefault();
          void Promise.resolve(openFile()).catch(() => {});
        }
        return;
      }
      const editable =
        event.target instanceof Element &&
        !!event.target.closest('input, textarea, select, [contenteditable="true"]');
      if (!ctrl) return;
      if (!editable && !event.shiftKey && keyFromEvent(event) === 'A') {
        event.preventDefault();
        toggleSelectAll();
        return;
      }
      if (editable && event.key !== '0') return;
      if (
        event.key === '+' ||
        event.key === '=' ||
        event.code === 'NumpadAdd' ||
        event.code === 'Equal'
      ) {
        event.preventDefault();
        stepZoom(1);
      } else if (
        event.key === '-' ||
        event.key === '_' ||
        event.code === 'NumpadSubtract' ||
        event.code === 'Minus'
      ) {
        event.preventDefault();
        stepZoom(-1);
      } else if (event.key === '0' || event.code === 'Numpad0' || event.code === 'Digit0') {
        event.preventDefault();
        resetZoom();
      }
    },
    { signal: lifecycle.signal },
  );

  previewScroll.addEventListener('pointerdown', (event) => {
    if (event.button !== 0 || zoomLevel <= 1 || working || !preview.contains(event.target)) return;
    if (
      event.target instanceof Element &&
      event.target.closest('.dimension-overlay-badge')
    )
      return;
    pan = {
      id: event.pointerId,
      x: event.clientX,
      y: event.clientY,
      left: previewScroll.scrollLeft,
      top: previewScroll.scrollTop,
    };
    previewScroll.setPointerCapture?.(event.pointerId);
    previewScroll.classList.add('panning');
    event.preventDefault();
  });
  previewScroll.addEventListener('pointermove', (event) => {
    if (!pan || event.pointerId !== pan.id) return;
    previewScroll.scrollLeft = pan.left - (event.clientX - pan.x);
    previewScroll.scrollTop = pan.top - (event.clientY - pan.y);
  });
  const endPan = (event) => {
    if (!pan || (event.pointerId != null && event.pointerId !== pan.id)) return;
    pan = null;
    previewScroll.classList.remove('panning');
    try {
      previewScroll.releasePointerCapture?.(event.pointerId);
    } catch {}
  };
  previewScroll.addEventListener('pointerup', endPan);
  previewScroll.addEventListener('pointercancel', endPan);

  preview.addEventListener('pointerdown', (event) => {
    if (event.button !== 0 || working) return;
    if (addingNumber) {
      const pageElement =
        event.target instanceof Element ? event.target.closest('.dimension-preview-page') : null;
      const pageView = pageViews.find((view) => view.element === pageElement);
      if (!pageView) return;
      event.preventDefault();
      event.stopPropagation();
      addNumberAt(pageView, event.clientX, event.clientY);
      return;
    }
    const element = event.target instanceof Element ? event.target : null;
    const badgeTarget = element?.closest('.dimension-overlay-badge') ?? null;
    if (!badgeTarget) return;
    const id = Number(badgeTarget.dataset.id);
    const item = items.find((entry) => entry.id === id);
    const pageView = pageViews.find((view) => view.pageNumber === item?.page);
    if (!item || !pageView) return;
    event.preventDefault();
    event.stopPropagation();
    preview.setPointerCapture?.(event.pointerId);
    const marker = overlayMarkers().find((entry) => entry.item.id === id);
    if (!marker) {
      try {
        preview.releasePointerCapture?.(event.pointerId);
      } catch {}
      return;
    }
    const arrowTarget = element?.closest('.dimension-overlay-arrow-handle') ?? null;
    const rect = pageView.img.getBoundingClientRect();
    let offsetU = 0;
    let offsetV = 0;
    if (!arrowTarget && rect.width > 0 && rect.height > 0) {
      const frame = pageView.frame;
      const pointerU = ((event.clientX - rect.left) / rect.width) * frame.width;
      const pointerV = (1 - (event.clientY - rect.top) / rect.height) * frame.height;
      offsetU = pointerU - marker.u;
      offsetV = pointerV - marker.v;
    }
    badgeDrag = {
      id,
      pointerId: event.pointerId,
      startX: event.clientX,
      startY: event.clientY,
      moved: false,
      kind: arrowTarget ? 'arrow' : 'badge',
      offsetU,
      offsetV,
      left: item.left,
      top: item.top,
      right: item.right,
      bottom: item.bottom,
      item,
      marker,
      pageView,
    };
    setActive(id);
  });

  window.addEventListener(
    'pointermove',
    (event) => {
      if (!badgeDrag || event.pointerId !== badgeDrag.pointerId) return;
      const drag = badgeDrag;
      if (!drag.moved && Math.hypot(event.clientX - drag.startX, event.clientY - drag.startY) < 3)
        return;
      const rect = drag.pageView.img.getBoundingClientRect();
      if (!(rect.width > 0) || !(rect.height > 0)) return;
      const { item, marker, pageView } = drag;
      const frame = pageView.frame;
      if (drag.kind === 'arrow') {
        const deltaX = ((event.clientX - drag.startX) / rect.width) * 1000;
        const deltaY = ((event.clientY - drag.startY) / rect.height) * 1000;
        const next = moveDimensionBox(drag, deltaX, deltaY);
        if (
          next.left === item.left &&
          next.top === item.top &&
          next.right === item.right &&
          next.bottom === item.bottom
        )
          return;
        let firstMove = false;
        if (!drag.moved) {
          recordHistory();
          drag.moved = true;
          firstMove = true;
          item.badgeU = (marker.u / frame.width) * 1000;
          item.badgeV = (marker.v / frame.height) * 1000;
        }
        Object.assign(item, next);
        if (firstMove) markDirty();
        markerKey = '';
        renderOverlay();
        event.preventDefault();
        return;
      }
      const margin = Math.min(marker.radius + 2, frame.width / 2, frame.height / 2);
      const clampValue = (value, min, max) => Math.min(max, Math.max(min, value));
      const pointerU = ((event.clientX - rect.left) / rect.width) * frame.width;
      const pointerV = (1 - (event.clientY - rect.top) / rect.height) * frame.height;
      const rawU = pointerU - drag.offsetU;
      const rawV = pointerV - drag.offsetV;
      const u = clampValue(rawU, margin, Math.max(margin, frame.width - margin));
      const v = clampValue(rawV, margin, Math.max(margin, frame.height - margin));
      const badgeU = (u / frame.width) * 1000;
      const badgeV = (v / frame.height) * 1000;
      let firstMove = false;
      if (!drag.moved) {
        if (badgeU === item.badgeU && badgeV === item.badgeV) return;
        recordHistory();
        drag.moved = true;
        firstMove = true;
      }
      item.badgeU = badgeU;
      item.badgeV = badgeV;
      marker.u = u;
      marker.v = v;
      markerKey = markerCacheKey(orderedDimensions(items));
      if (firstMove) markDirty();
      renderOverlay();
      event.preventDefault();
    },
    { signal: lifecycle.signal },
  );

  const finishBadgeDrag = (event) => {
    if (!badgeDrag || (event.pointerId != null && event.pointerId !== badgeDrag.pointerId)) return;
    const drag = badgeDrag;
    badgeDrag = null;
    try {
      preview.releasePointerCapture?.(drag.pointerId);
    } catch {}
    if (!drag.moved) {
      revealRow(drag.id);
      return;
    }
    if (drag.kind === 'arrow') {
      const numberingBefore = items.map((entry) => `${entry.id}:${entry.seqNo}`).join('|');
      if (autoNumber) renumberDimensions(items, startNumber, increment);
      const numberingChanged =
        items.map((entry) => `${entry.id}:${entry.seqNo}`).join('|') !== numberingBefore;
      markerKey = '';
      if (numberingChanged) {
        renderList();
        return;
      }
    } else {
      markerKey = '';
    }
    renderOverlay();
  };
  window.addEventListener('pointerup', finishBadgeDrag, { signal: lifecycle.signal });
  window.addEventListener('pointercancel', finishBadgeDrag, { signal: lifecycle.signal });

  function fieldWrap(label, control, extraClass = '') {
    return el(
      'div',
      { class: `dimension-field${extraClass ? ` ${extraClass}` : ''}` },
      el('span', {}, t(label)),
      control,
    );
  }

  function syncItemChangeLog(item) {
    const area = list.querySelector(`textarea[data-changelog="${item.id}"]`);
    if (!area) return;
    area.value = String(item.changeLog ?? '');
    area.scrollTop = area.scrollHeight;
  }

  function markItemEdited(item, now = new Date()) {
    appendDimensionChangeLog(item, user, now);
    syncItemChangeLog(item);
  }

  function textInput(
    item,
    field,
    label,
    { decimal = false, maxlength = null, disabled = false } = {},
  ) {
    const input = el('input', {
      type: 'text',
      class: 'input',
      autocomplete: 'off',
      spellcheck: 'false',
      'aria-label': t(label),
      'data-field': field,
      maxlength,
      value: item[field] ?? '',
    });
    if (decimal) input.setAttribute('inputmode', 'decimal');
    if (disabled) input.disabled = true;
    const key = `${item.id}:${field}`;
    input.addEventListener('input', () => {
      const previous = String(item[field] ?? '');
      const next = input.value;
      if (previous === next) return;
      if (typingKey !== key) {
        recordHistory(key);
        markItemEdited(item);
      }
      item[field] = next;
      input.removeAttribute('aria-invalid');
      markDirty();
    });
    input.addEventListener('blur', () => {
      if (typingKey === key) typingKey = null;
    });
    return input;
  }

  function focusRowControl(id, selector) {
    const row = list.querySelector(`.dimension-row[data-id="${id}"]`);
    const control = row?.querySelector(selector);
    if (control) control.focus({ preventScroll: true });
  }

  function syncControls() {
    updateSummary();
    emitState();
  }

  function applyNumbering() {
    if (autoNumber) renumberDimensions(items, startNumber, increment);
    else normalizeManualDimensionNumbers(items, startNumber, increment);
  }

  function toggleAutoNumber() {
    if (working || closingPrompt) return;
    recordHistory();
    autoNumber = !autoNumber;
    if (autoNumber) applyNumbering();
    markDirty();
    renderList();
  }

  function bindNumberSetting(input, { getValue, setValue, isValid, errorMessage }) {
    input.addEventListener('focus', () => input.select());
    input.addEventListener('input', () => input.removeAttribute('aria-invalid'));
    input.addEventListener('keydown', (event) => {
      if (event.key === 'Enter') {
        event.preventDefault();
        input.blur();
      } else if (event.key === 'Escape') {
        event.preventDefault();
        event.stopPropagation();
        input.value = String(getValue());
        input.removeAttribute('aria-invalid');
        input.blur();
      }
    });
    input.addEventListener('change', () => {
      const raw = input.value.trim();
      const next = /^[1-9]\d*$/.test(raw) ? Number(raw) : 0;
      if (!isValid(next)) {
        input.value = String(getValue());
        input.setAttribute('aria-invalid', 'true');
        showFeedback(errorMessage);
        return;
      }
      input.value = String(next);
      input.removeAttribute('aria-invalid');
      if (next === getValue()) return;
      recordHistory();
      setValue(next);
      markDirty();
      applyNumbering();
      renderList();
    });
  }

  bindNumberSetting(startNumberInput, {
    getValue: () => startNumber,
    setValue: (value) => {
      startNumber = value;
    },
    isValid: isValidStartNumber,
    errorMessage: 'Start number must be a whole number from 1 to 999.',
  });
  bindNumberSetting(incrementInput, {
    getValue: () => increment,
    setValue: (value) => {
      increment = value;
    },
    isValid: isValidIncrement,
    errorMessage: 'Increment must be a whole number from 1 to 10.',
  });

  function focusStartNumber() {
    if (working || closingPrompt) return;
    startNumberInput.scrollIntoView({ block: 'nearest' });
    startNumberInput.focus({ preventScroll: true });
    startNumberInput.select();
  }

  function toggleSelectAll() {
    if (!items.length) return;
    const allSelected = items.every((item) => item.included);
    const next = !allSelected;
    recordHistory();
    if (next && !autoNumber) {
      const used = new Set(
        items.filter((item) => item.included).map((item) => item.seqNo),
      );
      for (const item of sortDimensions(items)) {
        if (item.included) continue;
        item.included = true;
        if (!Number.isInteger(item.seqNo) || item.seqNo <= 0 || used.has(item.seqNo)) {
          item.seqNo = nextDimensionNumber(items, startNumber, increment);
        }
        used.add(item.seqNo);
      }
    } else {
      for (const item of items) {
        if (!!item.included === next) continue;
        item.included = next;
      }
    }
    if (!allSelected) activeId = null;
    clearFeedback();
    markDirty();
    applyNumbering();
    renderList();
  }

  function setActive(id) {
    if (activeId === id) return;
    activeId = id;
    for (const row of list.querySelectorAll('.dimension-row'))
      row.classList.toggle('active', Number(row.dataset.id) === id);
    renderOverlay();
  }

  function revealRow(id) {
    const row = list.querySelector(`.dimension-row[data-id="${id}"]`);
    row?.scrollIntoView({ block: 'center', inline: 'nearest', behavior: 'smooth' });
  }

  function nextItemId() {
    let max = 0;
    for (const item of items)
      if (Number.isInteger(item.id) && item.id > max) max = item.id;
    return max + 1;
  }

  function addNumberAt(pageView, clientX, clientY) {
    const rect = pageView.img.getBoundingClientRect();
    if (
      !(rect.width > 0) ||
      !(rect.height > 0) ||
      clientX < rect.left ||
      clientX > rect.right ||
      clientY < rect.top ||
      clientY > rect.bottom
    )
      return;
    const x = Math.min(1000, Math.max(0, ((clientX - rect.left) / rect.width) * 1000));
    const y = Math.min(1000, Math.max(0, ((clientY - rect.top) / rect.height) * 1000));
    const item = createManualDimension({
      id: nextItemId(),
      page: pageView.pageNumber,
      x,
      y,
    });
    recordHistory();
    items.push(item);
    if (autoNumber) renumberDimensions(items, startNumber, increment);
    else item.seqNo = nextDimensionNumber(items, startNumber, increment);
    item.changeLog = newDimensionChangeLog(item.seqNo, user);
    logAdd(log, item);
    renderLog();
    setAddMode(false);
    activeId = item.id;
    markDirty();
    renderList();
    revealRow(item.id);
    const nominal = list.querySelector(
      `.dimension-row[data-id="${item.id}"] [data-field="nominalValue"]`,
    );
    nominal?.focus({ preventScroll: true });
    nominal?.select?.();
  }

  let markers = [];
  let markerKey = '';
  function markerCacheKey(ordered) {
    return ordered
      .map((entry) => {
        const manual =
          Number.isFinite(entry.badgeU) && Number.isFinite(entry.badgeV)
            ? `m:${entry.badgeU},${entry.badgeV}`
            : '';
        return `${entry.id}:${entry.page}:${entry.seqNo}:${entry.left},${entry.top},${entry.right},${entry.bottom}:${entry.rawText ?? ''}:${entry.nominalText ?? ''}:${entry.nominalValue ?? ''}:${manual}`;
      })
      .join('|');
  }

  function overlayMarkers() {
    const ordered = orderedDimensions(items);
    const key = markerCacheKey(ordered);
    if (key !== markerKey) {
      markerKey = key;
      markers = layoutBadges(ordered, frameForPage, occupancyForPage);
    }
    return markers;
  }

  function badgeNode(marker) {
    const frame = marker.frame;
    const x = marker.u;
    const y = frame.height - marker.v;
    const targetX = marker.targetU;
    const targetY = frame.height - marker.targetV;
    const dx = marker.targetU - marker.u;
    const dy = marker.targetV - marker.v;
    const distance = Math.hypot(dx, dy);
    const startX = distance > marker.radius ? marker.u + (dx / distance) * marker.radius : marker.u;
    const startY = distance > marker.radius ? marker.v + (dy / distance) * marker.radius : marker.v;
    const strokeWidth = Math.min(1.6, Math.max(0.5, marker.radius * 0.13));
    const active = marker.item.id === activeId;
    const dragging = !!badgeDrag?.moved && badgeDrag.id === marker.item.id;
    const group = svgEl('g', {
      class: `dimension-overlay-badge${active ? ' active' : ''}${dragging ? ' dragging' : ''}`,
      'data-id': marker.item.id,
      'data-page': marker.item.page,
    });
    const tooltip = svgEl('title');
    tooltip.textContent = t('Drag the number or arrow to reposition it; click to locate its dimension.');
    group.append(tooltip);
    const leaderStroke = Math.min(1.2, Math.max(0.5, marker.radius * 0.11));
    let arrowHandle = null;
    if (distance > marker.radius) {
      const svgDx = targetX - x;
      const svgDy = targetY - y;
      const ux = svgDx / distance;
      const uy = svgDy / distance;
      const { arrowLength, arrowWidth } = badgeArrowShape(marker.radius, distance);
      const baseX = targetX - ux * arrowLength;
      const baseY = targetY - uy * arrowLength;
      const perpX = -uy * arrowWidth;
      const perpY = ux * arrowWidth;
      const arrowPath = `M ${baseX + perpX} ${baseY + perpY} L ${targetX} ${targetY} L ${baseX - perpX} ${baseY - perpY}`;
      const handleWidth = Math.max(10, marker.radius * 1.4);
      const handleExtend = handleWidth * 0.6;
      arrowHandle = svgEl('line', {
        x1: startX,
        y1: frame.height - startY,
        x2: targetX + ux * handleExtend,
        y2: targetY + uy * handleExtend,
        class: 'dimension-overlay-arrow-handle',
        stroke: 'transparent',
        'stroke-width': handleWidth,
        'stroke-linecap': 'butt',
      });
      group.append(
        svgEl('line', {
          x1: startX,
          y1: frame.height - startY,
          x2: targetX,
          y2: targetY,
          class: 'dimension-overlay-leader',
          stroke: '#db2121',
          'stroke-width': leaderStroke,
          'stroke-linecap': 'round',
        }),
        svgEl('path', {
          d: arrowPath,
          class: 'dimension-overlay-arrow',
          fill: 'none',
          stroke: '#db2121',
          'stroke-width': leaderStroke,
          'stroke-linecap': 'round',
          'stroke-linejoin': 'round',
        }),
      );
    }
    group.append(
      svgEl('circle', {
        cx: x,
        cy: y,
        r: marker.radius * 1.45,
        class: 'dimension-badge-hit',
      }),
      svgEl('circle', {
        cx: x,
        cy: y,
        r: marker.radius,
        class: 'dimension-badge-ring',
        fill: 'none',
        stroke: '#db2121',
        'stroke-width': active ? strokeWidth * 1.5 : strokeWidth,
      }),
    );
    const label = String(marker.seqNo);
    const text = svgEl('text', {
      x,
      y,
      class: 'dimension-badge-label',
      fill: '#db2121',
      'text-anchor': 'middle',
      'dominant-baseline': 'central',
      'font-family': 'Arial, Helvetica, sans-serif',
      'font-weight': '700',
      'font-size': badgeLabelFontSize(marker.radius, label),
    });
    text.textContent = label;
    group.append(text);
    if (arrowHandle) group.append(arrowHandle);
    return group;
  }

  function renderOverlay() {
    for (const view of pageViews) view.overlay.replaceChildren();
    const byPage = new Map();
    for (const marker of overlayMarkers()) {
      const list = byPage.get(marker.item.page) ?? [];
      list.push(marker);
      byPage.set(marker.item.page, list);
    }
    for (const view of pageViews) {
      for (const marker of byPage.get(view.pageNumber) ?? []) view.overlay.append(badgeNode(marker));
    }
  }

  function closePicker(restoreFocus = false) {
    if (!picker) return;
    const current = picker;
    picker = null;
    current.listeners.abort();
    current.pop.remove();
    if (current.trigger?.isConnected)
      current.trigger.setAttribute('aria-expanded', 'false');
    dialog.classList.remove('picker-open');
    if (restoreFocus && current.trigger?.isConnected)
      current.trigger.focus({ preventScroll: true });
  }

  function openTypePicker(item, trigger) {
    if (working) return;
    closePicker(false);
    trigger.setAttribute('aria-expanded', 'true');
    dialog.classList.add('picker-open');
    const search = el('input', {
      type: 'text',
      class: 'input dimension-type-search',
      role: 'combobox',
      'aria-expanded': 'true',
      'aria-controls': 'dimension-type-options',
      'aria-autocomplete': 'list',
      'aria-label': 'Search dimension types',
      placeholder: 'Search dimension types',
      autocomplete: 'off',
      spellcheck: 'false',
    });
    const options = el('div', {
      id: 'dimension-type-options',
      class: 'dimension-type-options',
      role: 'listbox',
      'aria-label': 'Dimension types',
    });
    const pop = el('div', { class: 'dimension-type-picker' }, search, options);
    const listeners = new AbortController();
    const { signal } = listeners;
    let filtered = [];
    let activeIndex = Number.isInteger(item.type) ? item.type : 0;

    function renderOptions(query = '') {
      const needle = query.trim().toLowerCase();
      filtered = DIMENSION_TYPE_NAMES.map((name, type) => ({ type, name })).filter(
        (entry) => !needle || entry.name.toLowerCase().includes(needle),
      );
      activeIndex = Math.max(0, Math.min(activeIndex, filtered.length - 1));
      if (!filtered.length) {
        options.replaceChildren(
          el('div', { class: 'dimension-type-empty' }, 'No matching types.'),
        );
        search.removeAttribute('aria-activedescendant');
        return;
      }
      options.replaceChildren(
        ...filtered.map((entry, index) => {
          const option = el('button', {
            type: 'button',
            class: `dimension-type-option${entry.type === item.type ? ' selected' : ''}${index === activeIndex ? ' active' : ''}`,
            id: `dimension-type-option-${entry.type}`,
            role: 'option',
            'aria-selected': String(entry.type === item.type),
            tabindex: '-1',
          });
          option.append(el('span', {}, entry.name));
          if (entry.type === item.type) option.append(icon('Check', 14, { plain: true }));
          option.addEventListener('pointerdown', (event) => event.preventDefault());
          option.addEventListener('click', () => choose(entry.type));
          return option;
        }),
      );
      const active = options.children[activeIndex];
      if (active) {
        search.setAttribute('aria-activedescendant', active.id);
        active.scrollIntoView({ block: 'nearest' });
      } else search.removeAttribute('aria-activedescendant');
    }

    function choose(type) {
      closePicker(false);
      clearFeedback();
      if (type !== item.type) {
        recordHistory();
        markItemEdited(item);
        applyDimensionType(item, type);
        if (autoNumber) renumberDimensions(items, startNumber, increment);
        markDirty();
        renderList();
      }
      focusRowControl(item.id, '.dimension-type-button');
    }

    search.addEventListener('input', () => {
      activeIndex = 0;
      renderOptions(search.value);
    });
    search.addEventListener('keydown', (event) => {
      if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
        if (!filtered.length) return;
        event.preventDefault();
        activeIndex =
          (activeIndex + (event.key === 'ArrowDown' ? 1 : -1) + filtered.length) %
          filtered.length;
        renderOptions(search.value);
      } else if (event.key === 'Enter') {
        if (filtered[activeIndex]) {
          event.preventDefault();
          event.stopPropagation();
          choose(filtered[activeIndex].type);
        }
      } else if (event.key === 'Escape') {
        event.preventDefault();
        event.stopPropagation();
        closePicker(true);
      } else if (event.key === 'Tab') {
        closePicker(false);
      }
    });
    const onPointerDown = (event) => {
      if (pop.contains(event.target) || trigger.contains(event.target)) return;
      closePicker(false);
    };
    const onFocusIn = (event) => {
      if (pop.contains(event.target) || trigger.contains(event.target)) return;
      closePicker(false);
    };
    dialog.addEventListener('pointerdown', onPointerDown, { capture: true, signal });
    dialog.addEventListener('focusin', onFocusIn, { capture: true, signal });
    window.addEventListener('resize', () => closePicker(false), { signal });
    list.addEventListener('scroll', () => closePicker(false), { capture: true, signal });

    dialog.append(pop);
    picker = { item, trigger, pop, search, listeners };
    renderOptions('');
    const rect = trigger.getBoundingClientRect();
    pop.style.width = `${Math.min(Math.max(rect.width, 220), window.innerWidth - 16)}px`;
    const popRect = pop.getBoundingClientRect();
    const left = Math.max(8, Math.min(rect.left, window.innerWidth - popRect.width - 8));
    const below = rect.bottom + 4;
    const above = rect.top - 4 - popRect.height;
    const top =
      below + popRect.height <= window.innerHeight - 8
        ? below
        : above >= 8
          ? above
          : Math.max(8, window.innerHeight - popRect.height - 8);
    pop.style.left = `${left}px`;
    pop.style.top = `${top}px`;
    search.focus({ preventScroll: true });
  }

  function askSaveChanges() {
    return new Promise((resolve) => {
      let settled = false;
      const finish = (value) => {
        if (settled) return;
        settled = true;
        resolve(value);
      };
      const prompt = modal(
        'Save changes?',
        el('p', {}, 'Save changes to this dimension file before closing?'),
        [
          button('Cancel', null, () => prompt.close(), 'btn'),
          button(
            'Discard',
            null,
            () => {
              finish('discard');
              prompt.close();
            },
            'btn',
          ),
          button(
            'Save',
            null,
            () => {
              finish('save');
              prompt.close();
            },
            'btn primary',
          ),
        ],
      );
      prompt.addEventListener('close', () => finish('cancel'), { once: true });
    });
  }

  async function requestClose() {
    if (working || closingPrompt) return;
    closePicker(false);
    setAddMode(false);
    if (!dirty) {
      if (dialog?.open) dialog.close();
      return;
    }
    closingPrompt = true;
    try {
      const choice = await askSaveChanges();
      if (choice === 'discard') {
        setDirty(false);
        if (dialog?.open) dialog.close();
      } else if (choice === 'save') {
        const saved = await saveDimensionFile({ saveAs: false });
        if (saved && dialog?.open) dialog.close();
      }
    } finally {
      closingPrompt = false;
    }
  }

  async function saveDimensionFile({ saveAs = false } = {}) {
    if (working) return false;
    closePicker(false);
    clearFeedback();
    clearStatus();
    if (!isAlive()) return false;
    typingKey = null;
    const useDirect = !saveAs && !!savedPath;
    setWorking(true);
    try {
      const filePages = await Promise.all(
        pages.map(async (page) => ({
          pageNumber: page.pageNumber,
          frame: page.frame,
          bytes: new Uint8Array(await page.previewBlob.arrayBuffer()),
        })),
      );
      const bytes = await buildDimensionFileBytes({
        pages: filePages,
        items,
        truncated,
        elapsedMs,
        defaultTolerance,
        autoNumber,
        startNumber,
        increment,
        log,
      });
      if (!isAlive()) return false;
      const suggested = savedName || dimensionFileName(name);
      const targetName = useDirect ? savedName || suggested : dimensionFileName(suggested);
      const written = await writeFile(bytes, targetName, {
        path: useDirect ? savedPath : null,
        source: savedPath || sourcePath || null,
        saveAs: !useDirect,
        track: false,
        type: BK2D_MIME,
      });
      if (!written) return false;
      savedPath = written.path || savedPath;
      savedName = written.name || targetName;
      savedStateKey = stateSnapshot();
      updateTitle();
      setDirty(false);
      showStatus(t(`Saved dimension file ${savedName}.`));
      return true;
    } catch (error) {
      if (isAlive() && dialog?.open) {
        showFeedback(error?.message || 'The dimension file could not be written.');
      }
      return false;
    } finally {
      if (dialog?.open && working) setWorking(false);
    }
  }

  async function recalculateTolerances() {
    if (working || closingPrompt || !items.length) return false;
    if (typeof recalculateTolerance !== 'function') {
      showFeedback('Tolerance recalculation is unavailable.');
      return false;
    }
    closePicker(false);
    clearFeedback();
    clearStatus();
    if (!isAlive()) return false;
    typingKey = null;
    const request = buildToleranceRecalcRequest(items, drawingDefaultTolerance);
    const beforeSnapshot = stateSnapshot();
    setWorking(true, 'Recalculating tolerances…');
    let changedCount = null;
    try {
      const result = await recalculateTolerance(request);
      if (!isAlive() || !dialog?.open) return false;
      const nextSummary = readDefaultTolerance(result?.defaultTolerance);
      const summaryChanged =
        !!nextSummary && JSON.stringify(nextSummary) !== JSON.stringify(defaultTolerance);
      if (summaryChanged) defaultTolerance = nextSummary;
      const changed = applyRecalculatedTolerances(items, result, user, new Date());
      if (changed > 0 || summaryChanged) {
        pushHistory(undoStack, beforeSnapshot);
        redoStack.length = 0;
        typingKey = null;
        setDirty(true);
        if (summaryChanged) renderDefaultTolerance();
        if (changed > 0) renderList();
        else updateSummary();
      }
      changedCount = changed;
      return true;
    } catch (error) {
      if (isAlive() && dialog?.open) {
        showFeedback(error?.message || 'Tolerance recalculation failed.');
      }
      return false;
    } finally {
      if (dialog?.open && working) setWorking(false);
      if (changedCount !== null && dialog?.open) {
        showStatus(
          changedCount > 0
            ? t(`Recalculated tolerances for ${changedCount} dimensions.`)
            : t('Tolerances are up to date.'),
        );
      }
    }
  }

  function setWorking(on, message = 'Saving…') {
    if (on) {
      workingMessage = message;
      setAddMode(false);
    }
    working = on;
    dialog.classList.toggle('dimension-working', on);
    dialog.setAttribute('aria-busy', String(on));
    body.inert = on;
    if (closeBtn) closeBtn.disabled = on;
    if (on && pan) endPan({});
    updateSummary();
    updateZoomControls();
    emitState();
  }

  function dimensionRow(item) {
    const quantity = isQuantityDimensionType(item.type);
    const include = el('input', {
      type: 'checkbox',
      class: 'dimension-include',
      'aria-label': 'Include dimension',
    });
    include.checked = !!item.included;
    include.addEventListener('change', () => {
      recordHistory();
      item.included = include.checked;
      if (!item.included && activeId === item.id) activeId = null;
      clearFeedback();
      markDirty();
      if (autoNumber) renumberDimensions(items, startNumber, increment);
      else if (
        item.included &&
        (!Number.isInteger(item.seqNo) ||
          item.seqNo <= 0 ||
          items.some(
            (entry) =>
              entry.id !== item.id && entry.included && entry.seqNo === item.seqNo,
          ))
      ) {
        item.seqNo = nextDimensionNumber(items, startNumber, increment);
      }
      renderList();
      focusRowControl(item.id, '.dimension-include');
    });
    const seq = el(
      'span',
      { class: `dimension-seq${item.included ? '' : ' none'}` },
      item.included ? String(item.seqNo) : '—',
    );
    const raw = el('span', { class: 'dimension-raw' });
    raw.textContent = item.rawText || dimensionTypeName(item.type) || '—';
    raw.title = raw.textContent;
    const remove = iconButton(
      'Delete dimension',
      'Trash2',
      () => {
        recordHistory();
        logDelete(log, item);
        renderLog();
        items = items.filter((entry) => entry.id !== item.id);
        if (activeId === item.id) activeId = null;
        clearFeedback();
        markDirty();
        if (autoNumber) renumberDimensions(items, startNumber, increment);
        renderList();
        const first = list.querySelector('.dimension-row .dimension-include');
        first?.focus({ preventScroll: true });
      },
      { class: 'icon-btn dimension-delete' },
    );
    const head = el(
      'div',
      { class: 'dimension-row-head' },
      include,
      seq,
      multiPage ? el('span', { class: 'dimension-page-tag' }, `Page ${item.page}`) : null,
      raw,
      remove,
    );

    const typeLabel = el('span', {}, dimensionTypeName(item.type) || '—');
    const typeButton = el(
      'button',
      {
        type: 'button',
        class: 'input dimension-type-button',
        'aria-haspopup': 'listbox',
        'aria-expanded': 'false',
        'aria-label': t('Dimension type'),
        title: t('Dimension type'),
      },
      typeLabel,
      icon('ChevronDown', 14),
    );
    typeButton.addEventListener('click', () => {
      if (picker?.trigger === typeButton) closePicker(true);
      else openTypePicker(item, typeButton);
    });
    typeButton.addEventListener('keydown', (event) => {
      if (event.key === 'ArrowDown' && !picker) {
        event.preventDefault();
        openTypePicker(item, typeButton);
      }
    });

    const numberInput = el('input', {
      type: 'text',
      class: `input dimension-number-input${item.included ? '' : ' dimension-static'}`,
      inputmode: 'numeric',
      maxlength: '10',
      autocomplete: 'off',
      spellcheck: 'false',
      readonly: !item.included,
      tabindex: item.included ? null : '-1',
      'aria-label': t('Dimension number'),
      'data-field': 'seqNo',
      value: item.included ? String(item.seqNo) : '—',
    });
    if (item.included) {
      numberInput.addEventListener('focus', () => numberInput.select());
      numberInput.addEventListener('input', () => numberInput.removeAttribute('aria-invalid'));
      numberInput.addEventListener('keydown', (event) => {
        if (event.key === 'Enter') {
          event.preventDefault();
          numberInput.blur();
        } else if (event.key === 'Escape') {
          event.preventDefault();
          event.stopPropagation();
          numberInput.value = String(item.seqNo);
          numberInput.removeAttribute('aria-invalid');
          numberInput.blur();
        }
      });
      numberInput.addEventListener('change', () => {
        const raw = numberInput.value.trim();
        const next = /^[1-9]\d*$/.test(raw) ? Number(raw) : 0;
        if (!Number.isSafeInteger(next) || next <= 0 || next > 2147483647) {
          numberInput.value = String(item.seqNo);
          numberInput.setAttribute('aria-invalid', 'true');
          showFeedback('Dimension number must be a positive whole number.');
          return;
        }
        if (
          items.some(
            (entry) =>
              entry.id !== item.id && entry.included && entry.seqNo === next,
          )
        ) {
          numberInput.value = String(item.seqNo);
          numberInput.setAttribute('aria-invalid', 'true');
          showFeedback(`Dimension number ${next} is already in use.`);
          return;
        }
        if (next === item.seqNo) {
          numberInput.value = String(item.seqNo);
          numberInput.removeAttribute('aria-invalid');
          return;
        }
        numberInput.removeAttribute('aria-invalid');
        recordHistory();
        autoNumber = false;
        item.seqNo = next;
        markItemEdited(item);
        markDirty();
        seq.textContent = String(item.seqNo);
        numberInput.value = String(item.seqNo);
        numberInput.classList.remove('dimension-static');
        markerKey = '';
        renderOverlay();
      });
    }

    const numericBox = el('input', {
      type: 'checkbox',
      class: 'dimension-checkbox',
      'data-field': 'isNumeric',
      'aria-label': t('Numeric'),
    });
    numericBox.checked = quantity || !!item.isNumeric;
    if (quantity) numericBox.disabled = true;
    numericBox.addEventListener('change', () => {
      if (quantity) {
        numericBox.checked = true;
        return;
      }
      const previous = !!item.isNumeric;
      const next = numericBox.checked;
      if (previous === next) return;
      recordHistory();
      markItemEdited(item);
      item.isNumeric = next;
      markDirty();
      renderList();
      focusRowControl(item.id, '.dimension-checkbox[data-field="isNumeric"]');
    });

    const activeBox = el('input', {
      type: 'checkbox',
      class: 'dimension-checkbox',
      'data-field': 'isActive',
      'aria-label': t('Active'),
    });
    activeBox.checked = item.isActive !== false;
    activeBox.addEventListener('change', () => {
      const previous = item.isActive !== false;
      const next = activeBox.checked;
      if (previous === next) return;
      recordHistory();
      markItemEdited(item);
      item.isActive = next;
      markDirty();
      activeBox.closest('.dimension-row')?.classList.toggle('inactive', !next);
    });

    const currentTool = quantity
      ? QUANTITY_INSPECT_TOOL
      : Number.isInteger(item.inspectTool) && INSPECT_TOOL_NAMES[item.inspectTool]
        ? item.inspectTool
        : defaultInspectTool(item.type, item.isNumeric);
    const inspectTool = selectInput(
      `dimension-inspect-tool-${item.id}`,
      quantity
        ? [[String(QUANTITY_INSPECT_TOOL), INSPECT_TOOL_NAMES[QUANTITY_INSPECT_TOOL]]]
        : Object.entries(INSPECT_TOOL_NAMES),
      String(currentTool),
    );
    inspectTool.setAttribute('aria-label', t('Inspect tool'));
    inspectTool.dataset.field = 'inspectTool';
    if (quantity) inspectTool.disabled = true;
    inspectTool.addEventListener('change', () => {
      if (quantity) {
        inspectTool.value = String(QUANTITY_INSPECT_TOOL);
        return;
      }
      const previous =
        Number.isInteger(item.inspectTool) && INSPECT_TOOL_NAMES[item.inspectTool]
          ? item.inspectTool
          : defaultInspectTool(item.type, item.isNumeric);
      const next = Number(inspectTool.value);
      if (previous === next) return;
      recordHistory();
      markItemEdited(item);
      item.inspectTool = next;
      markDirty();
    });

    const currentImportance = [0, 1, 2].includes(item.importance) ? item.importance : 0;
    const importanceGroup = el('div', {
      class: 'dimension-radio-group',
      role: 'radiogroup',
      'aria-label': t('Importance'),
    });
    for (const entry of DIMENSION_IMPORTANCE) {
      const label = t(LOG_IMPORTANCE_LABELS[entry.value] || entry.label);
      const radio = el('input', {
        type: 'radio',
        class: 'dimension-radio',
        name: `dimension-importance-${item.id}`,
        value: String(entry.value),
        'aria-label': label,
      });
      radio.checked = currentImportance === entry.value;
      radio.addEventListener('change', () => {
        if (!radio.checked) return;
        const previous = [0, 1, 2].includes(item.importance) ? item.importance : 0;
        const next = Number(radio.value);
        if (previous === next) return;
        recordHistory();
        markItemEdited(item);
        item.importance = next;
        markDirty();
      });
      importanceGroup.append(
        el('label', { class: 'dimension-radio-option' }, radio, el('span', {}, label)),
      );
    }

    const remarks = textInput(item, 'remarks', 'Remarks', { maxlength: 500 });

    const changeLog = el('textarea', {
      class: 'input dimension-changelog',
      rows: '3',
      readonly: true,
      spellcheck: 'false',
      'aria-label': t('Change log'),
      'data-changelog': String(item.id),
    });
    changeLog.value = String(item.changeLog ?? '');

    const fields = el('div', { class: 'dimension-fields' });
    fields.append(
      fieldWrap('Dimension number', numberInput),
      fieldWrap('Dimension type', typeButton),
      fieldWrap('Numeric', el('div', { class: 'dimension-check-wrap' }, numericBox)),
      fieldWrap('Active', el('div', { class: 'dimension-check-wrap' }, activeBox)),
      fieldWrap('Inspect tool', inspectTool),
      fieldWrap('Importance', importanceGroup),
    );
    if (item.isNumeric) {
      fields.append(
        fieldWrap(
          'Nominal value',
          textInput(item, 'nominalValue', 'Nominal value', { decimal: true }),
        ),
        fieldWrap(
          'Upper tolerance',
          textInput(item, 'upperTolerance', 'Upper tolerance', {
            decimal: true,
            disabled: quantity,
          }),
        ),
        fieldWrap(
          'Lower tolerance',
          textInput(item, 'lowerTolerance', 'Lower tolerance', {
            decimal: true,
            disabled: quantity,
          }),
        ),
      );
    } else {
      fields.append(
        fieldWrap(
          'Nominal text',
          textInput(item, 'nominalText', 'Nominal text', { maxlength: 200 }),
          'span-all',
        ),
      );
    }
    fields.append(
      fieldWrap('Remarks', remarks, 'span-all'),
      fieldWrap('Change log', changeLog, 'span-all'),
    );

    const row = el(
      'div',
      {
        class: `dimension-row${item.included ? '' : ' excluded'}${item.isActive === false ? ' inactive' : ''}${item.id === activeId ? ' active' : ''}`,
        'data-id': String(item.id),
      },
      head,
      fields,
    );
    row.addEventListener('pointerenter', () => setActive(item.id));
    row.addEventListener('focusin', () => setActive(item.id));
    return row;
  }

  function renderLog() {
    const events = (Array.isArray(log?.events) ? log.events : []).filter((event) =>
      FILE_LOG_ACTIONS.has(event?.action),
    );
    const stickToBottom =
      !logRendered || logList.scrollHeight - logList.scrollTop - logList.clientHeight < 24;
    logCount.textContent = t(`${events.length} entries`);
    if (!events.length) {
      logList.replaceChildren(
        el('li', { class: 'dimension-log-empty' }, 'No log entries yet.'),
      );
    } else {
      logList.replaceChildren(
        ...events.map((event) => {
          const time = el('time', {
            class: 'dimension-log-time',
            datetime: typeof event?.time === 'string' ? event.time : '',
          });
          time.textContent = formatLogTime(event?.time);
          const text = el('span', { class: 'dimension-log-text' });
          text.textContent = dimensionLogDescription(event);
          return el(
            'li',
            {
              class: 'dimension-log-entry',
              'data-action': String(event?.action ?? ''),
            },
            time,
            text,
          );
        }),
      );
    }
    logRendered = true;
    if (stickToBottom) logList.scrollTop = logList.scrollHeight;
  }

  function renderList() {
    closePicker(false);
    typingKey = null;
    list.replaceChildren(...sortDimensions(items).map((item) => dimensionRow(item)));
    if (!items.length) {
      list.append(
        el(
          'p',
          { class: 'dimension-empty' },
          'No dimensions yet. Use Add number to place one on the drawing.',
        ),
      );
    }
    syncControls();
    renderOverlay();
  }

  updateTitle();
  updateZoomControls();
  updateAddMode();
  renderList();
  renderLog();
  onDirtyChange?.(dirty);
  emitState();
  return {
    save: () => saveDimensionFile({ saveAs: false }),
    saveAs: () => saveDimensionFile({ saveAs: true }),
    undo: () => {
      if (!closingPrompt) undo();
    },
    redo: () => {
      if (!closingPrompt) redo();
    },
    recalculateTolerances: () => {
      if (!closingPrompt) return recalculateTolerances();
    },
    setShortcuts: (next) => {
      activeShortcuts = normalizeShortcuts(next);
    },
    toggleAddNumber: () => {
      if (!working) setAddMode(!addingNumber);
    },
    toggleAutoNumber: () => {
      if (!working) toggleAutoNumber();
    },
    toggleSelectAll: () => {
      if (!working) toggleSelectAll();
    },
    focusStartNumber: () => {
      focusStartNumber();
    },
    zoomIn: () => {
      if (!working) stepZoom(1);
    },
    zoomOut: () => {
      if (!working) stepZoom(-1);
    },
    fitWidth: () => {
      if (!working) resetZoom();
    },
    close: () => requestClose(),
    isDirty: () => dirty,
  };
}
