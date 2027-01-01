import { beforeEach, afterEach, describe, expect, it, vi } from 'vitest';
import { IDBFactory } from 'fake-indexeddb';
import { openCompose, closeComposers } from '../src/ui/compose.js';
import { createDraftStore } from '../src/lib/drafts.js';
import { memoryStorage } from '../src/lib/readstate.js';
import {
  splitMessage, parseHeaders, extractHtml, listInlineParts, listAttachments,
} from '../src/lib/mime.js';

const PNG = Uint8Array.from([
  0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2, 3, 4, 5, 6, 7, 8,
]);

const fileOf = (name = 'image.png', type = 'image/png', bytes = PNG) => ({
  name, type, size: bytes.length, arrayBuffer: async () => bytes.slice().buffer,
});

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
const editorOf = (modal) => modal.panel.querySelector('.rte-body');
const attachChips = (modal) => [...modal.panel.querySelectorAll('.compose-attachments .chip')];
const statusOf = (modal) => modal.panel.querySelector('.compose-status');
const drop = (modal, files) => {
  const event = new Event('drop', { bubbles: true, cancelable: true });
  event.dataTransfer = { types: ['Files'], files };
  modal.panel.querySelector('form').dispatchEvent(event);
};
const paste = (modal, files) => {
  const event = new Event('paste', { bubbles: true, cancelable: true });
  event.clipboardData = { files, getData: () => '' };
  editorOf(modal).dispatchEvent(event);
  return event;
};
const submit = (modal) => modal.panel.querySelector('form')
  .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
const rightClick = (modal) => {
  modal.panel.dispatchEvent(new MouseEvent('contextmenu', {
    bubbles: true, cancelable: true, clientX: 100, clientY: 80,
  }));
};
const pick = async (label) => {
  const item = [...document.querySelectorAll('.context-menu .menu-item')]
    .find((node) => node.textContent.trim() === label);
  item.click();
  await flush();
};

let drafts;
let modals;
const ready = (extra = {}) => {
  const modal = openCompose({
    username: 'me', mailPath: '/me/.mail', drafts,
    prefill: { to: 'ana@example.com', subject: 'Screenshot', body: 'See this:' },
    ...extra,
  });
  modals.push(modal);
  return modal;
};

const storedSnapshot = async (id) => drafts.loadAttachments(id);
const inlineSaved = (modal) => vi.waitFor(() => {
  expect(modal.panel.querySelector('.compose-save-state').textContent).not.toContain('Saving');
});

let posted;
let onHostMessage;
let replyTo;
const fakeWebview = {
  addEventListener(type, handler) { if (type === 'message') onHostMessage = handler; },
  postMessage(message) {
    posted.push(message);
    if (message.id == null) return;
    const answer = replyTo?.(message);
    if (!answer) return;
    onHostMessage?.({
      data: answer.ok === false
        ? { id: message.id, ok: false, error: answer.error || 'failed', code: answer.code }
        : { id: message.id, ok: true, result: answer.result },
    });
  },
};
const toBase64 = (bytes) => {
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000) {
    text += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
  }
  return btoa(text);
};
const serveClipboard = (reading, files = {}) => {
  replyTo = (message) => {
    if (message.type === 'clipboard.read') return { result: reading };
    if (message.type === 'clipboard.file-read') {
      const file = files[message.file];
      if (!file) return { ok: false, error: 'gone', code: 'not_found' };
      const slice = file.bytes.subarray(message.offset, message.offset + message.count);
      return { result: { data: slice.length ? toBase64(slice) : '' } };
    }
    if (message.type === 'clipboard.file-done') return { result: true };
    return undefined;
  };
};

beforeEach(() => {
  modals = [];
  posted = [];
  replyTo = () => undefined;
  vi.stubGlobal('indexedDB', new IDBFactory());
  vi.stubGlobal('puter', {
    ui: {}, APIOrigin: 'https://api.example', authToken: 'test', fs: { write: async () => {} },
  });
  vi.stubGlobal('fetch', vi.fn(async () => ({ ok: true, json: async () => ({}) })));
  vi.stubGlobal('chrome', { webview: fakeWebview });
  drafts = createDraftStore('me', memoryStorage());
});

