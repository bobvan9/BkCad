import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';

/**
 * Saving an attachment to the computer through the desktop host's save
 * dialog ("Save as…") and one folder for the whole message ("Save all as…").
 * The host is a stub: what is checked is what it is given and what is said
 * afterwards.
 */

const settle = (ms = 120) => new Promise((resolve) => setTimeout(resolve, ms));
const WITH_FILE = 'Q3 usage report attached';
const WITH_IMAGE = 'Print files, final versions';

let root;

const mount = (extra = {}) => {
  const { fs, mailPath, objectsPath } = createSampleMailbox();
  renderApp(root, {
    fs, mailPath, objectsPath, sample: true, account: { username: 'sample' }, ...extra,
  });
};

const open = async (subject) => {
  if (!root.querySelector('.row')) await settle(400);
  [...root.querySelectorAll('.row')]
    .find((row) => row.querySelector('.row-subject').textContent === subject)
    .click();
  await settle(250);
};

const lastToast = () => [...document.querySelectorAll('.toast')].pop()?.textContent ?? '';
const dialog = () => document.querySelector('.modal-root');

// -- a message carrying two attachments, for the batch save ---------------------

const DAY = '2026-09-14';
const NAME = '019965b0-0000-7000-8000-000000000002--VHdv';
const mailPath = '/sample/.mail';

const twoAttachmentMessage = () => new TextEncoder().encode([
  'From: Reports <reports@example.com>',
  'To: sample@example.com',
  'Subject: Two files',
  'Date: Mon, 14 Sep 2026 09:00:00 +0000',
  'Message-ID: <two-1@example.com>',
  'Content-Type: multipart/mixed; boundary="b1"',
  '',
  '--b1',
  'Content-Type: text/plain; charset=utf-8',
  '',
  'Both files attached.',
  '--b1',
  'Content-Type: text/plain; name="notes.txt"',
  'Content-Disposition: attachment; filename="notes.txt"',
  'Content-Transfer-Encoding: base64',
  '',
  'aGVsbG8=',
  '--b1',
  'Content-Type: application/pdf; name="invoice.pdf"',
  'Content-Disposition: attachment; filename="invoice.pdf"',
  'Content-Transfer-Encoding: base64',
  '',
  'JVBERi0xLjQK',
  '--b1--',
  '',
].join('\r\n'));

const mountTwo = async (extra = {}) => {
  const raw = twoAttachmentMessage();
  const dir = `${mailPath}/objects`;
  const path = `${dir}/${DAY}/${NAME}`;
  const fs = {
    async readdir(at) {
      if (at === dir) return [{ name: DAY, path: `${dir}/${DAY}`, is_dir: true }];
      if (at === `${dir}/${DAY}`) {
        return [{ name: NAME, path, is_dir: false, size: raw.length, modified: 1789376400 }];
      }
      throw new Error(`No such directory: ${at}`);
    },
    async read(at, opts = {}) {
      if (at !== path) throw new Error(`No such file: ${at}`);
      return new Blob([opts.byte_count ? raw.slice(0, opts.byte_count) : raw]);
    },
  };
  renderApp(root, {
    fs, mailPath, objectsPath: `${mailPath}/objects`, sample: true, account: { username: 'sample' },
    onCompose: () => {},
    ...extra,
  });
  await settle(500);
  root.querySelector('.row').click();
  await settle(500);
};

beforeEach(() => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
  URL.createObjectURL = () => 'blob:1';
  URL.revokeObjectURL = () => {};
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.toast, .modal-root').forEach((node) => node.remove());
  delete globalThis.__bkcadMail?.lang;
});

describe('Save as…', () => {
  it('is not offered where the host has no save dialog', async () => {
    mount();
    await open(WITH_FILE);
    expect(root.querySelector('.attachment')).not.toBe(null);
    expect(root.querySelector('.attachment-save-as')).toBe(null);
    expect(root.querySelector('.msg-attachments-saveall')).toBe(null);
    expect(root.querySelector('.msg-attachments-head')).toBe(null);
  });

  it('hands the decoded file and its safe name to the host and says it was saved', async () => {
    const given = [];
    mount({
      saveAttachmentAs: async (blob, name) => {
        given.push({ blob, name });
        return { saved: true, name, dir: 'D:\\Docs' };
      },
    });
    await open(WITH_FILE);
    const save = root.querySelector('.attachment-save-as');
    expect(save).not.toBe(null);
    const chipName = save.parentElement.querySelector('.attachment-name').textContent;
    expect(save.getAttribute('aria-label')).toBe(`Save ${chipName} as…`);
    expect(save.textContent).toBe('Save as…');

    save.click();
    await settle(50);

    expect(given).toHaveLength(1);
    expect(given[0].name).toBe(chipName);
    expect(given[0].blob).toBeInstanceOf(Blob);
    expect(given[0].blob.size).toBeGreaterThan(0);
    expect(lastToast()).toBe(`Saved ${chipName}.`);
  });

  it('says nothing when the save dialog is dismissed', async () => {
    mount({ saveAttachmentAs: async () => ({ cancelled: true }) });
    await open(WITH_FILE);
    root.querySelector('.attachment-save-as').click();
    await settle(50);
    expect(document.querySelectorAll('.toast')).toHaveLength(0);
  });

  it('reports why when the host could not write the file', async () => {
    mount({ saveAttachmentAs: async () => { throw new Error('Access is denied.'); } });
    await open(WITH_FILE);
    root.querySelector('.attachment-save-as').click();
    await settle(50);
    expect(lastToast()).toBe('Could not save q3-usage.csv: Access is denied.');
  });

  it('is offered in the preview of an image beside Download', async () => {
    const given = [];
    mount({
      saveAttachmentAs: async (blob, name) => { given.push(name); return { saved: true, name }; },
    });
    await open(WITH_IMAGE);
    root.querySelector('.attachment').click();
    await settle(50);
    const save = [...dialog().querySelectorAll('.preview-actions .btn')]
      .find((btn) => btn.textContent.includes('Save as'));
    expect(save).toBeTruthy();
    save.click();
    await settle(50);
    expect(given).toEqual(['swatch.png']);
    expect(lastToast()).toBe('Saved swatch.png.');
  });
});

