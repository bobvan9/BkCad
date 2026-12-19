/**
 * Sanitizer for the HTML view.
 *
 * The frame this feeds is the real defence: `sandbox` without `allow-scripts`
 * means no mail script can run. `allow-same-origin` is kept only so the app can
 * measure the sanitized document and size the frame to its content; scripts
 * remain blocked, so the message cannot reach this app's storage or its Puter
 * token. Remote images load directly, as they do in a desktop mail client.
 * This runs anyway, because a typo in a sandbox attribute should not be the
 * difference between a rendered newsletter and a disclosed auth token.
 *
 * It is an allowlist, not a blocklist: an element or attribute that is not
 * named here does not survive, so a tag nobody thought of is dropped by
 * default rather than passed through.
 */

import { misleadingLink, linkHost, disguisedHost } from './linkify.js';


// Layout and text elements real mail is built out of. Tables are in there
// because that is still how most HTML mail is laid out.
const ELEMENTS = new Set([
  'a', 'abbr', 'address', 'article', 'aside', 'b', 'bdi', 'bdo', 'big',
  'blockquote', 'br', 'caption', 'center', 'cite', 'code', 'col',
  'colgroup', 'dd', 'del', 'details', 'dfn', 'div', 'dl', 'dt', 'em',
  'figcaption', 'figure', 'font', 'footer', 'h1', 'h2', 'h3', 'h4', 'h5',
  'h6', 'header', 'hgroup', 'hr', 'i', 'img', 'ins', 'kbd', 'li', 'main',
  'mark', 'nav', 'ol', 'p', 'pre', 'q', 's', 'samp', 'section', 'small',
  'span', 'strike', 'strong', 'style', 'sub', 'summary', 'sup', 'table',
  'tbody', 'td', 'tfoot', 'th', 'thead', 'time', 'tr', 'tt', 'u', 'ul',
  'var', 'wbr',
]);

/**
 * Elements whose content is code, a form, or another document. These go with
 * everything inside them; anything else not on the allowlist is unwrapped
 * instead, because the text inside an unknown container is content while the
 * text inside a <script> is a program.
 */
const DROP_WITH_CONTENT = new Set([
  'applet', 'audio', 'base', 'body', 'button', 'canvas', 'embed', 'form',
  'frame', 'frameset', 'head', 'html', 'iframe', 'input', 'link', 'map',
  'math', 'meta', 'noscript', 'object', 'option', 'script', 'select', 'slot',
  'source', 'svg', 'template', 'textarea', 'title', 'track', 'video',
]);

// Attributes that carry presentation or meaning, and nothing that carries
// behaviour. `target` and `rel` are set by this module, never copied.
const GLOBAL_ATTRS = new Set([
  'align', 'alt', 'bgcolor', 'border', 'cellpadding', 'cellspacing', 'class',
  'color', 'colspan', 'dir', 'face', 'height', 'hspace', 'id', 'lang',
  'rowspan', 'size', 'span', 'start', 'style', 'title', 'type', 'valign',
  'vspace', 'width',
]);

const URL_ATTRS = { a: 'href', img: 'src' };

// The only schemes a mail body may point at. `javascript:` and `data:` in an
// href would be a real vulnerability; `data:` is allowed for an image, and
// only for an image.
const LINK_SCHEMES = /^(https?:|mailto:)/i;
const IMAGE_SCHEMES = /^(https?:|data:image\/(png|jpeg|jpg|gif|webp|avif|bmp|x-icon|svg\+xml);)/i;

// Whitespace and control characters are stripped before a scheme is judged:
// "java<tab>script:alert(1)" is javascript:, and so is " JavaScript:".
const scheme = (value = '') => String(value)
  .replace(/[\u0000-\u0020\u00a0\u1680\u2000-\u200f\u2028-\u202f\u205f\u3000\ufeff]/g, '')
  .toLowerCase();

