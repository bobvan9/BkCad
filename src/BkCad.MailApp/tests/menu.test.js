import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { attachMenu, openContextMenu } from '../src/ui/menu.js';
import { el } from '../src/ui/dom.js';

/** The dropdown behind the settings and account buttons. */

let anchor;
let button;

const open = () => button.click();
const items = () => [...document.querySelectorAll('.menu [role^="menuitem"]')];
const roles = () => items().map((node) => node.getAttribute('role'));

beforeEach(() => {
  button = el('button', { type: 'button' }, 'Settings');
  anchor = el('div.menu-anchor', {}, button);
  document.body.append(anchor);
});

afterEach(() => {
  anchor.remove();
  document.querySelectorAll('.context-menu').forEach((node) => node.remove());
});

describe('attachMenu', () => {
  it('opens and closes on the trigger, and says so', () => {
    attachMenu(button, () => [{ label: 'One', onSelect: () => {} }]);
    expect(button.getAttribute('aria-expanded')).toBe('false');
    open();
    expect(items()).toHaveLength(1);
    expect(button.getAttribute('aria-expanded')).toBe('true');
    button.click();
    expect(document.querySelector('.menu')).toBeNull();
    expect(button.getAttribute('aria-expanded')).toBe('false');
  });

  it('builds the items fresh on every open', () => {
    let label = 'First';
    attachMenu(button, () => [{ label, onSelect: () => {} }]);
    open();
    expect(items()[0].textContent).toBe('First');
    button.click();
    label = 'Second';
    open();
    expect(items()[0].textContent).toBe('Second');
  });

  it('tells a choice between several apart from a setting that is on or off', () => {
    attachMenu(button, () => [
      { header: 'Theme' },
      { label: 'Light', checked: true, onSelect: () => {} },
      { label: 'Dark', checked: false, onSelect: () => {} },
      { separator: true },
      { label: 'Notify me', checked: false, toggle: true, onSelect: () => {} },
      { label: 'Sign out', onSelect: () => {} },
    ]);
    open();
    expect(roles()).toEqual([
      'menuitemradio', 'menuitemradio', 'menuitemcheckbox', 'menuitem',
    ]);
    expect(items().map((node) => node.getAttribute('aria-checked')))
      .toEqual(['true', 'false', 'false', null]);
    expect(document.querySelectorAll('.menu-header')).toHaveLength(1);
    expect(document.querySelectorAll('.menu-sep')).toHaveLength(1);
  });

  it('is named after its button, and groups the items under each caption', () => {
    attachMenu(button, () => [
      { header: 'Theme' },
      { label: 'Light', checked: true, onSelect: () => {} },
      { label: 'Dark', checked: false, onSelect: () => {} },
      { header: 'Density' },
      { label: 'Comfortable', checked: true, onSelect: () => {} },
      { separator: true },
      { label: 'Sign out', onSelect: () => {} },
    ]);
    open();
    const menu = document.querySelector('.menu');
    expect(menu.getAttribute('aria-label')).toBe('Settings');
    const groups = [...menu.querySelectorAll('[role="group"]')];
    const name = (group) => document.getElementById(group.getAttribute('aria-labelledby')).textContent;
    expect(groups.map(name)).toEqual(['Theme', 'Density']);
    // One checked choice per group, not three in one set.
    expect(groups.map((group) => group.querySelectorAll('[aria-checked="true"]').length)).toEqual([1, 1]);
    // What follows a separator belongs to no caption.
    expect(items().at(-1).closest('[role="group"]')).toBeNull();
    // The arrow keys still reach every item.
    expect(items()).toHaveLength(4);
  });

  it('runs the item, closes, and gives focus back to the trigger', () => {
    let ran = 0;
    attachMenu(button, () => [{ label: 'One', onSelect: () => { ran++; } }]);
    open();
    items()[0].click();
    expect(ran).toBe(1);
    expect(document.querySelector('.menu')).toBeNull();
    expect(document.activeElement).toBe(button);
  });

  it('wraps the arrow keys around the items', () => {
    attachMenu(button, () => [
      { label: 'One', onSelect: () => {} },
      { label: 'Two', onSelect: () => {} },
    ]);
    open();
    expect(document.activeElement).toBe(items()[0]);
    const press = (key) => document.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true }));
    press('ArrowDown');
    expect(document.activeElement).toBe(items()[1]);
    press('ArrowDown');
    expect(document.activeElement).toBe(items()[0]);
    press('ArrowUp');
    expect(document.activeElement).toBe(items()[1]);
    press('Home');
    expect(document.activeElement).toBe(items()[0]);
    press('End');
    expect(document.activeElement).toBe(items()[1]);
  });

  it('closes on Escape without letting it reach anything behind', () => {
    attachMenu(button, () => [{ label: 'One', onSelect: () => {} }]);
    open();
    let behind = 0;
    const listener = () => { behind++; };
    document.addEventListener('keydown', listener);
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
    document.removeEventListener('keydown', listener);
    expect(document.querySelector('.menu')).toBeNull();
    expect(behind).toBe(0);
  });
});

