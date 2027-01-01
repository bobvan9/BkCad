import { describe, expect, it } from 'vitest';
import {
  applyRecalculatedTolerances,
  buildToleranceRecalcRequest,
  defaultToleranceMessage,
  dimensionLogDescription,
} from '../src/dimension-results.js';

describe('default tolerance banner', () => {
  it('describes a default tolerance read from the drawing', () => {
    expect(
      defaultToleranceMessage({
        kind: 'FIXED',
        source: 'drawing',
        rawText: '未注公差 ±0.1',
        appliedCount: 12,
        ranges: [],
      }),
    ).toBe('默认公差：未注公差 ±0.1 · 已补填 12 项尺寸');
  });

  it('describes the ISO 2768-F fallback', () => {
    expect(
      defaultToleranceMessage({
        kind: 'ISO2768F',
        source: 'iso2768F',
        rawText: 'ISO 2768-F',
        appliedCount: 5,
        ranges: [],
      }),
    ).toBe('默认公差：图纸未注明 · ISO 2768-F · 已补填 5 项尺寸');
  });

  it('uses the grade label when the drawing text is missing', () => {
    expect(
      defaultToleranceMessage({
        kind: 'ISO2768M',
        source: 'drawing',
        rawText: '',
        appliedCount: 2,
      }),
    ).toBe('默认公差：ISO 2768-M · 已补填 2 项尺寸');
  });

  it('ignores missing or blank tolerance metadata', () => {
    expect(defaultToleranceMessage(null)).toBe('');
    expect(defaultToleranceMessage({ kind: ' ' })).toBe('');
  });
});

describe('dimension modification log descriptions', () => {
  it('describes creation, additions and deletions', () => {
    expect(
      dimensionLogDescription({
        action: 'create',
        user: 'zhangsan',
        pages: 1,
        dimensions: 12,
        defaultTolerance: {
          kind: 'FIXED',
          source: 'drawing',
          rawText: '未注公差 ±0.1',
          appliedCount: 12,
        },
      }),
    ).toBe(
      '用户 zhangsan 调用尺寸识别功能，第 1 页识别到 12 项尺寸。图纸默认公差：未注公差 ±0.1，补填 12 项。',
    );
    expect(
      dimensionLogDescription({
        action: 'create',
        user: 'alice',
        pages: 2,
        dimensions: 24,
        defaultTolerance: {
          kind: 'ISO2768F',
          source: 'iso2768F',
          rawText: 'ISO 2768-F',
          appliedCount: 7,
        },
      }),
    ).toBe(
      '用户 alice 调用尺寸识别功能，共 2 页，识别到 24 项尺寸。图纸默认公差：ISO 2768-F（图纸未注明），补填 7 项。',
    );
    expect(dimensionLogDescription({ action: 'create', pages: 1, dimensions: 0 })).toBe(
      '用户 未知用户 调用尺寸识别功能，第 1 页识别到 0 项尺寸。图纸默认公差：未识别到，补填 0 项。',
    );
    expect(dimensionLogDescription({ action: 'add', seqNo: 3 })).toBe('添加编号 #3');
    expect(dimensionLogDescription({ action: 'delete', seqNo: 3 })).toBe('删除编号 #3');
    expect(dimensionLogDescription({ action: 'create-manual', user: 'alice', pages: 1 })).toBe(
      '用户 alice 打开尺寸编辑器：第 1 页，尺寸全部手工标注。',
    );
    expect(dimensionLogDescription({ action: 'create-manual', user: 'alice', pages: 3 })).toBe(
      '用户 alice 打开尺寸编辑器：共 3 页，尺寸全部手工标注。',
    );
  });

  it('only describes file-level events', () => {
    expect(dimensionLogDescription({ action: 'add', seqNo: 3 })).toBe('添加编号 #3');
    expect(dimensionLogDescription({ action: 'delete', seqNo: 3 })).toBe('删除编号 #3');
  });
});

