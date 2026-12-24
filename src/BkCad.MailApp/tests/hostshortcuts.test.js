import { describe, expect, it } from 'vitest';

const settle = (ms = 50) => new Promise((resolve) => setTimeout(resolve, ms));

const waitFor = async (predicate, timeout = 3000) => {
  const started = Date.now();
  while (Date.now() - started < timeout) {
    if (predicate()) return true;
    await settle();
  }
  return predicate();
};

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

const press = (target, key, options = {}) => {
  const event = new KeyboardEvent('keydown', {
    key,
    code: options.code ?? (key.length === 1 ? `Key${key.toUpperCase()}` : ''),
    bubbles: true,
    cancelable: true,
    ctrlKey: false,
    altKey: false,
    shiftKey: false,
    metaKey: false,
    ...options,
  });
  target.dispatchEvent(event);
  return event;
};

const toasts = () => [...document.querySelectorAll('.toast')].map((node) => node.textContent);

describe('configured keyboard shortcuts in the desktop mail app', () => {
  it('runs startup and live shortcuts, saves open drafts, and respects dialogs', async () => {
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
    globalThis.__bkcadMail = {
      account: null,
      lang: 'en',
      shortcuts: { undo: 'Ctrl+U', redo: 'Ctrl+Alt+Y', save: 'Ctrl+Alt+S' },
    };

    const field = document.createElement('textarea');
    document.body.append(field);
    const overlay = document.createElement('div');
    overlay.className = 'modal-root';
    overlay.innerHTML = '<div class="modal-panel">Other dialog</div>';

    const execCalls = [];
    const historyCalls = () => execCalls.filter(([command]) => command === 'undo' || command === 'redo');
    const hadExec = Object.prototype.hasOwnProperty.call(document, 'execCommand');
    const originalExec = document.execCommand;
    Object.defineProperty(document, 'execCommand', {
      configurable: true,
      writable: true,
      value: (...args) => {
        execCalls.push(args);
        return true;
      },
    });

    let modal = null;
    try {
      await import('../src/main.js');
      expect(await waitFor(() => posted.some((m) => m.id == null && m.type === 'state'))).toBe(true);
      expect(typeof onMessage).toBe('function');
      const { openCompose } = await import('../src/ui/compose.js');

      const drafts = draftStore();
      modal = openCompose({
        username: 'test',
        mailPath: '/test/.mail',
        drafts,
        prefill: { to: 'ana@example.com', subject: 'Status', body: 'Hello' },
      });
      const body = modal.panel.querySelector('.rte-body');
      body.innerHTML = '<div>Hello team</div>';
      body.dispatchEvent(new Event('input', { bubbles: true }));

      // The startup shortcuts replace the defaults rather than adding to them.
      expect(press(field, 'z', { ctrlKey: true }).defaultPrevented).toBe(false);
      expect(press(field, 'y', { ctrlKey: true }).defaultPrevented).toBe(false);
      expect(press(field, 's', { ctrlKey: true }).defaultPrevented).toBe(false);
      expect(drafts.count).toBe(0);
      expect(toasts().some((text) => text.includes('Draft saved'))).toBe(false);

      // Undo and redo run only on editable targets.
      expect(press(field, 'u', { ctrlKey: true }).defaultPrevented).toBe(true);
      expect(press(field, 'y', { ctrlKey: true, altKey: true }).defaultPrevented).toBe(true);
      expect(historyCalls()).toEqual([['undo', false, null], ['redo', false, null]]);
      expect(press(document.body, 'u', { ctrlKey: true }).defaultPrevented).toBe(false);
      expect(press(document.body, 'y', { ctrlKey: true, altKey: true }).defaultPrevented).toBe(false);
      expect(historyCalls()).toHaveLength(2);

      // Save prevents the browser's page-save and stores the open draft with a toast.
      expect(press(field, 's', { ctrlKey: true, shiftKey: true }).defaultPrevented).toBe(false);
      expect(drafts.count).toBe(0);
      expect(press(field, 's', { ctrlKey: true, altKey: true }).defaultPrevented).toBe(true);
      expect(drafts.count).toBe(1);
      expect(drafts.list()[0]).toMatchObject({ subject: 'Status' });
      expect(toasts().some((text) => text.includes('Draft saved.'))).toBe(true);

      // A dialog other than a composer owns the keyboard.
      document.querySelectorAll('.toast').forEach((node) => node.remove());
      document.body.append(overlay);
      expect(press(field, 'u', { ctrlKey: true }).defaultPrevented).toBe(false);
      expect(historyCalls()).toHaveLength(2);
      expect(press(field, 's', { ctrlKey: true, altKey: true }).defaultPrevented).toBe(false);
      expect(toasts().some((text) => text.includes('Draft saved.'))).toBe(false);
      overlay.remove();

      // A live notice from the host swaps the shortcuts without a reload.
      const next = { undo: 'Ctrl+Alt+U', redo: 'Ctrl+Alt+R', save: 'Ctrl+Alt+W' };
      onMessage({ data: { type: 'notice', kind: 'shortcuts', shortcuts: next } });
      expect(globalThis.__bkcadMail.shortcuts).toEqual(next);
      expect(press(field, 'u', { ctrlKey: true }).defaultPrevented).toBe(false);
      expect(historyCalls()).toHaveLength(2);
      expect(press(field, 'u', { ctrlKey: true, altKey: true }).defaultPrevented).toBe(true);
      expect(historyCalls().at(-1)).toEqual(['undo', false, null]);
      expect(press(field, 's', { ctrlKey: true, altKey: true }).defaultPrevented).toBe(false);
      expect(toasts().some((text) => text.includes('Draft saved.'))).toBe(false);
      expect(press(field, 'w', { ctrlKey: true, altKey: true }).defaultPrevented).toBe(true);
      expect(toasts().some((text) => text.includes('Draft saved.'))).toBe(true);
    } finally {
      if (modal) modal.close(true);
      overlay.remove();
      field.remove();
      root.remove();
      document.querySelectorAll('.modal-root, .toast, .compose-dock').forEach((node) => node.remove());
      delete globalThis.chrome;
      delete globalThis.__bkcadMail;
      if (hadExec) document.execCommand = originalExec;
      else delete document.execCommand;
    }
  });
});
