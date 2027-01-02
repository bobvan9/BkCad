import { beforeEach, afterEach, describe, expect, it } from 'vitest';
import { openCompose } from '../src/ui/compose.js';
import { MAX_ATTACHMENT_BYTES } from '../src/lib/compose.js';

/**
 * A message with no subject takes its subject from the file being attached --
 * picked, pasted or dropped. What the writer typed stays theirs: a draft that
 * arrived with a subject is not renamed, and neither is a field the writer has
 * already written in and then cleared.
 */

const draftStore = () => {
  const held = new Map();
  return {
    list: () => [...held.values()],
    get: (id) => held.get(id) ?? null,
    get count() { return held.size; },
    save(draft) { held.set(draft.id, draft); return true; },
    remove(id) { return held.delete(id); },
  };
};

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));

const toBase64 = (bytes) => {
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000) {
    text += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
  }
  return btoa(text);
};

let onHostMessage;
let replyTo;

// One webview object for the whole file: the host bridge binds its message
// listener once, so the handler has to survive between tests.
const fakeWebview = {
  addEventListener(type, handler) { if (type === 'message') onHostMessage = handler; },
  postMessage(message) {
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
      if (!file) return { ok: false, error: 'gone', code: 'not_found' };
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

const subjectOf = (modal) => modal.panel.querySelector('#compose-subject');
const attachChips = (modal) => [...modal.panel.querySelectorAll('.compose-attachments .chip')];
const rightClick = (modal) => modal.panel.dispatchEvent(new MouseEvent('contextmenu', {
  bubbles: true, cancelable: true, clientX: 120, clientY: 90,
}));
const pickMenuItem = async (label) => {
  [...document.querySelectorAll('.context-menu .menu-item')]
    .find((node) => node.textContent.trim() === label).click();
  await flush();
};

const typeIn = (modal, value) => {
  const input = subjectOf(modal);
  input.value = value;
  input.dispatchEvent(new Event('input', { bubbles: true }));
};

const pickFile = (modal, file) => {
  const input = modal.panel.querySelector('input[type="file"]');
  Object.defineProperty(input, 'files', { value: [file], configurable: true });
  input.dispatchEvent(new Event('change'));
};

const dropFiles = (modal, files) => {
  const event = new Event('drop', { bubbles: true, cancelable: true });
  event.dataTransfer = { types: ['Files'], files };
  modal.panel.querySelector('.compose-form').dispatchEvent(event);
};

const doc = (name, bytes = new Uint8Array([1, 2, 3])) => ({
  name, type: 'application/pdf', size: bytes.length, arrayBuffer: async () => bytes.buffer,
});

beforeEach(() => {
  globalThis.puter = { ui: {}, fs: {}, APIOrigin: 'https://api.example', authToken: 't' };
  globalThis.chrome = { webview: fakeWebview };
  replyTo = () => undefined;
});

afterEach(() => {
  document.querySelectorAll('.modal-root, .menu, .toast, .compose-dock').forEach((node) => node.remove());
  delete globalThis.chrome;
  delete globalThis.puter;
  window.localStorage.clear();
});

describe('the subject an attachment suggests', () => {
  it('names an empty subject after a copied file pasted onto the message', async () => {
    const bytes = new TextEncoder().encode('hello');
    serveClipboard({
      kind: 'files',
      files: [{ id: 'f-note', name: '检验报告 2027.pdf', size: bytes.length }],
    }, { 'f-note': { bytes } });

    const modal = open();
    expect(subjectOf(modal).value).toBe('');
    rightClick(modal);
    await pickMenuItem('Paste');
    await flush();

    expect(attachChips(modal)).toHaveLength(1);
    // The extension is dropped and the name itself kept, spaces and all.
    expect(subjectOf(modal).value).toBe('检验报告 2027');
  });

  it('names an empty subject after a file picked with the attach button', async () => {
    const modal = open();
    pickFile(modal, doc('report.pdf'));
    await flush();

    expect(attachChips(modal)).toHaveLength(1);
    expect(subjectOf(modal).value).toBe('report');
  });

  it('names an empty subject after a dropped file, the first one winning', async () => {
    const modal = open();
    dropFiles(modal, [doc('invoice.pdf'), doc('other.pdf')]);
    await flush();

    expect(attachChips(modal)).toHaveLength(2);
    expect(subjectOf(modal).value).toBe('invoice');
  });

  it('keeps the subject the writer typed', async () => {
    const modal = open();
    typeIn(modal, '请查收检验报告');
    pickFile(modal, doc('report.pdf'));
    await flush();

    expect(subjectOf(modal).value).toBe('请查收检验报告');
  });

  it('keeps a subject the writer cleared empty instead of naming it again', async () => {
    const modal = open();
    typeIn(modal, '草稿标题');
    typeIn(modal, '');
    pickFile(modal, doc('report.pdf'));
    await flush();

    expect(attachChips(modal)).toHaveLength(1);
    expect(subjectOf(modal).value).toBe('');
  });

  it('leaves a draft that arrived with a subject alone', async () => {
    const modal = open({ prefill: { to: 'ana@example.com', subject: 'Quarterly', body: 'Hi' } });
    pickFile(modal, doc('report.pdf'));
    await flush();

    expect(subjectOf(modal).value).toBe('Quarterly');
  });

  it('does not name the message after a file that was refused for its size', async () => {
    const modal = open();
    pickFile(modal, {
      name: 'huge.mov', type: 'video/quicktime',
      size: MAX_ATTACHMENT_BYTES + 1, arrayBuffer: async () => new ArrayBuffer(1),
    });
    await flush();

    // Refused files are not the message, so they do not name it.
    expect(attachChips(modal)).toHaveLength(1);
    expect(subjectOf(modal).value).toBe('');
  });
});
