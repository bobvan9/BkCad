import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { openCompose } from '../src/ui/compose.js';

/**
 * The compose dialog's right-click menu: Paste (clipboard text into the
 * message, copied files as attachments), Clear body (the message text only),
 * Clear attachments (the files only) and Save as draft. The clipboard comes
 * from the desktop host over the bridge, stubbed here the way the host
 * answers it.
 */

const draftStore = () => {
  const held = new Map();
  return {
    list: () => [...held.values()],
    get: (id) => held.get(id) ?? null,
    get count() { return held.size; },
    save(draft) {
      held.set(draft.id, draft);
      return true;
    },
    remove(id) {
      return held.delete(id);
    },
  };
};

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));

const CHUNK = 256 * 1024;

const toBase64 = (bytes) => {
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000) {
    text += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
  }
  return btoa(text);
};

let posted;
let onHostMessage;
let replyTo;

// One webview object for the whole file: the host bridge binds its message
// listener once, so the handler has to survive between tests.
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

const serveClipboard = (reading, files = {}) => {
  replyTo = (message) => {
    if (message.type === 'clipboard.read') return { result: reading };
    if (message.type === 'clipboard.file-read') {
      const file = files[message.file];
      if (!file) {
        return { ok: false, error: 'The clipboard item is no longer available.', code: 'not_found' };
      }
      const slice = file.bytes.subarray(message.offset, message.offset + message.count);
      return { result: { data: slice.length ? toBase64(slice) : '' } };
    }
    if (message.type === 'clipboard.file-done') return { result: true };
    return undefined;
  };
};

const open = (options = {}) => openCompose({
  username: 'me', mailPath: '/me/.mail', prefill: null, drafts: draftStore(), ...options,
});

const editorOf = (modal) => modal.panel.querySelector('.rte-body');
const bodyText = (modal) => editorOf(modal).textContent;
const chipsOf = (modal, field) => [...modal.panel
  .querySelectorAll(`#compose-${field}`)[0].parentElement
  .querySelectorAll('.recipient-chip .chip-name')].map((node) => node.textContent);
const attachChips = (modal) => [...modal.panel.querySelectorAll('.compose-attachments .chip')];
const menuItems = () => [...document.querySelectorAll('.context-menu .menu-item')];
const item = (label) => menuItems().find((node) => node.textContent.trim() === label);
const statusOf = (modal) => modal.panel.querySelector('.compose-status');
const toasts = () => [...document.querySelectorAll('.toast')].map((node) => node.textContent);

const rightClick = (modal) => {
  const event = new MouseEvent('contextmenu', {
    bubbles: true, cancelable: true, clientX: 120, clientY: 90,
  });
  modal.panel.dispatchEvent(event);
  return event;
};

const pick = async (label) => {
  item(label).click();
  await flush();
};

const drop = (modal, files) => {
  const event = new Event('drop', { bubbles: true, cancelable: true });
  event.dataTransfer = { types: ['Files'], files };
  modal.panel.querySelector('.compose-form').dispatchEvent(event);
};

const A_DRAFT = {
  id: 'draft-1',
  updated: 1_700_000_000_000,
  attachments: 1,
  domain: 'puter.email',
  to: 'ana@example.com',
  cc: '',
  subject: 'With a file',
  body: 'see attached',
  html: '<div>see attached</div>',
  inReplyTo: '',
  references: '',
  repliedId: '',
};

beforeEach(() => {
  globalThis.puter = { ui: {}, fs: {}, APIOrigin: 'https://api.example', authToken: 't' };
  globalThis.chrome = { webview: fakeWebview };
  posted = [];
  replyTo = () => undefined;
});

afterEach(() => {
  document.querySelectorAll('.modal-root, .menu, .toast, .compose-dock').forEach((node) => node.remove());
  document.getElementById('app')?.remove();
  delete globalThis.chrome;
  delete globalThis.puter;
  window.localStorage.clear();
});