afterEach(() => {
  modals.forEach((modal) => modal.close(true));
  document.querySelectorAll('.modal-root, .toast, .menu, .context-menu').forEach((node) => node.remove());
  vi.unstubAllGlobals();
});

describe('pasting a screenshot inline', () => {
  it('inserts the image in the body, not the attachment box, and saves its bytes with the draft', async () => {
    const modal = ready();
    const event = paste(modal, [fileOf()]);
    expect(event.defaultPrevented).toBe(true);

    const editor = editorOf(modal);
    await vi.waitFor(() => expect(editor.querySelectorAll('img')).toHaveLength(1));
    const img = editor.querySelector('img');
    const cid = img.getAttribute('data-inline-id');
    expect(cid).toMatch(/^[A-Za-z0-9._@+-]+$/);
    expect(img.getAttribute('src')).toMatch(/^(blob:|data:image\/png;base64,)/);
    expect(img.getAttribute('alt')).toBe('image.png');
    expect(editor.classList.contains('is-empty')).toBe(false);
    expect(attachChips(modal)).toHaveLength(0);
    expect(modal.panel.querySelector('.compose-attachments').hidden).toBe(true);
    expect(statusOf(modal).textContent).toBe('');

    await inlineSaved(modal);
    const [draft] = drafts.list();
    expect(draft.inlineImages).toBe(1);
    expect(draft.attachments).toBe(0);
    expect(draft.html).toContain(`<img src="cid:${cid}" alt="image.png" style="max-width: 100%; height: auto">`);
    expect(draft.body).toContain('[image.png]');
    const snapshot = await storedSnapshot(draft.id);
    expect(snapshot).toHaveLength(1);
    expect(snapshot[0]).toMatchObject({ filename: 'image.png', type: 'image/png', inline: true, cid });
    expect([...snapshot[0].bytes]).toEqual([...PNG]);
    modal.close(true);
  });

  it('puts the image where the caret was in the writer\'s text', async () => {
    const modal = ready({ prefill: { to: 'ana@example.com', subject: 'Screenshot', body: 'Hello world' } });
    const editor = editorOf(modal);
    const text = editor.querySelector('div').firstChild;
    const range = document.createRange();
    range.setStart(text, 5);
    range.collapse(true);
    const selection = document.getSelection();
    selection.removeAllRanges();
    selection.addRange(range);

    paste(modal, [fileOf()]);
    await vi.waitFor(() => expect(editor.querySelectorAll('img')).toHaveLength(1));
    const block = editor.querySelector('div');
    expect(block.textContent).toBe('Hello world');
    expect(block.querySelector('img')).not.toBeNull();
    expect(block.querySelector('img').previousSibling?.textContent).toBe('Hello');
    modal.close(true);
  });

  it('restores the local preview when the draft is reopened, and sends it as a related part', async () => {
    const modal = ready();
    paste(modal, [fileOf()]);
    await vi.waitFor(() => expect(editorOf(modal).querySelectorAll('img')).toHaveLength(1));
    const cid = editorOf(modal).querySelector('img').getAttribute('data-inline-id');
    await inlineSaved(modal);
    modal.close(true);

    const [saved] = drafts.list();
    const reopened = ready({ draft: saved, prefill: null });
    const editor = editorOf(reopened);
    await vi.waitFor(() => {
      const img = editor.querySelector('img');
      expect(img).not.toBeNull();
      expect(img.getAttribute('src')).toMatch(/^(blob:|data:image\/png;base64,)/);
      expect(img.getAttribute('data-inline-id')).toBe(cid);
    });
    await vi.waitFor(() => expect(reopened.panel.querySelector('.compose-note')).toBeNull());
    expect(attachChips(reopened)).toHaveLength(0);

    submit(reopened);
    await vi.waitFor(() => expect(fetch).toHaveBeenCalledOnce());
    const body = fetch.mock.calls[0][1].body;
    const { head, body: mimeBody } = splitMessage(body);
    const headers = parseHeaders(head);
    expect(headers.get('content-type')).toMatch(/^multipart\/related; type="multipart\/alternative"; boundary="/);
    const parts = listInlineParts(mimeBody, headers);
    expect(parts).toHaveLength(1);
    expect(parts[0]).toMatchObject({ cid, type: 'image/png', filename: 'image.png' });
    expect([...parts[0].bytes()]).toEqual([...PNG]);
    expect(listAttachments(mimeBody, headers)).toEqual([]);
    expect(mimeBody).toContain('Content-Disposition: inline; filename="image.png"');
    await vi.waitFor(() => expect(drafts.count).toBe(0));
    await vi.waitFor(() => expect(reopened.panel.isConnected).toBe(false));
  });

  it('keeps the snapshot on reopen so a restored image can be sent without a missing-image warning', async () => {
    const modal = ready();
    paste(modal, [fileOf()]);
    await vi.waitFor(() => expect(editorOf(modal).querySelectorAll('img')).toHaveLength(1));
    await inlineSaved(modal);
    const [saved] = drafts.list();
    modal.close(true);

    const reopened = ready({ draft: saved, prefill: null });
    await vi.waitFor(() => {
      const img = editorOf(reopened).querySelector('img');
      expect(img?.getAttribute('src')).toMatch(/^(blob:|data:image\/png;base64,)/);
    });
    submit(reopened);
    await vi.waitFor(() => expect(fetch).toHaveBeenCalledOnce());
  });

  it('pastes a copied image from the desktop clipboard into the body', async () => {
    serveClipboard({
      kind: 'files',
      files: [{ id: 'f-image', name: 'image.png', type: 'image/png', size: PNG.length }],
    }, { 'f-image': { bytes: PNG } });
    const modal = ready();
    rightClick(modal);
    await pick('Paste');
    await vi.waitFor(() => expect(editorOf(modal).querySelectorAll('img')).toHaveLength(1));
    expect(attachChips(modal)).toHaveLength(0);
    expect(modal.panel.querySelector('.compose-attachments').hidden).toBe(true);
    expect(editorOf(modal).querySelector('img').getAttribute('alt')).toBe('image.png');
    expect(posted.some((message) => message.type === 'clipboard.file-done' && message.file === 'f-image')).toBe(true);
    modal.close(true);
  });

  it('keeps ordinary pasted and dropped files as attachments', async () => {
    const modal = ready();
    paste(modal, [fileOf('report.pdf', 'application/pdf', Uint8Array.of(1, 2, 3))]);
    await vi.waitFor(() => expect(attachChips(modal)).toHaveLength(1));
    expect(attachChips(modal)[0].textContent).toContain('report.pdf');
    expect(editorOf(modal).querySelector('img')).toBeNull();

    drop(modal, [fileOf('photo.png', 'image/png')]);
    await vi.waitFor(() => expect(attachChips(modal)).toHaveLength(2));
    expect(attachChips(modal)[1].textContent).toContain('photo.png');
    expect(editorOf(modal).querySelector('img')).toBeNull();
    modal.close(true);
  });

  it('still treats a copied non-image file from the desktop clipboard as an attachment', async () => {
    const pdf = Uint8Array.of(4, 5, 6);
    serveClipboard({
      kind: 'files',
      files: [{ id: 'f-pdf', name: 'report.pdf', type: 'application/pdf', size: pdf.length }],
    }, { 'f-pdf': { bytes: pdf } });
    const modal = ready();
    rightClick(modal);
    await pick('Paste');
    await vi.waitFor(() => expect(attachChips(modal)).toHaveLength(1));
    expect(attachChips(modal)[0].textContent).toContain('report.pdf');
    expect(editorOf(modal).querySelector('img')).toBeNull();
    modal.close(true);
  });
  it('brings a copied worksheet in with the pictures its cells hold', async () => {
    const sheet = Uint8Array.from([0x89, 0x50, 0x4e, 0x47, 1, 2, 3, 4]);
    serveClipboard({
      kind: 'html',
      html: '<table border="0"><tr><td bgcolor="#C6EFCE"><img src="bkcad-clip:p1" width="80" height="20"></td>'
        + '<td>BK58-PC</td></tr></table>',
      text: 'BK58-PC',
      images: [{ id: 'p1', name: 'clip_image001.png', type: 'image/png', size: sheet.length }],
    }, { p1: { bytes: sheet } });
    const modal = ready();
    rightClick(modal);
    await pick('Paste');
    await vi.waitFor(() => expect(editorOf(modal).querySelectorAll('img')).toHaveLength(1));
    const markup = editorOf(modal).innerHTML;
    // A picture in the message, not a link into a temporary folder.
    expect(editorOf(modal).querySelector('img').getAttribute('data-inline-id')).toContain('@');
    expect(markup).not.toContain('bkcad-clip:');
    expect(markup).not.toContain('file:');
    expect(editorOf(modal).querySelector('table')).not.toBeNull();
    expect(attachChips(modal)).toHaveLength(0);
    modal.close(true);
  });

  it('pastes the whole copied selection as one picture when asked to', async () => {
    const shot = Uint8Array.from([0x89, 0x50, 0x4e, 0x47, 9, 9, 9, 9]);
    serveClipboard({
      kind: 'html',
      html: '<table><tr><td>BK58-PC</td></tr></table>',
      text: 'BK58-PC',
      image: { id: 'shot', name: 'image.png', type: 'image/png', size: shot.length },
    }, { shot: { bytes: shot } });
    const modal = ready();
    rightClick(modal);
    await pick('Paste as picture');
    await vi.waitFor(() => expect(editorOf(modal).querySelectorAll('img')).toHaveLength(1));
    expect(editorOf(modal).querySelector('table')).toBeNull();
    modal.close(true);
  });

  it('hands a Ctrl+V carrying local files to the desktop, which can read them', async () => {
    const sheet = Uint8Array.from([0x89, 0x50, 0x4e, 0x47, 5, 5, 5, 5]);
    serveClipboard({
      kind: 'html',
      html: '<table><tr><td><img src="bkcad-clip:p2"></td></tr></table>',
      text: '',
      images: [{ id: 'p2', name: 'clip_image002.png', type: 'image/png', size: sheet.length }],
    }, { p2: { bytes: sheet } });
    const modal = ready();
    // Office's own copy: the markup points at a temporary file the page may
    // not open, so it cannot be pasted from the event as it stands.
    const local = '<table><tr><td><img src="file:///C:/Users/me/AppData/Local/Temp/'
      + 'msohtmlclip1/01/clip_image002.png"></td></tr></table>';
    const event = new Event('paste', { bubbles: true, cancelable: true });
    event.clipboardData = { files: [], getData: (type) => (type === 'text/html' ? local : '') };
    editorOf(modal).dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
    await vi.waitFor(() => expect(editorOf(modal).querySelectorAll('img')).toHaveLength(1));
    expect(editorOf(modal).innerHTML).not.toContain('file:');
    modal.close(true);
  });
});

describe('clearing and inline images', () => {
  it('Clear body removes the inline image and leaves attachments', async () => {
    const modal = ready();
    paste(modal, [fileOf()]);
    await vi.waitFor(() => expect(editorOf(modal).querySelectorAll('img')).toHaveLength(1));
    drop(modal, [fileOf('report.pdf', 'application/pdf', Uint8Array.of(1, 2, 3))]);
    await vi.waitFor(() => expect(attachChips(modal)).toHaveLength(1));

    rightClick(modal);
    await pick('Clear body');
    expect(editorOf(modal).querySelector('img')).toBeNull();
    expect(editorOf(modal).textContent).toBe('');
    expect(editorOf(modal).classList.contains('is-empty')).toBe(true);
    expect(attachChips(modal)).toHaveLength(1);
    modal.close(true);
  });

  it('Clear attachments removes files only, keeping the inline picture in the body', async () => {
    const modal = ready();
    paste(modal, [fileOf()]);
    await vi.waitFor(() => expect(editorOf(modal).querySelectorAll('img')).toHaveLength(1));
    drop(modal, [fileOf('report.pdf', 'application/pdf', Uint8Array.of(1, 2, 3))]);
    await vi.waitFor(() => expect(attachChips(modal)).toHaveLength(1));

    rightClick(modal);
    await pick('Clear attachments');
    expect(attachChips(modal)).toHaveLength(0);
    expect(modal.panel.querySelector('.compose-attachments').hidden).toBe(true);
    expect(editorOf(modal).querySelectorAll('img')).toHaveLength(1);
    expect(editorOf(modal).textContent).toContain('See this:');
    modal.close(true);
  });

  it('keeps a restoring inline image when Clear attachments cancels only the files', async () => {
    let finishLoad;
    const snapshots = [];
    const base = createDraftStore('me', memoryStorage());
    const draft = {
      id: 'draft-inline', updated: 1_700_000_000_000, attachments: 1, inlineImages: 1,
      domain: 'puter.email', to: 'ana@example.com', cc: '', subject: 'Screenshot',
      body: 'See this:[image.png]',
      html: '<div>See this:<img src="cid:shot@puter.email" alt="image.png"></div>',
      inReplyTo: '', references: '', repliedId: '',
    };
    base.save(draft);
    await base.saveAttachments(draft.id, [
      { filename: 'report.pdf', type: 'application/pdf', bytes: Uint8Array.of(1, 2, 3) },
      { filename: 'image.png', type: 'image/png', bytes: PNG, inline: true, cid: 'shot@puter.email' },
    ]);
    const custom = {
      ...base,
      loadAttachments: () => new Promise((resolve) => { finishLoad = resolve; }),
      saveAttachments: (id, files) => { snapshots.push([id, files]); return base.saveAttachments(id, files); },
    };
    const modal = ready({ drafts: custom, draft });
    await vi.waitFor(() => expect(finishLoad).toBeTypeOf('function'));
    expect(modal.panel.querySelector('.compose-note')).not.toBeNull();

    rightClick(modal);
    await pick('Clear attachments');
    finishLoad(await base.loadAttachments(draft.id));
    await vi.waitFor(() => expect(modal.panel.querySelector('.compose-note')).toBeNull());
    await vi.waitFor(() => {
      const img = editorOf(modal).querySelector('img');
      expect(img?.getAttribute('src')).toMatch(/^(blob:|data:image\/png;base64,)/);
    });
    expect(attachChips(modal)).toHaveLength(0);
    expect(editorOf(modal).textContent).toContain('See this:');
    await vi.waitFor(() => {
      const latest = snapshots.at(-1);
      expect(latest?.[1]).toHaveLength(1);
      expect(latest[1][0]).toMatchObject({ inline: true, cid: 'shot@puter.email' });
    });
    modal.close(true);
  });
});

describe('editing inline images', () => {
  it('brings an inline image back with working bytes when Undo restores it after a delete', async () => {
    const modal = ready();
    paste(modal, [fileOf()]);
    const editor = editorOf(modal);
    await vi.waitFor(() => expect(editor.querySelectorAll('img')).toHaveLength(1));
    const cid = editor.querySelector('img').getAttribute('data-inline-id');
    await inlineSaved(modal);
    const [saved] = drafts.list();

    editor.querySelector('img').remove();
    editor.dispatchEvent(new Event('input', { bubbles: true }));
    await vi.waitFor(async () => expect(await storedSnapshot(saved.id)).toHaveLength(0));

    const undone = document.createElement('img');
    undone.setAttribute('src', 'blob:http://localhost/revoked');
    undone.setAttribute('data-inline-id', cid);
    undone.setAttribute('alt', 'image.png');
    editor.querySelector('div').append(undone);
    editor.dispatchEvent(new Event('input', { bubbles: true }));

    await vi.waitFor(() => {
      const restored = editor.querySelector('img');
      expect(restored?.getAttribute('src')).toMatch(/^(blob:|data:image\/png;base64,)/);
      expect(restored?.getAttribute('data-inline-id')).toBe(cid);
    });
    await vi.waitFor(async () => {
      const snapshot = await storedSnapshot(saved.id);
      expect(snapshot).toHaveLength(1);
      expect(snapshot[0]).toMatchObject({ inline: true, cid, filename: 'image.png' });
      expect([...snapshot[0].bytes]).toEqual([...PNG]);
    });
    modal.close(true);
  });

  it('stops warning once a broken image is deleted from the body', async () => {
    const modal = ready({
      prefill: null,
      draft: {
        id: 'draft-broken-delete', updated: 1_700_000_000_000, attachments: 0, inlineImages: 1,
        domain: 'puter.email', to: 'ana@example.com', cc: '', subject: 'Screenshot',
        body: 'See this:[image.png]',
        html: '<div>See this:<img src="cid:gone@puter.email" alt="image.png"></div>',
        inReplyTo: '', references: '', repliedId: '',
      },
    });
    await vi.waitFor(() => {
      const note = modal.panel.querySelector('.compose-note');
      expect(note?.hidden).toBe(false);
      expect(note?.textContent).toContain('image was not saved with this draft');
    });
    editorOf(modal).querySelector('img').remove();
    editorOf(modal).dispatchEvent(new Event('input', { bubbles: true }));
    await vi.waitFor(() => expect(modal.panel.querySelector('.compose-note')).toBeNull());

    submit(modal);
    await vi.waitFor(() => expect(fetch).toHaveBeenCalledOnce());
    expect(statusOf(modal).textContent).not.toContain('missing images');
  });
});

describe('missing inline images and undo send', () => {
  it('warns about a draft image whose bytes are gone, and asks for a second send', async () => {
    const modal = ready({
      prefill: null,
      draft: {
        id: 'draft-missing', updated: 1_700_000_000_000, attachments: 0, inlineImages: 1,
        domain: 'puter.email', to: 'ana@example.com', cc: '', subject: 'Screenshot',
        body: 'See this:[image.png]',
        html: '<div>See this:<img src="cid:gone@puter.email" alt="image.png"></div>',
        inReplyTo: '', references: '', repliedId: '',
      },
    });
    await vi.waitFor(() => {
      const note = modal.panel.querySelector('.compose-note');
      expect(note?.hidden).toBe(false);
      expect(note?.textContent).toContain('image was not saved with this draft');
    });
    submit(modal);
    expect(fetch).not.toHaveBeenCalled();
    expect(statusOf(modal).textContent).toContain('This draft has missing images.');
    submit(modal);
    await vi.waitFor(() => expect(fetch).toHaveBeenCalledOnce());
  });

  it('Undo Send brings inline images back with local previews and no loss note', async () => {
    const modal = ready({ undoSend: 5, prefill: { to: 'ana@example.com', subject: 'Screenshot' } });
    paste(modal, [fileOf()]);
    await vi.waitFor(() => expect(editorOf(modal).querySelectorAll('img')).toHaveLength(1));
    await inlineSaved(modal);
    submit(modal);
    await flush();
    expect(document.querySelector('.modal-root')).toBeNull();
    expect(fetch).not.toHaveBeenCalled();

    [...document.querySelectorAll('.toast-action')].pop().click();
    await flush();
    const reopened = document.querySelector('.modal-root');
    expect(reopened).not.toBeNull();
    const editor = reopened.querySelector('.rte-body');
    await vi.waitFor(() => {
      const img = editor.querySelector('img');
      expect(img).not.toBeNull();
      expect(img.getAttribute('src')).toMatch(/^(blob:|data:image\/png;base64,)/);
    });
    expect(reopened.querySelector('.compose-note')).toBeNull();
    expect(reopened.querySelector('.compose-attachments').hidden).toBe(true);
    const [restored] = drafts.list();
    const snapshot = await storedSnapshot(restored.id);
    expect(snapshot).toHaveLength(1);
    expect(snapshot[0]).toMatchObject({ inline: true, filename: 'image.png' });
    expect([...snapshot[0].bytes]).toEqual([...PNG]);
    closeComposers();
  });
});

describe('replying to an HTML message with inline images', () => {
  const CID = '_Foxmail.1@b3baf688-99eb-9ba7-d3ad-2c3e7d64d568';
  const replyPrefill = () => ({
    kind: 'reply',
    to: 'letty@boke3d.example',
    subject: 'Re: Drawing complaint',
    html: `<div>On Tuesday, Letty wrote:</div><blockquote><div>Hi Bob</div><div><img src="cid:${CID}" style="max-width: 100%; height: auto"></div><div>THX</div></blockquote>`,
    inlineImages: [{
      cid: CID, filename: 'drawing.png', type: 'image/png', bytes: PNG, read: async () => PNG,
    }],
  });

  it('shows the original image in the quote and sends it as a related part', async () => {
    const modal = ready({ prefill: replyPrefill() });
    const editor = editorOf(modal);
    const quote = editor.querySelector('blockquote');
    expect(quote).not.toBeNull();
    expect(quote.textContent).toContain('Hi Bob');
    expect(quote.textContent).toContain('THX');
    expect(editor.querySelector('hr')).not.toBeNull();
    const img = quote.querySelector('img');
    expect(img).not.toBeNull();
    expect(img.getAttribute('data-inline-id')).toBe(CID);
    expect(img.getAttribute('src')).toMatch(/^(blob:|data:image\/png;base64,)/);
    expect(modal.panel.querySelector('.compose-note')).toBeNull();
    expect(attachChips(modal)).toHaveLength(0);

    submit(modal);
    await vi.waitFor(() => expect(fetch).toHaveBeenCalledOnce());
    const body = fetch.mock.calls[0][1].body;
    const { head, body: mimeBody } = splitMessage(body);
    const headers = parseHeaders(head);
    expect(headers.get('content-type'))
      .toMatch(/^multipart\/related; type="multipart\/alternative"; boundary="/);
    const parts = listInlineParts(mimeBody, headers);
    expect(parts).toHaveLength(1);
    expect(parts[0]).toMatchObject({ cid: CID, type: 'image/png', filename: 'drawing.png' });
    expect([...parts[0].bytes()]).toEqual([...PNG]);
    expect(listAttachments(mimeBody, headers)).toEqual([]);
    const htmlPart = extractHtml(mimeBody, headers);
    expect(htmlPart).toContain(`cid:${CID}`);
    expect(htmlPart).toContain('Hi Bob');
    expect(htmlPart).toContain('Letty wrote:');
    await vi.waitFor(() => expect(modal.panel.isConnected).toBe(false));
  });

  it('places the signature between the writing area and the HTML quote', () => {
    const modal = ready({ prefill: replyPrefill(), signature: 'Ana' });
    const editor = editorOf(modal);
    const lines = [...editor.querySelectorAll(':scope > div')].map((node) => node.textContent);
    expect(lines).toEqual(['', '', '-- ', 'Ana', '', 'On Tuesday, Letty wrote:']);
    const quote = editor.querySelector('blockquote');
    expect(quote.textContent).toContain('Hi Bob');
    expect(quote.querySelector('img')?.getAttribute('data-inline-id')).toBe(CID);
    modal.close(true);
  });

  it('sends an HTML quote with no formatting marks as HTML, not just text', async () => {
    const modal = ready({
      prefill: {
        kind: 'reply',
        to: 'letty@boke3d.example',
        subject: 'Re: Plain HTML',
        html: '<div>On Tuesday, Letty wrote:</div><blockquote><div>Hi Bob</div></blockquote>',
        inlineImages: [],
      },
    });
    submit(modal);
    await vi.waitFor(() => expect(fetch).toHaveBeenCalledOnce());
    const body = fetch.mock.calls[0][1].body;
    const { head, body: mimeBody } = splitMessage(body);
    const headers = parseHeaders(head);
    expect(headers.get('content-type')).toMatch(/^multipart\/alternative; boundary="/);
    const html = extractHtml(mimeBody, headers);
    expect(html).toContain('<blockquote>');
    expect(html).toContain('Hi Bob');
    expect(html).toContain('Letty wrote:');
    await vi.waitFor(() => expect(modal.panel.isConnected).toBe(false));
  });

  it('keeps an HTML forward in HTML through a saved and reopened draft', async () => {
    const modal = ready({
      prefill: {
        kind: 'forward',
        to: '',
        subject: 'Fwd: Plain HTML',
        html: '<div>---------- Forwarded message ----------</div><div>From: Letty</div>'
          + '<blockquote><div>Hi Bob</div></blockquote>',
        inlineImages: [],
      },
    });
    const editor = editorOf(modal);
    expect(editor.textContent).toContain('---------- Forwarded message ----------');
    expect(editor.querySelector('blockquote').textContent).toBe('Hi Bob');
    editor.firstChild.textContent = 'FYI';
    editor.dispatchEvent(new Event('input', { bubbles: true }));
    await vi.waitFor(() => expect(drafts.count).toBe(1));
    modal.close(true);

    const reopened = openCompose({
      username: 'me', mailPath: '/me/.mail', drafts, draft: drafts.list()[0],
    });
    modals.push(reopened);
    expect(editorOf(reopened).textContent).toContain('---------- Forwarded message ----------');
    const to = reopened.panel.querySelector('#compose-to');
    to.value = 'ana@example.com';
    to.dispatchEvent(new Event('input'));
    to.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
    submit(reopened);
    await vi.waitFor(() => expect(fetch).toHaveBeenCalledOnce());
    const body = fetch.mock.calls[0][1].body;
    const { head, body: mimeBody } = splitMessage(body);
    const headers = parseHeaders(head);
    expect(headers.get('content-type')).toMatch(/^multipart\/alternative; boundary="/);
    const html = extractHtml(mimeBody, headers);
    expect(html).toContain('FYI');
    expect(html).toContain('---------- Forwarded message ----------');
    expect(html).toContain('Hi Bob');
    await vi.waitFor(() => expect(reopened.panel.isConnected).toBe(false));
  });

  it('sends a plain-looking message with an HTML part too', async () => {
    const modal = ready({
      prefill: { to: 'ana@example.com', subject: 'Hello', body: 'Just checking in.' },
    });
    submit(modal);
    await vi.waitFor(() => expect(fetch).toHaveBeenCalledOnce());
    const body = fetch.mock.calls[0][1].body;
    const { head, body: mimeBody } = splitMessage(body);
    const headers = parseHeaders(head);
    expect(headers.get('content-type')).toMatch(/^multipart\/alternative; boundary="/);
    const html = extractHtml(mimeBody, headers);
    expect(html).toContain('Just checking in.');
    await vi.waitFor(() => expect(modal.panel.isConnected).toBe(false));
  });
});

describe('subject from a dropped attachment', () => {
  const pdf = (name) => ({
    name, type: 'application/pdf', size: 4, arrayBuffer: async () => new Uint8Array([1, 2, 3, 4]).buffer,
  });

  it('fills an empty subject from the first dropped file name without its extension', () => {
    const modal = ready({ prefill: null });
    drop(modal, [pdf('报价单 2026.pdf'), pdf('notes.docx')]);
    expect(modal.panel.querySelector('#compose-subject').value).toBe('报价单 2026');
    modal.close(true);
  });

  it('keeps a subject that already has text', () => {
    const modal = ready({ prefill: { to: 'ana@example.com', subject: 'Quarterly report' } });
    drop(modal, [pdf('other.pdf')]);
    expect(modal.panel.querySelector('#compose-subject').value).toBe('Quarterly report');
    modal.close(true);
  });
});
