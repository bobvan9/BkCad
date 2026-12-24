import { describe, expect, it } from 'vitest';
import {
  DEFAULT_SHORTCUTS,
  keyFromEvent,
  matchShortcut,
  normalizeShortcuts,
  parseShortcut,
} from '../src/lib/shortcuts.js';

const press = (key, options = {}) => ({
  key,
  code: options.code ?? (key.length === 1 ? `Key${key.toUpperCase()}` : ''),
  ctrlKey: false,
  altKey: false,
  shiftKey: false,
  metaKey: false,
  defaultPrevented: false,
  ...options,
});

describe('parseShortcut', () => {
  it('parses modifiers, aliases and key names into a canonical gesture', () => {
    expect(parseShortcut('Ctrl+Shift+S')).toEqual({
      ctrl: true, alt: false, shift: true, win: false, key: 'S',
    });
    expect(parseShortcut(' control + ALT + win + x ')).toEqual({
      ctrl: true, alt: true, shift: false, win: true, key: 'X',
    });
    expect(parseShortcut('Windows+F12')).toEqual({
      ctrl: false, alt: false, shift: false, win: true, key: 'F12',
    });
    expect(parseShortcut('Ctrl+Num5')?.key).toBe('Num5');
    expect(parseShortcut('Alt+PageDown')?.key).toBe('PageDown');
    expect(parseShortcut('Ctrl+;')?.key).toBe(';');
  });

  it('rejects empty, modifier-only, unknown and unprotected shortcuts', () => {
    for (const invalid of [
      null, undefined, 42, '', 'S', 'Ctrl', 'Ctrl+', 'Shift+A',
      'Ctrl+Unknown', 'Ctrl+F25', 'Ctrl+Num10', 'Ctrl+Alt',
    ]) {
      expect(parseShortcut(invalid), String(invalid)).toBeNull();
    }
  });
});

describe('normalizeShortcuts', () => {
  it('fills defaults for missing or malformed input and keeps actions apart', () => {
    expect(normalizeShortcuts()).toEqual(DEFAULT_SHORTCUTS);
    expect(normalizeShortcuts(null)).toEqual(DEFAULT_SHORTCUTS);
    expect(normalizeShortcuts('not-an-object')).toEqual(DEFAULT_SHORTCUTS);
    expect(normalizeShortcuts({ undo: 'bad', redo: 42, save: 'Shift+S', saveAs: null })).toEqual(DEFAULT_SHORTCUTS);
  });

  it('canonicalizes configured values and repairs collisions', () => {
    expect(normalizeShortcuts({
      undo: ' control + u ',
      redo: 'alt+shift+y',
      save: 'win+s',
      saveAs: 'ctrl+alt+shift+x',
    })).toEqual({
      undo: 'Ctrl+U',
      redo: 'Alt+Shift+Y',
      save: 'Win+S',
      saveAs: 'Ctrl+Alt+Shift+X',
    });

    expect(normalizeShortcuts({
      undo: 'Ctrl+U',
      redo: 'Ctrl+U',
      save: 'Ctrl+S',
      saveAs: 'Ctrl+S',
    })).toEqual({
      undo: 'Ctrl+U',
      redo: 'Ctrl+Y',
      save: 'Ctrl+S',
      saveAs: 'Ctrl+Shift+S',
    });

    expect(normalizeShortcuts({
      undo: 'Ctrl+Y',
      redo: 'Ctrl+Y',
    })).toEqual({
      undo: 'Ctrl+Y',
      redo: 'Ctrl+Z',
      save: 'Ctrl+S',
      saveAs: 'Ctrl+Shift+S',
    });
  });

  it('only emits the requested actions', () => {
    expect(normalizeShortcuts({ saveAs: 'Ctrl+Alt+P', save: 'Ctrl+Alt+S' }, ['undo', 'redo', 'save']))
      .toEqual({ undo: 'Ctrl+Z', redo: 'Ctrl+Y', save: 'Ctrl+Alt+S' });
    expect(normalizeShortcuts({ undo: 'Ctrl+U' }, ['undo', 'bogus'])).toEqual({ undo: 'Ctrl+U' });
  });
});

