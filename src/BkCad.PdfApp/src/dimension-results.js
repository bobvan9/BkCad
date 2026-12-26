/**
 * The recognized-dimensions confirmation UI, shown in its own desktop window so the drawing
 * and the numbered markers can be read at full size. Exports never change the open document.
 */
import { button, el, icon, iconButton, modal, toast as uiToast } from './lib/ui.js';
import { t } from './lib/i18n.js';
import {
  DIMENSION_TYPE_NAMES,
  annotateDimensions,
  applyDimensionType,
  buildContentMap,
  dimensionIssues,
  dimensionTypeName,
  layoutBadges,
  orderedDimensions,
  renumberDimensions,
} from './core/dimension-recognition.js';
import { DIMENSION_XLSX_MIME, buildDimensionWorkbook } from './core/dimension-xlsx.js';
import { protectPdf } from './core/security.js';
import { MAX_FILE_SIZE, safeName } from './core/file-limits.js';

const SVG_NS = 'http://www.w3.org/2000/svg';
function svgEl(tag, attrs = {}) {
  const node = document.createElementNS(SVG_NS, tag);
  for (const [key, value] of Object.entries(attrs))
    if (value != null) node.setAttribute(key, String(value));
  return node;
}

const reasonOf = (error) =>
  String(error?.message || error?.error?.message || (typeof error === 'string' ? error : ''))
    .trim()
    .replace(/\.$/, '');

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

/** The bytes that leave the confirmation window, encrypted when the drawing is protected. */
export async function exportDocumentBytes(bytes, protection) {
  const output = protection ? await protectPdf(bytes, protection) : bytes;
  if (output.length > MAX_FILE_SIZE)
    throw new Error(
      'This export would exceed the 100 MB PDF limit. Reduce file size before saving or downloading.',
    );
  return output;
}

const ZOOM_LEVELS = [0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4];

const DEFAULT_TOLERANCE_KIND_LABELS = Object.freeze({
  ISO2768F: 'ISO 2768-F',
  ISO2768M: 'ISO 2768-M',
  IT10: 'IT10',
  IT11: 'IT11',
  IT12: 'IT12',
});

/** Banner text explaining which default tolerance filled the rows and how many were filled. */
export function defaultToleranceMessage(info) {
  if (!info || typeof info !== 'object') return '';
  const kind = String(info.kind ?? '').trim();
  if (!kind) return '';
  const count = Math.max(0, Math.trunc(Number(info.appliedCount) || 0));
  const source = String(info.source ?? '').trim();
  if (source === 'iso2768F' || source.toLowerCase() === 'iso2768f') {
    return t(`Default tolerance: not specified on drawing · ISO 2768-F · ${count} dimensions filled`);
  }
  const detail = String(info.rawText ?? '').trim() || DEFAULT_TOLERANCE_KIND_LABELS[kind] || kind;
  return t(`Default tolerance: ${detail} · ${count} dimensions filled`);
}

/** Local export timestamp, matching the app's yyyyMMdd-HHmmss convention. */
export function exportTimestamp(date = new Date()) {
  const pad = (value) => String(value).padStart(2, '0');
  return (
    `${date.getFullYear()}${pad(date.getMonth() + 1)}${pad(date.getDate())}-` +
    `${pad(date.getHours())}${pad(date.getMinutes())}${pad(date.getSeconds())}`
  );
}

