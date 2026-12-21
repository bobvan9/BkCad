/**
 * The bridge to the BkCad desktop host (WebView2). Everything the app used to
 * ask of the Puter SDK -- the mailbox, its flags, sending -- is answered by the
 * host over this channel (see puter-bridge.js, which installs `window.puter`
 * on top of it). Requests carry an `id` and are answered with
 * `{ id, ok, result | error, code? }`; messages without an `id` are host
 * events: `notice` and `command`, dispatched as `bkcad-host-notice` and
 * `bkcad-host-command` events.
 */
import { t } from './i18n.js';

const webview = () => globalThis.chrome?.webview;
export const hostAvailable = () => !!webview();

let listening = false;
let nextId = 1;
const pending = new Map();

function dispatchHostEvent(name, detail) {
  if (typeof globalThis.dispatchEvent !== 'function') return;
  const event = typeof CustomEvent === 'function'
    ? new CustomEvent(name, { detail })
    : Object.assign(new Event(name), { detail });
  globalThis.dispatchEvent(event);
}

function listen() {
  if (listening || !webview()) return;
  listening = true;
  webview().addEventListener('message', (event) => {
    const message = event.data;
    if (!message || typeof message !== 'object') return;
    if (message.id == null) {
      if (message.type === 'notice') dispatchHostEvent('bkcad-host-notice', message);
      else if (message.type === 'command') dispatchHostEvent('bkcad-host-command', message);
      return;
    }
    const waiting = pending.get(message.id);
    if (!waiting) return;
    pending.delete(message.id);
    if (message.ok) {
      waiting.resolve(message.result);
      return;
    }
    const error = new Error(message.error || t('The desktop request failed.'));
    if (message.code) error.code = message.code;
    waiting.reject(error);
  });
}

export function request(type, payload = {}) {
  if (!hostAvailable()) return Promise.reject(new Error(t('The desktop host is not available.')));
  listen();
  const id = nextId++;
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    webview().postMessage({ id, type, ...payload });
  });
}

export function notify(type, payload = {}) {
  if (!hostAvailable()) return;
  listen();
  webview().postMessage({ type, ...payload });
}

const UPLOAD_CHUNK = 256 * 1024;

const bytesToBase64 = (bytes) => {
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000) {
    text += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
  }
  return btoa(text);
};

/** Upload bytes in chunks the host can accept without one huge message. */
export async function uploadBytes(kind, bytes) {
  const { token } = await request(`${kind}-begin`, { size: bytes.length });
  try {
    for (let offset = 0; offset < bytes.length; offset += UPLOAD_CHUNK) {
      const piece = bytes.subarray(offset, offset + UPLOAD_CHUNK);
      await request(`${kind}-chunk`, { token, offset, data: bytesToBase64(piece) });
    }
  } catch (error) {
    request(`${kind}-cancel`, { token }).catch(() => {});
    throw error;
  }
  return token;
}
