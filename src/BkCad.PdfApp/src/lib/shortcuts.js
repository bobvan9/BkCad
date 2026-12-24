/**
 * User-configurable keyboard shortcuts. The desktop host stores each gesture as text such as
 * "Ctrl+Shift+S"; the page matches key events against the same names. Modifiers must match
 * exactly, and a gesture always needs Ctrl, Alt or Win (Shift alone is ordinary typing).
 */

export const DEFAULT_SHORTCUTS = Object.freeze({
  undo: 'Ctrl+Z',
  redo: 'Ctrl+Y',
  save: 'Ctrl+S',
  saveAs: 'Ctrl+Shift+S',
});

const MODIFIER_ALIASES = new Map([
  ['ctrl', 'ctrl'],
  ['control', 'ctrl'],
  ['alt', 'alt'],
  ['shift', 'shift'],
  ['win', 'win'],
  ['windows', 'win'],
]);

const NAMED_KEYS = new Map([
  ['space', 'Space'],
  ['tab', 'Tab'],
  ['enter', 'Enter'],
  ['backspace', 'Backspace'],
  ['insert', 'Insert'],
  ['delete', 'Delete'],
  ['home', 'Home'],
  ['end', 'End'],
  ['pageup', 'PageUp'],
  ['pagedown', 'PageDown'],
  ['left', 'Left'],
  ['up', 'Up'],
  ['right', 'Right'],
  ['down', 'Down'],
  ['printscreen', 'PrintScreen'],
  ['pause', 'Pause'],
  ['scrolllock', 'ScrollLock'],
  ['num0', 'Num0'],
  ['num1', 'Num1'],
  ['num2', 'Num2'],
  ['num3', 'Num3'],
  ['num4', 'Num4'],
  ['num5', 'Num5'],
  ['num6', 'Num6'],
  ['num7', 'Num7'],
  ['num8', 'Num8'],
  ['num9', 'Num9'],
]);

const PUNCTUATION = new Set([';', '=', ',', '-', '.', '/', '`', '[', '\\', ']', "'"]);

const EVENT_NAMED_KEYS = new Map([
  [' ', 'Space'],
  ['spacebar', 'Space'],
  ['tab', 'Tab'],
  ['enter', 'Enter'],
  ['backspace', 'Backspace'],
  ['insert', 'Insert'],
  ['delete', 'Delete'],
  ['home', 'Home'],
  ['end', 'End'],
  ['pageup', 'PageUp'],
  ['pagedown', 'PageDown'],
  ['arrowleft', 'Left'],
  ['arrowup', 'Up'],
  ['arrowright', 'Right'],
  ['arrowdown', 'Down'],
  ['printscreen', 'PrintScreen'],
  ['pause', 'Pause'],
  ['scrolllock', 'ScrollLock'],
]);

const CODE_KEYS = new Map();
for (let i = 0; i < 26; i++) {
  const letter = String.fromCharCode(65 + i);
  CODE_KEYS.set(`Key${letter}`, letter);
}
for (let i = 0; i < 10; i++) {
  CODE_KEYS.set(`Digit${i}`, String(i));
  CODE_KEYS.set(`Numpad${i}`, `Num${i}`);
}
for (let i = 1; i <= 24; i++) CODE_KEYS.set(`F${i}`, `F${i}`);
for (const [code, key] of [
  ['Space', 'Space'],
  ['Tab', 'Tab'],
  ['Enter', 'Enter'],
  ['NumpadEnter', 'Enter'],
  ['Backspace', 'Backspace'],
  ['Insert', 'Insert'],
  ['Delete', 'Delete'],
  ['Home', 'Home'],
  ['End', 'End'],
  ['PageUp', 'PageUp'],
  ['PageDown', 'PageDown'],
  ['ArrowLeft', 'Left'],
  ['ArrowUp', 'Up'],
  ['ArrowRight', 'Right'],
  ['ArrowDown', 'Down'],
  ['PrintScreen', 'PrintScreen'],
  ['Pause', 'Pause'],
  ['ScrollLock', 'ScrollLock'],
  ['Semicolon', ';'],
  ['Equal', '='],
  ['Comma', ','],
  ['Minus', '-'],
  ['Period', '.'],
  ['Slash', '/'],
  ['Backquote', '`'],
  ['BracketLeft', '['],
  ['Backslash', '\\'],
  ['BracketRight', ']'],
  ['Quote', "'"],
]) {
  CODE_KEYS.set(code, key);
}