describe('tolerance recalculation helpers', () => {
  it('builds request dimensions and includes only a drawing default declaration', () => {
    const items = [
      {
        type: 1,
        isNumeric: true,
        nominalValue: '25.5',
        upperTolerance: '-0.2',
        lowerTolerance: '0.1',
      },
      {
        type: 44,
        isNumeric: false,
        nominalValue: '',
        upperTolerance: '',
        lowerTolerance: '',
      },
    ];
    const drawing = {
      kind: 'TABLE',
      source: 'drawing',
      rawText: '未注线性尺寸公差',
      appliedCount: 2,
      ranges: [
        { minSize: '0.5', maxSize: '6', upperTolerance: '-0.05', lowerTolerance: '0.05' },
        { minSize: 6, maxSize: null, upperTolerance: 0.1, lowerTolerance: 0.1 },
      ],
    };

    expect(buildToleranceRecalcRequest(items, drawing)).toEqual({
      dimensions: [
        {
          index: 0,
          type: 1,
          isNumeric: true,
          nominalValue: 25.5,
          upperTolerance: 0.2,
          lowerTolerance: 0.1,
        },
        {
          index: 1,
          type: 44,
          isNumeric: false,
          nominalValue: 0,
          upperTolerance: 0,
          lowerTolerance: 0,
        },
      ],
      drawingDefaultTolerance: {
        kind: 'TABLE',
        rawText: '未注线性尺寸公差',
        ranges: [
          { minSize: 0.5, maxSize: 6, upperTolerance: 0.05, lowerTolerance: 0.05 },
          { minSize: 6, maxSize: null, upperTolerance: 0.1, lowerTolerance: 0.1 },
        ],
      },
    });

    const config = {
      kind: 'ISO2768M',
      source: 'config',
      rawText: '按尺寸类型配置的默认公差',
      appliedCount: 2,
      ranges: [],
    };
    expect(buildToleranceRecalcRequest(items, config).drawingDefaultTolerance).toBeUndefined();
  });

  it('forces quantity recalc requests to numeric with zero tolerance', () => {
    const request = buildToleranceRecalcRequest([
      {
        type: 45,
        isNumeric: false,
        nominalValue: '4',
        upperTolerance: '0.5',
        lowerTolerance: '0.2',
      },
    ]);
    expect(request).toEqual({
      dimensions: [
        {
          index: 0,
          type: 45,
          isNumeric: true,
          nominalValue: 4,
          upperTolerance: 0,
          lowerTolerance: 0,
        },
      ],
    });
  });

  it('resets quantity tolerances to zero even when the server returns zero tolerance', () => {
    const items = [
      {
        seqNo: 1,
        type: 45,
        isNumeric: true,
        upperTolerance: '0.5',
        lowerTolerance: '0.2',
        changeLog: '',
      },
      {
        seqNo: 2,
        type: 45,
        isNumeric: true,
        upperTolerance: '0',
        lowerTolerance: '0',
        changeLog: '',
      },
      {
        seqNo: 3,
        type: 2,
        isNumeric: true,
        upperTolerance: '0.3',
        lowerTolerance: '0.3',
        changeLog: '',
      },
    ];
    const changed = applyRecalculatedTolerances(
      items,
      {
        tolerances: [
          { index: 0, upperTolerance: 0, lowerTolerance: 0 },
          { index: 1, upperTolerance: 0, lowerTolerance: 0 },
          { index: 2, upperTolerance: 0, lowerTolerance: 0 },
        ],
      },
      'alice',
      new Date(2026, 0, 2, 3, 4, 5),
    );

    expect(changed).toBe(1);
    expect(items[0]).toMatchObject({ upperTolerance: '0', lowerTolerance: '0' });
    expect(items[0].changeLog).toBe('2026-01-02 03:04:05 alice 编辑尺寸1');
    expect(items[1].changeLog).toBe('');
    expect(items[2]).toMatchObject({
      upperTolerance: '0.3',
      lowerTolerance: '0.3',
      changeLog: '',
    });
  });

  it('applies only changed numeric tolerances and logs one edit per changed dimension', () => {
    const items = [
      {
        seqNo: 1,
        type: 1,
        isNumeric: true,
        upperTolerance: '0.1',
        lowerTolerance: '0.1',
        changeLog: '',
      },
      {
        seqNo: 2,
        type: 1,
        isNumeric: true,
        upperTolerance: '0.05',
        lowerTolerance: '0.050',
        changeLog: 'existing',
      },
      {
        seqNo: 3,
        type: 2,
        isNumeric: false,
        upperTolerance: '0.2',
        lowerTolerance: '0.2',
        changeLog: '',
      },
      {
        seqNo: 4,
        type: 1,
        isNumeric: true,
        upperTolerance: '0.3',
        lowerTolerance: '0',
        changeLog: '',
      },
      {
        seqNo: 5,
        type: 1,
        isNumeric: true,
        upperTolerance: '0.4',
        lowerTolerance: '0.2',
        changeLog: '',
      },
      {
        seqNo: 6,
        type: 1,
        isNumeric: true,
        upperTolerance: '0.4',
        lowerTolerance: '0.4',
        changeLog: '',
      },
    ];
    const changed = applyRecalculatedTolerances(
      items,
      {
        tolerances: [
          { index: 0, upperTolerance: 0.2, lowerTolerance: 0.1 },
          { index: 1, upperTolerance: 0.05, lowerTolerance: 0.05 },
          { index: 2, upperTolerance: 9, lowerTolerance: 9 },
          { index: 3, upperTolerance: 0.3, lowerTolerance: 0 },
          { index: 4, upperTolerance: 0, lowerTolerance: 0.15 },
          { index: 5, upperTolerance: 0, lowerTolerance: 0 },
          { index: 99, upperTolerance: 1, lowerTolerance: 1 },
          { index: 0, upperTolerance: 'bad', lowerTolerance: 0 },
        ],
      },
      'alice',
      new Date(2026, 0, 2, 3, 4, 5),
    );

    expect(changed).toBe(2);
    expect(items[0]).toMatchObject({ upperTolerance: '0.2', lowerTolerance: '0.1' });
    expect(items[0].changeLog).toBe('2026-01-02 03:04:05 alice 编辑尺寸1');
    expect(items[1]).toMatchObject({
      upperTolerance: '0.05',
      lowerTolerance: '0.050',
      changeLog: 'existing',
    });
    expect(items[2]).toMatchObject({
      upperTolerance: '0.2',
      lowerTolerance: '0.2',
      changeLog: '',
    });
    expect(items[3]).toMatchObject({
      upperTolerance: '0.3',
      lowerTolerance: '0',
      changeLog: '',
    });
    expect(items[4]).toMatchObject({ upperTolerance: '0', lowerTolerance: '0.15' });
    expect(items[4].changeLog).toBe('2026-01-02 03:04:05 alice 编辑尺寸5');
    expect(items[5]).toMatchObject({
      upperTolerance: '0.4',
      lowerTolerance: '0.4',
      changeLog: '',
    });
  });
});
