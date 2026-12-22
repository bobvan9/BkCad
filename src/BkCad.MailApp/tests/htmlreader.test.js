import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';
import { applyTheme } from '../src/ui/theme.js';

/**
 * Messages are read in the sender's original formatting: HTML opens as HTML,
 * plain text stays plain text, and View source still shows the raw message.
 */

const settle = (ms = 300) => new Promise((resolve) => setTimeout(resolve, ms));

let root;

const mount = () => {
  const { fs, mailPath, objectsPath } = createSampleMailbox();
  renderApp(root, {
    fs, mailPath, objectsPath, sample: true, account: { username: 'sample' },
  });
};

const open = async (subject) => {
  if (!root.querySelector('.row')) await settle(400);
  [...root.querySelectorAll('.row')]
    .find((row) => row.querySelector('.row-subject').textContent === subject)
    .click();
  await settle();
};

const sourceButton = () => root.querySelector('.msg-toolbar [aria-label="View source"]');

beforeEach(() => {
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
});

afterEach(() => {
  root.remove();
  delete document.documentElement.dataset.theme;
  localStorage.removeItem('puter-mail:theme');
  document.querySelectorAll('.toast, .menu, .modal-root').forEach((node) => node.remove());
});

describe('reading a message in its original formatting', () => {
  it('opens an HTML message as HTML without asking, loading its remote and inline images', async () => {
    mount();
    await open('Issue 214: Interfaces that disappear');

    const html = root.querySelector('.msg-html');
    const frame = html.querySelector('iframe.msg-frame');
    expect(html.hidden).toBe(false);
    expect(frame).not.toBe(null);
    expect(frame.getAttribute('sandbox')).toBe('allow-popups allow-popups-to-escape-sandbox allow-same-origin');
    expect(frame.getAttribute('sandbox')).not.toContain('allow-scripts');
    expect(frame.srcdoc).toContain('<h1 style="font-size:26px;margin:8px 0 4px">Interfaces that disappear</h1>');
    expect(frame.srcdoc).toContain('data:image/png;base64,');
    expect(frame.srcdoc).toContain('<img src="https://designweekly.example/img/issue-214-hero.png"');
    expect(frame.srcdoc).not.toContain('<script');
    expect(frame.srcdoc).toContain('img-src data: https: http:');
    expect(root.querySelector('.msg-images')).toBe(null);
    expect(root.textContent).not.toContain('Show images');
    expect(root.textContent).not.toContain('Remote images are blocked');
    expect(root.querySelector('.msg-body').hidden).toBe(true);
    expect(root.querySelector('.msg-attachments')).toBe(null);
    expect(root.querySelector('.msg-format')).toBe(null);
  });

  it('shows a pasted inline image even when its MIME part says application/octet-stream', async () => {
    const mailbox = createSampleMailbox();
    const subject = 'RFQ with pasted drawing';
    const boundary = 'aliyun-related';
    const png = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP4z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==';
    const raw = [
      'From: Mike <mike@example.com>',
      'To: sample@puter.com',
      `Subject: ${subject}`,
      `Date: ${new Date().toUTCString()}`,
      'MIME-Version: 1.0',
      `Content-Type: multipart/related; boundary="${boundary}"`,
      '',
      `--${boundary}`,
      'Content-Type: text/html; charset=UTF-8',
      '',
      '<p>thx</p><div><img data-alimail-uploaded-src="true" src="cid:__aliyun123" style="max-width: 1582px;"></div>',
      `--${boundary}`,
      'Content-Type: application/octet-stream',
      'Content-ID: <__aliyun123>',
      'Content-Disposition: inline; filename="pasted-image-1797819251238-hex0af.png"',
      'Content-Transfer-Encoding: base64',
      '',
      png,
      `--${boundary}--`,
      '',
    ].join('\r\n');
    const now = new Date();
    const day = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
    const name = `01900000-0000-7000-8000-000000000077--${btoa(subject).replace(/=+$/, '')}`;
    await mailbox.fs.write(`${mailbox.objectsPath}/${day}/${name}`, new Blob([raw]));
    renderApp(root, { ...mailbox, sample: true, account: { username: 'sample' } });
    await settle(400);
    await open(subject);

    const frame = root.querySelector('.msg-html iframe.msg-frame');
    expect(frame).not.toBe(null);
    expect(frame.srcdoc).toContain(`src="data:image/png;base64,${png}"`);
    expect(root.querySelector('.msg-attachments')).toBe(null);
  });

  it('prefers the HTML alternative over a plain-text copy of the same message', async () => {
    mount();
    await open('[HeyPuter/puter] Pull request #4821: Fix window snapping on multi-monitor setups');

    const frame = root.querySelector('.msg-html iframe.msg-frame');
    expect(frame).not.toBe(null);
    expect(frame.srcdoc).toContain('<b>@mira-dev</b> requested your review.');
    expect(root.querySelector('.msg-html').hidden).toBe(false);
    expect(root.querySelector('.msg-body').hidden).toBe(true);
  });

  it('keeps a plain-text message as text', async () => {
    mount();
    await open('Welcome to your Puter mailbox');

    expect(root.querySelector('.msg-html').hidden).toBe(true);
    expect(root.querySelector('.msg-frame')).toBe(null);
    expect(root.querySelector('.msg-body').hidden).toBe(false);
    expect(root.querySelector('.msg-body').textContent)
      .toContain('This inbox lives entirely in your Puter account.');
  });

  it('previews a large source without embedding the whole raw message', async () => {
    const mailbox = createSampleMailbox();
    const subject = 'Large attachment source';
    const boundary = 'big-boundary';
    const marker = 'TAIL-MARKER-7f3a';
    const raw = [
      'From: Mike <mike@example.com>',
      'To: sample@puter.com',
      `Subject: ${subject}`,
      `Date: ${new Date().toUTCString()}`,
      'MIME-Version: 1.0',
      `Content-Type: multipart/mixed; boundary="${boundary}"`,
      '',
      `--${boundary}`,
      'Content-Type: text/plain; charset=UTF-8',
      '',
      'See the attached data.',
      `--${boundary}`,
      'Content-Type: application/octet-stream; name="blob.bin"',
      'Content-Transfer-Encoding: base64',
      '',
      'QUJD'.repeat(40000),
      `--${boundary}--`,
      marker,
      '',
    ].join('\r\n');
    const now = new Date();
    const day = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
    const name = `01900000-0000-7000-8000-000000000078--${btoa(subject).replace(/=+$/, '')}`;
    await mailbox.fs.write(`${mailbox.objectsPath}/${day}/${name}`, new Blob([raw]));
    renderApp(root, { ...mailbox, sample: true, account: { username: 'sample' } });
    await settle(400);
    await open(subject);

    const note = root.querySelector('.msg-source-note');
    expect(note.hidden).toBe(true);

    sourceButton().click();
    await settle(30);
    const source = root.querySelector('.msg-body.msg-source').textContent;
    expect(note.hidden).toBe(false);
    expect(note.textContent).toContain('Showing the first 128 KB');
    expect(note.textContent).toContain('Download original (.eml)');
    expect(source.startsWith('From: Mike <mike@example.com>')).toBe(true);
    expect(source.length).toBeLessThanOrEqual(128 * 1024);
    expect(source).not.toContain(marker);

    sourceButton().click();
    await settle(30);
    expect(note.hidden).toBe(true);
  });

  it('switches an HTML message to its raw source and back', async () => {
    mount();
    await open('Issue 214: Interfaces that disappear');

    sourceButton().click();
    await settle(30);
    expect(root.querySelector('.msg-body').hidden).toBe(false);
    expect(root.querySelector('.msg-body').classList.contains('msg-source')).toBe(true);
    expect(root.querySelector('.msg-body').textContent).toContain('Content-Type: multipart/related');
    expect(root.querySelector('.msg-html').hidden).toBe(true);

    sourceButton().click();
    await settle(30);
    expect(root.querySelector('.msg-body').hidden).toBe(true);
    expect(root.querySelector('.msg-html').hidden).toBe(false);
    expect(root.querySelector('.msg-frame')).not.toBe(null);
  });
});