function canonicalKey(token) {
  if (typeof token !== 'string' || !token) return null;
  if (token.length === 1) {
    const upper = token.toUpperCase();
    if ((upper >= 'A' && upper <= 'Z') || (upper >= '0' && upper <= '9')) return upper;
    return PUNCTUATION.has(token) ? token : null;
  }
  const named = NAMED_KEYS.get(token.toLowerCase());
  if (named) return named;
  const fn = /^f([1-9]|1\d|2[0-4])$/i.exec(token);
  return fn ? `F${fn[1]}` : null;
}

/** Parses "Ctrl+Shift+S" into a gesture, or null when it is not a valid shortcut. */
export function parseShortcut(text) {
  if (typeof text !== 'string') return null;
  const parts = text
    .split('+')
    .map((part) => part.trim())
    .filter(Boolean);
  if (parts.length < 2) return null;
  const gesture = { ctrl: false, alt: false, shift: false, win: false, key: null };
  for (let i = 0; i < parts.length - 1; i++) {
    const modifier = MODIFIER_ALIASES.get(parts[i].toLowerCase());
    if (!modifier) return null;
    gesture[modifier] = true;
  }
  gesture.key = canonicalKey(parts[parts.length - 1]);
  if (!gesture.key || !(gesture.ctrl || gesture.alt || gesture.win)) return null;
  return gesture;
}

function formatShortcut(gesture) {
  const parts = [];
  if (gesture.ctrl) parts.push('Ctrl');
  if (gesture.alt) parts.push('Alt');
  if (gesture.shift) parts.push('Shift');
  if (gesture.win) parts.push('Win');
  parts.push(gesture.key);
  return parts.join('+');
}

function gestureId(gesture) {
  return `${gesture.ctrl ? 1 : 0}${gesture.alt ? 1 : 0}${gesture.shift ? 1 : 0}${gesture.win ? 1 : 0}:${gesture.key}`;
}

/**
 * Returns formatted shortcuts for the given actions, replacing invalid or duplicate entries
 * with defaults so the actions of one module always stay distinct.
 */
export function normalizeShortcuts(raw, actions = Object.keys(DEFAULT_SHORTCUTS)) {
  const source = raw && typeof raw === 'object' ? raw : {};
  const allowed = actions.filter((action) => DEFAULT_SHORTCUTS[action]);
  const result = {};
  const used = new Set();
  for (const action of allowed) {
    const fallback = parseShortcut(DEFAULT_SHORTCUTS[action]);
    const saved = typeof source[action] === 'string' ? parseShortcut(source[action]) : null;
    let chosen = saved || fallback;
    if (!chosen) continue;
    if (used.has(gestureId(chosen))) {
      chosen = fallback;
      if (used.has(gestureId(chosen))) {
        for (const otherAction of allowed) {
          const other = parseShortcut(DEFAULT_SHORTCUTS[otherAction]);
          if (other && !used.has(gestureId(other))) {
            chosen = other;
            break;
          }
        }
      }
    }
    used.add(gestureId(chosen));
    result[action] = formatShortcut(chosen);
  }
  return result;
}

/** The canonical key name for a KeyboardEvent, or null when its key cannot be a shortcut. */
export function keyFromEvent(event) {
  const code = typeof event?.code === 'string' ? event.code : '';
  if (code.startsWith('Numpad')) {
    const numpad = CODE_KEYS.get(code);
    if (numpad) return numpad;
  }
  const raw = typeof event?.key === 'string' ? event.key : '';
  if (raw.length === 1) {
    const upper = raw.toUpperCase();
    if ((upper >= 'A' && upper <= 'Z') || (upper >= '0' && upper <= '9')) return upper;
    if (PUNCTUATION.has(raw)) return raw;
  }
  const byCode = CODE_KEYS.get(code);
  if (byCode) return byCode;
  if (!raw) return null;
  if (EVENT_NAMED_KEYS.has(raw.toLowerCase())) return EVENT_NAMED_KEYS.get(raw.toLowerCase());
  const fn = /^f([1-9]|1\d|2[0-4])$/i.exec(raw);
  return fn ? `F${fn[1]}` : null;
}

/** The action whose shortcut this keyboard event triggers, or null. */
export function matchShortcut(event, shortcuts) {
  if (!event || event.defaultPrevented) return null;
  const key = keyFromEvent(event);
  if (!key) return null;
  const pressed = {
    ctrl: !!event.ctrlKey,
    alt: !!event.altKey,
    shift: !!event.shiftKey,
    win: !!event.metaKey,
    key,
  };
  const id = gestureId(pressed);
  for (const [action, text] of Object.entries(shortcuts || {})) {
    const gesture = parseShortcut(text);
    if (gesture && gestureId(gesture) === id) return action;
  }
  return null;
}
