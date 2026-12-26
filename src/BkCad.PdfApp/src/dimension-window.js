import './style.css';
import './shell/shell.css';
import './glass-icons.css';
import './dimension-window.css';
import { button, download, el, toast as uiToast } from './lib/ui.js';
import {
  hostAvailable,
  hostCloseWindow,
  hostSaveFile,
  hostTransferImport,
  hostTransferImportResult,
  hostWindowToast,
} from './lib/host.js';
import { deserializeProtection } from './core/security.js';
import { previewContentMap, openDimensionResultsDialog } from './dimension-results.js';
import { safeName } from './core/file-limits.js';
import { t } from './lib/i18n.js';

const root = document.querySelector('#dimension-root');
document.body.classList.add('dimension-window');
let token = '';
try {
  token = new URLSearchParams(location.search).get('token') || '';
} catch {}
let importReported = false;
let closingRequested = false;

function requestClose() {
  if (closingRequested) return;
  closingRequested = true;
  setTimeout(() => hostCloseWindow(), 0);
}

function showLoading() {
  const card = el(
    'div',
    { class: 'dimension-window-state-card', role: 'status' },
    el('p', { class: 'dimension-window-state-title' }, 'Loading drawing preview…'),
    button('Cancel', null, requestClose, 'btn'),
  );
  root.replaceChildren(el('div', { class: 'dimension-window-state' }, card));
}

function showError(message) {
  const close = button('Close', null, requestClose, 'btn primary');
  const card = el(
    'div',
    { class: 'dimension-window-state-card', role: 'alert' },
    el('p', { class: 'dimension-window-state-title' }, t(message)),
    close,
  );
  root.replaceChildren(el('div', { class: 'dimension-window-state' }, card));
  close.focus();
}

async function reportImport(ok, error = '') {
  if (!token || importReported) return;
  importReported = true;
  try {
    await hostTransferImportResult(token, ok, error);
  } catch {}
}

function readDefaultTolerance(value) {
  if (!value || typeof value !== 'object') return null;
  const kind = typeof value.kind === 'string' ? value.kind.trim() : '';
  if (!kind) return null;
  const source = typeof value.source === 'string' ? value.source.trim() : '';
  const rawText = typeof value.rawText === 'string' ? value.rawText.trim() : '';
  const appliedCount = Number.isFinite(Number(value.appliedCount))
    ? Math.max(0, Math.trunc(Number(value.appliedCount)))
    : 0;
  const ranges = Array.isArray(value.ranges)
    ? value.ranges
        .filter((range) => range && typeof range === 'object')
        .map((range) => ({
          minSize: Number(range.minSize) || 0,
          maxSize: Number.isFinite(Number(range.maxSize)) && range.maxSize !== null && range.maxSize !== ''
            ? Number(range.maxSize)
            : null,
          upperTolerance: Math.abs(Number(range.upperTolerance) || 0),
          lowerTolerance: Math.abs(Number(range.lowerTolerance) || 0),
        }))
    : [];
  return { kind, source, rawText, appliedCount, ranges };
}

function readSnapshot(meta, buffers) {
  const invalid = () => new Error('The dimension window data is invalid.');
  if (!meta || typeof meta !== 'object') throw invalid();
  const frame = meta.frame;
  if (
    !frame ||
    !Number.isFinite(frame.width) ||
    frame.width <= 0 ||
    !Number.isFinite(frame.height) ||
    frame.height <= 0
  )
    throw invalid();
  if (
    !Array.isArray(meta.initialItems) ||
    !meta.initialItems.length ||
    !meta.initialItems.every((item) => item && typeof item === 'object')
  )
    throw invalid();
  if (
    !Array.isArray(buffers) ||
    buffers.length < 2 ||
    !(buffers[0] instanceof Uint8Array) ||
    !(buffers[1] instanceof Uint8Array) ||
    !buffers[0].length ||
    !buffers[1].length
  )
    throw invalid();
  return {
    frame: { width: frame.width, height: frame.height },
    pageNumber: Number.isInteger(meta.pageNumber) && meta.pageNumber > 0 ? meta.pageNumber : 1,
    name: safeName(typeof meta.name === 'string' ? meta.name : 'drawing.pdf'),
    drawingPath: typeof meta.path === 'string' && meta.path.trim() ? meta.path : null,
    protection: deserializeProtection(meta.protection),
    initialItems: meta.initialItems,
    truncated: !!meta.truncated,
    elapsedMs: Number(meta.elapsedMs) || 0,
    defaultTolerance: readDefaultTolerance(meta.defaultTolerance),
    documentBytes: buffers[0],
    previewBytes: buffers[1],
  };
}

function writeFile(drawingPath) {
  return async (
    bytes,
    fileName,
    { path: targetPath = null, source = null, saveAs = false, track = true, type = 'application/pdf' } = {},
  ) => {
    if (!hostAvailable()) {
      download(bytes, fileName, type);
      return { path: targetPath || fileName, name: fileName };
    }
    return hostSaveFile(fileName, bytes, {
      path: targetPath,
      source: source === null ? drawingPath : source,
      saveAs,
      track,
    });
  };
}

function popupToast(message, options = {}) {
  if (!options.error && !document.querySelector('dialog[open]')) {
    hostWindowToast(t(message));
    return;
  }
  uiToast(message, options);
}

async function start() {
  if (!hostAvailable()) throw new Error('Dimension recognition is available in the BkCad desktop app.');
  if (!token) throw new Error('The dimension window data is invalid.');
  const { meta, buffers } = await hostTransferImport(token);
  const snapshot = readSnapshot(meta, buffers);
  await reportImport(true);
  const previewBlob = new Blob([snapshot.previewBytes], { type: 'image/png' });
  const contentMap = await previewContentMap(previewBlob, snapshot.frame).catch(() => null);
  const titleName = snapshot.name.replace(/\.pdf$/i, '');
  document.title = `${t('Confirm recognized dimensions')} — ${titleName}`;
  openDimensionResultsDialog({
    name: snapshot.name,
    pageNumber: snapshot.pageNumber,
    frame: snapshot.frame,
    previewBlob,
    contentMap,
    initialItems: snapshot.initialItems,
    truncated: snapshot.truncated,
    elapsedMs: snapshot.elapsedMs,
    defaultTolerance: snapshot.defaultTolerance,
    documentBytes: snapshot.documentBytes,
    protection: snapshot.protection,
    writeFile: writeFile(snapshot.drawingPath),
    toast: popupToast,
    isAlive: () => true,
    onClosed: requestClose,
  });
}

showLoading();
void start().catch(async (error) => {
  const message = error?.message || 'The dimension window could not be opened.';
  await reportImport(false, message);
  showError(message);
});
