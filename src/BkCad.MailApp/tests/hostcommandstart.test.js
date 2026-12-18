import { describe, it, expect } from 'vitest';

const settle = (ms = 50) => new Promise((resolve) => setTimeout(resolve, ms));

const waitFor = async (predicate, timeout = 1500) => {
  const started = Date.now();
  while (Date.now() - started < timeout) {
    if (predicate()) return true;
    await settle();
  }
  return predicate();
};

describe('host commands reach the running desktop mail app', () => {
  it('posts its state and runs commands sent by the host', async () => {
    const posted = [];
    let onMessage = null;
    globalThis.chrome = {
      webview: {
        addEventListener(type, handler) { if (type === 'message') onMessage = handler; },
        postMessage(message) { posted.push(message); },
      },
    };
    const root = document.createElement('div');
    root.id = 'app';
    document.body.append(root);
    globalThis.__bkcadMail = { account: null, lang: 'en' };
    try {
      await import('../src/main.js');
      expect(await waitFor(() => posted.some((m) => m.id == null && m.type === 'state'))).toBe(true);
      expect(posted.find((m) => m.id == null && m.type === 'state')).toMatchObject({
        folder: 'inbox', reading: false, canCompose: true,
      });
      expect(typeof onMessage).toBe('function');

      onMessage({ data: { type: 'command', name: 'compose' } });
      expect(await waitFor(() => posted.some((m) => m.id != null && m.type === 'account.settings'))).toBe(true);

      onMessage({ data: { type: 'command', name: 'folder', folder: 'trash' } });
      expect(await waitFor(() => posted.filter((m) => m.id == null && m.type === 'state').at(-1)?.folder === 'trash')).toBe(true);
    } finally {
      root.remove();
      delete globalThis.chrome;
      delete globalThis.__bkcadMail;
    }
  });
});
