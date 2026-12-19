import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { openCompose } from '../src/ui/compose.js';

/**
 * The composer opens at 80% of the mail area and can be grown from its
 * bottom-right grip. These tests pin the clamp, pointer/keyboard resizing,
 * remembered size and the expand button's interaction with a manual size.
 */

const SIZE_KEY = 'puter-mail:compose-size:me';

const rect = (width, height = 800) => ({
  x: 0, y: 0, top: 0, left: 0, right: width, bottom: height, width, height,
  toJSON() { return this; },
});

const pointerEvent = (type, props = {}) => {
  const event = new Event(type, { bubbles: true, cancelable: true });
  Object.assign(event, { button: 0, pointerId: 1, clientX: 0, clientY: 0, ...props });
  return event;
};

const keyEvent = (key, props = {}) => new KeyboardEvent('keydown', {
  key, bubbles: true, cancelable: true, ...props,
});

const open = () => openCompose({
  username: 'me',
  mailPath: '/me/.mail',
  prefill: { kind: 'reply', to: 'ana@example.com', subject: 'Re: hello', body: '\n\n> hi' },
});

const stubLayout = (modal, { areaWidth = 1000, areaHeight = 800, width = 800, height = 600 } = {}) => {
  const root = modal.panel.closest('.modal-root');
  Object.defineProperty(root, 'getBoundingClientRect', {
    configurable: true,
    value: () => rect(areaWidth, areaHeight),
  });
  Object.defineProperty(modal.panel, 'getBoundingClientRect', {
    configurable: true,
    value: () => {
      const styledWidth = Number.parseFloat(modal.panel.style.width);
      const styledHeight = Number.parseFloat(modal.panel.style.height);
      return rect(Number.isFinite(styledWidth) ? styledWidth : width,
        Number.isFinite(styledHeight) ? styledHeight : height);
    },
  });
};

const withModalRootRect = (areaWidth, areaHeight, fn) => {
  const proto = HTMLElement.prototype;
  const original = proto.getBoundingClientRect;
  proto.getBoundingClientRect = function getBoundingClientRect() {
    if (this.classList?.contains('modal-root')) return rect(areaWidth, areaHeight);
    return original.call(this);
  };
  try {
    return fn();
  } finally {
    proto.getBoundingClientRect = original;
  }
};

beforeEach(() => {
  globalThis.puter = { ui: {}, fs: {}, APIOrigin: 'https://api.example', authToken: 't' };
  window.localStorage.clear();
});

afterEach(() => {
  document.querySelectorAll('.modal-root').forEach((node) => node.remove());
  document.getElementById('app')?.remove();
  window.localStorage.clear();
  delete globalThis.puter;
});

