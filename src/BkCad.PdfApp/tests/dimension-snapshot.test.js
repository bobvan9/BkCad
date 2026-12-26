import { describe, expect, it } from 'vitest';
import { readDimensionSnapshot } from '../src/core/dimension-snapshot.js';

const item = { id: 1, page: 1, left: 100, top: 100, right: 200, bottom: 130 };
const bytes = (...values) => Uint8Array.from(values);

describe('dimension window snapshot', () => {
  it('reads a multi-page snapshot with one preview buffer per page', () => {
    const meta = {
      version: 2,
      pageNumber: 1,
      frame: { width: 612, height: 792 },
      pages: [
        { pageNumber: 1, frame: { width: 612, height: 792 } },
        { pageNumber: 2, frame: { width: 792, height: 612 } },
      ],
      name: 'part.pdf',
      path: 'C:\\work\\part.pdf',
      user: ' alice ',
      initialItems: [item, { ...item, id: 2, page: 2 }],
      truncated: true,
      elapsedMs: 1500,
      defaultTolerance: {
        kind: 'ISO2768F',
        source: 'iso2768F',
        rawText: 'ISO 2768-F',
        appliedCount: 4,
        ranges: [],
      },
    };
    const buffers = [bytes(4, 5), bytes(6)];
    const snapshot = readDimensionSnapshot(meta, buffers);

    expect(snapshot.pages).toEqual([
      { pageNumber: 1, frame: { width: 612, height: 792 }, previewBytes: buffers[0] },
      { pageNumber: 2, frame: { width: 792, height: 612 }, previewBytes: buffers[1] },
    ]);
    expect(snapshot.frame).toEqual({ width: 612, height: 792 });
    expect(snapshot).not.toHaveProperty('documentBytes');
    expect(snapshot).not.toHaveProperty('protection');
    expect(snapshot).toMatchObject({
      name: 'part.pdf',
      drawingPath: 'C:\\work\\part.pdf',
      user: 'alice',
      truncated: true,
      elapsedMs: 1500,
      defaultTolerance: { kind: 'ISO2768F', appliedCount: 4 },
    });
  });

  it('still accepts a legacy single-page snapshot', () => {
    const meta = {
      version: 1,
      pageNumber: 3,
      frame: { width: 100, height: 200 },
      initialItems: [item],
    };
    const snapshot = readDimensionSnapshot(meta, [bytes(2)]);
    expect(snapshot.pages).toEqual([
      { pageNumber: 3, frame: { width: 100, height: 200 }, previewBytes: expect.any(Uint8Array) },
    ]);
    expect(snapshot.user).toBe('');
  });

  it('rejects missing previews, duplicate pages and invalid frames', () => {
    const frame = { width: 100, height: 200 };
    const base = { pages: [{ pageNumber: 1, frame }], initialItems: [item] };
    expect(() => readDimensionSnapshot(base, [])).toThrow('dimension window data is invalid');
    expect(() => readDimensionSnapshot(base, [bytes(1), bytes(2)])).toThrow(
      'dimension window data is invalid',
    );
    expect(() => readDimensionSnapshot(base, [new Uint8Array()])).toThrow(
      'dimension window data is invalid',
    );
    expect(() =>
      readDimensionSnapshot(
        {
          ...base,
          pages: [
            { pageNumber: 1, frame },
            { pageNumber: 1, frame },
          ],
        },
        [bytes(1), bytes(2)],
      ),
    ).toThrow('dimension window data is invalid');
    expect(() =>
      readDimensionSnapshot(
        { ...base, pages: [{ pageNumber: 1, frame: { width: 0, height: 200 } }] },
        [bytes(1)],
      ),
    ).toThrow('dimension window data is invalid');
    expect(() => readDimensionSnapshot({ ...base, initialItems: [] }, [bytes(1)])).toThrow(
      'dimension window data is invalid',
    );
  });
});
