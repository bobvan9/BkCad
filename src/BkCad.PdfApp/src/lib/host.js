/**
 * The bridge to the BkCad desktop host (WebView2). In the desktop window, PDFs are opened and
 * saved through the host's own dialogs and the local file system; bytes cross the bridge in
 * chunks so a large file never travels in one message. A plain browser tab has no host, and
 * callers fall back to the browser's file picker and downloads.
 */
import { t } from './i18n.js';
const CHUNK = 512 * 1024;
// Slightly above the host's 120 s HTTP timeout so a late host error wins when it arrives.
const RECOGNIZE_WATCHDOG_MS = 160_000;
const webview = () => globalThis.chrome?.webview;
export const hostAvailable = () => !!webview();

let listening = false;
let nextId = 1;
const pending = new Map();
const openHandlers = new Set();
const openPathsHandlers = new Set();
const saveHandlers = new Set();
const openRequestHandlers = new Set();
const closeHandlers = new Set();
const commandHandlers = new Set();
const transferExportHandlers = new Set();
const transferImportHandlers = new Set();
const shortcutHandlers = new Set();
const recognizeProgressHandlers = new Map();

function listen() {
  if (listening || !webview()) return;
  listening = true;
  webview().addEventListener('message', (event) => {
    const message = event.data;
    if (!message || typeof message !== 'object') return;
    if (message.id != null) {
      const waiting = pending.get(message.id);
      if (!waiting) return;
      pending.delete(message.id);
      if (message.ok) waiting.resolve(message.result);
      else waiting.reject(new Error(message.error || t('The desktop request failed.')));
    } else if (message.type === 'open-path' && message.path) {
      for (const handler of openHandlers) handler(message.path);
    } else if (message.type === 'open-paths' && Array.isArray(message.items)) {
      for (const handler of openPathsHandlers) handler(message.items);
    } else if (message.type === 'save') {
      for (const handler of saveHandlers) handler();
    } else if (message.type === 'open') {
      for (const handler of openRequestHandlers) handler();
    } else if (message.type === 'close') {
      for (const handler of closeHandlers) handler();
    } else if (message.type === 'command' && message.command) {
      for (const handler of commandHandlers) handler(message.command);
    } else if (message.type === 'transfer-export' && message.token) {
      for (const handler of transferExportHandlers) handler(message.token);
    } else if (message.type === 'transfer-import' && message.token) {
      for (const handler of transferImportHandlers) handler(message.token);
    } else if (message.type === 'shortcuts' && message.shortcuts && typeof message.shortcuts === 'object') {
      for (const handler of shortcutHandlers) handler(message.shortcuts);
    } else if (message.type === 'recognize-progress' && message.token != null) {
      const handler = recognizeProgressHandlers.get(String(message.token));
      if (!handler) return;
      try {
        handler(message.progress);
      } catch {
        // Progress hints are best-effort and must not break the bridge.
      }
    }
  });
}

function request(type, payload = {}) {
  if (!hostAvailable()) return Promise.reject(new Error(t('The desktop host is not available.')));
  listen();
  const id = nextId++;
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    webview().postMessage({ id, type, ...payload });
  });
}

function notify(type, payload = {}) {
  if (!hostAvailable()) return;
  listen();
  webview().postMessage({ type, ...payload });
}

/** A path the host opened or launched the app with; the handler opens it. */
export function onOpenPath(handler) {
  listen();
  openHandlers.add(handler);
}

/** Picked files `[{ path, name, size }]` the host hands to a window as the page's Open command takes them. */
export function onOpenPaths(handler) {
  listen();
  openPathsHandlers.add(handler);
}

/**
 * The host asks for the open document to be saved, from its Save button or because the user
 * chose to save. The handler saves and then answers with `hostSaveDone`.
 */
export function onSaveRequested(handler) {
  listen();
  saveHandlers.add(handler);
}

/** Answer a host save request: whether the open document is saved now. */
export function hostSaveDone(saved) {
  notify('save-done', { saved: !!saved });
}

/** The host asks for its Open dialog to be shown, as its title bar Open button does. */
export function onOpenRequested(handler) {
  listen();
  openRequestHandlers.add(handler);
}

