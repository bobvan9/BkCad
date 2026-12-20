import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createDraftStore } from '../src/lib/drafts.js';
import { memoryStorage } from '../src/lib/readstate.js';

/**
 * The ribbon's Fetch command asks the desktop host to sync with the server
 * right away. The page waits for that sync before re-listing the folder from
 * the updated local store, keeping the refresh controls busy meanwhile.
 */

const settle = (ms = 60) => new Promise((resolve) => setTimeout(resolve, ms));

const waitFor = async (predicate, timeout = 3000) => {
  const started = Date.now();
  while (Date.now() - started < timeout) {
    if (predicate()) return true;
    await settle();
  }
  return predicate();
};

const DAY = '2026-09-14';
const NAME = '019965b0-0000-7000-8000-000000000001--UGhvdG8';
const NEW_NAME = '019965b0-ffff-7000-8000-000000000002--RnJlc2g';

const rawMessage = (subject, id) => new TextEncoder().encode([
  'From: Ana Petrova <ana@meridianlabs.example>',
  'To: tester@example.com',
  `Subject: ${subject}`,
  'Date: Mon, 14 Sep 2026 09:00:00 +0000',
  `Message-ID: <${id}@meridianlabs.example>`,
  '',
  'Hi,',
  '',
].join('\r\n'));

const mailPath = '/tester/.mail';
const objectsPath = `${mailPath}/objects`;

let root;
let posted;
let onHostMessage;
let files;
let syncReply;
let held;

const fakeWebview = {
  addEventListener(type, handler) { if (type === 'message') onHostMessage = handler; },
  postMessage(message) {
    posted.push(message);
    if (message.id == null) return;
    if (message.type === 'mail.replied') {
      onHostMessage?.({ data: { id: message.id, ok: true, result: [] } });
      return;
    }
    if (message.type !== 'mail.sync') return;
    if (held) {
      held.push(message);
      return;
    }
    respond(message);
  },
};

const respond = (message) => {
  const result = syncReply(message);
  if (result === undefined) return;
  if (result instanceof Error) {
    onHostMessage?.({ data: { id: message.id, ok: false, error: result.message } });
    return;
  }
  onHostMessage?.({ data: { id: message.id, ok: true, result } });
};

const mount = () => renderApp(root, {
  fs: {
    async readdir(dir) {
      if (dir === objectsPath) return [{ name: DAY, path: `${objectsPath}/${DAY}`, is_dir: true }];
      if (dir === `${objectsPath}/${DAY}`) {
        return files.map(({ name, raw }) => ({
          name, path: `${objectsPath}/${DAY}/${name}`, is_dir: false, size: raw.length, modified: 1789376400,
        }));
      }
      throw new Error(`No such directory: ${dir}`);
    },
    async read(at, opts = {}) {
      const file = files.find(({ name }) => at === `${objectsPath}/${DAY}/${name}`);
      if (!file) throw new Error(`No such file: ${at}`);
      return new Blob([opts.byte_count ? file.raw.slice(0, opts.byte_count) : file.raw]);
    },
  },
  mailPath, objectsPath, sample: false, account: { username: 'tester' },
  drafts: createDraftStore('tester', memoryStorage()), onCompose: () => {},
});

const rows = () => [...root.querySelectorAll('.row')].filter((row) => !row.hidden);
const subjects = () => rows().map((row) => row.querySelector('.row-subject').textContent);
const refreshButtons = () => [
  root.querySelector('.side-refresh'),
  root.querySelector('.list-toolbar .icon-btn[aria-label="Refresh this folder"]'),
].filter(Boolean);

beforeEach(() => {
  window.localStorage.clear();
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
  posted = [];
  held = null;
  files = [{ name: NAME, raw: rawMessage('Photo', 'photo-1') }];
  syncReply = () => [];
  globalThis.chrome = { webview: fakeWebview };
});

afterEach(() => {
  held = null;
  root.remove();
  document.querySelectorAll('.toast, .menu, .modal-root').forEach((node) => node.remove());
  window.localStorage.clear();
  delete globalThis.chrome;
});

describe('fetching mail from the ribbon', () => {
  it('waits for the server sync, then lists the new message and clears the busy controls', async () => {
    const app = mount();
    expect(await waitFor(() => rows().length === 1)).toBe(true);
    await settle(120);

    const beforeSyncs = posted.filter((m) => m.type === 'mail.sync').length;
    held = [];
    const done = app.handleCommand('fetch');
    expect(await waitFor(() => held.some((m) => m.type === 'mail.sync'))).toBe(true);
    const request = held.find((m) => m.type === 'mail.sync');

    expect(refreshButtons().length).toBeGreaterThan(0);
    expect(refreshButtons().every((btn) => btn.disabled && btn.classList.contains('is-busy'))).toBe(true);
    expect(refreshButtons().every((btn) => btn.getAttribute('aria-busy') === 'true')).toBe(true);
    expect([...document.querySelectorAll('.toast')].some((t) => t.textContent.includes('Fetching mail…'))).toBe(true);

    // A second click while the first sync is in flight does not start another.
    app.handleCommand('fetch');
    held = null;

    files = [
      ...files,
      { name: NEW_NAME, raw: rawMessage('Fresh', 'fresh-1') },
    ];
    respond(request);
    await done;

    expect(rows()).toHaveLength(2);
    expect(subjects()[0]).toBe('Fresh');
    expect(refreshButtons().every((btn) => !btn.disabled && !btn.classList.contains('is-busy'))).toBe(true);
    expect(refreshButtons().every((btn) => btn.getAttribute('aria-busy') === 'false')).toBe(true);
    expect(await waitFor(() => [...document.querySelectorAll('.toast')]
      .some((t) => t.textContent.includes('Fetched the latest mail from the server.')))).toBe(true);
    expect(posted.filter((m) => m.type === 'mail.sync')).toHaveLength(beforeSyncs + 1);
  });

  it('reports a failed sync and still releases the refresh controls', async () => {
    const app = mount();
    expect(await waitFor(() => rows().length === 1)).toBe(true);
    await settle(120);

    syncReply = () => new Error('The mail server refused the connection.');
    await app.handleCommand('fetch');

    expect(rows()).toHaveLength(1);
    expect(refreshButtons().every((btn) => !btn.disabled && !btn.classList.contains('is-busy'))).toBe(true);
    expect(await waitFor(() => [...document.querySelectorAll('.toast')]
      .some((t) => t.textContent.includes('Could not fetch mail: The mail server refused the connection.')))).toBe(true);
  });
});