describe('keyFromEvent', () => {
  it('reads letters, digits, named keys and punctuation', () => {
    expect(keyFromEvent({ key: 'a', code: 'KeyA' })).toBe('A');
    expect(keyFromEvent({ key: 'Z' })).toBe('Z');
    expect(keyFromEvent({ key: '4', code: 'Digit4' })).toBe('4');
    expect(keyFromEvent({ key: '', code: 'KeyQ' })).toBe('Q');
    expect(keyFromEvent({ key: 'ArrowLeft', code: 'ArrowLeft' })).toBe('Left');
    expect(keyFromEvent({ key: 'PageDown' })).toBe('PageDown');
    expect(keyFromEvent({ key: ' ', code: 'Space' })).toBe('Space');
    expect(keyFromEvent({ key: 'F5', code: 'F5' })).toBe('F5');
    expect(keyFromEvent({ key: 'f24' })).toBe('F24');
  });

  it('prefers physical numpad codes and falls back to the code for shifted punctuation', () => {
    expect(keyFromEvent({ key: '1', code: 'Numpad1' })).toBe('Num1');
    expect(keyFromEvent({ key: '6', code: 'Numpad6' })).toBe('Num6');
    expect(keyFromEvent({ key: 'Enter', code: 'NumpadEnter' })).toBe('Enter');
    expect(keyFromEvent({ key: ':', code: 'Semicolon' })).toBe(';');
    expect(keyFromEvent({ key: '?', code: 'Slash' })).toBe('/');
    expect(keyFromEvent({ key: '+', code: 'Equal' })).toBe('=');
    expect(keyFromEvent({ key: '_', code: 'Minus' })).toBe('-');
  });

  it('returns null for events without a usable key', () => {
    for (const event of [
      null, undefined, {}, { key: 'Dead', code: '' }, { key: 'Unidentified' },
      { key: 'F25' }, { key: '+', code: 'NumpadAdd' },
    ]) {
      expect(keyFromEvent(event)).toBeNull();
    }
  });
});

describe('matchShortcut', () => {
  const defaults = normalizeShortcuts();

  it('matches configured gestures only when every modifier matches exactly', () => {
    expect(matchShortcut(press('z', { ctrlKey: true }), defaults)).toBe('undo');
    expect(matchShortcut(press('y', { ctrlKey: true }), defaults)).toBe('redo');
    expect(matchShortcut(press('s', { ctrlKey: true }), defaults)).toBe('save');
    expect(matchShortcut(press('S', { ctrlKey: true, shiftKey: true }), defaults)).toBe('saveAs');
    expect(matchShortcut(press('s', { ctrlKey: true, shiftKey: true }), defaults)).toBe('saveAs');

    expect(matchShortcut(press('z', { ctrlKey: true, altKey: true }), defaults)).toBeNull();
    expect(matchShortcut(press('s', { ctrlKey: true, metaKey: true }), defaults)).toBeNull();
    expect(matchShortcut(press('z'), defaults)).toBeNull();
    expect(matchShortcut(press('s', { ctrlKey: true, shiftKey: true, altKey: true }), defaults)).toBeNull();
  });

  it('follows custom Win and punctuation bindings and shifted punctuation', () => {
    expect(matchShortcut(press('s', { metaKey: true }), normalizeShortcuts({ save: 'Win+S' }))).toBe('save');
    expect(matchShortcut(press('s', { metaKey: true, ctrlKey: true }), { save: 'Win+S' })).toBeNull();
    expect(matchShortcut(press(';', { ctrlKey: true, code: 'Semicolon' }), normalizeShortcuts({ undo: 'Ctrl+;' })))
      .toBe('undo');
    expect(matchShortcut(press(':', { ctrlKey: true, shiftKey: true, code: 'Semicolon' }),
      normalizeShortcuts({ undo: 'Ctrl+Shift+;' }))).toBe('undo');
    expect(matchShortcut(press('1', { ctrlKey: true, code: 'Numpad1' }), normalizeShortcuts({ undo: 'Ctrl+Num1' })))
      .toBe('undo');
  });

  it('ignores already handled events, missing bindings and malformed input', () => {
    expect(matchShortcut({ ...press('z', { ctrlKey: true }), defaultPrevented: true }, defaults)).toBeNull();
    expect(matchShortcut(null, defaults)).toBeNull();
    expect(matchShortcut(press('z', { ctrlKey: true }), null)).toBeNull();
    expect(matchShortcut(press('z', { ctrlKey: true }), {})).toBeNull();
    expect(matchShortcut(press('z', { ctrlKey: true }), { undo: 'not-a-shortcut' })).toBeNull();
  });
});