/** The host asks for the open document to be closed; the handler then reports the new title. */
export function onCloseRequested(handler) {
  listen();
  closeHandlers.add(handler);
}

/** The host's title bar menus and command search ask to run a ribbon command by id. */
export function onCommandRequested(handler) {
  listen();
  commandHandlers.add(handler);
}

/** The host sends the configured module shortcuts at startup and after Options changes. */
export function onShortcutsChanged(handler) {
  listen();
  shortcutHandlers.add(handler);
}

/** Tell the host the app is up: it then sends a file it launched with, if any. */
let readySent = false;
export function hostReady() {
  if (readySent) return;
  readySent = true;
  notify('ready');
}

/** Name the open document in the host window's title bar, with its undo and redo state. */
export function hostTitle(name, dirty, canUndo = false, canRedo = false) {
  notify('title', { name, dirty, canUndo: !!canUndo, canRedo: !!canRedo });
}

/** Tell the host's title bar whether the PDF is showing its pure viewing page. */
export function hostViewMode(viewing) {
  notify('view-mode', { viewing: !!viewing });
}

/** Ask the host for files to open; resolves `[{ path, name, size }]`, empty when cancelled. */
export async function hostOpenDialog({ multi = true } = {}) {
  return (await request('open-dialog', { multi })) || [];
}

function base64ToBytes(text) {
  const binary = atob(text);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
  return bytes;
}

function bytesToBase64(bytes) {
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000)
    text += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
  return btoa(text);
}

/** Read a local file the host can see, a chunk at a time. */
export async function hostReadFile(
  path,
  { maxBytes = Infinity, signal, tooLargeMessage = '' } = {},
) {
  signal?.throwIfAborted();
  const parts = [];
  let size = 0;
  for (;;) {
    signal?.throwIfAborted();
    const text = await request('read-chunk', { path, offset: size, length: CHUNK });
    if (!text) break;
    const bytes = base64ToBytes(text);
    if (!bytes.length) break;
    size += bytes.length;
    if (size > maxBytes)
      throw new Error(
        t(
          tooLargeMessage ||
            `Choose a PDF smaller than ${maxBytes / (1024 * 1024)} MB.`,
        ),
      );
    parts.push(bytes);
  }
  signal?.throwIfAborted();
  const out = new Uint8Array(size);
  let at = 0;
  for (const part of parts) {
    out.set(part, at);
    at += part.length;
  }
  return out;
}

/**
 * Write `bytes` through the host: over `path` itself when one is given and `saveAs` is false,
 * otherwise through the host's save dialog suggesting `name`. `source` is the open document's
 * own path (or URL), so a dialog can start beside a local document or in the configured default
 * folder. Resolves `{ path, name }`, or null when the dialog was cancelled. `track: false` leaves
 * the open document's own path alone.
 */
export async function hostSaveFile(
  name,
  bytes,
  { path = null, source = null, saveAs = false, track = true } = {},
) {
  const started = await request('save-begin', {
    name,
    path: saveAs ? null : path,
    source: source ?? path ?? '',
    ask: !!saveAs || !path,
    track: track !== false,
  });
  if (!started) return null;
  const { token } = started;
  try {
    for (let offset = 0; offset < bytes.length; offset += CHUNK) {
      const chunk = bytes.subarray(offset, Math.min(bytes.length, offset + CHUNK));
      await request('save-chunk', { token, data: bytesToBase64(chunk) });
    }
    return await request('save-end', { token });
  } catch (error) {
    request('save-abort', { token }).catch(() => {});
    throw error;
  }
}

/** Rename the open local file beside itself; resolves `{ path, name }`. */
export function hostRenameFile(path, name) {
  return request('rename-file', { path, name });
}

const CLIPBOARD_KEY = 'pdf-editor:clipboard-payload';

/**
 * Put a PDF clipboard payload on the desktop clipboard, with optional plain text for other
 * programs. A browser tab has no shared OS clipboard format, so it keeps the payload locally
 * and publishes the plain text through the web clipboard.
 */
