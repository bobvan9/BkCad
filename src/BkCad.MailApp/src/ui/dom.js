import { t } from '../lib/i18n.js';

const RAW = Symbol('raw');
const TR_ATTRS = new Set(['title', 'aria-label', 'placeholder', 'aria-placeholder']);

/** Marks text that is user data (a name, subject, filename) so `el` leaves it be. */
export function raw(value) {
  if (Array.isArray(value)) return value.map(raw);
  if (value === null || value === undefined || value === false) return value;
  return { [RAW]: true, value: String(value) };
}

const isRaw = (value) => typeof value === 'object' && value !== null && value[RAW] === true;

// Children are written as `condition && el(...)`, so every falsy value a
// short-circuit can yield has to be dropped, not just `false`.
function childValue(child) {
  if (!child) return null;
  if (child instanceof Node) return child;
  if (isRaw(child)) return String(child.value);
  return t(String(child));
}

/** Tiny element builder: el('button.btn.btn-primary', { onclick }, children...) */
export function el(spec, attrs = {}, ...children) {
  const [tag, ...classes] = spec.split('.');
  const node = document.createElement(tag || 'div');
  if (classes.length) node.className = classes.join(' ');

  for (const [k, v] of Object.entries(attrs || {})) {
    if (v === null || v === undefined || v === false) continue;
    if (k.startsWith('on') && typeof v === 'function') {
      node.addEventListener(k.slice(2), v);
    } else if (k === 'html') {
      node.innerHTML = v;
    } else if (k === 'dataset') {
      Object.assign(node.dataset, v);
    } else if (k === 'style' && typeof v === 'object') {
      for (const [prop, value] of Object.entries(v)) {
        // A CSS custom property is not an IDL attribute on the style object,
        // so assigning it there does nothing at all: it lands as a plain
        // expando and the declaration is never written. Every avatar built
        // this way fell back to the default hue, which is why senders in the
        // reader were all the same blue while the same senders in the list --
        // set through setProperty -- each had their own colour.
        if (prop.startsWith('--')) node.style.setProperty(prop, value);
        else node.style[prop] = value;
      }
    } else if (k in node && k !== 'list' && k !== 'form') {
      node[k] = TR_ATTRS.has(k) && typeof v === 'string' ? t(v) : v;
    } else {
      const value = TR_ATTRS.has(k) && typeof v === 'string' ? t(v) : v;
      node.setAttribute(k, value === true ? '' : value);
    }
  }

  appendUi(node, children);
  return node;
}

export function append(node, children) {
  for (const child of children.flat(Infinity)) {
    if (!child) continue;
    node.append(child instanceof Node ? child : document.createTextNode(String(isRaw(child) ? child.value : child)));
  }
  return node;
}

/** `el` with its own strings translated; kept for the shared builder. */
export function appendUi(node, children) {
  for (const child of children.flat(Infinity)) {
    const value = childValue(child);
    if (value === null) continue;
    node.append(value instanceof Node ? value : document.createTextNode(value));
  }
  return node;
}

export function clear(node) {
  node.replaceChildren();
  return node;
}
