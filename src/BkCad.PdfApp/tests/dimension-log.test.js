import { describe, expect, it } from 'vitest';
import { applyDimensionType } from '../src/core/dimension-recognition.js';
import {
  BK2D_LOG_FORMAT,
  BK2D_LOG_VERSION,
  amendDimensionLogEvent,
  createDimensionLog,
  dimensionItemEditState,
  dimensionItemKey,
  logAdd,
  logBadgeMove,
  logDelete,
  logFieldUpdate,
  logTypeChange,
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

  it('logs edits, type changes, badge moves and deletions in sequence', () => {
    const item = sampleItem();
    const log = createDimensionLog({ pageCount: 1, itemCount: 1, now: new Date('2026-12-26T10:00:00Z') });

    item.nominalValue = '12.6';
    const update = logFieldUpdate(
      log,
      item,
      'nominalValue',
      '12.5',
      '12.6',
      new Date('2026-12-26T10:00:01Z'),
    );
    expect(update).toMatchObject({
      seq: 2,
      time: '2026-12-26T10:00:01.000Z',
      action: 'update',
      id: 7,
      itemKey: '1:100,200,300,260',
      seqNo: 1,
      page: 1,
      rawText: '12.5 ±0.1',
      field: 'nominalValue',
      from: '12.5',
      to: '12.6',
    });
    expect(log.updatedAt).toBe('2026-12-26T10:00:01.000Z');

    item.nominalValue = '13';
    amendDimensionLogEvent(log, update, { to: '13' }, new Date('2026-12-26T10:00:02Z'));
    expect(log.events).toHaveLength(2);
    expect(update).toMatchObject({ time: '2026-12-26T10:00:02.000Z', to: '13' });
    expect(log.updatedAt).toBe('2026-12-26T10:00:02.000Z');

    const before = dimensionItemEditState(item);
    applyDimensionType(item, 1);
    const typeChange = logTypeChange(log, item, before, new Date('2026-12-26T10:00:03Z'));
    expect(typeChange).toMatchObject({
      seq: 3,
      action: 'set-type',
      id: 7,
      from: { type: 2, isNumeric: true, nominalValue: '13' },
      to: { type: 1, isNumeric: false, nominalText: '12.5 ±0.1' },
    });
    expect(logTypeChange(log, item, dimensionItemEditState(item))).toBeNull();

    const firstMove = logBadgeMove(
      log,
      item,
      { to: { u: 10, v: 20 }, now: new Date('2026-12-26T10:00:04Z') },
    );
    expect(firstMove).toMatchObject({
      seq: 4,
      action: 'move-badge',
      from: null,
      to: { u: 10, v: 20 },
    });
    const secondMove = logBadgeMove(log, item, {
      to: { u: 11, v: 22 },
      event: firstMove,
      now: new Date('2026-12-26T10:00:05Z'),
    });
    expect(secondMove).toBe(firstMove);
    expect(log.events).toHaveLength(4);
    expect(firstMove).toMatchObject({
      time: '2026-12-26T10:00:05.000Z',
      to: { u: 11, v: 22 },
    });

    const deleted = logDelete(log, item, new Date('2026-12-26T10:00:06Z'));
    expect(deleted).toMatchObject({
      seq: 5,
      action: 'delete',
      id: 7,
      itemKey: '1:100,200,300,260',
      item: {
        id: 7,
        page: 1,
        left: 100,
        top: 200,
        right: 300,
        bottom: 260,
        type: 1,
        isNumeric: false,
        nominalText: '12.5 ±0.1',
        nominalValue: '0',
        upperTolerance: '0',
        lowerTolerance: '0',
        included: true,
        rawText: '12.5 ±0.1',
      },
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

  it('logs a badge move from a previous manual position', () => {
    const item = sampleItem({ badgeU: 123.5, badgeV: 456.25 });
    const log = createDimensionLog({ pageCount: 1, itemCount: 1 });
    const event = logBadgeMove(log, item, {
      from: { u: item.badgeU, v: item.badgeV },
      to: { u: 200, v: 300 },
      now: new Date('2026-12-26T10:00:01Z'),
    });
    expect(event).toMatchObject({
      seq: 2,
      action: 'move-badge',
      from: { u: 123.5, v: 456.25 },
      to: { u: 200, v: 300 },
    });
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
