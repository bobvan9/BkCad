import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';

/**
 * The reader's right-click menu: selected text can be copied, links opened or
 * copied, and images in an HTML message saved or copied. The desktop host turns
 * off WebView2's own menu, so the app supplies these itself for both the plain
 * text/source view and the sandboxed HTML frame.
 */

const settle = (ms = 300) => new Promise((resolve) => setTimeout(resolve, ms));
const flush = () => new Promise((resolve) => setTimeout(resolve, 0));

let root;
let clipboard;
let saved;
let clipboardDescriptor;
let ClipboardItemDescriptor;
let openDescriptor;

const mount = (extra = {}) => {
  const { fs, mailPath, objectsPath } = createSampleMailbox();
  renderApp(root, {
    fs, mailPath, objectsPath, sample: true, account: { username: 'sample' },
    saveAttachmentAs: async (blob, name) => {
      saved.push({ blob, name });
      return { saved: true, name };
    },
    ...extra,
  });
};

const open = async (subject) => {
  if (!root.querySelector('.row')) await settle(400);
  [...root.querySelectorAll('.row')]
    .find((row) => row.querySelector('.row-subject').textContent === subject)
    .click();
  await settle();
};

const menu = () => document.querySelector('.context-menu');
const menuItems = () => [...document.querySelectorAll('.context-menu .menu-item')];
const labels = () => menuItems().map((node) => node.textContent.trim());
const item = (label) => menuItems().find((node) => node.textContent.trim() === label);
const toasts = () => [...document.querySelectorAll('.toast')].map((node) => node.textContent);

const pick = async (label) => {
  item(label).click();
  await flush();
};

const rightClick = (node, { x = 140, y = 120, EventWindow = window } = {}) => {
  const event = new EventWindow.MouseEvent('contextmenu', {
    bubbles: true, cancelable: true, clientX: x, clientY: y,
  });
  node.dispatchEvent(event);
  return event;
};

const selectText = (doc, node) => {
  const range = doc.createRange();
  range.selectNodeContents(node);
  const selection = doc.getSelection();
  selection.removeAllRanges();
  selection.addRange(range);
  return selection.toString();
};

const addMessage = async (mailbox, subject, lines) => {
  const raw = [
    'From: Ana Petrova <ana@example.com>',
    'To: sample@puter.com',
    `Subject: ${subject}`,
    `Date: ${new Date().toUTCString()}`,
    'Content-Type: text/plain; charset=utf-8',
    '',
    ...lines,
  ].join('\r\n');
  const now = new Date();
  const day = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
  const name = `01900000-0000-7000-8000-0000000000a1--${btoa(subject).replace(/=+$/, '')}`;
  await mailbox.fs.write(`${mailbox.objectsPath}/${day}/${name}`, new Blob([raw]));
};

beforeEach(() => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
  saved = [];
  clipboard = {
    text: [],
    images: [],
    writeText: async (text) => { clipboard.text.push(text); },
    write: async (items) => { clipboard.images.push(items); },
  };
  clipboardDescriptor = Object.getOwnPropertyDescriptor(navigator, 'clipboard');
  Object.defineProperty(navigator, 'clipboard', { configurable: true, value: clipboard });
  ClipboardItemDescriptor = Object.getOwnPropertyDescriptor(globalThis, 'ClipboardItem');
  globalThis.ClipboardItem = class {
    constructor(items) {
      this.items = items;
      this.types = Object.keys(items);
      this.presentationStyle = 'unspecified';
    }
  };
  openDescriptor = Object.getOwnPropertyDescriptor(window, 'open');
  window.open = () => null;
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.toast, .menu, .modal-root').forEach((node) => node.remove());
  if (clipboardDescriptor) Object.defineProperty(navigator, 'clipboard', clipboardDescriptor);
  else delete navigator.clipboard;
  if (ClipboardItemDescriptor) Object.defineProperty(globalThis, 'ClipboardItem', ClipboardItemDescriptor);
  else delete globalThis.ClipboardItem;
  if (openDescriptor) Object.defineProperty(window, 'open', openDescriptor);
  else delete window.open;
});

