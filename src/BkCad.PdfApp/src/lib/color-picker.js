import { el, icon } from './ui.js';

// The classic Windows Paint palette: two rows of ten ready-made colors.
export const DEFAULT_COLOR = '#ed1c24';
export const PAINT_PALETTE = [
  ['#000000', 'Black'],
  ['#7f7f7f', 'Dark gray'],
  ['#880015', 'Dark red'],
  [DEFAULT_COLOR, 'Red'],
  ['#ff7f27', 'Orange'],
  ['#fff200', 'Yellow'],
  ['#22b14c', 'Green'],
  ['#00a2e8', 'Sky blue'],
  ['#3f48cc', 'Blue'],
  ['#a349a4', 'Purple'],
  ['#ffffff', 'White'],
  ['#c3c3c3', 'Light gray'],
  ['#b97a57', 'Brown'],
  ['#ffaec9', 'Pink'],
  ['#ffc90e', 'Gold'],
  ['#efe4b0', 'Light yellow'],
  ['#b5e61d', 'Lime'],
  ['#99d9ea', 'Pale blue'],
  ['#7092be', 'Blue-gray'],
  ['#c8bfe7', 'Lavender'],
].map(([hex, name]) => ({ hex, name }));

const normalize = (value) => {
  const hex = String(value || '').toLowerCase();
  return /^#[0-9a-f]{6}$/.test(hex) ? hex : DEFAULT_COLOR;
};

/**
 * A color swatch that opens a palette of ready-made colors, plus the system picker for any
 * other color. The returned element stands in for a color input: `value` and `hidden` are
 * properties, and `onChange` receives each chosen hex color.
 */
export function createColorPicker({
  value = DEFAULT_COLOR,
  label = 'Annotation color',
  onChange,
} = {}) {
  let current = normalize(value);
  let open = false;
  let focusBeforeOpen = null;
  const swatch = el('span', { class: 'color-picker-swatch', 'aria-hidden': 'true' });
  const trigger = el(
    'button',
    {
      type: 'button',
      class: 'color-picker-trigger',
      'aria-label': label,
      title: label,
      'aria-haspopup': 'dialog',
      'aria-expanded': 'false',
      onpointerdown: () => {
        if (!open)
          focusBeforeOpen = document.activeElement instanceof HTMLElement ? document.activeElement : null;
      },
      onclick: () => (open ? closePicker(true) : openPicker()),
    },
    swatch,
    el('span', { class: 'color-picker-caret', 'aria-hidden': 'true' }, icon('ChevronDown', 12)),
  );
  const buttons = PAINT_PALETTE.map(({ hex, name }) =>
    el('button', {
      type: 'button',
      class: 'color-swatch',
      style: `--swatch: ${hex}`,
      'aria-label': name,
      title: name,
      'aria-pressed': 'false',
      onclick: () => choose(hex),
    }),
  );
  const custom = el('input', {
    type: 'color',
    value: current,
    'aria-label': 'Custom color…',
    title: 'Custom color…',
    oninput: () => choose(custom.value, false),
    onchange: () => choose(custom.value),
  });
  const panel = el(
    'div',
    { class: 'color-picker-panel', role: 'dialog', 'aria-label': label, hidden: true },
    el('div', { class: 'color-picker-grid' }, buttons),
    el(
      'label',
      { class: 'color-picker-custom' },
      el('span', { class: 'color-picker-custom-swatch', 'aria-hidden': 'true' }),
      el('span', { 'aria-hidden': 'true' }, 'Custom color…'),
      custom,
    ),
  );
  const root = el('span', { class: 'color-picker' }, trigger);

  function sync() {
    root.style.setProperty('--swatch', current);
    custom.value = current;
    buttons.forEach((button, index) =>
      button.setAttribute('aria-pressed', String(PAINT_PALETTE[index].hex === current)),
    );
  }
  function choose(hex, close = true) {
    const next = normalize(hex);
    const changed = next !== current;
    current = next;
    sync();
    if (changed) onChange?.(current);
    if (close) closePicker(true);
  }
  function place() {
    const style = getComputedStyle(document.documentElement);
    const inset = (side) => parseFloat(style.getPropertyValue(`--safe-${side}`)) || 0;
    const pad = 8;
    const vw = document.documentElement.clientWidth;
    const vh = window.innerHeight;
    const anchor = trigger.getBoundingClientRect();
    const rect = panel.getBoundingClientRect();
    let left = anchor.left;
    let top = anchor.bottom + 4;
    const below = vh - pad - inset('bottom') - top;
    const above = anchor.top - 4 - pad - inset('top');
    if (rect.height > below && above > below) top = anchor.top - 4 - rect.height;
    left = Math.min(Math.max(pad + inset('left'), left), vw - pad - inset('right') - rect.width);
    top = Math.min(Math.max(pad + inset('top'), top), vh - pad - inset('bottom') - rect.height);
    panel.style.left = `${Math.round(left)}px`;
    panel.style.top = `${Math.round(top)}px`;
  }
  function openPicker() {
    if (open) return;
    open = true;
    if (!focusBeforeOpen)
      focusBeforeOpen = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    trigger.setAttribute('aria-expanded', 'true');
    (document.fullscreenElement || document.body).append(panel);
    panel.hidden = false;
    place();
    document.addEventListener('pointerdown', onOutside, true);
    document.addEventListener('keydown', onKey, true);
    window.addEventListener('resize', onResize);
    window.addEventListener('blur', onResize);
    const selected = buttons.find((b) => b.getAttribute('aria-pressed') === 'true') || buttons[0];
    selected?.focus({ preventScroll: true });
  }
  function closePicker(restoreFocus) {
    if (!open) return;
    open = false;
    document.removeEventListener('pointerdown', onOutside, true);
    document.removeEventListener('keydown', onKey, true);
    window.removeEventListener('resize', onResize);
    window.removeEventListener('blur', onResize);
    panel.hidden = true;
    panel.remove();
    trigger.setAttribute('aria-expanded', 'false');
    // Back to the text being edited when the palette closes, or to the swatch it opened from.
    const target = focusBeforeOpen?.isConnected ? focusBeforeOpen : trigger;
    focusBeforeOpen = null;
    if (restoreFocus && target.isConnected) target.focus({ preventScroll: true });
  }
  function onOutside(e) {
    if (panel.contains(e.target) || root.contains(e.target)) return;
    closePicker(false);
  }
  function onKey(e) {
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      closePicker(true);
      return;
    }
    if (e.key === 'Tab') {
      const inside = panel.contains(document.activeElement);
      closePicker(false);
      if (inside && trigger.isConnected) trigger.focus({ preventScroll: true });
      return;
    }
    const step = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -10, ArrowDown: 10 }[e.key];
    if (step === undefined) return;
    const index = buttons.indexOf(document.activeElement);
    if (index < 0) return;
    e.preventDefault();
    buttons[(index + step + buttons.length) % buttons.length].focus({ preventScroll: true });
  }
  function onResize() {
    closePicker(false);
  }

  sync();
  Object.defineProperties(root, {
    value: {
      get: () => current,
      set: (next) => {
        current = normalize(next);
        sync();
      },
    },
    hidden: {
      get: () => root.hasAttribute('hidden'),
      set: (hide) => {
        root.toggleAttribute('hidden', !!hide);
        if (hide) closePicker(false);
      },
    },
  });
  return root;
}