export async function hostClipboardWrite(data, text = '') {
  if (hostAvailable()) {
    await request('clipboard-write', { data: String(data || ''), text: String(text || '') });
    return true;
  }
  try {
    if (text) await navigator.clipboard?.writeText(String(text));
  } catch {
    // The Web Clipboard needs permission and a secure context; the local copy still works.
  }
  try {
    localStorage.setItem(CLIPBOARD_KEY, String(data || ''));
  } catch {
    // Storage can be unavailable in private contexts.
  }
  return true;
}

/** Read the shared PDF clipboard payload and plain text, resolving `{ data, text }`. */
export async function hostClipboardRead() {
  if (hostAvailable()) {
    const result = await request('clipboard-read');
    return {
      data: typeof result?.data === 'string' ? result.data : '',
      text: typeof result?.text === 'string' ? result.text : '',
    };
  }
  let data = '';
  let text = '';
  try {
    data = localStorage.getItem(CLIPBOARD_KEY) || '';
  } catch {
    // Storage can be unavailable in private contexts.
  }
  try {
    text = (await navigator.clipboard?.readText?.()) || '';
  } catch {
    // Reading the Web Clipboard needs permission; the local payload is still available.
  }
  return { data, text };
}

/** Rejects with the reason when the signed-in account may not use dimension recognition. */
export function hostRecognizeAccess() {
  return request('recognize-access');
}

/**
 * Send one rendered drawing page to the host for dimension recognition with the company
 * vision model; resolves `{ dimensions, truncated, elapsedMs }`. Cancelling aborts the upload
 * and the server request; the watchdog rejects if the host never answers. `onProgress` only
 * receives category-count hints while the server streams its ordered results; the final
 * payload is still resolved once, complete.
 */
export async function hostRecognizeDimensions(
  png,
  { page = 1, fileName = '', signal, onProgress } = {},
) {
  signal?.throwIfAborted();
  const started = await request('recognize-begin');
  const { token } = started;
  if (typeof onProgress === 'function') recognizeProgressHandlers.set(String(token), onProgress);
  let onAbort = null;
  const aborted = new Promise((resolve, reject) => {
    if (!signal) return;
    onAbort = () => {
      request('recognize-abort', { token }).catch(() => {});
      reject(signal.reason ?? new DOMException('Aborted', 'AbortError'));
    };
    if (signal.aborted) onAbort();
    else signal.addEventListener('abort', onAbort, { once: true });
  });
  aborted.catch(() => {});
  let watchdog = null;
  const timedOut = new Promise((resolve, reject) => {
    watchdog = setTimeout(() => {
      request('recognize-abort', { token }).catch(() => {});
      reject(new Error(t('Dimension recognition timed out. Please try again later.')));
    }, RECOGNIZE_WATCHDOG_MS);
  });
  timedOut.catch(() => {});
  try {
    for (let offset = 0; offset < png.length; offset += CHUNK) {
      signal?.throwIfAborted();
      const chunk = png.subarray(offset, Math.min(png.length, offset + CHUNK));
      await request('recognize-chunk', { token, data: bytesToBase64(chunk) });
    }
    signal?.throwIfAborted();
    return await Promise.race([request('recognize-end', { token, page, fileName }), aborted, timedOut]);
  } catch (error) {
    request('recognize-abort', { token }).catch(() => {});
    throw error;
  } finally {
    recognizeProgressHandlers.delete(String(token));
    clearTimeout(watchdog);
    if (onAbort) signal?.removeEventListener('abort', onAbort);
  }
}

/** Open the third-party notices shipped with the PDF app in the desktop host's viewer. */
export function hostOpenNotices() {
  return request('open-notices');
}

/** The host asks the page to write its document, history and view for a new window. */
export function onTransferExport(handler) {
  listen();
  transferExportHandlers.add(handler);
}

/** The host asks the page to replace its document with one prepared for a new window. */
export function onTransferImport(handler) {
  listen();
  transferImportHandlers.add(handler);
}

