import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';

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
