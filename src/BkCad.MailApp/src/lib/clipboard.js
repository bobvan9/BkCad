/**
 * Reading what the user last copied, for the compose dialog's context menu.
 *
 * In the BkCad desktop the page cannot reach files copied in Explorer through
 * `navigator.clipboard`, so the host reads the Windows clipboard and hands
 * files over in chunks by id. A standalone browser answers from
 * `navigator.clipboard.read()`, falling back to `readText()`.
 *
 * Returns `{ text, html, files, images, image }`: text was copied, or files (a
 * copied image counts as `image.png`), or neither. `images` are the pictures a
 * copied worksheet put in its cells -- the host hands over their bytes because
 * the markup only carries a `file:` link the page cannot follow -- and `image`
 * is the bitmap of the whole copied selection, for "paste as picture". Files
 * carry a lazy `read()` so the compose dialog can enforce its size limit
 * before any bytes are moved.
 */
import { hostAvailable, request } from './host.js';

const HOST_CHUNK = 256 * 1024;

/** Decode the base64 the host bridge uses for bytes. */
export const base64ToBytes = (text) => {
  if (!text) return new Uint8Array(0);
  const binary = atob(text);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
  return bytes;
};

const joinParts = (parts, total) => {
  if (parts.length === 1) return parts[0];
  const out = new Uint8Array(total);
  let at = 0;
  for (const part of parts) {
    out.set(part, at);
    at += part.length;
  }
  return out;
};

const readHostFile = async (entry) => {
  const parts = [];
  let total = 0;
  try {
    for (let offset = 0; offset < entry.size; offset += HOST_CHUNK) {
      const { data } = await request('clipboard.file-read', {
        file: entry.id, offset, count: Math.min(HOST_CHUNK, entry.size - offset),
      });
      const bytes = base64ToBytes(data);
      if (!bytes.length) break;
      parts.push(bytes);
      total += bytes.length;
    }
  } finally {
    request('clipboard.file-done', { file: entry.id }).catch(() => {});
  }
  return joinParts(parts, total);
};

const hostEntry = (entry) => ({
  id: entry.id,
  name: entry.name || 'image.png',
  type: entry.type || '',
  size: Number(entry.size) || 0,
  read: () => readHostFile(entry),
});

const hostClipboard = async () => {
  const answer = await request('clipboard.read');
  if (answer?.kind === 'html' && typeof answer.html === 'string') {
    return {
      text: typeof answer.text === 'string' ? answer.text : '',
      html: answer.html,
      files: [],
      images: Array.isArray(answer.images) ? answer.images.map(hostEntry) : [],
      image: answer.image ? hostEntry(answer.image) : null,
    };
  }
  if (answer?.kind === 'text' && typeof answer.text === 'string') {
    return { text: answer.text, files: [], images: [], image: null };
  }
  if (answer?.kind === 'files' && Array.isArray(answer.files)) {
    return {
      text: '',
      files: answer.files.map((entry) => ({
        name: entry.name || 'attachment',
        type: entry.type || '',
        size: Number(entry.size) || 0,
        read: () => readHostFile(entry),
      })),
      images: [],
      image: null,
    };
  }
  return { text: '', files: [], images: [], image: null };
};

const extensionFor = (type) => {
  const sub = String(type).split('/')[1]?.split(';')[0]?.trim().toLowerCase() || '';
  if (sub === 'jpeg') return 'jpg';
  return sub.replace(/[^a-z0-9]/g, '') || 'png';
};

const browserClipboard = async () => {
  const clipboard = globalThis.navigator?.clipboard;
  if (!clipboard) return { text: '', files: [], images: [], image: null };
  if (typeof clipboard.read === 'function') {
    const items = await clipboard.read();
    const files = [];
    for (const item of items ?? []) {
      const types = [...(item.types ?? [])];
      if (types.includes('text/plain')) {
        const text = await (await item.getType('text/plain')).text();
        if (text) return { text, files: [], images: [], image: null };
        continue;
      }
      for (const type of types) {
        const blob = await item.getType(type);
        const image = type.startsWith('image/');
        files.push({
          name: image ? `image.${extensionFor(type)}` : 'attachment',
          type,
          size: blob.size,
          read: async () => new Uint8Array(await blob.arrayBuffer()),
        });
      }
    }
    if (files.length) return { text: '', files, images: [], image: null };
  }
  if (typeof clipboard.readText === 'function') {
    const text = await clipboard.readText();
    if (text) return { text, files: [], images: [], image: null };
  }
  return { text: '', files: [], images: [], image: null };
};

export const readClipboard = () => (hostAvailable() ? hostClipboard() : browserClipboard());