describe('right-clicking in a plain-text message', () => {
  it('offers Copy for the selected text and Select all otherwise', async () => {
    mount();
    await open('Welcome to your Puter mailbox');
    const body = root.querySelector('.msg-body');
    expect(body.hidden).toBe(false);

    const selection = window.getSelection();
    selection.removeAllRanges();
    const event = rightClick(body);
    expect(event.defaultPrevented).toBe(true);
    expect(menu()).not.toBeNull();
    expect(menu().getAttribute('role')).toBe('menu');
    expect(menu().getAttribute('aria-label')).toBe('Message body');
    expect(labels()).toEqual(['Select all']);

    const range = document.createRange();
    range.selectNodeContents(body);
    selection.removeAllRanges();
    selection.addRange(range);
    const selected = selection.toString();
    expect(selected.length).toBeGreaterThan(0);

    rightClick(body);
    expect(labels()).toEqual(['Copy', 'Select all']);
    await pick('Copy');
    expect(clipboard.text).toEqual([selected]);
    expect(toasts()).toContain('Copied.');
  });

  it('Select all selects the body, not the rest of the app', async () => {
    mount();
    await open('Welcome to your Puter mailbox');
    const body = root.querySelector('.msg-body');
    rightClick(body);
    await pick('Select all');
    expect(menu()).toBeNull();
    const selected = window.getSelection().toString();
    expect(selected).toContain('This inbox lives entirely in your Puter account.');
    expect(selected).not.toContain('Welcome to your Puter mailbox');
  });

  it('offers Open link and Copy link address on a link in plain text', async () => {
    const mailbox = createSampleMailbox();
    const subject = 'Plain text with a link';
    await addMessage(mailbox, subject, ['Read more at https://example.com/docs?page=2 today.']);
    renderApp(root, {
      ...mailbox, sample: true, account: { username: 'sample' },
      saveAttachmentAs: async (blob, name) => { saved.push({ blob, name }); return { saved: true, name }; },
    });
    await settle(400);
    await open(subject);
    const body = root.querySelector('.msg-body');
    const link = body.querySelector('a[href="https://example.com/docs?page=2"]');
    expect(link).not.toBeNull();
    const opened = [];
    window.open = (url, target, features) => { opened.push({ url, target, features }); return null; };

    const event = rightClick(link);
    expect(event.defaultPrevented).toBe(true);
    expect(labels()).toEqual(['Open link', 'Copy link address', 'Select all']);
    await pick('Copy link address');
    expect(clipboard.text).toEqual(['https://example.com/docs?page=2']);
    expect(toasts()).toContain('Copied link address.');

    rightClick(link);
    await pick('Open link');
    expect(opened).toEqual([{
      url: 'https://example.com/docs?page=2', target: '_blank', features: 'noopener,noreferrer',
    }]);
  });

  it('offers Copy email address on an email compose link in plain text', async () => {
    const mailbox = createSampleMailbox();
    const subject = 'Plain text with an email address';
    await addMessage(mailbox, subject, ['Contact ana@example.com for details.']);
    renderApp(root, {
      ...mailbox, sample: true, account: { username: 'sample' }, onCompose: () => {},
      saveAttachmentAs: async (blob, name) => { saved.push({ blob, name }); return { saved: true, name }; },
    });
    await settle(400);
    await open(subject);
    const body = root.querySelector('.msg-body');
    const button = body.querySelector('button.msg-link[data-email="ana@example.com"]');
    expect(button).not.toBeNull();

    rightClick(button);
    expect(labels()).toEqual(['Copy email address', 'Select all']);
    await pick('Copy email address');
    expect(clipboard.text).toEqual(['ana@example.com']);
    expect(toasts()).toContain('Copied email address.');
  });

  it('offers Copy for a selection and ignores a selection made outside the body', async () => {
    mount();
    await open('Welcome to your Puter mailbox');
    const body = root.querySelector('.msg-body');
    const subject = root.querySelector('.msg-subject');
    const outside = selectText(document, subject);
    expect(outside.length).toBeGreaterThan(0);
    rightClick(body);
    expect(labels()).toEqual(['Select all']);
  });

  it('opens a right-click menu in the source view too', async () => {
    mount();
    await open('Issue 214: Interfaces that disappear');
    const sourceButton = root.querySelector('.msg-toolbar [aria-label="View source"]');
    sourceButton.click();
    await settle(50);
    const body = root.querySelector('.msg-body');
    expect(body.classList.contains('msg-source')).toBe(true);
    const event = rightClick(body);
    expect(event.defaultPrevented).toBe(true);
    expect(labels()).toEqual(['Select all']);
  });

  it('reports a clipboard refusal instead of claiming a copy', async () => {
    clipboard.writeText = async () => { throw new Error('denied'); };
    mount();
    await open('Welcome to your Puter mailbox');
    const body = root.querySelector('.msg-body');
    selectText(document, body);
    rightClick(body);
    await pick('Copy');
    expect(toasts()).toContain('Could not copy to the clipboard.');
  });
});