/** Derive the numbered PDF beside the saved Excel table, sharing its timestamp. */
export function numberedPdfTarget(writtenName, writtenPath = '', timestamp = '') {
  const fallbackStamp = String(timestamp ?? '').trim() || exportTimestamp();
  const name =
    String(writtenName ?? '').trim() || `drawing_dimension_table_${fallbackStamp}.xlsx`;
  const baseName = name.replace(/\.xlsx$/i, '').trim();
  const match = baseName.match(/^(.*)_dimension_table_(\d{8}-\d{6})$/i);
  const stem =
    (match ? match[1] : baseName.replace(/_dimension_table$/i, '')).trim() || 'drawing';
  const stamp = match ? match[2] : fallbackStamp;
  const pdfName = `${stem}_numbered_${stamp}.pdf`;
  const path = String(writtenPath ?? '').trim();
  const separator = Math.max(path.lastIndexOf('\\'), path.lastIndexOf('/'));
  const pdfPath = separator >= 0 ? `${path.slice(0, separator + 1)}${pdfName}` : path || pdfName;
  return { name: pdfName, path: pdfPath };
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
  defaultTolerance = null,
  documentBytes,
  protection = null,
  writeFile,
  toast = uiToast,
  isAlive = () => true,
  dialogOptions = {},
  onClosed = null,
}) {
  let items = initialItems;
  let activeId = null;
  let working = false;
  let picker = null;
  let dialog = null;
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
  const fallbackPageView = pageViews[0];
  const preview = el(
    'div',
    { class: 'dimension-preview' },
    ...pageViews.map((view) => view.element),
  );
  const previewScroll = el('div', { class: 'dimension-preview-scroll' }, preview);
  let zoomLevel = 1;
  let pan = null;
  let badgeDrag = null;
  const lifecycle = new AbortController();
  const zoomOutBtn = iconButton('Zoom out', 'ZoomOut', () => stepZoom(-1), {
    class: 'icon-btn dimension-zoom-btn',
  });
  const zoomFitBtn = button('Fit width', null, resetZoom, 'btn dimension-zoom-label');
  const zoomInBtn = iconButton('Zoom in', 'ZoomIn', () => stepZoom(1), {
    class: 'icon-btn dimension-zoom-btn',
  });
  const zoomTools = el(
    'div',
    { class: 'dimension-preview-tools' },
    el('span', { class: 'dimension-zoom-hint' }, 'Ctrl + mouse wheel to zoom'),
    zoomOutBtn,
    zoomFitBtn,
    zoomInBtn,
  );
  const previewPane = el(
    'section',
    { class: 'dimension-pane' },
    el(
      'div',
      { class: 'dimension-pane-head' },
      el('span', { class: 'dimension-pane-title' }, 'Drawing preview'),
      zoomTools,
    ),
    previewScroll,
  );

  const list = el('div', { class: 'dimension-list' });
  const selectToggle = button('Select all', 'ListChecks', () => {
    if (!working) toggleSelectAll();
  }, 'btn dimension-select-toggle');
  const listPane = el(
    'section',
    { class: 'dimension-pane' },
    el(
      'div',
      { class: 'dimension-pane-head' },
      el('span', { class: 'dimension-pane-title' }, 'Recognized dimensions'),
      selectToggle,
    ),
    list,
  );

  const meta = el(
    'div',
    { class: 'dimension-meta dimension-meta-row' },
    el(
      'span',
      { class: 'dimension-title' },
      multiPage
        ? `${pages.length} pages · ${items.length} dimensions recognized`
        : `Page ${pages[0].pageNumber} · ${items.length} dimensions recognized`,
    ),
    elapsedMs > 0
      ? el('span', { class: 'muted' }, `Model time ${(elapsedMs / 1000).toFixed(1)} s`)
      : null,
  );
  const warning = truncated
    ? el(
        'p',
        { class: 'dimension-warning', role: 'status' },
        'The model reached its output limit, so some dimensions may be missing from this list.',
      )
    : null;
  const defaultToleranceNote = defaultToleranceMessage(defaultTolerance);
  const defaultToleranceBanner = defaultToleranceNote
    ? el(
        'p',
        { class: 'dimension-default-tolerance', role: 'status' },
        defaultToleranceNote,
      )
    : null;
  const columns = el(
    'div',
    { class: 'dimension-columns' },
    previewPane,
    listPane,
  );
  const body = el(
    'div',
    { class: 'dimension-dialog-body' },
    meta,
    warning,
    defaultToleranceBanner,
    columns,
  );

  const summary = el('span', { class: 'dimension-summary', role: 'status' });
  const cancelBtn = button('Cancel', null, () => {
    if (dialog?.open) dialog.close();
  }, 'btn dimension-cancel');
  const generateBtn = button(
    'Generate dimension table',
    null,
    safe(generateDimensionTable),
    'btn primary dimension-generate',
  );
  const actions = el(
    'div',
    { class: 'dimension-actions-inner' },
    summary,
    el('div', { class: 'dimension-action-buttons' }, cancelBtn, generateBtn),
  );

  dialog = modal('Confirm recognized dimensions', body, [actions], dialogOptions);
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
      }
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
    'close',
    () => {
      closePicker(false);
      lifecycle.abort();
      for (const url of previewUrls) URL.revokeObjectURL(url);
      onClosed?.();
    },
    { once: true },
  );

  function setButtonText(btn, label) {
    const text = t(label);
    const span = btn.querySelector('span');
    if (span) span.textContent = text;
    btn.setAttribute('aria-label', text);
    btn.title = text;
  }

  function clearFeedback() {
    const feedback = dialog.querySelector('.dialog-error');
    if (!feedback) return;
    feedback.hidden = true;
    feedback.textContent = '';
  }

  function safe(fn) {
    return async (...args) => {
      try {
        return await fn(...args);
      } catch (error) {
        if (isAlive()) toast(error?.message || 'This action could not be completed.', { error: true });
      }
    };
  }

  function updateZoomControls() {
    setButtonText(zoomFitBtn, `${Math.round(zoomLevel * 100)}%`);
    zoomFitBtn.title = t('Fit width');
    zoomFitBtn.setAttribute('aria-label', t('Fit width'));
    zoomOutBtn.disabled = working || zoomLevel <= ZOOM_LEVELS[0];
    zoomInBtn.disabled = working || zoomLevel >= ZOOM_LEVELS[ZOOM_LEVELS.length - 1];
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

  dialog.addEventListener(
    'keydown',
    (event) => {
      if (working || event.altKey || !(event.ctrlKey || event.metaKey)) return;
      const editable =
        event.target instanceof Element &&
        !!event.target.closest('input, textarea, select, [contenteditable="true"]');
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
    if (event.target instanceof Element && event.target.closest('.dimension-overlay-badge')) return;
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
    const target =
      event.target instanceof Element ? event.target.closest('.dimension-overlay-badge') : null;
    if (!target) return;
    const id = Number(target.dataset.id);
    const item = items.find((entry) => entry.id === id);
    const marker = overlayMarkers().find((entry) => entry.item.id === id);
    const pageView = pageViews.find((view) => view.pageNumber === item?.page);
    if (!item || !marker || !pageView) return;
    event.preventDefault();
    event.stopPropagation();
    preview.setPointerCapture?.(event.pointerId);
    badgeDrag = {
      id,
      pointerId: event.pointerId,
      startX: event.clientX,
      startY: event.clientY,
      moved: false,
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
      if (!drag.moved) {
        if (Math.hypot(event.clientX - drag.startX, event.clientY - drag.startY) < 3) return;
        drag.moved = true;
      }
      const rect = drag.pageView.img.getBoundingClientRect();
      if (!(rect.width > 0) || !(rect.height > 0)) return;
      const { marker, pageView } = drag;
      const frame = pageView.frame;
      const margin = Math.min(marker.radius + 2, frame.width / 2, frame.height / 2);
      const clampValue = (value, min, max) => Math.min(max, Math.max(min, value));
      const rawU = ((event.clientX - rect.left) / rect.width) * frame.width;
      const rawV = (1 - (event.clientY - rect.top) / rect.height) * frame.height;
      const u = clampValue(rawU, margin, Math.max(margin, frame.width - margin));
      const v = clampValue(rawV, margin, Math.max(margin, frame.height - margin));
      drag.item.badgeU = (u / frame.width) * 1000;
      drag.item.badgeV = (v / frame.height) * 1000;
      marker.u = u;
      marker.v = v;
      marker.targetU = clampValue(u, marker.box.u0, marker.box.u1);
      marker.targetV = clampValue(v, marker.box.vBottom, marker.box.vTop);
      markerKey = markerCacheKey(orderedDimensions(items));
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
    if (drag.moved) {
      markerKey = '';
      renderOverlay();
    } else {
      revealRow(drag.id);
    }
  };
  window.addEventListener('pointerup', finishBadgeDrag, { signal: lifecycle.signal });
  window.addEventListener('pointercancel', finishBadgeDrag, { signal: lifecycle.signal });

  function fieldWrap(label, control, extraClass = '') {
    return el(
      'div',
      { class: `dimension-field${extraClass ? ` ${extraClass}` : ''}` },
      el('span', {}, label),
      control,
    );
  }

  function textInput(item, field, label, { decimal = false } = {}) {
    const input = el('input', {
      type: 'text',
      class: 'input',
      autocomplete: 'off',
      spellcheck: 'false',
      'aria-label': label,
      'data-field': field,
      value: item[field] ?? '',
    });
    if (decimal) input.setAttribute('inputmode', 'decimal');
    input.addEventListener('input', () => {
      item[field] = input.value;
      input.removeAttribute('aria-invalid');
    });
    return input;
  }

  function focusRowControl(id, selector) {
    const row = list.querySelector(`.dimension-row[data-id="${id}"]`);
    const control = row?.querySelector(selector);
    if (control) control.focus({ preventScroll: true });
  }

  function syncControls() {
    const total = items.length;
    const selected = items.filter((item) => item.included).length;
    const allSelected = total > 0 && selected === total;
    selectToggle.disabled = working || total === 0;
    setButtonText(selectToggle, allSelected ? 'Unselect all' : 'Select all');
    summary.textContent = t(`${selected} of ${total} selected`);
  }

  function toggleSelectAll() {
    const allSelected = items.length > 0 && items.every((item) => item.included);
    for (const item of items) item.included = !allSelected;
    if (!allSelected) activeId = null;
    clearFeedback();
    renumberDimensions(items);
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

  let markers = [];
  let markerKey = '';
  function markerCacheKey(ordered) {
    return ordered
      .map((entry) => {
        const manual =
          Number.isFinite(entry.badgeU) && Number.isFinite(entry.badgeV)
            ? `m:${entry.badgeU},${entry.badgeV}`
            : '';
        return `${entry.id}:${entry.page}:${entry.left},${entry.top},${entry.right},${entry.bottom}:${manual}`;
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
    tooltip.textContent = t('Drag to move the number; click to locate its dimension.');
    group.append(tooltip);
    if (distance > marker.radius) {
      group.append(
        svgEl('line', {
          x1: startX,
          y1: frame.height - startY,
          x2: targetX,
          y2: targetY,
          class: 'dimension-overlay-leader',
          stroke: '#db2121',
          'stroke-width': Math.min(1.2, Math.max(0.5, marker.radius * 0.11)),
          'stroke-linecap': 'round',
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
    const scale = label.length <= 2 ? 1.12 : label.length === 3 ? 0.9 : 0.62;
    const text = svgEl('text', {
      x,
      y,
      class: 'dimension-badge-label',
      fill: '#db2121',
      'text-anchor': 'middle',
      'dominant-baseline': 'central',
      'font-family': 'Arial, Helvetica, sans-serif',
      'font-weight': '700',
      'font-size': marker.radius * scale,
    });
    text.textContent = label;
    group.append(text);
    return group;
  }

  function renderOverlay() {
    for (const view of pageViews) view.overlay.replaceChildren();
    const active = items.find((item) => item.id === activeId && item.included);
    if (active) {
      const view = pageViews.find((entry) => entry.pageNumber === active.page) ?? fallbackPageView;
      const frame = view.frame;
      view.overlay.append(
        svgEl('rect', {
          x: (active.left / 1000) * frame.width,
          y: (active.top / 1000) * frame.height,
          width: Math.max(1, ((active.right - active.left) / 1000) * frame.width),
          height: Math.max(1, ((active.bottom - active.top) / 1000) * frame.height),
          class: 'dimension-overlay-box',
          'stroke-width': Math.max(1.2, frame.width / 500),
        }),
      );
    }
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
      applyDimensionType(item, type);
      renderList();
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

  function validate() {
    clearFeedback();
    dialog
      .querySelectorAll('[aria-invalid="true"]')
      .forEach((node) => node.removeAttribute('aria-invalid'));
    const feedback = dialog.querySelector('.dialog-error');
    const showError = (message) => {
      if (feedback) {
        feedback.textContent = t(message);
        feedback.hidden = false;
        feedback.scrollIntoView({ block: 'nearest' });
      }
      return false;
    };
    const issues = dimensionIssues(items);
    if (!issues.length) return true;
    if (issues[0].field === 'selection') {
      const first = items[0]
        ? list.querySelector(
            `.dimension-row[data-id="${items[0].id}"] .dimension-include`,
          )
        : null;
      first?.focus({ preventScroll: true });
      return showError('Select at least one dimension.');
    }
    for (const issue of issues) {
      const field = list.querySelector(
        `.dimension-row[data-id="${issue.id}"] [data-field="${issue.field}"]`,
      );
      if (field) field.setAttribute('aria-invalid', 'true');
    }
    const firstIssue = issues[0];
    const firstItem = items.find((item) => item.id === firstIssue.id);
    const firstField = list.querySelector(
      `.dimension-row[data-id="${firstIssue.id}"] [data-field="${firstIssue.field}"]`,
    );
    firstField?.focus({ preventScroll: true });
    if (firstField instanceof HTMLInputElement) firstField.select();
    const seq = firstItem?.seqNo ?? 0;
    const messages = {
      nominalValue: `Dimension ${seq}: enter a valid nominal value.`,
      upperTolerance: `Dimension ${seq}: enter a valid upper tolerance.`,
      lowerTolerance: `Dimension ${seq}: enter a valid lower tolerance.`,
      nominalText: `Dimension ${seq}: enter the nominal text.`,
    };
    return showError(
      messages[firstIssue.field] || 'Check the highlighted dimension fields.',
    );
  }

  async function generateDimensionTable() {
    if (working) return;
    closePicker(false);
    if (!validate()) return;
    if (!isAlive()) return;
    setWorking(true);
    try {
      const workbook = buildDimensionWorkbook(items);
      const annotated = await annotateDimensions(documentBytes.slice(), items, {
        occupancy: occupancyForPage,
      });
      if (!isAlive()) return;
      const pdfOutput = await exportDocumentBytes(annotated, protection);
      const base = safeName(name).replace(/\.pdf$/i, '').trim() || 'drawing';
      const timestamp = exportTimestamp();
      const written = await writeFile(workbook, `${base}_dimension_table_${timestamp}.xlsx`, {
        saveAs: true,
        track: false,
        type: DIMENSION_XLSX_MIME,
      });
      if (!written) return;
      const pdfTarget = numberedPdfTarget(written.name, written.path, timestamp);
      try {
        await writeFile(pdfOutput, pdfTarget.name, {
          path: pdfTarget.path,
          saveAs: false,
          track: false,
          type: 'application/pdf',
        });
      } catch (error) {
        throw new Error(
          `The dimension table was saved as ${written.name}, but the numbered PDF could not be saved: ${reasonOf(error)}.`,
        );
      }
      if (dialog.open) dialog.close();
      if (isAlive()) toast('Saved dimension table and numbered PDF.');
    } catch (error) {
      if (isAlive() && dialog.open) {
        setWorking(false);
        const feedback = dialog.querySelector('.dialog-error');
        if (feedback) {
          feedback.textContent = t(error?.message || 'The dimension table could not be written.');
          feedback.hidden = false;
          feedback.scrollIntoView({ block: 'nearest' });
        }
      }
    } finally {
      if (dialog.open && working) setWorking(false);
    }
  }

  function setWorking(on) {
    working = on;
    dialog.classList.toggle('dimension-working', on);
    dialog.setAttribute('aria-busy', String(on));
    body.inert = on;
    if (closeBtn) closeBtn.disabled = on;
    cancelBtn.disabled = on;
    generateBtn.disabled = on;
    if (on) {
      if (pan) endPan({});
      selectToggle.disabled = true;
    } else syncControls();
    setButtonText(generateBtn, on ? 'Generating…' : 'Generate dimension table');
    updateZoomControls();
  }

  function dimensionRow(item) {
    const include = el('input', {
      type: 'checkbox',
      class: 'dimension-include',
      'aria-label': 'Include dimension',
    });
    include.checked = !!item.included;
    include.addEventListener('change', () => {
      item.included = include.checked;
      if (!item.included && activeId === item.id) activeId = null;
      clearFeedback();
      renumberDimensions(items);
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
        items = items.filter((entry) => entry.id !== item.id);
        if (activeId === item.id) activeId = null;
        clearFeedback();
        renumberDimensions(items);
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
        'aria-label': 'Dimension type',
        title: 'Dimension type',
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

    const importance = selectInput(
      `dimension-importance-${item.id}`,
      [
        ['0', 'General'],
        ['1', 'Major'],
        ['2', 'Critical'],
      ],
      String(item.importance),
    );
    importance.setAttribute('aria-label', t('Importance'));
    importance.addEventListener('change', () => {
      item.importance = Number(importance.value);
    });

    const remarks = el('input', {
      type: 'text',
      class: 'input',
      maxlength: 500,
      autocomplete: 'off',
      'data-field': 'remarks',
      'aria-label': 'Remarks',
      value: item.remarks ?? '',
    });
    remarks.addEventListener('input', () => {
      item.remarks = remarks.value;
    });

    const fields = el('div', { class: 'dimension-fields' });
    fields.append(
      fieldWrap('Dimension type', typeButton),
      fieldWrap('Importance', importance),
      fieldWrap('Remarks', remarks),
    );
    if (item.isNumeric) {
      fields.append(
        fieldWrap(
          'Nominal value',
          textInput(item, 'nominalValue', 'Nominal value', { decimal: true }),
        ),
        fieldWrap(
          'Upper tolerance',
          textInput(item, 'upperTolerance', 'Upper tolerance', { decimal: true }),
        ),
        fieldWrap(
          'Lower tolerance',
          textInput(item, 'lowerTolerance', 'Lower tolerance', { decimal: true }),
        ),
      );
    } else {
      fields.append(
        fieldWrap(
          'Nominal text',
          textInput(item, 'nominalText', 'Nominal text'),
          'span-all',
        ),
      );
    }

    const row = el(
      'div',
      {
        class: `dimension-row${item.included ? '' : ' excluded'}${item.id === activeId ? ' active' : ''}`,
        'data-id': String(item.id),
      },
      head,
      fields,
    );
    row.addEventListener('pointerenter', () => setActive(item.id));
    row.addEventListener('focusin', () => setActive(item.id));
    return row;
  }

  function renderList() {
    closePicker(false);
    list.replaceChildren(...items.map((item) => dimensionRow(item)));
    if (!items.length) {
      list.append(
        el(
          'p',
          { class: 'dimension-empty' },
          'No dimensions left. Close this dialog and recognize again.',
        ),
      );
    }
    syncControls();
    renderOverlay();
  }

  updateZoomControls();
  renderList();
}