describe('leaving the menu with the keyboard', () => {
  const press = (key) => document.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }));

  it('closes on Tab and hands focus back to the trigger, so Tab carries on from there', () => {
    attachMenu(button, () => [
      { label: 'One', onSelect: () => {} },
      { label: 'Two', onSelect: () => {} },
    ]);
    open();
    expect(document.activeElement).toBe(items()[0]);
    const event = new KeyboardEvent('keydown', { key: 'Tab', bubbles: true, cancelable: true });
    document.dispatchEvent(event);
    expect(document.querySelector('.menu')).toBeNull();
    expect(button.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(button);
    // The browser's own Tab is left to move focus on from the trigger.
    expect(event.defaultPrevented).toBe(false);
  });

  it('closes when focus lands somewhere else on the page', () => {
    const elsewhere = el('button', { type: 'button' }, 'Elsewhere');
    document.body.append(elsewhere);
    attachMenu(button, () => [{ label: 'One', onSelect: () => {} }]);
    open();
    const item = items()[0];
    item.dispatchEvent(new FocusEvent('focusout', { bubbles: true, relatedTarget: elsewhere }));
    expect(document.querySelector('.menu')).toBeNull();
    elsewhere.remove();
  });

  it('stays open while focus moves between its own items, or reports no destination', () => {
    attachMenu(button, () => [
      { label: 'One', onSelect: () => {} },
      { label: 'Two', onSelect: () => {} },
    ]);
    open();
    const [one, two] = items();
    one.dispatchEvent(new FocusEvent('focusout', { bubbles: true, relatedTarget: two }));
    expect(document.querySelector('.menu')).not.toBeNull();
    // A click on an item in a browser that does not focus buttons.
    one.dispatchEvent(new FocusEvent('focusout', { bubbles: true, relatedTarget: null }));
    expect(document.querySelector('.menu')).not.toBeNull();
    press('Escape');
  });
});