describe('the compose context menu', () => {
  it('opens beside the pointer inside the dialog with Paste, Paste as picture, Clear body, Clear attachments and Save as draft', () => {
    const modal = open();
    const event = rightClick(modal);
    expect(event.defaultPrevented).toBe(true);
    const root = modal.panel.closest('.modal-root');
    const menu = root.querySelector('.context-menu');
    expect(menu).not.toBeNull();
    expect(menu.getAttribute('role')).toBe('menu');
    expect(menu.getAttribute('aria-label')).toBe('Compose');
    expect(menu.style.left).toBe('120px');
    expect(menu.style.top).toBe('90px');
    expect(menuItems().map((node) => node.textContent.trim()))
      .toEqual(['Paste', 'Paste as picture', 'Clear body', 'Clear attachments', 'Save as draft']);
    expect(document.activeElement).toBe(menuItems()[0]);
    modal.close(true);
  });

  it('closes on Escape without closing the dialog, and gives focus back', () => {
    const modal = open();
    const subject = modal.panel.querySelector('#compose-subject');
    subject.focus();
    rightClick(modal);
    expect(document.activeElement).toBe(menuItems()[0]);
    const escape = new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true });
    document.activeElement.dispatchEvent(escape);
    expect(escape.defaultPrevented).toBe(true);
    expect(document.querySelector('.context-menu')).toBeNull();
    expect(modal.panel.isConnected).toBe(true);
    expect(document.activeElement).toBe(subject);
    modal.close(true);
  });

  it('goes with the dialog when the dialog is closed', () => {
    const modal = open();
    rightClick(modal);
    expect(document.querySelector('.context-menu')).not.toBeNull();
    modal.close(true);
    expect(document.querySelector('.context-menu')).toBeNull();
  });
});

describe('Paste', () => {
  it('puts copied text into the message body', async () => {
    serveClipboard({ kind: 'text', text: 'Hello from the clipboard' });
    const drafts = draftStore();
    const modal = open({ drafts });
    rightClick(modal);
    await pick('Paste');
    expect(bodyText(modal)).toContain('Hello from the clipboard');
    expect(statusOf(modal).textContent).toBe('');
    modal.close();
    const [saved] = drafts.list();
    expect(saved.body).toContain('Hello from the clipboard');
    expect(toasts()).toContain('Draft saved.');
  });

  it('writes at the end of the writer\'s own text, above the signature', async () => {
    serveClipboard({ kind: 'text', text: 'Pasted line' });
    const drafts = draftStore();
    const modal = open({ drafts, signature: 'Bob' });
    expect(bodyText(modal)).toContain('--');
    rightClick(modal);
    await pick('Paste');
    modal.close();
    const [saved] = drafts.list();
    const pasted = saved.body.indexOf('Pasted line');
    const separator = saved.body.indexOf('--');
    const signature = saved.body.indexOf('Bob');
    expect(pasted).toBeGreaterThan(-1);
    expect(separator).toBeGreaterThan(pasted);
    expect(signature).toBeGreaterThan(separator);
  });

  it('attaches copied files, reading their bytes lazily in chunks and releasing them', async () => {
    const big = new Uint8Array(300 * 1024);
    for (let i = 0; i < big.length; i++) big[i] = i % 253;
    const note = new TextEncoder().encode('hello');
    serveClipboard({
      kind: 'files',
      files: [
        { id: 'f-big', name: 'report.pdf', size: big.length },
        { id: 'f-note', name: 'notes.txt', size: note.length },
      ],
    }, { 'f-big': { bytes: big }, 'f-note': { bytes: note } });

    const drafts = draftStore();
    const modal = open({ drafts });
    rightClick(modal);
    await pick('Paste');
    await flush();

    const chips = attachChips(modal);
    expect(chips.map((chip) => chip.querySelector('.chip-name').textContent))
      .toEqual(['report.pdf', 'notes.txt']);
    expect(chips[0].textContent).toContain('300 KB');
    expect(chips[1].textContent).toContain('5 B');
    expect(modal.panel.querySelector('.attach-total').textContent).toBe('2 attachments · 300 KB');
    expect(modal.panel.querySelector('.compose-attachments').hidden).toBe(false);

    const reads = posted.filter((message) => message.type === 'clipboard.file-read');
    expect(reads.filter((message) => message.file === 'f-big').map((message) => [message.offset, message.count]))
      .toEqual([[0, CHUNK], [CHUNK, 300 * 1024 - CHUNK]]);
    expect(reads.filter((message) => message.file === 'f-note').map((message) => [message.offset, message.count]))
      .toEqual([[0, 5]]);
    expect(posted.filter((message) => message.type === 'clipboard.file-done').map((message) => message.file).sort())
      .toEqual(['f-big', 'f-note']);

    // Attachment bytes are not stored with the draft: closing says so, and the
    // draft keeps the count of files the message had.
    modal.close();
    expect(statusOf(modal).textContent).toContain('Close again');
    modal.close();
    const [saved] = drafts.list();
    expect(saved.attachments).toBe(2);
  });

  it('refuses an oversized copied file before a byte of it is read', async () => {
    serveClipboard({
      kind: 'files',
      files: [{ id: 'huge', name: 'huge.iso', size: 19 * 1024 * 1024 }],
    }, { huge: { bytes: new Uint8Array(0) } });
    const modal = open();
    rightClick(modal);
    await pick('Paste');
    await flush();
    const [chip] = attachChips(modal);
    expect(chip.classList.contains('is-error')).toBe(true);
    expect(chip.textContent).toContain('File exceeds the attachment limit');
    expect(statusOf(modal).textContent).toContain('Attachments exceed 18.0 MB');
    expect(posted.some((message) => message.type === 'clipboard.file-read')).toBe(false);
    expect(posted.some((message) => message.type === 'clipboard.file-done')).toBe(false);
    modal.close(true);
  });

  it('says so when the clipboard holds nothing, and when the clipboard refuses', async () => {
    const modal = open();
    serveClipboard({ kind: 'empty' });
    rightClick(modal);
    await pick('Paste');
    expect(statusOf(modal).textContent).toBe('Nothing to paste.');
    expect(statusOf(modal).classList.contains('error')).toBe(false);

    replyTo = (message) => (message.type === 'clipboard.read'
      ? { ok: false, error: 'The clipboard is busy.', code: 'busy' }
      : undefined);
    rightClick(modal);
    await pick('Paste');
    expect(statusOf(modal).textContent).toBe('Could not paste from the clipboard.');
    expect(statusOf(modal).classList.contains('error')).toBe(true);
    modal.close(true);
  });

  it('does not bring an old status back when a paste succeeds', async () => {
    serveClipboard({ kind: 'empty' });
    const modal = open();
    rightClick(modal);
    await pick('Paste');
    expect(statusOf(modal).textContent).toBe('Nothing to paste.');
    serveClipboard({ kind: 'text', text: 'words' });
    rightClick(modal);
    await pick('Paste');
    expect(statusOf(modal).textContent).toBe('');
    expect(bodyText(modal)).toContain('words');
    modal.close(true);
  });
});

