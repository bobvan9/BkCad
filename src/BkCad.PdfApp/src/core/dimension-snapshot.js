import { safeName } from './file-limits.js';
import { readDefaultTolerance } from './dimension-file.js';
import {
  DEFAULT_INCREMENT,
  DEFAULT_START_NUMBER,
  isValidIncrement,
  isValidStartNumber,
} from './dimension-recognition.js';

/** Validate the metadata and preview buffers transferred into the standalone dimension window. */
export function readDimensionSnapshot(meta, buffers) {
  const invalid = () => new Error('The dimension window data is invalid.');
  if (!meta || typeof meta !== 'object') throw invalid();
  // An empty list is valid: the editor is also opened directly, before anything was recognized,
  // so every number is placed by hand there.
  if (
    !Array.isArray(meta.initialItems) ||
    !meta.initialItems.every((item) => item && typeof item === 'object')
  )
    throw invalid();
  if (!Array.isArray(buffers) || !buffers.length) throw invalid();
  const readFrame = (frame) => {
    if (
      !frame ||
      !Number.isFinite(frame.width) ||
      frame.width <= 0 ||
      !Number.isFinite(frame.height) ||
      frame.height <= 0
    )
      throw invalid();
    return { width: frame.width, height: frame.height };
  };
  let pages;
  if (Array.isArray(meta.pages)) {
    if (!meta.pages.length || buffers.length !== meta.pages.length) throw invalid();
    const seen = new Set();
    pages = meta.pages.map((page, index) => {
      if (!page || typeof page !== 'object') throw invalid();
      const pageNumber =
        Number.isInteger(page.pageNumber) && page.pageNumber > 0 ? page.pageNumber : index + 1;
      if (seen.has(pageNumber)) throw invalid();
      seen.add(pageNumber);
      const previewBytes = buffers[index];
      if (!(previewBytes instanceof Uint8Array) || !previewBytes.length) throw invalid();
      return { pageNumber, frame: readFrame(page.frame), previewBytes };
    });
  } else {
    if (buffers.length !== 1) throw invalid();
    const frame = readFrame(meta.frame);
    if (!(buffers[0] instanceof Uint8Array) || !buffers[0].length) throw invalid();
    pages = [
      {
        pageNumber: Number.isInteger(meta.pageNumber) && meta.pageNumber > 0 ? meta.pageNumber : 1,
        frame,
        previewBytes: buffers[0],
      },
    ];
  }
  return {
    pages,
    frame: pages[0].frame,
    pageNumber: pages[0].pageNumber,
    name: safeName(typeof meta.name === 'string' ? meta.name : 'drawing.pdf'),
    drawingPath: typeof meta.path === 'string' && meta.path.trim() ? meta.path : null,
    initialItems: meta.initialItems,
    blank: meta.blank === true,
    truncated: !!meta.truncated,
    elapsedMs: Number(meta.elapsedMs) || 0,
    defaultTolerance: readDefaultTolerance(meta.defaultTolerance),
    startNumber: isValidStartNumber(meta.startNumber)
      ? meta.startNumber
      : DEFAULT_START_NUMBER,
    increment: isValidIncrement(meta.increment) ? meta.increment : DEFAULT_INCREMENT,
    user: typeof meta.user === 'string' ? meta.user.trim().slice(0, 128) : '',
  };
}