describe('right-clicking in an HTML message', () => {
  const frameOf = async (subject) => {
    mount();
    await open(subject);
    const frame = root.querySelector('.msg-html iframe.msg-frame');
    expect(frame).not.toBeNull();
    expect(frame.contentDocument).not.toBeNull();
    return frame;
  };

  it('copies selected text from the frame and Select all selects its body', async () => {
    const frame = await frameOf('Issue 214: Interfaces that disappear');
    const doc = frame.contentDocument;
    const heading = doc.querySelector('h1');
    const selected = selectText(doc, heading);
    expect(selected).toBe('Interfaces that disappear');

    const event = rightClick(heading, { EventWindow: doc.defaultView });
    expect(event.defaultPrevented).toBe(true);
    expect(menu().getAttribute('aria-label')).toBe('Message body');
    expect(labels()).toEqual(['Copy', 'Select all']);
    await pick('Copy');
    expect(clipboard.text).toEqual(['Interfaces that disappear']);
    expect(toasts()).toContain('Copied.');

    doc.getSelection().removeAllRanges();
    rightClick(heading, { EventWindow: doc.defaultView });
    expect(labels()).toEqual(['Select all']);
    await pick('Select all');
    expect(doc.getSelection().toString()).toContain('Interfaces that disappear');
    expect(doc.getSelection().toString()).toContain('The best tools stay out of the way.');
  });

  it('offers Open link and Copy link address on a link', async () => {
    const frame = await frameOf('Issue 214: Interfaces that disappear');
    const doc = frame.contentDocument;
    doc.getSelection().removeAllRanges();
    const link = doc.querySelector('a[href="https://designweekly.example/214"]');
    expect(link).not.toBeNull();
    const opened = [];
    window.open = (url, target, features) => { opened.push({ url, target, features }); return null; };

    selectText(doc, doc.querySelector('h1'));
    rightClick(link, { EventWindow: doc.defaultView });
    expect(labels()).toEqual(['Copy', 'Open link', 'Copy link address', 'Select all']);
    await pick('Open link');
    expect(opened).toEqual([{
      url: 'https://designweekly.example/214', target: '_blank', features: 'noopener,noreferrer',
    }]);

    rightClick(link, { EventWindow: doc.defaultView });
    await pick('Copy link address');
    expect(clipboard.text).toEqual(['https://designweekly.example/214']);
    expect(toasts()).toContain('Copied link address.');
  });

  it('places the menu at the pointer in window coordinates, not frame-local coordinates', async () => {
    const frame = await frameOf('Issue 214: Interfaces that disappear');
    const doc = frame.contentDocument;
    frame.getBoundingClientRect = () => ({
      left: 520, top: 140, right: 1020, bottom: 700,
      width: 500, height: 560, x: 520, y: 140, toJSON() {},
    });

    const heading = doc.querySelector('h1');
    selectText(doc, heading);
    rightClick(heading, { x: 40, y: 25, EventWindow: doc.defaultView });
    expect(menu().style.left).toBe('560px');
    expect(menu().style.top).toBe('165px');

    doc.getSelection().removeAllRanges();
    rightClick(doc.querySelector('img[src^="data:image/png;base64,"]'), {
      x: 60, y: 45, EventWindow: doc.defaultView,
    });
    expect(menu().style.left).toBe('580px');
    expect(menu().style.top).toBe('185px');
  });

  it('offers Save image as, Copy image and Copy image address on an inline image', async () => {
    const frame = await frameOf('Issue 214: Interfaces that disappear');
    const doc = frame.contentDocument;
    doc.getSelection().removeAllRanges();
    const image = doc.querySelector('img[src^="data:image/png;base64,"]');
    expect(image).not.toBeNull();
    const src = image.getAttribute('src');

    const event = rightClick(image, { EventWindow: doc.defaultView });
    expect(event.defaultPrevented).toBe(true);
    expect(labels()).toEqual(['Save image as…', 'Copy image', 'Select all']);

    await pick('Save image as…');
    expect(saved.length).toBe(1);
    expect(saved[0].name).toBe('logo.png');
    expect(saved[0].blob.type).toBe('image/png');
    const bytes = new Uint8Array(await saved[0].blob.arrayBuffer());
    expect([...bytes.slice(0, 8)]).toEqual([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
    expect(toasts()).toContain('Saved logo.png.');

    rightClick(image, { EventWindow: doc.defaultView });
    await pick('Copy image');
    expect(clipboard.images.length).toBe(1);
    const [clipboardItem] = clipboard.images[0];
    expect(clipboardItem.types).toEqual(['image/png']);
    expect(clipboardItem.items['image/png'].type).toBe('image/png');
    expect(toasts()).toContain('Copied image.');
    expect(src).toContain('data:image/png;base64,');
  });

  it('offers remote image save and address copy without embedding the bytes', async () => {
    const frame = await frameOf('Issue 214: Interfaces that disappear');
    const doc = frame.contentDocument;
    doc.getSelection().removeAllRanges();
    const remote = doc.querySelector('img[src^="https://designweekly.example/img/"]');
    expect(remote).not.toBeNull();
    const src = remote.getAttribute('src');

    rightClick(remote, { EventWindow: doc.defaultView });
    expect(labels()).toEqual(['Save image as…', 'Copy image', 'Copy image address', 'Select all']);
    await pick('Copy image address');
    expect(clipboard.text).toEqual([src]);
    expect(toasts()).toContain('Copied image address.');
  });

  it('reports an image the clipboard refused', async () => {
    const frame = await frameOf('Issue 214: Interfaces that disappear');
    const doc = frame.contentDocument;
    doc.getSelection().removeAllRanges();
    clipboard.write = async () => { throw new Error('denied'); };
    const image = doc.querySelector('img[src^="data:image/png;base64,"]');
    rightClick(image, { EventWindow: doc.defaultView });
    await pick('Copy image');
    expect(toasts()).toContain('Could not copy the image.');
  });

  it('asks the desktop host to save or read a remote image, since the page cannot', async () => {
    const png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    const posted = [];
    let onHostMessage;
    const webview = {
      addEventListener(type, handler) { if (type === 'message') onHostMessage = handler; },
      postMessage(message) {
        posted.push(message);
        if (message.id == null) return;
        const result = message.type === 'image.save-url'
          ? { saved: true, name: 'issue-214-hero.png' }
          : { data: btoa(String.fromCharCode(...png)), type: 'image/png' };
        onHostMessage?.({ data: { id: message.id, ok: true, result } });
      },
    };
    globalThis.chrome = { webview };
    try {
      const frame = await frameOf('Issue 214: Interfaces that disappear');
      const doc = frame.contentDocument;
      doc.getSelection().removeAllRanges();
      const remote = doc.querySelector('img[src^="https://designweekly.example/img/"]');
      const src = remote.getAttribute('src');

      rightClick(remote, { EventWindow: doc.defaultView });
      await pick('Save image as…');
      const save = posted.find((message) => message.type === 'image.save-url');
      expect(save).toMatchObject({ url: src, name: 'issue-214-hero.png' });
      expect(toasts()).toContain('Saved issue-214-hero.png.');

      rightClick(remote, { EventWindow: doc.defaultView });
      await pick('Copy image');
      const read = posted.find((message) => message.type === 'image.read-url');
      expect(read).toMatchObject({ url: src });
      expect(clipboard.images.length).toBe(1);
      expect(clipboard.images[0][0].types).toEqual(['image/png']);
      expect(toasts()).toContain('Copied image.');
    } finally {
      delete globalThis.chrome;
    }
  });

  it('closes the menu on a click inside the frame', async () => {
    const frame = await frameOf('Issue 214: Interfaces that disappear');
    const doc = frame.contentDocument;
    rightClick(doc.querySelector('h1'), { EventWindow: doc.defaultView });
    expect(menu()).not.toBeNull();
    doc.querySelector('h1').dispatchEvent(new doc.defaultView.Event('pointerdown', { bubbles: true }));
    expect(menu()).toBeNull();
  });

  it('labels the menu in Chinese when asked for it', async () => {
    globalThis.__bkcadMail = { lang: 'zh' };
    try {
      const frame = await frameOf('Issue 214: Interfaces that disappear');
      const doc = frame.contentDocument;
      doc.getSelection().removeAllRanges();
      rightClick(doc.querySelector('a[href="https://designweekly.example/214"]'), {
        EventWindow: doc.defaultView,
      });
      expect(menu().getAttribute('aria-label')).toBe('邮件正文');
      expect(labels()).toEqual(['打开链接', '复制链接地址', '全选']);
    } finally {
      delete globalThis.__bkcadMail;
    }
  });
});