describe('Clear body', () => {
  it('empties only the body, leaving recipients, subject, attachments and the draft in place', async () => {
    const store = draftStore();
    const resumed = {
      ...A_DRAFT,
      id: 'draft-7',
      attachments: 0,
      to: 'ana@example.com, carl@example.com',
      cc: 'bob@example.com',
      subject: 'Quarterly',
      body: 'Some text',
      html: '<div>Some text</div>',
    };
    store.save(resumed);
    const modal = open({ drafts: store, draft: store.get('draft-7') });
    drop(modal, [{
      name: 'notes.txt', type: 'text/plain', size: 5,
      arrayBuffer: async () => new Uint8Array([104, 105]).buffer,
    }]);
    await flush();
    expect(attachChips(modal)).toHaveLength(1);
    expect(store.count).toBe(1);

    rightClick(modal);
    await pick('Clear body');
    await flush();

    expect(bodyText(modal)).toBe('');
    expect(editorOf(modal).classList.contains('is-empty')).toBe(true);
    expect(chipsOf(modal, 'to')).toEqual(['ana@example.com', 'carl@example.com']);
    expect(modal.panel.querySelector('#compose-to').value).toBe('');
    expect(chipsOf(modal, 'cc')).toEqual(['bob@example.com']);
    expect(modal.panel.querySelector('#compose-subject').value).toBe('Quarterly');
    expect(attachChips(modal)).toHaveLength(1);
    expect(modal.panel.querySelector('.compose-attachments').hidden).toBe(false);
    expect(statusOf(modal).textContent).toBe('');
    expect(document.activeElement).toBe(editorOf(modal));
    expect(store.count).toBe(1);

    // Closing keeps the draft, now without its body; the unsaved attachment
    // still asks once before the dialog goes.
    modal.close();
    expect(modal.panel.isConnected).toBe(true);
    expect(statusOf(modal).textContent).toContain('Close again');
    expect(store.get('draft-7').body).toBe('');
    expect(store.get('draft-7').subject).toBe('Quarterly');
    modal.close();
    expect(modal.panel.isConnected).toBe(false);
    expect(store.get('draft-7').to).toBe('ana@example.com, carl@example.com');
    expect(store.get('draft-7').attachments).toBe(1);
    expect(toasts()).toContain('Draft saved.');
  });

  it('lets a reopened draft finish restoring its attachments after the body is cleared', async () => {
    const pending = [];
    const store = draftStore();
    const drafts = {
      ...store,
      loadAttachments: () => new Promise((resolve) => { pending.push(resolve); }),
    };
    store.save(A_DRAFT);
    const modal = open({ drafts, draft: store.get('draft-1') });
    expect(modal.panel.querySelector('.compose-note')).not.toBeNull();
    rightClick(modal);
    await pick('Clear body');
    expect(bodyText(modal)).toBe('');
    expect(modal.panel.querySelector('#compose-subject').value).toBe('With a file');
    expect(attachChips(modal)).toHaveLength(0);

    pending[0]([{ filename: 'report.pdf', type: 'application/pdf', bytes: new Uint8Array([1, 2, 3]) }]);
    await flush();
    expect(attachChips(modal)).toHaveLength(1);
    expect(attachChips(modal)[0].textContent).toContain('report.pdf');
    expect(modal.panel.querySelector('.compose-note')).toBeNull();
    expect(bodyText(modal)).toBe('');
    expect(modal.panel.querySelector('#compose-subject').value).toBe('With a file');
    expect(store.count).toBe(1);
    modal.close();
    expect(modal.panel.isConnected).toBe(false);
    expect(store.get('draft-1').body).toBe('');
    expect(store.get('draft-1').subject).toBe('With a file');
  });

  it('leaves no draft behind when the message held only the cleared text', async () => {
    const store = draftStore();
    const modal = open({ drafts: store });
    const body = editorOf(modal);
    body.innerHTML = '<div>only words</div>';
    body.dispatchEvent(new Event('input', { bubbles: true }));
    rightClick(modal);
    await pick('Clear body');
    expect(bodyText(modal)).toBe('');
    modal.close();
    expect(modal.panel.isConnected).toBe(false);
    expect(store.count).toBe(0);
    expect(toasts()).not.toContain('Draft saved.');
  });
});