describe('reading HTML mail in the dark workspace', () => {
  it('renders a dark frame with the sender colours mapped onto it', async () => {
    document.documentElement.dataset.theme = 'dark';
    mount();
    await open('Issue 214: Interfaces that disappear');

    const srcdoc = root.querySelector('.msg-html iframe.msg-frame').srcdoc;
    expect(srcdoc).toContain('html{color-scheme:dark;background:transparent}');
    expect(srcdoc).toContain('background:transparent;color:#e3e3e3');
    expect(srcdoc).toContain('a{color:#a8c7fa}');
    expect(srcdoc).toContain('bgcolor="#1e1f20"');
    expect(srcdoc).not.toContain('bgcolor="#ffffff"');
    // The style sheet's dark ink was lightened too.
    expect(srcdoc).not.toContain('.wrap { font-family: Georgia, serif; color: #222; }');
  });

  it('repaints an open message when the theme flips, but not over the source view', async () => {
    mount();
    await open('Issue 214: Interfaces that disappear');
    expect(root.querySelector('.msg-frame').srcdoc)
      .toContain('html{color-scheme:light;background:transparent}');
    expect(root.querySelector('.msg-frame').srcdoc)
      .toContain('background:transparent;color:#1f1f1f');

    applyTheme('dark');
    expect(root.querySelector('.msg-frame').srcdoc)
      .toContain('html{color-scheme:dark;background:transparent}');

    sourceButton().click();
    await settle(30);
    applyTheme('light');
    expect(root.querySelector('.msg-frame').srcdoc)
      .toContain('html{color-scheme:dark;background:transparent}');

    sourceButton().click();
    await settle(30);
    const frame = root.querySelector('.msg-frame');
    expect(frame.srcdoc).toContain('html{color-scheme:light;background:transparent}');
    expect(frame.srcdoc).toContain('bgcolor="#ffffff"');
  });
});
