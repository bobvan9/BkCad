import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createDraftStore } from '../src/lib/drafts.js';
import { memoryStorage } from '../src/lib/readstate.js';

/**
 * A reply sent from another computer exists here only in the synced Sent
 * folder, so the desktop host scans its headers and reports the answered
 * messages. The shell merges those ids into the replied flags, and asks the
 * host to sync on a manual refresh.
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

const RAW = new TextEncoder().encode([
  'From: Ana Petrova <ana@meridianlabs.example>',
  'To: tester@example.com',
  'Subject: Photo',
  'Date: Mon, 14 Sep 2026 09:00:00 +0000',
  'Message-ID: <photo-1@meridianlabs.example>',
  '',
  'Hi,',
  '',
].join('\r\n'));

const mailPath = '/tester/.mail';
const objectsPath = `${mailPath}/objects`;
const path = `${objectsPath}/${DAY}/${NAME}`;

const fs = {
  async readdir(dir) {
    if (dir === objectsPath) return [{ name: DAY, path: `${objectsPath}/${DAY}`, is_dir: true }];
    if (dir === `${objectsPath}/${DAY}`) {
      return [{ name: NAME, path, is_dir: false, size: RAW.length, modified: 1789376400 }];
    }
    throw new Error(`No such directory: ${dir}`);
  },
  async read(at, opts = {}) {
    if (at !== path) throw new Error(`No such file: ${at}`);
    return new Blob([opts.byte_count ? RAW.slice(0, opts.byte_count) : RAW]);
  },
};

let root;
let posted;
let onHostMessage;
let answered;
let replyTo;

const fakeWebview = {
  addEventListener(type, handler) { if (type === 'message') onHostMessage = handler; },
  postMessage(message) {
    posted.push(message);
    if (message.id == null) return;
    const result = replyTo(message);
    if (result === undefined) return;
    onHostMessage?.({ data: { id: message.id, ok: true, result } });
  },
};

const mount = () => renderApp(root, {
  fs, mailPath, objectsPath, sample: false, account: { username: 'tester' },
  drafts: createDraftStore('tester', memoryStorage()), onCompose: () => {},
});

const row = () => root.querySelector('.row');
const syncNotice = (box) =>
  globalThis.dispatchEvent(new CustomEvent('bkcad-host-notice', {
    detail: { type: 'notice', kind: 'mail-sync', box },
  }));

beforeEach(() => {
  window.localStorage.clear();
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
  posted = [];
  answered = [];
  replyTo = (message) => {
    if (message.type === 'mail.replied' || message.type === 'mail.sync') return answered;
    return undefined;
  };
  globalThis.chrome = { webview: fakeWebview };
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.toast, .menu, .modal-root').forEach((node) => node.remove());
  window.localStorage.clear();
  delete globalThis.chrome;
});

describe('replied state reported by the desktop host', () => {
  it('marks the row and the reader for a reply sent on another computer', async () => {
    answered = [NAME];
    mount();
    expect(await waitFor(() => row() && !row().querySelector('.row-replied').hidden)).toBe(true);
    expect(row().getAttribute('aria-label')).toContain('Replied');
    expect(posted.some((m) => m.type === 'mail.replied')).toBe(true);

    row().click();
    expect(await waitFor(() => {
      const badge = root.querySelector('.msg-replied');
      return badge && !badge.hidden;
    }, 4000)).toBe(true);
    expect(root.querySelector('.msg-replied').textContent.trim()).toBe('Replied');
  });

  it('asks again when a later sync delivers the sent folder', async () => {
    mount();
    expect(await waitFor(() => row() !== null)).toBe(true);
    expect(row().querySelector('.row-replied').hidden).toBe(true);

    answered = [NAME];
    syncNotice('sent');
    expect(await waitFor(() => !row().querySelector('.row-replied').hidden)).toBe(true);
  });

  it('syncs the server and shows the replied marker when refreshed', async () => {
    const app = mount();
    expect(await waitFor(() => row() !== null)).toBe(true);
    expect(row().querySelector('.row-replied').hidden).toBe(true);

    answered = [NAME];
    replyTo = (message) => {
      if (message.type === 'mail.sync') return [NAME];
      if (message.type === 'mail.replied') return [];
      return undefined;
    };
    await app.handleCommand('refresh');
    expect(await waitFor(() => posted.some((m) => m.type === 'mail.sync'))).toBe(true);
    expect(await waitFor(() => !row().querySelector('.row-replied').hidden)).toBe(true);
  });
});
