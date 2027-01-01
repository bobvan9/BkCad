import { describe, expect, it } from 'vitest';
import {
  BK2D_LOG_FORMAT,
  BK2D_LOG_VERSION,
  createDimensionLog,
  dimensionItemKey,
  logAdd,
  logDelete,
  parseDimensionLog,
} from '../src/core/dimension-log.js';

function sampleItem(overrides = {}) {
  return {
    id: 7,
    page: 1,
    left: 100,
    top: 200,
    right: 300,
    bottom: 260,
    type: 2,
    isNumeric: true,
    nominalText: '长度',
    nominalValue: '12.5',
    upperTolerance: '0.1',
    lowerTolerance: '-0.2',
    inspectTool: 101,
    importance: 1,
    remarks: '重要面',
    rawText: '12.5 ±0.1',
    included: true,
    seqNo: 1,
    ...overrides,
  };
}

describe('bk2d modification log', () => {
  it('records an editor opened by hand as a manual creation', () => {
    const log = createDimensionLog({ pageCount: 1, itemCount: 0, manual: true, user: 'alice' });
    expect(log.events[0]).toMatchObject({
      action: 'create-manual',
      user: 'alice',
      pages: 1,
      dimensions: 0,
    });
  });

  it('starts with a creation event carrying source metadata', () => {
    const now = new Date('2026-12-26T10:00:00.000Z');
    const log = createDimensionLog({
      pageCount: 2,
      itemCount: 3,
      truncated: true,
      elapsedMs: 1200,
      defaultTolerance: {
        kind: 'ISO2768F',
        source: 'iso2768F',
        rawText: 'ISO 2768-F',
        appliedCount: 2,
        ranges: [],
      },
      user: 'alice',
      now,
    });

    expect(log).toEqual({
      format: BK2D_LOG_FORMAT,
      version: BK2D_LOG_VERSION,
      createdAt: now.toISOString(),
      updatedAt: now.toISOString(),
      events: [
        {
          seq: 1,
          time: now.toISOString(),
          action: 'create',
          user: 'alice',
          pages: 2,
          dimensions: 3,
          truncated: true,
          elapsedMs: 1200,
          defaultTolerance: {
            kind: 'ISO2768F',
            source: 'iso2768F',
            rawText: 'ISO 2768-F',
            appliedCount: 2,
            ranges: [],
          },
        },
      ],
    });
  });

  it('logs added and deleted dimensions in sequence', () => {
    const item = sampleItem();
    const log = createDimensionLog({
      pageCount: 1,
      itemCount: 0,
      now: new Date('2026-12-26T10:00:00Z'),
    });

    const added = logAdd(log, item, new Date('2026-12-26T10:00:01Z'));
    expect(added).toMatchObject({
      seq: 2,
      time: '2026-12-26T10:00:01.000Z',
      action: 'add',
      id: 7,
      itemKey: '1:100,200,300,260',
      seqNo: 1,
      page: 1,
      rawText: '12.5 ±0.1',
      item: { seqNo: 1, nominalValue: '12.5' },
    });

    const deleted = logDelete(log, item, new Date('2026-12-26T10:00:02Z'));
    expect(deleted).toMatchObject({
      seq: 3,
      time: '2026-12-26T10:00:02.000Z',
      action: 'delete',
      id: 7,
      itemKey: '1:100,200,300,260',
      seqNo: 1,
      item: { seqNo: 1, isActive: true, changeLog: '' },
    });
    expect(log.events).toHaveLength(3);
    expect(log.updatedAt).toBe('2026-12-26T10:00:02.000Z');
  });

  it('includes active state and per-dimension change log in snapshots', () => {
    const item = sampleItem({
      isActive: false,
      changeLog: '2026-12-26 18:00:00 alice 新增尺寸1',
    });
    const log = createDimensionLog({ pageCount: 1, itemCount: 0 });
    const event = logAdd(log, item);
    expect(event.item).toMatchObject({
      isActive: false,
      changeLog: '2026-12-26 18:00:00 alice 新增尺寸1',
    });
  });

  it('logs a manually added dimension with its initial snapshot', () => {
    const log = createDimensionLog({
      pageCount: 1,
      itemCount: 0,
      now: new Date('2026-12-26T10:00:00Z'),
    });
    const item = sampleItem({
      id: 3,
      seqNo: 2,
      importance: 0,
      remarks: '',
      rawText: '',
      badgeU: 250,
      badgeV: 600,
    });
    const event = logAdd(log, item, new Date('2026-12-26T10:00:01Z'));
    expect(event).toMatchObject({
      seq: 2,
      time: '2026-12-26T10:00:01.000Z',
      action: 'add',
      id: 3,
      itemKey: '1:100,200,300,260',
      seqNo: 2,
      page: 1,
      rawText: '',
      item: {
        id: 3,
        page: 1,
        left: 100,
        top: 200,
        right: 300,
        bottom: 260,
        type: 2,
        isNumeric: true,
        nominalText: '长度',
        nominalValue: '12.5',
        upperTolerance: '0.1',
        lowerTolerance: '-0.2',
        inspectTool: 101,
        importance: 0,
        remarks: '',
        rawText: '',
        included: true,
        badgeU: 250,
        badgeV: 600,
      },
    });
    expect(log.updatedAt).toBe('2026-12-26T10:00:01.000Z');
  });

  it('keeps item references stable across id changes', () => {
    const first = sampleItem({ id: 9 });
    const second = sampleItem({ id: 2 });
    expect(dimensionItemKey(first)).toBe('1:100,200,300,260');
    expect(dimensionItemKey(second)).toBe(dimensionItemKey(first));
  });

  it('validates parsed logs and rejects newer log versions', () => {
    const parsed = parseDimensionLog({
      format: BK2D_LOG_FORMAT,
      version: BK2D_LOG_VERSION,
      createdAt: '2026-12-26T10:00:00.000Z',
      updatedAt: '2026-12-26T10:00:01.000Z',
      events: [{ seq: 99, time: '2026-12-26T10:00:00.000Z', action: 'create' }],
    });
    expect(parsed.events[0].seq).toBe(1);
    expect(() =>
      parseDimensionLog({ format: BK2D_LOG_FORMAT, version: BK2D_LOG_VERSION + 1, events: [] }),
    ).toThrow('The dimension file was created by a newer version of BkCad.');
    expect(() => parseDimensionLog({ format: 'other', version: 1, events: [] })).toThrow(
      'This is not a valid BkCad dimension file.',
    );
    expect(() =>
      parseDimensionLog({
        format: BK2D_LOG_FORMAT,
        version: BK2D_LOG_VERSION,
        events: [{ action: 'create' }],
      }),
    ).toThrow('This is not a valid BkCad dimension file.');
  });
});