describe('Clear attachments', () => {
  it('takes the files off the message, leaving the text, fields and draft alone', async () => {
    const store = draftStore();
    const resumed = {
      ...A_DRAFT,
      id: 'draft-7',
      attachments: 0,
      to: 'ana@example.com, carl@example.com',
      cc: 'bob@example.com',
      subject: 'Quarterly',
      body: 'Some text',
      html: '<div>Some text</div>',
    };
    store.save(resumed);
    const modal = open({ drafts: store, draft: store.get('draft-7') });
    drop(modal, [{
      name: 'notes.txt', type: 'text/plain', size: 5,
      arrayBuffer: async () => new Uint8Array([104, 105]).buffer,
    }]);
    await flush();
    expect(attachChips(modal)).toHaveLength(1);
    expect(modal.panel.querySelector('.compose-attachments').hidden).toBe(false);

    rightClick(modal);
    await pick('Clear attachments');
    await flush();

    expect(attachChips(modal)).toHaveLength(0);
    expect(modal.panel.querySelector('.compose-attachments').hidden).toBe(true);
    expect(bodyText(modal)).toBe('Some text');
    expect(chipsOf(modal, 'to')).toEqual(['ana@example.com', 'carl@example.com']);
    expect(chipsOf(modal, 'cc')).toEqual(['bob@example.com']);
    expect(modal.panel.querySelector('#compose-subject').value).toBe('Quarterly');
    expect(statusOf(modal).textContent).toBe('');
    expect(store.count).toBe(1);

    modal.close();
    expect(modal.panel.isConnected).toBe(false);
    const saved = store.get('draft-7');
    expect(saved.body).toBe('Some text');
    expect(saved.subject).toBe('Quarterly');
    expect(saved.attachments).toBe(0);
  });

  it('drops the stored attachment snapshot and cancels a draft restore still in flight', async () => {
    const pending = [];
    const snapshots = [];
    const store = draftStore();
    const drafts = {
      ...store,
      loadAttachments: () => new Promise((resolve) => { pending.push(resolve); }),
      saveAttachments: (id, files) => { snapshots.push([id, files]); return true; },
    };
    store.save(A_DRAFT);
    const modal = open({ drafts, draft: store.get('draft-1') });
    expect(modal.panel.querySelector('.compose-note')).not.toBeNull();
    rightClick(modal);
    await pick('Clear attachments');
    await flush();
    expect(modal.panel.querySelector('.compose-note')).toBeNull();
    expect(snapshots.at(-1)).toEqual(['draft-1', []]);

    pending[0]([{ filename: 'report.pdf', type: 'application/pdf', bytes: new Uint8Array([1, 2, 3]) }]);
    await flush();
    expect(attachChips(modal)).toHaveLength(0);
    expect(modal.panel.querySelector('.compose-attachments').hidden).toBe(true);
    expect(bodyText(modal)).toBe('see attached');
    expect(modal.panel.querySelector('#compose-subject').value).toBe('With a file');
    expect(store.count).toBe(1);

    modal.close();
    expect(modal.panel.isConnected).toBe(false);
    expect(store.get('draft-1').attachments).toBe(0);
    expect(store.get('draft-1').body).toBe('see attached');
    expect(store.get('draft-1').subject).toBe('With a file');
  });

  it('does not let a file still being read land back on the message', async () => {
    const pendingRead = [];
    const modal = open();
    drop(modal, [{
      name: 'slow.txt', type: 'text/plain', size: 4,
      arrayBuffer: () => new Promise((resolve) => { pendingRead.push(resolve); }),
    }]);
    expect(attachChips(modal)).toHaveLength(1);
    rightClick(modal);
    await pick('Clear attachments');
    expect(attachChips(modal)).toHaveLength(0);

    pendingRead[0](new Uint8Array([1, 2, 3, 4]).buffer);
    await flush();
    expect(attachChips(modal)).toHaveLength(0);
    expect(modal.panel.querySelector('.compose-attachments').hidden).toBe(true);
    modal.close();
    expect(modal.panel.isConnected).toBe(false);
  });

  it('does nothing when the message has no attachments', async () => {
    const modal = open();
    const body = editorOf(modal);
    body.innerHTML = '<div>words</div>';
    body.dispatchEvent(new Event('input', { bubbles: true }));
    rightClick(modal);
    await pick('Clear attachments');
    expect(bodyText(modal)).toBe('words');
    expect(modal.panel.querySelector('.compose-attachments').hidden).toBe(true);
    expect(statusOf(modal).textContent).toBe('');
    modal.close(true);
  });
});

