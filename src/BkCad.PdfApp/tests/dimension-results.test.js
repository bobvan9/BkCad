import { describe, expect, it } from 'vitest';
import { defaultToleranceMessage } from '../src/dimension-results.js';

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
