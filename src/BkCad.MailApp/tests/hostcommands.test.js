import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest';
import { renderApp } from '../src/ui/app.js';
import { createSampleMailbox } from '../src/lib/sample.js';

const settle = (ms = 50) => new Promise((resolve) => setTimeout(resolve, ms));

let root;
const posted = [];
const fakeWebview = {
  addEventListener() {},
  postMessage(message) { posted.push(message); },
};

const lastState = () => posted.filter((m) => m.id == null && m.type === 'state').at(-1);

const waitFor = async (predicate, timeout = 3000) => {
  const started = Date.now();
  while (Date.now() - started < timeout) {
    if (predicate()) return true;
    await settle();
  }
  return predicate();
};

const mount = ({ onCompose = vi.fn() } = {}) => {
  const { fs, mailPath, objectsPath } = createSampleMailbox();
  const app = renderApp(root, {
    fs,
    mailPath,
    objectsPath,
    sample: true,
    account: { username: 'sample' },
    onCompose,
  });
  return { app, onCompose };
};

const press = (key, options = {}, target = document.body) => {
  const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...options });
  target.dispatchEvent(event);
  return event;
};

beforeEach(() => {
  posted.length = 0;
  globalThis.chrome = { webview: fakeWebview };
  root = document.createElement('div');
  root.id = 'app';
  document.body.append(root);
});

afterEach(() => {
  root.remove();
  document.querySelectorAll('.toast, .modal-root').forEach((node) => node.remove());
  delete globalThis.chrome;
});

describe('host toolbar state and commands', () => {
  it('reports the folder and selection state to the host', async () => {
    const { app } = mount();
    expect(await waitFor(() => root.querySelector('.row') && lastState()?.canSelectAll)).toBe(true);
    expect(lastState()).toMatchObject({
      folder: 'inbox', reading: false, canCompose: true, canSelectAll: true, hasSelection: false,
    });

    app.handleCommand('selectAll');
    expect(root.querySelectorAll('.row-check:checked').length).toBeGreaterThan(0);
    expect(lastState().hasSelection).toBe(true);

    app.handleCommand('clearSelection');
    expect(root.querySelectorAll('.row-check:checked').length).toBe(0);
    expect(lastState().hasSelection).toBe(false);

    app.handleCommand('folder', { folder: 'trash' });
    expect(await waitFor(() => lastState()?.folder === 'trash'
      && root.querySelector('.nav-item[aria-current="true"]')?.textContent.includes('Trash'))).toBe(true);
  });

  it('runs compose, search and refresh from host commands', async () => {
    const { app, onCompose } = mount();
    expect(await waitFor(() => lastState() !== undefined)).toBe(true);

    app.handleCommand('compose');
    expect(onCompose).toHaveBeenCalledTimes(1);

    app.handleCommand('search');
    expect(document.activeElement).toBe(root.querySelector('.search-input'));

    app.handleCommand('shortcuts');
    expect(document.querySelector('.shortcuts, .modal-root')).toBeNull();

    app.handleCommand('refresh');
    expect(await waitFor(() => document.querySelector('.toast')?.textContent.includes('refreshed'))).toBe(true);
  });

  it('passes mailto prefill fields from the host to compose', async () => {
    const { app, onCompose } = mount();
    expect(await waitFor(() => lastState() !== undefined)).toBe(true);

    app.handleCommand('compose', {
      to: 'ana@example.com',
      cc: 'bob@example.com',
      subject: 'Hello',
      body: 'Line 1\nLine 2',
    });
    expect(onCompose).toHaveBeenCalledTimes(1);
    expect(onCompose.mock.calls[0][0]).toEqual({
      to: 'ana@example.com',
      cc: 'bob@example.com',
      subject: 'Hello',
      body: 'Line 1\nLine 2',
    });

    app.handleCommand('compose');
    expect(onCompose).toHaveBeenCalledTimes(2);
    expect(onCompose.mock.calls[1][0]).toBeUndefined();
  });

  it('enables message commands only after the open message is ready', async () => {
    const { app, onCompose } = mount();
    expect(await waitFor(() => root.querySelector('.row') !== null)).toBe(true);

    root.querySelector('.row').click();
    expect(await waitFor(() => {
      const state = lastState();
      return state?.reading && state.canReply && state.canReplyAll && state.canForward;
    }, 4000)).toBe(true);
    const opened = lastState();
    expect(opened).toMatchObject({
      reading: true, canReply: true, canReplyAll: true, canForward: true,
    });
    expect(opened.canSelectAll).toBe(false);

    app.handleCommand('forward');
    expect(onCompose).toHaveBeenCalledTimes(1);

    app.handleCommand('back');
    expect(await waitFor(() => lastState()?.reading === false
      && lastState()?.canReply === false
      && lastState()?.canReplyAll === false)).toBe(true);
  });

  it('leaves page shortcuts to the browser', async () => {
    const { onCompose } = mount();
    expect(await waitFor(() => lastState() !== undefined)).toBe(true);

    const find = press('f', { ctrlKey: true });
    expect(find.defaultPrevented).toBe(false);
    expect(document.activeElement).not.toBe(root.querySelector('.search-input'));

    const compose = press('n', { ctrlKey: true });
    expect(compose.defaultPrevented).toBe(false);
    expect(onCompose).not.toHaveBeenCalled();

    const refresh = press('F5');
    expect(refresh.defaultPrevented).toBe(false);
    await settle(100);
    expect(document.querySelector('.toast')?.textContent ?? '').not.toContain('refreshed');

    const help = press('?', { shiftKey: true });
    expect(help.defaultPrevented).toBe(false);
    expect(document.querySelector('.shortcuts, .modal-root')).toBeNull();
  });
});
