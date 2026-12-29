import { describe, expect, it } from 'vitest';
import { PDFDocument, StandardFonts, degrees } from 'pdf-lib';
import {
  METRIC_PAGE_NOTE,
  appendMetricDrawingPages,
  metricLabelOf,
} from '../src/core/dimension-metric-page.js';
import {
  combineRecognizedDimensions,
  normalizeDimensionUnit,
} from '../src/core/dimension-recognition.js';
import { buildPdf, compact, pageTexts } from './helpers/pdf.js';

const rawDimension = (overrides = {}) => ({
  left: 100,
  top: 100,
  right: 200,
  bottom: 130,
  type: 9,
  isNumeric: true,
  nominalValue: 25.4,
  upperTolerance: 0.05,
  lowerTolerance: 0.02,
  importance: 1,
  remarks: '',
  rawText: 'Ø1 +0.002/-0.001',
  ...overrides,
});

const item = (overrides = {}) => ({
  left: 100,
  top: 100,
  right: 200,
  bottom: 140,
  type: 9,
  isNumeric: true,
  nominalValue: '25.4',
  upperTolerance: '0.05',
  lowerTolerance: '0.02',
  included: true,
  ...overrides,
});

describe('drawing units and metric labels', () => {
  it('normalizes page units and lists imperial pages in a mixed PDF', () => {
    expect(normalizeDimensionUnit()).toBe('metric');
    expect(normalizeDimensionUnit(' INCH ')).toBe('inch');
    expect(normalizeDimensionUnit('metric')).toBe('metric');
    expect(normalizeDimensionUnit('imperial')).toBe('metric');

    const combined = combineRecognizedDimensions([
      { page: 1, result: { dimensions: [rawDimension()], unit: 'inch' } },
      { page: 2, result: { dimensions: [rawDimension()], unit: 'metric' } },
      { page: 3, result: { dimensions: [], unit: 'inch' } },
    ]);
    expect(combined.pageUnits).toEqual([
      { page: 1, unit: 'inch' },
      { page: 2, unit: 'metric' },
      { page: 3, unit: 'inch' },
    ]);
    expect(combined.imperialPages).toEqual([1, 3]);
    expect(combined.items.map((entry) => entry.page)).toEqual([1, 2]);
    expect(combined.items.map((entry) => entry.nominalValue)).toEqual(['25.4', '25.4']);
    expect(combineRecognizedDimensions([])).toMatchObject({
      pageUnits: [],
      imperialPages: [],
    });
  });

  it('builds metric labels from structured values and skips non-length entries', () => {
    expect(metricLabelOf(item())).toBe('Ø25.4 +0.05/-0.02');
    expect(metricLabelOf(item({ upperTolerance: '0.127', lowerTolerance: '0.127' }))).toBe(
      'Ø25.4 ±0.127',
    );
    expect(metricLabelOf(item({ upperTolerance: '0.05', lowerTolerance: '0' }))).toBe(
      'Ø25.4 +0.05/0',
    );
    expect(metricLabelOf(item({ upperTolerance: '0', lowerTolerance: '0.05' }))).toBe(
      'Ø25.4 +0/-0.05',
    );
    expect(metricLabelOf(item({ upperTolerance: '0', lowerTolerance: '0' }))).toBe('Ø25.4');
    expect(metricLabelOf(item({ type: 10 }))).toBe('R25.4 +0.05/-0.02');
    expect(metricLabelOf(item({ type: 14 }))).toBe('DEPTH 25.4 +0.05/-0.02');
    expect(metricLabelOf(item({ type: 20 }))).toBe('C25.4 +0.05/-0.02');
    expect(
      metricLabelOf(item({ type: 33, upperTolerance: '0', lowerTolerance: '0' })),
    ).toBe('POS 25.4');

    expect(metricLabelOf(item({ type: 45 }))).toBeNull();
    expect(metricLabelOf(item({ type: 22 }))).toBeNull();
    expect(metricLabelOf(item({ type: 40, isNumeric: false }))).toBeNull();
    expect(metricLabelOf(item({ type: 0, isNumeric: false }))).toBeNull();
    expect(metricLabelOf(item({ included: false }))).toBeNull();
    expect(metricLabelOf(item({ nominalValue: 'not a number' }))).toBeNull();
  });
});

describe('metric drawing page copies', () => {
  it('inserts copies after each imperial page and leaves metric pages alone', async () => {
    const { bytes } = await buildPdf([
      ['Page 1 INCH 1.0'],
      ['Page 2 METRIC 30'],
      ['Page 3 INCH 2.0'],
    ]);
    const doc = await PDFDocument.load(bytes);
    const inserted = await appendMetricDrawingPages(doc, [
      { page: 1, items: [item()] },
      {
        page: 3,
        items: [
          item({
            type: 10,
            nominalValue: '12.7',
            upperTolerance: '0.127',
            lowerTolerance: '0.127',
          }),
        ],
      },
      { page: 99, items: [item()] },
    ]);
    expect(inserted).toEqual([
      { sourcePage: 1, copyPage: 2 },
      { sourcePage: 3, copyPage: 5 },
    ]);

    const texts = await pageTexts(await doc.save());
    expect(texts).toHaveLength(5);
    expect(compact(texts[0])).toContain('Page1INCH1.0');
    expect(compact(texts[1])).toContain('Page1INCH1.0');
    expect(compact(texts[1])).toContain('Ø25.4+0.05/-0.02');
    expect(compact(texts[1])).toContain(compact(METRIC_PAGE_NOTE));
    expect(compact(texts[2])).toContain('Page2METRIC30');
    expect(compact(texts[3])).toContain('Page3INCH2.0');
    expect(compact(texts[4])).toContain('Page3INCH2.0');
    expect(compact(texts[4])).toContain('R12.7±0.127');
    expect(compact(texts[4])).toContain(compact(METRIC_PAGE_NOTE));
    expect(compact(texts[0])).not.toContain('METRICDRAWING');
    expect(compact(texts[2])).not.toContain('METRICDRAWING');
    expect(compact(texts[3])).not.toContain('METRICDRAWING');
  });

  it('draws converted text upright on a rotated imperial page', async () => {
    const doc = await PDFDocument.create();
    const font = await doc.embedFont(StandardFonts.Helvetica);
    const page = doc.addPage([612, 792]);
    page.drawText('ROTATED INCH', { x: 72, y: 700, size: 12, font });
    page.setRotation(degrees(90));
    const loaded = await PDFDocument.load(await doc.save());

    const inserted = await appendMetricDrawingPages(loaded, [
      {
        page: 1,
        items: [
          item({
            left: 400,
            top: 100,
            right: 430,
            bottom: 300,
            type: 14,
            nominalValue: '12',
            upperTolerance: '0',
            lowerTolerance: '0',
          }),
        ],
      },
    ]);
    expect(inserted).toEqual([{ sourcePage: 1, copyPage: 2 }]);
    const texts = await pageTexts(await loaded.save());
    expect(texts).toHaveLength(2);
    expect(compact(texts[1])).toContain('ROTATEDINCH');
    expect(compact(texts[1])).toContain('DEPTH12');
    expect(compact(texts[1])).toContain(compact(METRIC_PAGE_NOTE));
  });

  it('does nothing when no imperial pages are listed', async () => {
    const doc = await PDFDocument.create();
    doc.addPage();
    await expect(appendMetricDrawingPages(doc, [])).resolves.toEqual([]);
    expect(doc.getPageCount()).toBe(1);
  });
});