describe('Save all as…', () => {
  it('sends every attachment in one batch and says where they went', async () => {
    const batches = [];
    await mountTwo({
      saveAllAttachmentsAs: async (files) => {
        batches.push(files);
        return { saved: files.length, failed: 0, folder: 'Attachments', error: '' };
      },
    });
    const head = root.querySelector('.msg-attachments-head');
    expect(head).not.toBe(null);
    expect(head.querySelector('.msg-attachments-title').textContent).toBe('2 attachments');
    const button = head.querySelector('.msg-attachments-saveall');
    expect(button.textContent).toBe('Save all as…');

    button.click();
    await settle(50);

    expect(batches).toHaveLength(1);
    expect(batches[0].map((f) => f.name)).toEqual(['notes.txt', 'invoice.pdf']);
    expect(batches[0].every((f) => f.blob instanceof Blob && f.blob.size > 0)).toBe(true);
    expect(lastToast()).toBe('Saved 2 attachments to Attachments.');
    expect(button.disabled).toBe(false);
  });

  it('keeps the button disabled while the batch runs', async () => {
    let release;
    const gate = new Promise((resolve) => { release = resolve; });
    await mountTwo({
      saveAllAttachmentsAs: async (files) => {
        await gate;
        return { saved: files.length, failed: 0, folder: 'Docs' };
      },
    });
    const button = root.querySelector('.msg-attachments-saveall');
    button.click();
    await settle(20);
    expect(button.disabled).toBe(true);
    release();
    await settle(20);
    expect(button.disabled).toBe(false);
    expect(lastToast()).toBe('Saved 2 attachments to Docs.');
  });

  it('says nothing when the folder dialog is dismissed', async () => {
    await mountTwo({ saveAllAttachmentsAs: async () => ({ cancelled: true }) });
    root.querySelector('.msg-attachments-saveall').click();
    await settle(50);
    expect(document.querySelectorAll('.toast')).toHaveLength(0);
  });

  it('reports a partial save without hiding the files that made it', async () => {
    await mountTwo({
      saveAllAttachmentsAs: async () => ({ saved: 1, failed: 1, folder: 'Docs', error: 'Access is denied.' }),
    });
    root.querySelector('.msg-attachments-saveall').click();
    await settle(50);
    expect(lastToast()).toBe('Saved 1 attachment to Docs. 1 attachment could not be saved.');
  });

  it('reports why when none of the files could be saved', async () => {
    await mountTwo({
      saveAllAttachmentsAs: async () => ({ saved: 0, failed: 2, folder: 'Docs', error: 'Access is denied.' }),
    });
    root.querySelector('.msg-attachments-saveall').click();
    await settle(50);
    expect(lastToast()).toBe('Could not save 2 attachments: Access is denied.');
  });

  it('reports a host failure before any file was tried', async () => {
    await mountTwo({
      saveAllAttachmentsAs: async () => { throw new Error('The folder is gone.'); },
    });
    root.querySelector('.msg-attachments-saveall').click();
    await settle(50);
    expect(lastToast()).toBe('Could not save the attachments: The folder is gone.');
  });
});

describe('in Chinese', () => {
  it('labels the save buttons, the count and the toasts in Chinese', async () => {
    globalThis.__bkcadMail = { ...(globalThis.__bkcadMail || {}), lang: 'zh' };
    mount({
      saveAttachmentAs: async (blob, name) => ({ saved: true, name }),
      saveAllAttachmentsAs: async (files) => ({ saved: files.length, failed: 0, folder: '文档' }),
    });
    await open(WITH_FILE);
    const save = root.querySelector('.attachment-save-as');
    expect(save.textContent).toBe('另存为…');
    expect(save.getAttribute('aria-label')).toBe('将 q3-usage.csv 另存为…');
    expect(root.querySelector('.msg-attachments-saveall').textContent).toBe('全部另存为…');
    expect(root.querySelector('.msg-attachments-title').textContent).toBe('1 个附件');

    save.click();
    await settle(50);
    expect(lastToast()).toBe('已保存 q3-usage.csv。');

    root.querySelector('.msg-attachments-saveall').click();
    await settle(50);
    expect(lastToast()).toBe('已将 1 个附件保存到 文档。');
  });
});
