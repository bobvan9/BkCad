import { describe, expect, it } from 'vitest';
import {
  BK2D_ENVELOPE_MAGIC,
  BK2D_VERSION,
  buildDimensionFileBytes,
  dimensionFileName,
  encryptDimensionArchive,
  parseDimensionFile,
} from '../src/core/dimension-file.js';
import { zipPackage } from '../src/core/ooxml-zip.js';
import { createDimensionLog, logAdd, logDelete } from '../src/core/dimension-log.js';
import { createManualDimension, renumberDimensions } from '../src/core/dimension-recognition.js';

const png = (tail = []) =>
  Uint8Array.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, ...tail]);

const baseItem = {
  id: 7,
  page: 1,
  left: 100,
  top: 200,
  right: 300,
  bottom: 260,
  type: 2,
  isNumeric: true,
  nominalText: '线性尺寸',
  nominalValue: '12.5',
  upperTolerance: '0.1',
  lowerTolerance: '-0.2',
  inspectTool: 101,
  importance: 1,
  remarks: '重要面',
  rawText: '12.5 ±0.1',
  included: true,
  seqNo: 1,
  badgeU: 123.5,
  badgeV: 456.25,
};

async function sampleFile(overrides = {}) {
  return buildDimensionFileBytes({
    pages: [
      { pageNumber: 1, frame: { width: 612, height: 792 }, bytes: png([1, 2, 3]) },
      { pageNumber: 2, frame: { width: 792, height: 612 }, bytes: png([4, 5]) },
    ],
    items: [
      baseItem,
      {
        ...baseItem,
        id: 8,
        page: 2,
        left: 50,
        top: 60,
        right: 150,
        bottom: 90,
        nominalText: '倒角',
        nominalValue: 'C1',
        upperTolerance: '',
        lowerTolerance: '',
        remarks: '',
        rawText: 'C1',
        included: false,
        seqNo: 0,
        badgeU: undefined,
        badgeV: undefined,
      },
    ],
    truncated: true,
    elapsedMs: 1234,
    defaultTolerance: {
      kind: 'ISO2768F',
      source: 'iso2768F',
      rawText: 'ISO 2768-F',
      appliedCount: 2,
      ranges: [{ minSize: 0, maxSize: 6, upperTolerance: 0.05, lowerTolerance: 0.05 }],
    },
    user: 'alice',
    now: new Date(2026, 11, 26, 20, 15, 30),
    ...overrides,
  });
}

