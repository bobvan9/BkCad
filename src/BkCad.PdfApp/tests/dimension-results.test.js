import { describe, expect, it } from 'vitest';
import { defaultToleranceMessage, dimensionLogDescription } from '../src/dimension-results.js';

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
  });

  it('only describes file-level events', () => {
    expect(dimensionLogDescription({ action: 'add', seqNo: 3 })).toBe('添加编号 #3');
    expect(dimensionLogDescription({ action: 'delete', seqNo: 3 })).toBe('删除编号 #3');
  });
});
