/**
 * The ribbon across the top of the editor, drawn like the 2D workspace's ribbon: tabs switch
 * between pages of commands, and each page is a row of titled panels holding large buttons
 * and columns of small ones. A button runs its command or opens a popup menu. Labels,
 * pressed, disabled and hidden states come from the definitions and are read again whenever
 * refresh() runs.
 */
import { el, icon, formatShortcut } from '../lib/ui.js';
import { openMenu } from '../lib/menu.js';
import { t } from '../lib/i18n.js';
import { hasToolIcon, toolIcon } from './icons.js';

const COLLAPSE_KEY = 'pdf-editor:ribbon-collapsed';
const COLUMN = 3;

const valueOf = (value) => (typeof value === 'function' ? value() : value);
/** A single-colour icon for a command: its drawn glyph when it has one, else a line icon. */
function glyph(name, size) {
  if (!name) return null;
  return hasToolIcon(name)
    ? toolIcon(name, size, { color: false })
    : icon(name, size, { plain: true });
}

/**
 * tabs: [{ id, label, panels: [{ title, items: [item | { col: [item, ...] }] }] }]
 * item: { id, size ('big' default | 'small'), label (string | () => string), icon,
 *         run(event, button), menu() -> menu items, menuAlign, menuWidth, tool, shortcut,
 *         title, pressed() -> bool, disabled() -> bool, hidden() -> bool, danger }
 * Consecutive small items run together into columns of up to three; { col: [...] } starts a
 * column of its own.
 */
