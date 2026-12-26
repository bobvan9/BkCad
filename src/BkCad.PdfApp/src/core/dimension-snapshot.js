import { safeName } from './file-limits.js';
import { deserializeProtection } from './security.js';

function readDefaultTolerance(value) {
  if (!value || typeof value !== 'object') return null;
  const kind = typeof value.kind === 'string' ? value.kind.trim() : '';
  if (!kind) return null;
  const source = typeof value.source === 'string' ? value.source.trim() : '';
  const rawText = typeof value.rawText === 'string' ? value.rawText.trim() : '';
  const appliedCount = Number.isFinite(Number(value.appliedCount))
    ? Math.max(0, Math.trunc(Number(value.appliedCount)))
    : 0;
  const ranges = Array.isArray(value.ranges)
    ? value.ranges
        .filter((range) => range && typeof range === 'object')
        .map((range) => ({
          minSize: Number(range.minSize) || 0,
          maxSize:
            Number.isFinite(Number(range.maxSize)) &&
            range.maxSize !== null &&
            range.maxSize !== ''
              ? Number(range.maxSize)
              : null,
          upperTolerance: Math.abs(Number(range.upperTolerance) || 0),
          lowerTolerance: Math.abs(Number(range.lowerTolerance) || 0),
        }))
    : [];
  return { kind, source, rawText, appliedCount, ranges };
}

/** Validate the metadata and buffers transferred into the standalone dimension window. */
export function readDimensionSnapshot(meta, buffers) {
  const invalid = () => new Error('The dimension window data is invalid.');
  if (!meta || typeof meta !== 'object') throw invalid();
  if (
    !Array.isArray(meta.initialItems) ||
    !meta.initialItems.length ||
    !meta.initialItems.every((item) => item && typeof item === 'object')
  )
    throw invalid();
  if (
    !Array.isArray(buffers) ||
    buffers.length < 2 ||
    !(buffers[0] instanceof Uint8Array) ||
    !buffers[0].length
  )
    throw invalid();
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
    if (!meta.pages.length || buffers.length !== meta.pages.length + 1) throw invalid();
    const seen = new Set();
    pages = meta.pages.map((page, index) => {
      if (!page || typeof page !== 'object') throw invalid();
      const pageNumber =
        Number.isInteger(page.pageNumber) && page.pageNumber > 0 ? page.pageNumber : index + 1;
      if (seen.has(pageNumber)) throw invalid();
      seen.add(pageNumber);
      const previewBytes = buffers[index + 1];
      if (!(previewBytes instanceof Uint8Array) || !previewBytes.length) throw invalid();
      return { pageNumber, frame: readFrame(page.frame), previewBytes };
    });
  } else {
    const frame = readFrame(meta.frame);
    if (!(buffers[1] instanceof Uint8Array) || !buffers[1].length) throw invalid();
    pages = [
      {
        pageNumber: Number.isInteger(meta.pageNumber) && meta.pageNumber > 0 ? meta.pageNumber : 1,
        frame,
        previewBytes: buffers[1],
      },
    ];
  }
  return {
    pages,
    frame: pages[0].frame,
    pageNumber: pages[0].pageNumber,
    name: safeName(typeof meta.name === 'string' ? meta.name : 'drawing.pdf'),
    drawingPath: typeof meta.path === 'string' && meta.path.trim() ? meta.path : null,
    protection: deserializeProtection(meta.protection),
    initialItems: meta.initialItems,
    truncated: !!meta.truncated,
    elapsedMs: Number(meta.elapsedMs) || 0,
    defaultTolerance: readDefaultTolerance(meta.defaultTolerance),
    documentBytes: buffers[0],
  };
}
