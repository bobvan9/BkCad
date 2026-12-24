import { afterEach, describe, expect, it, vi } from 'vitest';

function fakeHost() {
  const sent = [];
  let listener = null;
  globalThis.chrome = {
    webview: {
      addEventListener(type, handler) {
        if (type === 'message') listener = handler;
      },
      postMessage(message) {
        sent.push(message);
      },
    },
  };
  return { sent, send: (data) => listener({ data }) };
}

afterEach(() => {
  delete globalThis.chrome;
  vi.resetModules();
});

describe('host shortcuts bridge', () => {
  it('delivers configured shortcuts from the host to every registered handler', async () => {
    const host = fakeHost();
    vi.resetModules();
    const { onShortcutsChanged } = await import('../src/lib/host.js');
    const first = vi.fn();
    const second = vi.fn();
    onShortcutsChanged(first);
    onShortcutsChanged(second);

    const shortcuts = {
      undo: 'Ctrl+U', redo: 'Ctrl+Alt+Y', save: 'Ctrl+Alt+S', saveAs: 'Ctrl+Alt+Shift+S',
    };
    host.send({ type: 'shortcuts', shortcuts });

    expect(first).toHaveBeenCalledTimes(1);
    expect(first).toHaveBeenCalledWith(shortcuts);
    expect(second).toHaveBeenCalledWith(shortcuts);
    expect(host.sent).toEqual([]);
  });

  it('ignores messages that do not carry a shortcuts object', async () => {
    const host = fakeHost();
    vi.resetModules();
    const { onShortcutsChanged } = await import('../src/lib/host.js');
    const handler = vi.fn();
    onShortcutsChanged(handler);

    host.send({ type: 'shortcuts' });
    host.send({ type: 'shortcuts', shortcuts: null });
    host.send({ type: 'shortcuts', shortcuts: 'Ctrl+U' });
    host.send({ type: 'save' });
    host.send({ type: 'title', name: 'a.pdf' });
    host.send(null);

    expect(handler).not.toHaveBeenCalled();
  });
});
