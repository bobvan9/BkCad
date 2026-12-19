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

describe('desktop preferences reach the running mail app', () => {
  it('starts from host preferences, hides the gear and applies later notices live', async () => {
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
    const prefs = { density: 'default', conversationView: true, autoAdvance: false, undoSend: 5, signature: '' };
    globalThis.__bkcadMail = { account: null, lang: 'en', prefs, prefsStored: true };
    try {
      await import('../src/main.js');
      expect(await waitFor(() => posted.some((m) => m.id == null && m.type === 'state'))).toBe(true);
      expect(root.querySelector('[aria-label="Settings"]')).toBeNull();
      expect(root.querySelector('.app-frame').classList.contains('density-compact')).toBe(false);

      onMessage({ data: {
        type: 'notice',
        kind: 'preferences',
        preferences: { density: 'compact', conversationView: false, autoAdvance: true, undoSend: 0, signature: 'Bye' },
      } });
      expect(await waitFor(() => root.querySelector('.app-frame').classList.contains('density-compact'))).toBe(true);
      expect(globalThis.__bkcadMail.prefs).toMatchObject({ density: 'compact', autoAdvance: true, undoSend: 0, signature: 'Bye' });

      onMessage({ data: {
        type: 'notice',
        kind: 'preferences',
        preferences: { density: 'default', conversationView: true, autoAdvance: false, undoSend: 5, signature: '' },
      } });
      expect(await waitFor(() => !root.querySelector('.app-frame').classList.contains('density-compact'))).toBe(true);
    } finally {
      root.remove();
      delete globalThis.chrome;
      delete globalThis.__bkcadMail;
    }
  });
});
