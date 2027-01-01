import './style.css';
import './shell/shell.css';
import './glass-icons.css';
import './dimension-window.css';
import { button, download, el, toast as uiToast } from './lib/ui.js';
import {
  hostAvailable,
  hostCloseWindow,
  hostDimensionFileInfo,
  hostOpenDimensionFile,
  hostReadFile,
  hostRecalcDimensionTolerances,
  hostSaveDone,
  hostSaveFile,
  hostTransferImport,
  hostTransferImportResult,
  hostWindowDirty,
  hostWindowState,
  hostWindowToast,
  onCommandRequested,
  onSaveRequested,
  onShortcutsChanged,
} from './lib/host.js';
import { normalizeShortcuts } from './lib/shortcuts.js';
import { readDimensionSnapshot } from './core/dimension-snapshot.js';
import {
  BK2D_MIME,
  MAX_DIMENSION_FILE_BYTES,
  dimensionFileName,
  parseDimensionFile,
} from './core/dimension-file.js';
import { previewContentMap, openDimensionResultsDialog } from './dimension-results.js';
import { t } from './lib/i18n.js';

const root = document.querySelector('#dimension-root');
document.body.classList.add('dimension-window');
let token = '';
let fileMode = false;
try {
  const params = new URLSearchParams(location.search);
  token = params.get('token') || '';
  fileMode = params.get('mode') === 'file';
} catch {}
let importReported = false;
let closingRequested = false;
let controller = null;
let shortcuts = normalizeShortcuts();

onShortcutsChanged((next) => {
  shortcuts = normalizeShortcuts(next);
  controller?.setShortcuts?.(shortcuts);
});

onSaveRequested(async () => {
  let saved = false;
  try {
    saved = !!(await controller?.save?.());
  } catch {}
  hostSaveDone(saved);
});

onCommandRequested((command) => {
  const actions = {
    save: () => controller?.save?.(),
    'save-as': () => controller?.saveAs?.(),
    undo: () => controller?.undo?.(),
    redo: () => controller?.redo?.(),
    'recalc-tolerance': () => controller?.recalculateTolerances?.(),
    'add-number': () => controller?.toggleAddNumber?.(),
    'toggle-auto-number': () => controller?.toggleAutoNumber?.(),
    'start-number': () => controller?.focusStartNumber?.(),
    'select-all': () => controller?.toggleSelectAll?.(),
    'zoom-in': () => controller?.zoomIn?.(),
    'zoom-out': () => controller?.zoomOut?.(),
    'fit-width': () => controller?.fitWidth?.(),
    close: () => controller?.close?.(),
  };
  void actions[command]?.();
});

function requestClose() {
  if (closingRequested) return;
  closingRequested = true;
  setTimeout(() => hostCloseWindow(), 0);
}

function showLoading() {
  const card = el(
    'div',
    { class: 'dimension-window-state-card', role: 'status' },
    el(
      'p',
      { class: 'dimension-window-state-title' },
      fileMode ? 'Loading dimension file…' : 'Loading drawing preview…',
    ),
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

function writeFile(sourcePath) {
  return async (
    bytes,
    fileName,
    { path: targetPath = null, source = null, saveAs = false, track = false, type = BK2D_MIME } = {},
  ) => {
    if (!hostAvailable()) {
      download(bytes, fileName, type);
      return { path: targetPath || fileName, name: fileName };
    }
    return hostSaveFile(fileName, bytes, {
      path: targetPath,
      source: source === null ? sourcePath : source,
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
  if (!hostAvailable())
    throw new Error('Dimension recognition is available in the BkCad desktop app.');
  if (!fileMode && !token) throw new Error('The dimension window data is invalid.');
  let name = '';
  let savedPath = null;
  let savedName = null;
  let sourcePath = null;
  let data;
  if (fileMode) {
    const info = await hostDimensionFileInfo();
    if (!info?.path) throw new Error('The dimension file could not be read.');
    const bytes = await hostReadFile(info.path, {
      maxBytes: MAX_DIMENSION_FILE_BYTES,
      tooLargeMessage: 'This dimension file is too large to open.',
    });
    data = await parseDimensionFile(bytes);
    data.user = typeof info.user === 'string' ? info.user : '';
    savedPath = info.path;
    savedName = info.name || String(info.path).split(/[\\/]/).pop() || dimensionFileName('drawing');
    sourcePath = info.path;
    name = savedName;
  } else {
    const { meta, buffers } = await hostTransferImport(token);
    const snapshot = readDimensionSnapshot(meta, buffers);
    await reportImport(true);
    data = {
      pages: snapshot.pages,
      items: snapshot.initialItems,
      truncated: snapshot.truncated,
      elapsedMs: snapshot.elapsedMs,
      defaultTolerance: snapshot.defaultTolerance,
      startNumber: snapshot.startNumber,
      increment: snapshot.increment,
      user: snapshot.user,
      blank: snapshot.blank === true,
    };
    sourcePath = snapshot.drawingPath;
    name = snapshot.name;
  }
  const previewBlobs = data.pages.map(
    (page) => new Blob([page.previewBytes], { type: 'image/png' }),
  );
  const contentMaps = await Promise.all(
    data.pages.map((page, index) =>
      previewContentMap(previewBlobs[index], page.frame).catch(() => null),
    ),
  );
  const pages = data.pages.map((page, index) => ({
    pageNumber: page.pageNumber,
    frame: page.frame,
    previewBlob: previewBlobs[index],
    contentMap: contentMaps[index],
  }));
  controller = openDimensionResultsDialog({
    name,
    pages,
    initialItems: data.items,
    truncated: data.truncated,
    elapsedMs: data.elapsedMs,
    defaultTolerance: data.defaultTolerance,
    autoNumber: data.autoNumber !== false,
    startNumber: data.startNumber,
    increment: data.increment,
    user: data.user ?? '',
    manual: data.blank === true,
    log: data.log ?? null,
    savedPath,
    savedName,
    sourcePath,
    shortcuts,
    openFile: () => hostOpenDimensionFile(),
    recalculateTolerance: (payload) => hostRecalcDimensionTolerances(payload),
    writeFile: writeFile(sourcePath),
    toast: popupToast,
    isAlive: () => true,
    onClosed: requestClose,
    onDirtyChange: (dirty) => hostWindowDirty(dirty),
    onStateChange: (state) => hostWindowState(state),
  });
}

showLoading();
void start().catch(async (error) => {
  const message = error?.message || 'The dimension window could not be opened.';
  await reportImport(false, message);
  showError(message);
});
