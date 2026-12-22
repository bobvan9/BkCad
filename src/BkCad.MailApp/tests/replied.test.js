import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';

/**
 * A received message gets a "Replied" marker once a reply to it has actually
 * been sent; an untouched message has none, and forwarding it does not count.
 */

const settle = (ms = 400) => new Promise((resolve) => setTimeout(resolve, ms));

const DAY = '2026-09-14';
const NAME = '019965b0-0000-7000-8000-000000000001--UGhvdG8';

const RAW = new TextEncoder().encode([
  'From: Ana Petrova <ana@meridianlabs.example>',
  'To: sample@puter.email',
  'Cc: Bob Chen <bob@meridianlabs.example>',
  'Subject: Photo',
  'Date: Mon, 14 Sep 2026 09:00:00 +0000',
  'Message-ID: <photo-1@meridianlabs.example>',
  '',
  'Hi Bob,',
  '',
].join('\r\n'));

const mailPath = '/sample/.mail';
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
let calls;

const button = (label) => [...root.querySelectorAll('.msg-reply .btn')]
  .find((btn) => btn.textContent.trim() === label);

const mount = async () => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
  calls = [];
  renderApp(root, {
    fs, mailPath, objectsPath, sample: true, account: { username: 'sample@puter.email' },
    onCompose: (prefill, hooks) => calls.push({ prefill, hooks }),
  });
  await settle(500);
};

beforeEach(async () => {
  window.localStorage.clear();
  await mount();
});

afterEach(() => {
  root?.remove();
  document.querySelectorAll('.toast, .menu, .modal-root').forEach((node) => node.remove());
});

describe('replied marker', () => {
  it('is absent until a reply is sent, then shows on the row and in the reader', async () => {
    const row = root.querySelector('.row');
    expect(row.querySelector('.row-replied').hidden).toBe(true);
    expect(row.getAttribute('aria-label')).not.toContain('Replied');

    row.click();
    await settle(500);
    expect(root.querySelector('.msg-replied').hidden).toBe(true);

    button('Reply').click();
    expect(calls).toHaveLength(1);
    expect(calls[0].prefill.kind).toBe('reply');
    expect(calls[0].prefill.repliedId).toBe(NAME);
    expect(calls[0].prefill.inReplyTo).toBe('<photo-1@meridianlabs.example>');

    calls[0].hooks.onReplied(calls[0].prefill.repliedId);

    expect(row.querySelector('.row-replied').hidden).toBe(false);
    expect(row.getAttribute('aria-label')).toContain('Replied');
    expect(row.querySelector('.row-marks .row-replied')).toBe(row.querySelector('.row-replied'));
    expect(row.querySelector('.row-marks .star-btn')).toBeNull();
    expect(row.querySelector('.row-end .star-btn')).toBeNull();
    expect(row.lastElementChild.className).toBe('row-star');
    expect(row.lastElementChild.querySelector('.star-btn')).not.toBeNull();
    const badge = root.querySelector('.msg-replied');
    expect(badge.hidden).toBe(false);
    expect(badge.textContent.trim()).toBe('Replied');
  });

  it('carries the same replied target on Reply all, but not on Forward', async () => {
    root.querySelector('.row').click();
    await settle(500);

    button('Reply all').click();
    expect(calls[0].prefill.kind).toBe('replyAll');
    expect(calls[0].prefill.repliedId).toBe(NAME);
    expect(calls[0].prefill.to).toBe('ana@meridianlabs.example');
    expect(calls[0].prefill.cc).toBe('bob@meridianlabs.example');

    button('Forward').click();
    expect(calls[1].prefill.kind).toBe('forward');
    expect(calls[1].prefill.repliedId).toBeUndefined();
  });

  it('stays unmarked when Reply or Forward is only opened, not sent', async () => {
    const row = root.querySelector('.row');
    row.click();
    await settle(500);

    button('Reply').click();
    button('Forward').click();

    expect(row.querySelector('.row-replied').hidden).toBe(true);
    expect(row.getAttribute('aria-label')).not.toContain('Replied');
    expect(root.querySelector('.msg-replied').hidden).toBe(true);
  });
});