describe('composer resizing', () => {
  it('drags the grip inside the 80% floor and the mail area edges', () => {
    const modal = open();
    stubLayout(modal, { areaWidth: 1000, areaHeight: 800, width: 800, height: 600 });
    const grip = modal.panel.querySelector('.compose-resize');
    expect(grip).not.toBeNull();
    expect(grip.getAttribute('type')).toBe('button');
    expect(grip.getAttribute('aria-label')).toBe('Resize compose window');
    expect(grip.title).toBe('Resize compose window');

    grip.dispatchEvent(pointerEvent('pointerdown', { clientX: 0, clientY: 0 }));
    expect(modal.panel.classList.contains('resizing-compose')).toBe(true);

    document.dispatchEvent(pointerEvent('pointermove', { clientX: 120, clientY: 50 }));
    expect(modal.panel.style.width).toBe('920px');
    expect(modal.panel.style.height).toBe('650px');

    document.dispatchEvent(pointerEvent('pointermove', { clientX: 5000, clientY: 5000 }));
    expect(modal.panel.style.width).toBe('968px');
    expect(modal.panel.style.height).toBe('752px');

    document.dispatchEvent(pointerEvent('pointermove', { clientX: -1000, clientY: -1000 }));
    expect(modal.panel.style.width).toBe('800px');
    expect(modal.panel.style.height).toBe('360px');

    document.dispatchEvent(pointerEvent('pointerup', { clientX: -1000, clientY: -1000 }));
    expect(modal.panel.classList.contains('resizing-compose')).toBe(false);
    expect(JSON.parse(window.localStorage.getItem(SIZE_KEY))).toEqual({ width: 800, height: 360 });
    modal.close(true);
  });

  it('resizes with the arrow keys and clamps every edge', () => {
    const modal = open();
    stubLayout(modal, { areaWidth: 1000, areaHeight: 800, width: 800, height: 600 });
    const grip = modal.panel.querySelector('.compose-resize');
    grip.focus();

    grip.dispatchEvent(keyEvent('ArrowRight'));
    expect(modal.panel.style.width).toBe('816px');

    grip.dispatchEvent(keyEvent('ArrowRight', { shiftKey: true }));
    expect(modal.panel.style.width).toBe('880px');

    grip.dispatchEvent(keyEvent('ArrowDown'));
    expect(modal.panel.style.height).toBe('616px');

    for (let i = 0; i < 20; i += 1) grip.dispatchEvent(keyEvent('ArrowLeft'));
    expect(modal.panel.style.width).toBe('800px');

    for (let i = 0; i < 20; i += 1) grip.dispatchEvent(keyEvent('ArrowUp', { shiftKey: true }));
    expect(modal.panel.style.height).toBe('360px');

    for (let i = 0; i < 20; i += 1) grip.dispatchEvent(keyEvent('ArrowRight', { shiftKey: true }));
    expect(modal.panel.style.width).toBe('968px');
    expect(JSON.parse(window.localStorage.getItem(SIZE_KEY))).toEqual({ width: 968, height: 360 });
    modal.close(true);
  });

  it('restores a remembered size clamped to the current bounds', () => {
    window.localStorage.setItem(SIZE_KEY, JSON.stringify({ width: 900, height: 700 }));
    let first;
    withModalRootRect(1000, 800, () => { first = open(); });
    expect(first.panel.style.width).toBe('900px');
    expect(first.panel.style.height).toBe('700px');
    first.close(true);

    window.localStorage.setItem(SIZE_KEY, JSON.stringify({ width: 200, height: 5000 }));
    let second;
    withModalRootRect(1000, 800, () => { second = open(); });
    expect(second.panel.style.width).toBe('800px');
    expect(second.panel.style.height).toBe('752px');
    second.close(true);

    window.localStorage.setItem(SIZE_KEY, '{not json');
    let third;
    withModalRootRect(1000, 800, () => { third = open(); });
    expect(third.panel.style.width).toBe('');
    expect(third.panel.style.height).toBe('');
    third.close(true);
  });

  it('expands to the available mail area and restores the previous size', () => {
    const modal = open();
    stubLayout(modal, { areaWidth: 1000, areaHeight: 800, width: 800, height: 600 });
    const expand = modal.panel.querySelector('[aria-label="Expand composer"]');
    expect(expand).not.toBeNull();

    expand.click();
    expect(modal.panel.style.width).toBe('968px');
    expect(modal.panel.style.height).toBe('752px');
    expect(expand.getAttribute('aria-pressed')).toBe('true');
    expect(expand.getAttribute('aria-label')).toBe('Restore composer size');
    expect(modal.panel.classList.contains('compose-expanded')).toBe(false);

    expand.click();
    expect(modal.panel.style.width).toBe('');
    expect(modal.panel.style.height).toBe('');
    expect(expand.getAttribute('aria-pressed')).toBe('false');
    expect(expand.getAttribute('aria-label')).toBe('Expand composer');

    expand.click();
    const grip = modal.panel.querySelector('.compose-resize');
    grip.dispatchEvent(keyEvent('ArrowLeft'));
    expect(modal.panel.style.width).toBe('952px');
    expect(expand.getAttribute('aria-pressed')).toBe('false');
    expect(expand.getAttribute('aria-label')).toBe('Expand composer');
    modal.close(true);
  });
});
