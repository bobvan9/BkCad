/**
 * The bridge to the BkCad desktop host (WebView2). Everything the app used to
 * ask of the Puter SDK -- the mailbox, its flags, sending -- is answered by the
 * host over this channel (see puter-bridge.js, which installs `window.puter`
 * on top of it). Requests carry an `id` and are answered with
 * `{ id, ok, result | error, code? }`; messages without an `id` would be
 * notifications from the host, of which there are none yet.
 */
const webview = () => globalThis.chrome?.webview;
export const hostAvailable = () => !!webview();

let listening = false;
let nextId = 1;
const pending = new Map();

function listen() {
  if (listening || !webview()) return;
  listening = true;
  webview().addEventListener('message', (event) => {
    const message = event.data;
    if (!message || typeof message !== 'object' || message.id == null) return;
    const waiting = pending.get(message.id);
    if (!waiting) return;
    pending.delete(message.id);
    if (message.ok) {
      waiting.resolve(message.result);
      return;
    }
    const error = new Error(message.error || 'The desktop request failed.');
    if (message.code) error.code = message.code;
    waiting.reject(error);
  });
}

export function request(type, payload = {}) {
  if (!hostAvailable()) return Promise.reject(new Error('The desktop host is not available.'));
  listen();
  const id = nextId++;
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    webview().postMessage({ id, type, ...payload });
  });
}
