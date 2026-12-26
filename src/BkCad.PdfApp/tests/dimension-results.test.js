import { describe, expect, it } from 'vitest';
import {
  defaultToleranceMessage,
  exportTimestamp,
  numberedPdfTarget,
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

describe('export file names', () => {
  const stamp = '20261226-201530';

  it('formats the local export timestamp as yyyyMMdd-HHmmss', () => {
    expect(exportTimestamp(new Date(2026, 11, 26, 20, 15, 30))).toBe(stamp);
    expect(exportTimestamp(new Date(2026, 0, 2, 3, 4, 5))).toBe('20260102-030405');
  });

  it('replaces the English dimension-table suffix and keeps the export timestamp', () => {
    expect(
      numberedPdfTarget(
        `drawing_dimension_table_${stamp}.xlsx`,
        `C:\\output\\drawing_dimension_table_${stamp}.xlsx`,
      ),
    ).toEqual({
      name: `drawing_numbered_${stamp}.pdf`,
      path: `C:\\output\\drawing_numbered_${stamp}.pdf`,
    });
  });

  it('uses a custom saved base name and falls back to the bare name', () => {
    expect(numberedPdfTarget('my-part.XLSX', '/tmp/my-part.XLSX', stamp)).toEqual({
      name: `my-part_numbered_${stamp}.pdf`,
      path: `/tmp/my-part_numbered_${stamp}.pdf`,
    });
    expect(numberedPdfTarget('my-part.xlsx', '', stamp)).toEqual({
      name: `my-part_numbered_${stamp}.pdf`,
      path: `my-part_numbered_${stamp}.pdf`,
    });
  });

  it('falls back to drawing when the saved Excel name is empty', () => {
    expect(numberedPdfTarget('', '', stamp)).toEqual({
      name: `drawing_numbered_${stamp}.pdf`,
      path: `drawing_numbered_${stamp}.pdf`,
    });
  });
});