describe('bk2d dimension file', () => {
  it('round-trips pages, editable records and metadata', async () => {
    const bytes = await sampleFile();
    expect(
      new TextDecoder('windows-1252').decode(
        bytes.subarray(0, BK2D_ENVELOPE_MAGIC.length),
      ),
    ).toBe(BK2D_ENVELOPE_MAGIC);
    const parsed = await parseDimensionFile(bytes);

    expect(parsed.pages).toHaveLength(2);
    expect(parsed.pages[0]).toMatchObject({
      pageNumber: 1,
      frame: { width: 612, height: 792 },
    });
    expect(Array.from(parsed.pages[0].previewBytes)).toEqual(
      Array.from(png([1, 2, 3])),
    );
    expect(parsed.pages[1]).toMatchObject({
      pageNumber: 2,
      frame: { width: 792, height: 612 },
    });
    expect(parsed.truncated).toBe(true);
    expect(parsed.elapsedMs).toBe(1234);
    expect(parsed.defaultTolerance).toMatchObject({
      kind: 'ISO2768F',
      source: 'iso2768F',
      appliedCount: 2,
    });
    expect(parsed.log).toMatchObject({
      format: 'bk2d-log',
      version: 1,
      createdAt: new Date(2026, 11, 26, 20, 15, 30).toISOString(),
    });
    expect(parsed.log.events).toHaveLength(1);
    expect(parsed.log.events[0]).toMatchObject({
      seq: 1,
      action: 'create',
      user: 'alice',
      pages: 2,
      dimensions: 2,
      truncated: true,
      elapsedMs: 1234,
      defaultTolerance: { kind: 'ISO2768F' },
    });

    expect(parsed.items).toHaveLength(2);
    expect(parsed.items[0]).toMatchObject({
      id: 1,
      page: 1,
      left: 100,
      top: 200,
      right: 300,
      bottom: 260,
      type: 2,
      isNumeric: true,
      nominalValue: '12.5',
      upperTolerance: '0.1',
      lowerTolerance: '-0.2',
      inspectTool: 101,
      importance: 1,
      isActive: true,
      remarks: '重要面',
      changeLog: '',
      rawText: '12.5 ±0.1',
      included: true,
      badgeU: 123.5,
      badgeV: 456.25,
      seqNo: 1,
    });
    expect(parsed.items[1]).toMatchObject({
      id: 2,
      page: 2,
      type: 2,
      nominalText: '倒角',
      nominalValue: 'C1',
      upperTolerance: '',
      lowerTolerance: '',
      included: false,
      seqNo: 0,
    });
    expect(parsed.items[1]).not.toHaveProperty('badgeU');
  });

  it('keeps empty items and replaces stale numbering on reopen', async () => {
    const empty = await parseDimensionFile(await sampleFile({ items: [] }));
    expect(empty.items).toEqual([]);

    const parsed = await parseDimensionFile(
      await sampleFile({
        items: [
          { ...baseItem, id: 99, seqNo: 42 },
          { ...baseItem, id: 99, top: 10, included: false, seqNo: 9 },
        ],
      }),
    );
    expect(parsed.items.map((item) => item.id)).toEqual([1, 2]);
    expect(parsed.items.map((item) => item.seqNo)).toEqual([1, 0]);
    expect(parsed.autoNumber).toBe(true);
  });

  it('persists manual numbering mode and restores custom numbers on reopen', async () => {
    const parsed = await parseDimensionFile(
      await sampleFile({
        autoNumber: false,
        items: [
          { ...baseItem, id: 1, top: 300, bottom: 360, seqNo: 7 },
          { ...baseItem, id: 2, top: 100, bottom: 160, seqNo: 3 },
          { ...baseItem, id: 3, top: 50, bottom: 110, included: false, seqNo: 9 },
        ],
      }),
    );
    expect(parsed.autoNumber).toBe(false);
    expect(parsed.items.map((item) => item.seqNo)).toEqual([7, 3, 9]);
  });

  it('repairs missing manual numbers while preserving valid ones', async () => {
    const parsed = await parseDimensionFile(
      await sampleFile({
        autoNumber: false,
        items: [
          { ...baseItem, id: 1, top: 300, bottom: 360, seqNo: 5 },
          { ...baseItem, id: 2, top: 100, bottom: 160, seqNo: 0 },
          { ...baseItem, id: 3, top: 200, seqNo: 5 },
        ],
      }),
    );
    expect(parsed.autoNumber).toBe(false);
    expect(parsed.items.map((item) => item.seqNo)).toEqual([7, 6, 5]);
  });

  it('records the numeric text and type along with the overlay badge position', async () => {
    const parsed = await parseDimensionFile(
      await sampleFile({
        items: [
          {
            ...baseItem,
            type: 1,
            isNumeric: false,
            nominalText: '90°',
            nominalValue: '',
            upperTolerance: '',
            lowerTolerance: '',
          },
        ],
      }),
    );
    expect(parsed.items[0].isNumeric).toBe(false);
    expect(parsed.items[0].nominalText).toBe('90°');
    expect(parsed.items[0].nominalValue).toBe('');
  });

  it('persists explicit numeric flag, active state and per-dimension change log', async () => {
    const changeLog =
      '2026-12-27 08:00:00 alice 新增尺寸1\n2026-12-27 08:05:00 alice 编辑尺寸1';
    const parsed = await parseDimensionFile(
      await sampleFile({
        items: [
          {
            ...baseItem,
            type: 1,
            isNumeric: true,
            nominalValue: '12.5',
            upperTolerance: '0.1',
            lowerTolerance: '0.2',
            isActive: false,
            changeLog,
          },
        ],
      }),
    );
    expect(parsed.items[0]).toMatchObject({
      type: 1,
      isNumeric: true,
      isActive: false,
      changeLog,
    });
  });

  it('rejects files that are not valid bk2d archives', async () => {
    await expect(parseDimensionFile(Uint8Array.of(1, 2, 3))).rejects.toThrow(
      'This is not a valid BkCad dimension file.',
    );
    const corrupt = await sampleFile();
    corrupt[corrupt.length - 1] ^= 0xff;
    await expect(parseDimensionFile(corrupt)).rejects.toThrow(
      'This is not a valid BkCad dimension file.',
    );
  });

  it('uses a random IV for every save', async () => {
    const first = await sampleFile();
    const second = await sampleFile();
    const ivAt = BK2D_ENVELOPE_MAGIC.length;
    expect(Array.from(first.subarray(ivAt, ivAt + 12))).not.toEqual(
      Array.from(second.subarray(ivAt, ivAt + 12)),
    );
    expect(Array.from(first)).not.toEqual(Array.from(second));
    const firstParsed = await parseDimensionFile(first);
    const secondParsed = await parseDimensionFile(second);
    expect(secondParsed.items).toEqual(firstParsed.items);
  });

  it('writes and round-trips the dedicated modification log segment', async () => {
    const created = new Date(2026, 11, 26, 20, 0, 0);
    const edited = new Date(2026, 11, 26, 20, 5, 0);
    const log = createDimensionLog({
      pageCount: 2,
      itemCount: 2,
      truncated: true,
      elapsedMs: 1234,
      defaultTolerance: { kind: 'ISO2768F', source: 'iso2768F', rawText: 'ISO 2768-F' },
      now: created,
    });
    logDelete(log, baseItem, edited);
    const bytes = await sampleFile({
      log,
      now: new Date(2026, 11, 26, 20, 15, 30),
    });
    const cipherText = new TextDecoder('windows-1252').decode(bytes);
    expect(cipherText).not.toContain('manifest.json');
    expect(cipherText).not.toContain('log.json');

    const parsed = await parseDimensionFile(bytes);
    expect(parsed.log.format).toBe('bk2d-log');
    expect(parsed.log.createdAt).toBe(created.toISOString());
    expect(parsed.log.updatedAt).toBe(edited.toISOString());
    expect(parsed.log.events.map((event) => event.action)).toEqual(['create', 'delete']);
    expect(parsed.log.events[1]).toMatchObject({
      seq: 2,
      time: edited.toISOString(),
      action: 'delete',
      itemKey: '1:100,200,300,260',
      seqNo: 1,
      item: { nominalValue: '12.5' },
    });
  });

  it('round-trips a manually added dimension and its log entry', async () => {
    const item = createManualDimension({ id: 1, page: 1, x: 250, y: 400 });
    renumberDimensions([item]);
    const log = createDimensionLog({
      pageCount: 1,
      itemCount: 0,
      now: new Date(2026, 11, 26, 20, 0, 0),
    });
    logAdd(log, item, new Date(2026, 11, 26, 20, 1, 0));
    const bytes = await buildDimensionFileBytes({
      pages: [{ pageNumber: 1, frame: { width: 612, height: 792 }, bytes: png([1]) }],
      items: [item],
      log,
    });
    const parsed = await parseDimensionFile(bytes);
    expect(parsed.items).toHaveLength(1);
    expect(parsed.items[0]).toMatchObject({
      page: 1,
      left: 245,
      top: 395,
      right: 255,
      bottom: 405,
      type: 2,
      nominalText: '长度',
      nominalValue: '0',
      upperTolerance: '0',
      lowerTolerance: '0',
      included: true,
      seqNo: 1,
      badgeU: 250,
      badgeV: 600,
    });
    expect(parsed.log.events.map((event) => event.action)).toEqual(['create', 'add']);
    expect(parsed.log.events[1]).toMatchObject({
      action: 'add',
      itemKey: '1:245,395,255,405',
      item: { seqNo: 1, badgeU: 250, badgeV: 600 },
    });
  });

  it('continues an existing log across reopen and save', async () => {
    const first = await parseDimensionFile(
      await sampleFile({ now: new Date(2026, 11, 26, 20, 0, 0) }),
    );
    expect(first.log.events).toHaveLength(1);
    const item = first.items[0];
    logDelete(first.log, item, new Date(2026, 11, 26, 21, 0, 0));
    const bytes = await buildDimensionFileBytes({
      pages: first.pages.map((page) => ({
        pageNumber: page.pageNumber,
        frame: page.frame,
        bytes: page.previewBytes,
      })),
      items: first.items,
      truncated: first.truncated,
      elapsedMs: first.elapsedMs,
      defaultTolerance: first.defaultTolerance,
      log: first.log,
      now: new Date(2026, 11, 26, 21, 0, 0),
    });
    const second = await parseDimensionFile(bytes);
    expect(second.log.createdAt).toBe(first.log.createdAt);
    expect(second.log.events.map((event) => event.action)).toEqual(['create', 'delete']);
    expect(second.log.events[1]).toMatchObject({
      seq: 2,
      action: 'delete',
      seqNo: 1,
      itemKey: '1:100,200,300,260',
    });
  });

  it('rejects unencrypted ZIP archives', async () => {
    const manifest = {
      format: 'bk2d',
      version: BK2D_VERSION,
      pages: [{ pageNumber: 1, frame: { width: 100, height: 100 }, image: 'pages/1.png' }],
      items: [],
    };
    const bytes = await zipPackage([
      { name: 'manifest.json', data: JSON.stringify(manifest), store: false },
      { name: 'pages/1.png', data: png([1]), store: true },
    ]);
    await expect(parseDimensionFile(bytes)).rejects.toThrow(
      'This is not a valid BkCad dimension file.',
    );
  });

  it('rejects invalid or newer log segments', async () => {
    const manifest = {
      format: 'bk2d',
      version: BK2D_VERSION,
      pages: [{ pageNumber: 1, frame: { width: 100, height: 100 }, image: 'pages/1.png' }],
      items: [],
    };
    const withLog = async (log) =>
      encryptDimensionArchive(
        await zipPackage([
          { name: 'manifest.json', data: JSON.stringify(manifest), store: false },
          { name: 'log.json', data: log, store: false },
          { name: 'pages/1.png', data: png([1]), store: true },
        ]),
      );
    await expect(
      parseDimensionFile(
        await withLog(JSON.stringify({ format: 'bk2d-log', version: 2, events: [] })),
      ),
    ).rejects.toThrow('The dimension file was created by a newer version of BkCad.');
    await expect(
      parseDimensionFile(await withLog(JSON.stringify({ format: 'bk2d-log', version: 1 }))),
    ).rejects.toThrow('This is not a valid BkCad dimension file.');
    await expect(parseDimensionFile(await withLog('{not json'))).rejects.toThrow(
      'This is not a valid BkCad dimension file.',
    );
    await expect(
      parseDimensionFile(
        await encryptDimensionArchive(
          await zipPackage([
            { name: 'manifest.json', data: JSON.stringify(manifest), store: false },
            { name: 'pages/1.png', data: png([1]), store: true },
          ]),
        ),
      ),
    ).rejects.toThrow('This is not a valid BkCad dimension file.');
  });

  it('reports a newer file version', async () => {
    const manifest = {
      format: 'bk2d',
      version: BK2D_VERSION + 1,
      pages: [{ pageNumber: 1, frame: { width: 100, height: 100 }, image: 'pages/1.png' }],
      items: [],
    };
    const bytes = await encryptDimensionArchive(
      await zipPackage([
        { name: 'manifest.json', data: JSON.stringify(manifest), store: false },
        { name: 'pages/1.png', data: png([1]), store: true },
      ]),
    );
    await expect(parseDimensionFile(bytes)).rejects.toThrow(
      'The dimension file was created by a newer version of BkCad.',
    );
  });

  it('suggests a safe .bk2d file name from the drawing name', () => {
    expect(dimensionFileName('part.pdf')).toBe('part.bk2d');
    expect(dimensionFileName('my.part.BK2D')).toBe('my.part.bk2d');
    expect(dimensionFileName('a/b:c*?.pdf')).toBe('a b c.bk2d');
    expect(dimensionFileName('')).toBe('drawing.bk2d');
    expect(dimensionFileName('   ')).toBe('drawing.bk2d');
  });
});
