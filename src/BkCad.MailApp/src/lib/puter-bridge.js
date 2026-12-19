/**
 * `window.puter`, the slice of the Puter SDK this app calls, answered by the
 * BkCad desktop host over the WebView2 bridge (host.js) instead of js.puter.com.
 *
 * The host keeps one mailbox per account (IMAP and SMTP, configured in BkCad)
 * and exposes it in the shape the app was written against: a virtual
 * filesystem under `/<email>/.mail` holding the raw messages, a key-value
 * store for flags and snoozes, and a send that hands the built RFC 822
 * message to the host's SMTP connection. The boot script the host injects
 * ahead of this module supplies `__bkcadMail.account` ({ email, name } or
 * null); signing in is the host's account dialog.
 *
 * This module runs for its side effect and must be imported before anything
 * reads `window.puter`.
 */
import { request, hostAvailable } from './host.js';
import { t } from './i18n.js';

const CHUNK = 256 * 1024;
const MIME = 'message/rfc822';

const state = () => {
  if (!globalThis.__bkcadMail || typeof globalThis.__bkcadMail !== 'object') {
    globalThis.__bkcadMail = { account: null };
  }
  return globalThis.__bkcadMail;
};

const bytesToBase64 = (bytes) => {
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000) {
    text += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
  }
  return btoa(text);
};

const base64ToBytes = (text) => {
  const binary = atob(text || '');
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
  return bytes;
};

const toBytes = async (data) => {
  if (typeof data === 'string') return new TextEncoder().encode(data);
  if (data instanceof Blob) return new Uint8Array(await data.arrayBuffer());
  if (data instanceof ArrayBuffer) return new Uint8Array(data);
  if (ArrayBuffer.isView(data)) return new Uint8Array(data.buffer, data.byteOffset, data.byteLength);
  return new TextEncoder().encode(String(data ?? ''));
};

/** Upload bytes in chunks the host can accept without one huge message. */
async function upload(kind, bytes) {
  const { token } = await request(`${kind}-begin`, { size: bytes.length });
  try {
    for (let offset = 0; offset < bytes.length; offset += CHUNK) {
      const piece = bytes.subarray(offset, offset + CHUNK);
      await request(`${kind}-chunk`, { token, offset, data: bytesToBase64(piece) });
    }
  } catch (error) {
    request(`${kind}-cancel`, { token }).catch(() => {});
    throw error;
  }
  return token;
}

/** Read `count` bytes at `offset`, in pieces; the whole message when no count is given. */
async function download(path, offset, count) {
  const parts = [];
  let got = 0;
  const want = count == null ? Infinity : count;
  const readAt = (at, take) => request('fs.read', { path, offset: at, count: take });
  let total = Infinity;
  while (got < want && offset + got < total) {
    const remaining = want - got;
    const take = Number.isFinite(remaining) ? Math.min(remaining, CHUNK) : CHUNK;
    const res = await readAt(offset + got, take);
    if (typeof res?.size === 'number') total = res.size;
    const piece = base64ToBytes(res?.data || '');
    if (!piece.length) break;
    parts.push(piece);
    got += piece.length;
    if (piece.length < take) break;
  }
  return new Blob(parts, { type: MIME });
}

const fs = {
  readdir: (path, options = {}) => request('fs.readdir', {
    path,
    cursor: options?.cursor ?? null,
    limit: options?.limit ?? null,
    sortBy: options?.sortBy ?? null,
    sortOrder: options?.sortOrder ?? null,
    recursive: options?.recursive === true,
    depth: options?.depth ?? null,
  }),
  read: (path, options = {}) => download(path, options?.offset ?? 0, options?.byte_count ?? null),
  stat: (path) => request('fs.stat', { path }),
  mkdir: (path, options = {}) => request('fs.mkdir', {
    path, createMissingParents: options?.createMissingParents !== false,
  }),
  move: (from, to, options = {}) => request('fs.move', {
    from, to, newName: options?.newName ?? null,
  }),
  delete: (path) => request('fs.delete', { path }),
  async write(path, data, options = {}) {
    const bytes = await toBytes(data);
    const token = await upload('fs.write', bytes);
    return request('fs.write-end', {
      token,
      path,
      createMissingParents: options?.createMissingParents !== false,
      overwrite: options?.overwrite !== false,
    });
  },
};

const kv = {
  get: (key) => request('kv.get', { key }),
  set: (key, value) => request('kv.set', { key, value }),
  del: (key) => request('kv.del', { key }),
  list: (options = {}) => request('kv.list', {
    pattern: options?.pattern ?? null,
    returnValues: options?.returnValues === true,
    limit: options?.limit ?? null,
    cursor: options?.cursor ?? null,
  }),
};

const auth = {
  isSignedIn: () => Boolean(state().account?.email),
  async whoami() {
    const account = await request('account.whoami');
    if (account?.email) state().account = account;
    return {
      username: account.email, email: account.email,
      name: account.name || account.email, icon: account.icon || 'mail',
    };
  },
  /** No account yet: the host's mailbox settings dialog is the sign-in. */
  async signIn() {
    const result = await request('account.settings');
    if (result?.cancelled || !result?.account?.email) throw new Error(t('No mailbox account was set up.'));
    state().account = result.account;
    return result.account;
  },
  async signOut() {},
  async getProfilePicture() { return null; },
  /** Every mailbox account set up in BkCad, the current one marked. */
  async listAccounts() {
    try {
      const result = await request('account.list');
      return Array.isArray(result) ? result : [];
    } catch {
      return [];
    }
  },
  /** Makes another configured account current; the app reloads into it. */
  async switchAccount(email) {
    const result = await request('account.switch', { email });
    if (result?.switched) location.reload();
    return result;
  },
  /** The host's mailbox settings; reloads the app when the account moved. */
  async openAccountSettings() {
    const result = await request('account.settings');
    if (result?.changed) location.reload();
    return result;
  },
};

const email = {
  /** Hand a built RFC 822 message to the host's SMTP connection. */
  async send(raw) {
    try {
      const bytes = await toBytes(raw);
      const token = await upload('mail.send', bytes);
      const result = await request('mail.send-end', { token });
      return result && typeof result === 'object' ? result : { ok: true };
    } catch (error) {
      return { ok: false, status: 0, message: error?.message || t('Send failed.') };
    }
  },
};

const puter = {
  env: 'app',
  APIOrigin: 'https://mail.bkcad.local',
  authToken: '',
  auth,
  fs,
  kv,
  email,
  ui: { requestPermission: async () => true },
  perms: { request: async () => true, check: async () => true },
};

globalThis.puter = puter;
globalThis.puterSdkFailed = !hostAvailable();