// CSS that is executable somewhere, or that pulls in another stylesheet.
const EXECUTABLE_CSS = /expression\(|javascript:|behaviou?r\s*:|-moz-binding|@import/i;

/** Executable CSS empties the whole declaration. */
const safeStyle = (value = '') => (EXECUTABLE_CSS.test(value) ? '' : value);

const collectComments = (root) => {
  const found = [];
  const walk = (node) => {
    for (const child of [...node.childNodes]) {
      if (child.nodeType === 8) found.push(child);
      else if (child.nodeType === 1) walk(child);
    }
  };
  walk(root);
  return found;
};

const sanitizeLink = (element) => {
  const href = element.getAttribute('href') ?? '';
  if (!LINK_SCHEMES.test(scheme(href))) {
    element.removeAttribute('href');
    return;
  }
  // A mail link always leaves the frame, and must not be able to reach back
  // into whatever opened it.
  element.setAttribute('target', '_blank');
  element.setAttribute('rel', 'noopener noreferrer');
  // Hovering shows the real target rather than whatever title the message
  // chose for it.
  element.setAttribute('title', href.trim());

  // A link whose text claims one host and whose href points at another is the
  // shape of every phishing link there has ever been. The real host goes next
  // to it, as text, so the reader can see the difference. So is an href that
  // names its host in a form other than the one the browser connects to -- a
  // homograph, or userinfo in front of the real host -- whatever its text says.
  if (misleadingLink(element.textContent ?? '', href) || disguisedHost(href)) {
    element.after(element.ownerDocument.createTextNode(` (${linkHost(href)})`));
  }
};

const sanitizeImage = (element, { resolveCid }) => {
  const src = element.getAttribute('src') ?? '';
  const cleaned = scheme(src);

  if (cleaned.startsWith('cid:')) {
    // An inline image is part of the message, not remote content, so it is
    // rewritten to the bytes that came with it.
    const id = src.trim().slice(4).replace(/^</, '').replace(/>$/, '');
    const resolved = resolveCid?.(id);
    // The part declares its own Content-Type, and this is going into an
    // `img` src: anything that is not an image data: URL has no business
    // here, whatever the message said it was.
    if (resolved && /^data:image\//i.test(resolved)) element.setAttribute('src', resolved);
    else element.removeAttribute('src');
    return;
  }

  if (!IMAGE_SCHEMES.test(cleaned)) element.removeAttribute('src');
};

/**
 * sanitizeHtml(html, { resolveCid })
 *
 * `resolveCid(cid)` turns a `cid:` reference into a data: URL from the
 * matching MIME part -- without it, inline images show as broken. Remote
 * http(s) images are kept and load directly.
 */
export function sanitizeHtml(html, { resolveCid = null } = {}) {
  // A missing body is nothing to render, not the string "null".
  const doc = new DOMParser().parseFromString(html == null ? '' : String(html), 'text/html');
  if (!doc.body) return '';

  // Most newsletters put their CSS in <head><style>, and only the body is
  // returned -- so the styles are moved into it, in order, before anything is
  // judged. They are sanitized with everything else.
  for (const style of [...(doc.head?.querySelectorAll('style') ?? [])].reverse()) {
    doc.body.prepend(style);
  }

  // A comment can hide markup from a naive parser, and no comment in a mail
  // body is worth keeping.
  for (const comment of collectComments(doc.body)) comment.remove();

  for (const element of [...doc.body.querySelectorAll('*')]) {
    // A node inside something already removed went with it.
    if (!doc.body.contains(element)) continue;

    const tag = element.tagName?.toLowerCase();
    if (!ELEMENTS.has(tag)) {
      if (DROP_WITH_CONTENT.has(tag)) element.remove();
      else element.replaceWith(...element.childNodes);
      continue;
    }

    const urlAttr = URL_ATTRS[tag];
    for (const attr of [...element.attributes]) {
      const name = attr.name.toLowerCase();
      if (name === urlAttr) continue;
      // Every on* handler goes, whether or not the allowlist would have kept
      // the attribute.
      if (name.startsWith('on') || !GLOBAL_ATTRS.has(name)) {
        element.removeAttribute(attr.name);
        continue;
      }
      if (name === 'style') {
        const safe = safeStyle(attr.value);
        if (safe) element.setAttribute('style', safe);
        else element.removeAttribute('style');
      }
    }

    if (tag === 'a') sanitizeLink(element);
    if (tag === 'img') sanitizeImage(element, { resolveCid });
    if (tag === 'style') {
      element.textContent = safeStyle(element.textContent || '');
    }
  }

  return doc.body.innerHTML;
}