export function createRibbon({
  tabs,
  label = 'Ribbon',
  end = [],
  onTab = null,
  onCollapse = null,
} = {}) {
  let collapsed = false;
  try {
    collapsed = localStorage.getItem(COLLAPSE_KEY) === '1';
  } catch {
    /* Storage may be unavailable; the ribbon then always starts expanded. */
  }
  let selectedId = tabs[0]?.id ?? null;
  const entries = [];
  const itemButtons = new Map();
  const tabButtons = new Map();
  const pages = new Map();

  const ribbon = el('div', { class: 'ribbon', role: 'region', 'aria-label': label });

  const collapseIcon = el('span', { class: 'rb-collapse-icon', 'aria-hidden': 'true' });
  const collapseButton = el(
    'button',
    { type: 'button', class: 'rb-collapse', onclick: () => setCollapsed(!collapsed) },
    collapseIcon,
  );
  const tabStrip = el('div', { class: 'rb-tabs', role: 'tablist', 'aria-label': label });
  const endStrip = el('div', { class: 'rb-tabs-end' }, ...end, collapseButton);
  tabStrip.append(endStrip);

  const body = el('div', { class: 'rb-body' });
  const arrowLeft = el(
    'button',
    {
      type: 'button',
      class: 'rb-scroll rb-scroll-left',
      tabindex: -1,
      'aria-label': 'Scroll the ribbon left',
      onclick: () => scrollBody(-1),
    },
    icon('ChevronLeft', 16, { plain: true }),
  );
  const arrowRight = el(
    'button',
    {
      type: 'button',
      class: 'rb-scroll rb-scroll-right',
      tabindex: -1,
      'aria-label': 'Scroll the ribbon right',
      onclick: () => scrollBody(1),
    },
    icon('ChevronRight', 16, { plain: true }),
  );
  arrowLeft.hidden = arrowRight.hidden = true;
  ribbon.append(tabStrip, body, arrowLeft, arrowRight);

  function buildItem(def, big) {
    const ico = el('span', { class: 'rb-ico', 'aria-hidden': 'true' });
    const labelEl = el('span', { class: 'rb-label' });
    const button = el(
      'button',
      {
        type: 'button',
        class: `rb-item ${big ? 'rb-big' : 'rb-small'}${def.danger ? ' rb-danger' : ''}`,
        'data-rb-id': def.id ?? null,
      },
      ico,
      labelEl,
    );
    const drawing = glyph(def.icon, big ? 30 : 16);
    if (drawing) ico.append(drawing);
    if (def.tool) button.dataset.tool = def.tool;
    if (def.pressed !== undefined) button.setAttribute('aria-pressed', 'false');
    if (def.menu) {
      button.setAttribute('aria-haspopup', 'menu');
      button.setAttribute('aria-expanded', 'false');
      button.append(
        el(
          'span',
          { class: 'rb-caret', 'aria-hidden': 'true' },
          icon('ChevronDown', 12, { plain: true }),
        ),
      );
    }
    const entry = { def, button, labelEl, text: null, tip: null, on: null };
    button.addEventListener('click', (event) => {
      if (button.disabled) return;
      if (def.menu) {
        openMenu({
          anchor: button,
          items: def.menu() || [],
          align: def.menuAlign || 'start',
          label: entry.text || t(String(valueOf(def.label) ?? '')),
          minWidth: def.menuWidth || 220,
        });
        return;
      }
      def.run?.(event, button);
    });
    entries.push(entry);
    if (def.id) itemButtons.set(def.id, button);
    return button;
  }

  function buildPanel(panel) {
    const row = el('div', { class: 'rb-panel-items' });
    let column = null;
    const flush = () => {
      if (!column) return;
      row.append(column);
      column = null;
    };
    for (const entry of panel.items) {
      if (!entry) continue;
      if (Array.isArray(entry.col)) {
        flush();
        row.append(
          el(
            'div',
            { class: 'rb-col' },
            ...entry.col.slice(0, COLUMN).map((def) => buildItem(def, false)),
          ),
        );
        continue;
      }
      if (entry.size === 'small') {
        if (!column) column = el('div', { class: 'rb-col' });
        column.append(buildItem(entry, false));
        if (column.children.length >= COLUMN) flush();
        continue;
      }
      flush();
      row.append(buildItem(entry, true));
    }
    flush();
    return el(
      'section',
      { class: 'rb-panel', 'aria-label': panel.title },
      row,
      el('div', { class: 'rb-panel-title' }, panel.title),
    );
  }

  tabs.forEach((tab, index) => {
    const page = el(
      'div',
      {
        class: 'rb-page',
        role: 'tabpanel',
        id: `rb-page-${tab.id}`,
        'aria-labelledby': `rb-tab-${tab.id}`,
      },
      ...tab.panels.map(buildPanel),
    );
    page.hidden = true;
    pages.set(tab.id, page);
    body.append(page);

    const tabButton = el(
      'button',
      {
        type: 'button',
        class: 'rb-tab',
        role: 'tab',
        id: `rb-tab-${tab.id}`,
        'aria-controls': `rb-page-${tab.id}`,
        'aria-selected': 'false',
        tabindex: -1,
        onclick: () => select(tab.id, { expand: true }),
        onkeydown: (event) => onTabKey(event, index),
      },
      t(tab.label),
    );
    tabButtons.set(tab.id, tabButton);
    tabStrip.insertBefore(tabButton, endStrip);
  });

  function renderCollapsed() {
    ribbon.classList.toggle('rb-collapsed', collapsed);
    const tip = t(collapsed ? 'Expand the ribbon' : 'Minimize the ribbon');
    collapseButton.title = tip;
    collapseButton.setAttribute('aria-label', tip);
    collapseButton.setAttribute('aria-expanded', String(!collapsed));
    collapseIcon.replaceChildren(icon(collapsed ? 'ChevronDown' : 'ChevronUp', 16, { plain: true }));
  }

  function setCollapsed(on) {
    const next = !!on;
    if (next === collapsed) return;
    collapsed = next;
    renderCollapsed();
    try {
      localStorage.setItem(COLLAPSE_KEY, collapsed ? '1' : '0');
    } catch {
      /* Storage may be unavailable; collapsing still works for this window. */
    }
    if (collapsed) arrowLeft.hidden = arrowRight.hidden = true;
    else updateOverflow();
    onCollapse?.(collapsed);
  }

  function select(id, { focus = false, expand = false } = {}) {
    if (!pages.has(id)) return;
    if (expand && collapsed) setCollapsed(false);
    const changed = selectedId !== id;
    selectedId = id;
    for (const [key, tabButton] of tabButtons) {
      const on = key === id;
      tabButton.setAttribute('aria-selected', String(on));
      tabButton.tabIndex = on ? 0 : -1;
    }
    for (const [key, page] of pages) page.hidden = key !== id;
    if (focus) tabButtons.get(id)?.focus({ preventScroll: true });
    if (changed) {
      body.scrollLeft = 0;
      updateOverflow();
      onTab?.(id);
    }
  }

  function onTabKey(event, index) {
    if (event.altKey || event.ctrlKey || event.metaKey) return;
    if (event.key === 'ArrowDown') {
      // A collapsed ribbon opens on the tab that has the focus, as a click does.
      if (!collapsed) return;
      event.preventDefault();
      event.stopPropagation();
      setCollapsed(false);
      return;
    }
    let next = null;
    if (event.key === 'ArrowRight') next = (index + 1) % tabs.length;
    else if (event.key === 'ArrowLeft') next = (index - 1 + tabs.length) % tabs.length;
    else if (event.key === 'Home') next = 0;
    else if (event.key === 'End') next = tabs.length - 1;
    if (next === null) return;
    event.preventDefault();
    event.stopPropagation();
    select(tabs[next].id, { focus: true, expand: true });
  }

  /** Narrower than its commands: the small buttons drop their names, as in the 2D ribbon. */
  function updateOverflow() {
    if (collapsed) {
      arrowLeft.hidden = arrowRight.hidden = true;
      return;
    }
    ribbon.classList.remove('rb-compact');
    const page = pages.get(selectedId);
    const over = !!page && body.clientWidth > 0 && page.scrollWidth > body.clientWidth + 1;
    if (over) ribbon.classList.add('rb-compact');
    syncArrows();
  }

  function syncArrows() {
    const max = body.scrollWidth - body.clientWidth;
    const over = max > 1 && !collapsed;
    const left = over && body.scrollLeft > 1;
    const right = over && body.scrollLeft < max - 1;
    if (arrowLeft.hidden !== !left) arrowLeft.hidden = !left;
    if (arrowRight.hidden !== !right) arrowRight.hidden = !right;
  }

  function scrollBody(direction) {
    body.scrollLeft += Math.round(direction * Math.max(120, body.clientWidth * 0.6));
  }

  /** Read every button's state and name from its definition again. */
  function refresh() {
    for (const entry of entries) {
      const { def, button } = entry;
      if (def.hidden !== undefined) {
        const hide = !!valueOf(def.hidden);
        if (button.hidden !== hide) button.hidden = hide;
      }
      if (def.disabled !== undefined) {
        const off = !!valueOf(def.disabled);
        if (button.disabled !== off) button.disabled = off;
      }
      if (def.pressed !== undefined) {
        const on = !!valueOf(def.pressed);
        if (on !== entry.on) {
          entry.on = on;
          button.classList.toggle('rb-on', on);
          button.setAttribute('aria-pressed', String(on));
        }
      }
      const text = t(String(valueOf(def.label) ?? ''));
      if (text !== entry.text) {
        entry.text = text;
        entry.labelEl.textContent = text;
        button.setAttribute('aria-label', text);
      }
      const tip =
        def.title !== undefined
          ? t(String(valueOf(def.title) ?? ''))
          : def.shortcut
            ? `${text} (${formatShortcut(def.shortcut)})`
            : text;
      if (tip !== entry.tip) {
        entry.tip = tip;
        button.title = tip;
      }
    }
    updateOverflow();
  }

  body.addEventListener(
    'wheel',
    (event) => {
      if (body.scrollWidth <= body.clientWidth + 1) return;
      const delta = Math.abs(event.deltaY) > Math.abs(event.deltaX) ? event.deltaY : event.deltaX;
      if (!delta) return;
      body.scrollLeft += delta;
      event.preventDefault();
    },
    { passive: false },
  );
  body.addEventListener('scroll', syncArrows, { passive: true });
  const observer = new ResizeObserver(() => updateOverflow());
  observer.observe(ribbon);

  renderCollapsed();
  select(selectedId);
  updateOverflow();

  return {
    root: ribbon,
    get selected() {
      return selectedId;
    },
    get collapsed() {
      return collapsed;
    },
    select,
    refresh,
    setCollapsed,
    button: (id) => itemButtons.get(id) || null,
    // Runs a ribbon item by id as a click does; false when the item is missing, hidden or disabled.
    run: (id) => {
      const button = itemButtons.get(id);
      if (!button || button.disabled || button.hidden) return false;
      button.click();
      return true;
    },
    tabButton: (id) => tabButtons.get(id) || null,
    destroy: () => observer.disconnect(),
  };
}