/** Send the exported PDF buffers to the host, a chunk at a time. */
export async function hostTransferExport(token, meta, buffers) {
  await request('transfer-export-begin', {
    token,
    meta,
    lengths: buffers.map((bytes) => bytes.length),
  });
  for (const bytes of buffers) {
    for (let offset = 0; offset < bytes.length; offset += CHUNK) {
      const chunk = bytes.subarray(offset, Math.min(bytes.length, offset + CHUNK));
      await request('transfer-export-chunk', { token, data: bytesToBase64(chunk) });
    }
  }
  await request('transfer-export-end', { token });
}

/** Report an export that could not be prepared, so the source window stays as it was. */
export function hostTransferExportFail(token, error) {
  return request('transfer-export-fail', { token, error: String(error || '') }).catch(() => {});
}

/** Read a transferred document's metadata and buffers from the host. */
export async function hostTransferImport(token) {
  const info = await request('transfer-import-info', { token });
  if (!info || !info.meta || !Array.isArray(info.lengths))
    throw new Error(t('The PDF could not be moved to a new window.'));
  const buffers = [];
  let start = 0;
  for (const rawLength of info.lengths) {
    if (!Number.isInteger(rawLength) || rawLength < 0)
      throw new Error(t('The PDF could not be moved to a new window.'));
    const bytes = new Uint8Array(rawLength);
    for (let offset = 0; offset < rawLength; offset += CHUNK) {
      const length = Math.min(CHUNK, rawLength - offset);
      const text = await request('transfer-import-chunk', {
        token,
        offset: start + offset,
        length,
      });
      const chunk = base64ToBytes(text || '');
      if (chunk.length !== length)
        throw new Error(t('The PDF could not be moved to a new window.'));
      bytes.set(chunk, offset);
    }
    buffers.push(bytes);
    start += rawLength;
  }
  return { meta: info.meta, buffers };
}

/** Tell the host whether the transferred document was restored in this window. */
export function hostTransferImportResult(token, ok, error = '') {
  return request('transfer-import-result', { token, ok: !!ok, error: String(error || '') });
}

/**
 * Hand the recognized page, its preview and a snapshot of the drawing to the host, which opens
 * the standalone dimension-confirmation window. The window reads the payload back through the
 * PDF transfer bridge. Cancelling removes the temporary transfer.
 */
export async function hostOpenDimensionWindow(meta, buffers, { signal } = {}) {
  signal?.throwIfAborted();
  const started = await request('dimension-open-begin', {
    meta,
    lengths: buffers.map((bytes) => bytes.length),
  });
  const { token } = started;
  try {
    for (const bytes of buffers) {
      for (let offset = 0; offset < bytes.length; offset += CHUNK) {
        signal?.throwIfAborted();
        const chunk = bytes.subarray(offset, Math.min(bytes.length, offset + CHUNK));
        await request('dimension-open-chunk', { token, data: bytesToBase64(chunk) });
      }
    }
    signal?.throwIfAborted();
    await request('dimension-open-end', { token });
  } catch (error) {
    request('dimension-open-fail', { token }).catch(() => {});
    throw error;
  }
}

/** Ask the host to close the current window, used by the standalone dimension window. */
export function hostCloseWindow() {
  notify('window-close');
}

/** The local `.bk2d` file this standalone dimension window was opened for. */
export function hostDimensionFileInfo() {
  return request('dimension-file-info');
}

/** Ask the host to recalculate every dimension tolerance through the BkErp API. */
export function hostRecalcDimensionTolerances(payload) {
  return request('dimension-recalc-tolerances', payload || {});
}

/** Ask the host to pick and open another `.bk2d` file in its own dimension window. */
export function hostOpenDimensionFile() {
  return request('open-dimension-file');
}

/** Tell the host whether the standalone dimension window has unsaved changes. */
export function hostWindowDirty(dirty) {
  notify('window-dirty', { dirty: !!dirty });
}

/** Show a short message in the desktop host's toast, after the dimension window closes. */
export function hostWindowToast(message) {
  notify('window-toast', { message: String(message || '') });
}

/** Report the dimension editor state to the desktop host's title bar and toolbar. */
export function hostWindowState(state) {
  notify('window-state', state || {});
}