describe('Save as draft', () => {
  const fill = (modal) => {
    const toInput = modal.panel.querySelector('#compose-to');
    toInput.value = 'ana@example.com';
    toInput.dispatchEvent(new Event('input'));
    toInput.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
    modal.panel.querySelector('#compose-subject').value = 'Half written';
    const body = editorOf(modal);
    body.innerHTML = '<div>some text</div>';
    body.dispatchEvent(new Event('input', { bubbles: true }));
  };

  it('stores the message, closes the dialog and says the draft was saved', async () => {
    const drafts = draftStore();
    const modal = open({ drafts });
    fill(modal);
    rightClick(modal);
    await pick('Save as draft');

    expect(document.querySelector('.modal-root')).toBeNull();
    const [saved] = drafts.list();
    expect(saved.to).toBe('ana@example.com');
    expect(saved.subject).toBe('Half written');
    expect(saved.body).toBe('some text');
    expect(toasts()).toContain('Draft saved.');
  });

  it('closes an untouched message without leaving an empty draft behind', async () => {
    const drafts = draftStore();
    const modal = open({ drafts });
    rightClick(modal);
    await pick('Save as draft');

    expect(document.querySelector('.modal-root')).toBeNull();
    expect(drafts.count).toBe(0);
    expect(toasts()).not.toContain('Draft saved.');
  });

  it('keeps the dialog open once to warn about attachments that cannot be stored', async () => {
    const drafts = draftStore();
    const modal = open({ drafts });
    fill(modal);
    drop(modal, [{
      name: 'notes.txt', type: 'text/plain', size: 5,
      arrayBuffer: async () => new Uint8Array([104, 105]).buffer,
    }]);
    await flush();
    expect(attachChips(modal)).toHaveLength(1);

    rightClick(modal);
    await pick('Save as draft');
    expect(modal.panel.isConnected).toBe(true);
    expect(statusOf(modal).textContent).toContain('Close again');
    expect(drafts.list()[0]?.attachments).toBe(1);

    rightClick(modal);
    await pick('Save as draft');
    expect(modal.panel.isConnected).toBe(false);
    expect(drafts.list()[0]?.attachments).toBe(1);
  });
});
