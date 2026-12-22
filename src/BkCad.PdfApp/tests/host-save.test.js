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
        const reply = (result) => listener({ data: { id: message.id, ok: true, result } });
        if (message.type === 'save-begin') reply({ token: 'token-1' });
        else if (message.type === 'save-end') reply({ path: 'C:\\output\\file.pdf', name: 'file.pdf' });
        else if (message.type === 'save-chunk') reply(true);
      },
    },
  };
  return sent;
}

describe('hostSaveFile source', () => {
  afterEach(() => {
    delete globalThis.chrome;
    vi.resetModules();
  });

  it('passes the open document address as the initial-directory source', async () => {
    vi.resetModules();
    const { hostSaveFile } = await import('../src/lib/host.js');
    const sent = fakeHost();
    const result = await hostSaveFile('drawing_尺寸编号.pdf', new Uint8Array([1, 2, 3, 4]), {
      saveAs: true,
      source: 'https://example.com/files/drawing.pdf',
      track: false,
    });

    expect(result).toEqual({ path: 'C:\\output\\file.pdf', name: 'file.pdf' });
    const begin = sent.find((message) => message.type === 'save-begin');
    expect(begin).toMatchObject({
      name: 'drawing_尺寸编号.pdf',
      path: null,
      source: 'https://example.com/files/drawing.pdf',
      ask: true,
      track: false,
    });
  });

  it('defaults the source to a direct target path', async () => {
    vi.resetModules();
    const { hostSaveFile } = await import('../src/lib/host.js');
    const sent = fakeHost();
    await hostSaveFile('file.pdf', new Uint8Array([1]), {
      path: 'C:\\local\\file.pdf',
      saveAs: false,
    });

    const begin = sent.find((message) => message.type === 'save-begin');
    expect(begin).toMatchObject({
      path: 'C:\\local\\file.pdf',
      source: 'C:\\local\\file.pdf',
      ask: false,
      track: true,
    });
  });
});