describe('openContextMenu', () => {
  const menuItems = () => [...document.querySelectorAll('.context-menu [role^="menuitem"]')];
  const press = (key, target = document.activeElement) => {
    const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true });
    (target ?? document).dispatchEvent(event);
    return event;
  };
  const entries = (onPick = () => {}) => [
    { label: 'Paste', icon: 'paste', onSelect: () => onPick('paste') },
    { label: 'Clear', icon: 'eraser', danger: true, onSelect: () => onPick('clear') },
    { label: 'Save as draft', icon: 'save', onSelect: () => onPick('save') },
  ];

  let surface;
  beforeEach(() => {
    surface = el('div.modal-root');
    document.body.append(surface);
  });
  afterEach(() => {
    surface.remove();
  });

  it('opens at the pointer inside its surface, named, with the first item focused', () => {
    const menu = openContextMenu(entries(), { x: 40, y: 30, container: surface, label: 'Compose' });
    const popup = surface.querySelector('.context-menu');
    expect(popup).not.toBeNull();
    expect(popup.getAttribute('role')).toBe('menu');
    expect(popup.getAttribute('aria-label')).toBe('Compose');
    expect(menuItems().map((node) => node.textContent.trim()))
      .toEqual(['Paste', 'Clear', 'Save as draft']);
    expect(popup.style.left).toBe('40px');
    expect(popup.style.top).toBe('30px');
    expect(document.activeElement).toBe(menuItems()[0]);
    expect(menuItems()[0].querySelector('.menu-item-icon svg')).not.toBeNull();
    expect(menuItems()[1].classList.contains('danger')).toBe(true);
    menu.close();
  });

  it('is pulled back inside the window when opened near an edge', () => {
    const width = window.innerWidth || document.documentElement?.clientWidth || 0;
    const height = window.innerHeight || document.documentElement?.clientHeight || 0;
    expect(width).toBeGreaterThan(0);
    expect(height).toBeGreaterThan(0);
    const menu = openContextMenu(entries(), { x: width + 200, y: height + 200, container: surface });
    expect(menu.popup.style.left).toBe(`${width - 8}px`);
    expect(menu.popup.style.top).toBe(`${height - 8}px`);
    menu.close();
    const negative = openContextMenu(entries(), { x: -20, y: -20, container: surface });
    expect(negative.popup.style.left).toBe('8px');
    expect(negative.popup.style.top).toBe('8px');
    negative.close();
  });

  it('takes the item, closes the menu, and runs the action after it has gone', () => {
    const picked = [];
    let stillOpen = null;
    openContextMenu([
      { label: 'One', onSelect: () => picked.push('one') },
      { label: 'Two', onSelect: () => { stillOpen = document.querySelector('.context-menu'); picked.push('two'); } },
    ], { container: surface });
    menuItems()[1].click();
    expect(picked).toEqual(['two']);
    expect(stillOpen).toBeNull();
    expect(document.querySelector('.context-menu')).toBeNull();
  });

  it('closes on Escape without letting it reach what is behind, and returns focus to the opener', () => {
    const opener = el('button', { type: 'button' }, 'Opener');
    surface.append(opener);
    opener.focus();
    let behind = 0;
    const listener = () => { behind++; };
    document.addEventListener('keydown', listener);
    openContextMenu(entries(), { container: surface });
    expect(document.activeElement).toBe(menuItems()[0]);
    const event = press('Escape');
    document.removeEventListener('keydown', listener);
    expect(event.defaultPrevented).toBe(true);
    expect(behind).toBe(0);
    expect(document.querySelector('.context-menu')).toBeNull();
    expect(document.activeElement).toBe(opener);
  });

  it('closes on Tab and puts focus back on the opener so Tab carries on from there', () => {
    const opener = el('button', { type: 'button' }, 'Opener');
    surface.append(opener);
    opener.focus();
    openContextMenu(entries(), { container: surface });
    const event = press('Tab');
    expect(event.defaultPrevented).toBe(false);
    expect(document.querySelector('.context-menu')).toBeNull();
    expect(document.activeElement).toBe(opener);
  });

  it('closes on a press outside, but stays open for one inside it', () => {
    const opener = el('button', { type: 'button' }, 'Opener');
    surface.append(opener);
    const menu = openContextMenu(entries(), { container: surface });
    menuItems()[1].dispatchEvent(new MouseEvent('pointerdown', { bubbles: true }));
    expect(document.querySelector('.context-menu')).not.toBeNull();
    opener.dispatchEvent(new MouseEvent('pointerdown', { bubbles: true }));
    expect(document.querySelector('.context-menu')).toBeNull();
  });

  it('replaces an earlier context menu and reports each close once', () => {
    let firstCloses = 0;
    const first = openContextMenu(entries(), { container: surface, onClose: () => { firstCloses++; } });
    const second = openContextMenu(entries(), { container: surface });
    expect(document.querySelectorAll('.context-menu')).toHaveLength(1);
    expect(firstCloses).toBe(1);
    expect(first.popup.isConnected).toBe(false);
    second.close();
    second.close();
    expect(firstCloses).toBe(1);
    first.close();
    expect(firstCloses).toBe(1);
  });

  it('walks the items with the arrow keys, Home and End', () => {
    openContextMenu(entries(), { container: surface });
    press('ArrowDown');
    expect(document.activeElement).toBe(menuItems()[1]);
    press('ArrowDown');
    expect(document.activeElement).toBe(menuItems()[2]);
    press('ArrowDown');
    expect(document.activeElement).toBe(menuItems()[0]);
    press('ArrowUp');
    expect(document.activeElement).toBe(menuItems()[2]);
    press('Home');
    expect(document.activeElement).toBe(menuItems()[0]);
    press('End');
    expect(document.activeElement).toBe(menuItems()[2]);
  });
});
