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
import { readDimensionSnapshot } from './core/dimension-snapshot.js';
import { previewContentMap, openDimensionResultsDialog } from './dimension-results.js';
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
  const snapshot = readDimensionSnapshot(meta, buffers);
  await reportImport(true);
  const previewBlobs = snapshot.pages.map(
    (page) => new Blob([page.previewBytes], { type: 'image/png' }),
  );
  const contentMaps = await Promise.all(
    snapshot.pages.map((page, index) =>
      previewContentMap(previewBlobs[index], page.frame).catch(() => null),
    ),
  );
  const pages = snapshot.pages.map((page, index) => ({
    pageNumber: page.pageNumber,
    frame: page.frame,
    previewBlob: previewBlobs[index],
    contentMap: contentMaps[index],
  }));
  const titleName = snapshot.name.replace(/\.pdf$/i, '');
  document.title = `${t('Confirm recognized dimensions')} — ${titleName}`;
  openDimensionResultsDialog({
    name: snapshot.name,
    pages,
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
