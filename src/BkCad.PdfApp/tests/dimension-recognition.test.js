import { describe, expect, it } from 'vitest';
import { PDFDocument, degrees } from 'pdf-lib';
import {
  DIMENSION_TYPE_NAMES,
  applyDimensionType,
  annotateDimensions,
  buildContentMap,
  buildPartQcDimensions,
  defaultInspectTool,
  dimensionIssues,
  dimensionTypeName,
  inspectToolName,
  isNumericDimensionType,
  layoutBadges,
  normalizeRecognizedDimensions,
  orderedDimensions,
  parseDecimalInput,
  placeBadge,
  renumberDimensions,
} from '../src/core/dimension-recognition.js';
import { buildPdf, extractText, openPdf, pageTexts } from './helpers/pdf.js';

async function textItems(bytes) {
  const { doc, task } = await openPdf(bytes);
  try {
    const pages = [];
    for (let i = 1; i <= doc.numPages; i++) {
      const content = await (await doc.getPage(i)).getTextContent();
      pages.push(content.items.map((entry) => entry.str ?? ''));
    }
    return pages;
  } finally {
    await task.destroy();
  }
}

const rawDimension = (overrides = {}) => ({
  left: 100,
  top: 100,
  right: 200,
  bottom: 130,
  type: 9,
  isNumeric: true,
  nominalValue: 25.4,
  upperTolerance: 0.05,
  lowerTolerance: -0.02,
  importance: 1,
  remarks: '',
  rawText: 'Ø25.4 +0.05/-0.02',
  ...overrides,
});

const item = (overrides = {}) => ({
  id: 1,
  page: 1,
  left: 100,
  top: 100,
  right: 200,
  bottom: 130,
  type: 2,
  isNumeric: true,
  nominalText: '长度',
  nominalValue: '30',
  upperTolerance: '0.1',
  lowerTolerance: '0.05',
  inspectTool: 101,
  importance: 1,
  remarks: '',
  rawText: '30±0.1',
  included: true,
  seqNo: 1,
  ...overrides,
});

describe('dimension types and normalization', () => {
  it('lists all 45 BKERP dimension types', () => {
    expect(DIMENSION_TYPE_NAMES).toHaveLength(45);
    expect(dimensionTypeName(0)).toBe('材料型号');
    expect(dimensionTypeName(9)).toBe('直径');
    expect(dimensionTypeName(44)).toBe('镀层厚度');
    expect(dimensionTypeName(45)).toBe('');
    expect([0, 1, 40, 42, 43].every(isNumericDimensionType)).toBe(false);
    expect([2, 9, 44].every(isNumericDimensionType)).toBe(true);
  });

  it('derives the same default inspection tool as the server', () => {
    expect(defaultInspectTool(1, false)).toBe(502);
    expect(defaultInspectTool(42, false)).toBe(501);
    expect(defaultInspectTool(44, true)).toBe(505);
    expect(defaultInspectTool(9, true)).toBe(101);
    expect(defaultInspectTool(40, false)).toBe(601);
  });

  it('normalizes, clamps, sorts and numbers recognized rows', () => {
    const items = normalizeRecognizedDimensions(
      [
        rawDimension({ left: 120, top: 300, right: 220, bottom: 330, type: 5, rawText: 'Ø20' }),
        rawDimension({ type: 1, isNumeric: false, nominalText: 'Ra3.2', rawText: 'Ra3.2', top: 50 }),
        rawDimension({ left: -20, right: 1200, top: 50, bottom: 80 }),
        { left: 1, top: 2, right: 1, bottom: 3, type: 2 },
        rawDimension({ type: 99, isNumeric: true, inspectTool: 0, nominalValue: 12 }),
      ],
      { page: 2 },
    );

    expect(items.map((entry) => entry.id)).toEqual([3, 2, 4, 1]);
    expect(items.every((entry) => entry.page === 2)).toBe(true);
    expect(items.every((entry) => entry.seqNo > 0)).toBe(true);

    const roughness = items.find((entry) => entry.type === 1);
    expect(roughness).toMatchObject({
      isNumeric: false,
      nominalText: 'Ra3.2',
      nominalValue: '0',
      upperTolerance: '0',
      lowerTolerance: '0',
      inspectTool: 502,
      seqNo: 2,
    });

    const diameter = items.find((entry) => entry.type === 9);
    expect(diameter).toMatchObject({
      isNumeric: true,
      nominalText: '直径',
      nominalValue: '25.4',
      upperTolerance: '0.05',
      lowerTolerance: '0.02',
      inspectTool: 101,
      importance: 1,
    });

    const clamped = items.find((entry) => entry.left === 0);
    expect(clamped).toMatchObject({ right: 1000, top: 50, bottom: 80, seqNo: 1 });
    expect(clamped.rawText).toBe('Ø25.4 +0.05/-0.02');

    const fallback = items.find((entry) => entry.nominalValue === '12');
    expect(fallback.type).toBe(2);
    expect(fallback.nominalText).toBe('长度');
    expect(fallback.inspectTool).toBe(101);
    expect(fallback.seqNo).toBe(3);
  });

  it('keeps rows without a numeric nominal as non-numeric when the flag says so', () => {
    const items = normalizeRecognizedDimensions([
      rawDimension({ type: 1, isNumeric: true, nominalText: 'Ra3.2', nominalValue: 0 }),
    ]);
    expect(items[0].isNumeric).toBe(false);
    expect(items[0].inspectTool).toBe(502);
    expect(items[0].nominalText).toBe('Ra3.2');
  });

  it('adjusts fields when the user changes a type', () => {
    const numeric = item();
    applyDimensionType(numeric, 1);
    expect(numeric).toMatchObject({
      type: 1,
      isNumeric: false,
      nominalText: '30±0.1',
      nominalValue: '0',
      upperTolerance: '0',
      lowerTolerance: '0',
      inspectTool: 502,
    });
    applyDimensionType(numeric, 44);
    expect(numeric).toMatchObject({
      type: 44,
      isNumeric: true,
      nominalText: '镀层厚度',
      inspectTool: 505,
    });
    applyDimensionType(numeric, 10);
    expect(numeric.nominalText).toBe('半径');
    expect(numeric.inspectTool).toBe(101);
  });

  it('parses decimal input strictly', () => {
    expect(parseDecimalInput(' 25.4 ')).toBe(25.4);
    expect(parseDecimalInput('−0.05')).toBe(-0.05);
    expect(parseDecimalInput('.5')).toBe(0.5);
    expect(parseDecimalInput('')).toBeNull();
    expect(parseDecimalInput('12abc')).toBeNull();
    expect(parseDecimalInput('1e3')).toBeNull();
    expect(parseDecimalInput('1,5')).toBeNull();
  });
});

describe('BKERP C payload', () => {
  it('flags missing selections and invalid fields', () => {
    expect(dimensionIssues([])).toEqual([{ id: null, field: 'selection' }]);
    expect(dimensionIssues([item({ included: false })])[0].field).toBe('selection');

    const numeric = item({ id: 3, nominalValue: '' });
    expect(dimensionIssues([numeric])).toEqual([{ id: 3, field: 'nominalValue' }]);
    expect(dimensionIssues([item({ upperTolerance: 'x' })])[0].field).toBe('upperTolerance');
    expect(dimensionIssues([item({ lowerTolerance: 'x' })])[0].field).toBe('lowerTolerance');

    const text = item({ id: 4, type: 1, isNumeric: false, nominalText: '  ', nominalValue: '0' });
    expect(dimensionIssues([text])).toEqual([{ id: 4, field: 'nominalText' }]);
  });

  it('renumbers included rows in drawing order and clears excluded rows', () => {
    const items = [
      item({ id: 1, top: 300, seqNo: 9 }),
      item({ id: 2, top: 100, seqNo: 8 }),
      item({ id: 3, top: 50, included: false, seqNo: 7 }),
    ];
    expect(renumberDimensions(items).map((entry) => entry.id)).toEqual([2, 1]);
    expect(items.map((entry) => [entry.id, entry.seqNo])).toEqual([
      [1, 2],
      [2, 1],
      [3, 0],
    ]);
    expect(orderedDimensions(items).map((entry) => entry.id)).toEqual([2, 1]);
  });

  it('builds PartQcDimension rows with camelCase fields and numeric enums', () => {
    const items = [
      item({ id: 1, top: 300, nominalValue: '30', upperTolerance: '-0.1', lowerTolerance: '0.05', importance: 2, remarks: ' 关键 ' }),
      item({
        id: 2,
        top: 100,
        type: 1,
        isNumeric: false,
        nominalText: ' Ra3.2 ',
        nominalValue: '0',
        upperTolerance: '0',
        lowerTolerance: '0',
        inspectTool: 502,
        importance: 0,
      }),
      item({ id: 3, top: 20, included: false, type: 9 }),
    ];
    const rows = buildPartQcDimensions(items);

    expect(rows).toEqual([
      {
        id: 0,
        seqNo: 1,
        type: 1,
        isNumeric: false,
        nominalText: 'Ra3.2',
        nominalValue: 0,
        upperTolerance: 0,
        lowerTolerance: 0,
        inspectTool: 502,
        importance: 0,
        isActive: true,
        remarks: '',
        changeLog: '',
      },
      {
        id: 0,
        seqNo: 2,
        type: 2,
        isNumeric: true,
        nominalText: '长度',
        nominalValue: 30,
        upperTolerance: 0.1,
        lowerTolerance: 0.05,
        inspectTool: 101,
        importance: 2,
        isActive: true,
        remarks: '关键',
        changeLog: '',
      },
    ]);
    expect(Object.keys(rows[0])).toEqual([
      'id',
      'seqNo',
      'type',
      'isNumeric',
      'nominalText',
      'nominalValue',
      'upperTolerance',
      'lowerTolerance',
      'inspectTool',
      'importance',
      'isActive',
      'remarks',
      'changeLog',
    ]);
  });

  it('validates dimensions without requiring a part number', () => {
    expect(() => buildPartQcDimensions([item()])).not.toThrow();
    expect(() => buildPartQcDimensions([item({ nominalValue: '?' })])).toThrow(
      'Check the highlighted dimension fields',
    );
  });

  it('names inspection tools and falls back to other for unknown codes', () => {
    expect(inspectToolName(101)).toBe('卡尺');
    expect(inspectToolName(502)).toBe('粗糙度仪');
    expect(inspectToolName(505)).toBe('膜厚测试仪');
    expect(inspectToolName(901)).toBe('其他');
    expect(inspectToolName(9999)).toBe('其他');
  });
});

describe('badge layout and numbered copy', () => {
  it('places a badge outside the dimension box and avoids other badges', () => {
    const frame = { width: 600, height: 800 };
    const box = { u0: 100, u1: 200, vBottom: 600, vTop: 650 };
    const first = placeBadge(box, 10, frame, []);
    expect(first.u + 10 <= box.u0 || first.u - 10 >= box.u1 || first.v + 10 <= box.vBottom || first.v - 10 >= box.vTop).toBe(true);
    expect(first.targetU).toBeGreaterThanOrEqual(box.u0);
    expect(first.targetU).toBeLessThanOrEqual(box.u1);
    expect(first.targetV).toBeGreaterThanOrEqual(box.vBottom);
    expect(first.targetV).toBeLessThanOrEqual(box.vTop);

    const second = placeBadge(box, 10, frame, [{ u: first.u, v: first.v }]);
    expect(Math.hypot(second.u - first.u, second.v - first.v)).toBeGreaterThanOrEqual(21);
  });

  it('moves a badge into blank whitespace away from drawing content', () => {
    const frame = { width: 600, height: 800 };
    const box = { u0: 100, u1: 200, vBottom: 600, vTop: 650 };
    const cols = 60;
    const rows = 80;
    const data = new Uint8ClampedArray(cols * rows * 4);
    for (let y = 0; y < rows; y++) {
      for (let x = 0; x < cols; x++) {
        const i = (y * cols + x) * 4;
        const u = ((x + 0.5) / cols) * frame.width;
        const v = frame.height - ((y + 0.5) / rows) * frame.height;
        const blank = u >= box.u0 && u <= box.u1 && v < box.vBottom;
        const value = blank ? 255 : 0;
        data[i] = value;
        data[i + 1] = value;
        data[i + 2] = value;
        data[i + 3] = 255;
      }
    }
    const map = buildContentMap({ data, width: cols, height: rows }, frame);

    const spot = placeBadge(box, 10, frame, [], map);

    expect(spot.v + 10).toBeLessThanOrEqual(box.vBottom);
    expect(spot.u - 10).toBeGreaterThanOrEqual(box.u0);
    expect(spot.u + 10).toBeLessThanOrEqual(box.u1);
    expect(spot.targetV).toBe(box.vBottom);
  });

  it('keeps badges inside the page near an edge', () => {
    const frame = { width: 300, height: 300 };
    const spot = placeBadge({ u0: 0, u1: 20, vBottom: 280, vTop: 300 }, 12, frame, []);
    expect(spot.u - 12).toBeGreaterThanOrEqual(0);
    expect(spot.u + 12).toBeLessThanOrEqual(300);
    expect(spot.v - 12).toBeGreaterThanOrEqual(0);
    expect(spot.v + 12).toBeLessThanOrEqual(300);
  });

  it('lays out numbered markers using the same reader coordinates as the page', () => {
    const frame = { width: 612, height: 792 };
    const items = [
      item({ id: 1, top: 100, left: 100, right: 200, bottom: 120 }),
      item({ id: 2, top: 110, left: 100, right: 200, bottom: 130 }),
    ];
    const markers = layoutBadges(items, frame);
    expect(markers.map((marker) => marker.seqNo)).toEqual([1, 2]);
    expect(markers[0].box.u0).toBeCloseTo(61.2, 6);
    expect(markers[0].box.u1).toBeCloseTo(122.4, 6);
    expect(markers[0].box.vBottom).toBeCloseTo(696.96, 6);
    expect(markers[0].box.vTop).toBeCloseTo(712.8, 6);
    expect(markers[0].radius).toBeCloseTo(9.792, 5);
    expect(Math.hypot(markers[0].u - markers[1].u, markers[0].v - markers[1].v)).toBeGreaterThan(19);
  });

  it('writes a new PDF with numbered marks and leaves the source untouched', async () => {
    const { bytes } = await buildPdf([['Drawing 30±0.1'], ['Second sheet']]);
    const snapshot = bytes.slice();
    const items = [
      item({ id: 1, page: 1, top: 100, left: 80, right: 300, bottom: 140 }),
      item({ id: 2, page: 1, top: 240, left: 120, right: 280, bottom: 275, type: 1, isNumeric: false, nominalText: 'Ra3.2', rawText: 'Ra3.2', nominalValue: '0', upperTolerance: '0', lowerTolerance: '0', inspectTool: 502 }),
      item({ id: 3, page: 1, top: 300, left: 150, right: 260, bottom: 340, included: false }),
    ];

    const out = await annotateDimensions(bytes, items);

    expect(bytes).toEqual(snapshot);
    expect(out).not.toEqual(bytes);
    const texts = await pageTexts(out);
    expect(texts[0]).toContain('Drawing 30±0.1');
    const drawn = await textItems(out);
    expect(drawn[0]).toContain('1');
    expect(drawn[0]).toContain('2');
    expect(drawn[0]).not.toContain('3');
    expect(drawn[1]).toEqual(['Second sheet']);
    await expect(extractText(out)).resolves.toContain('Second sheet');

    const doc = await PDFDocument.load(out);
    expect(doc.getPageCount()).toBe(2);
  });

  it('draws upright on rotated pages', async () => {
    const doc = await PDFDocument.create();
    const page = doc.addPage([612, 792]);
    page.setRotation(degrees(90));
    const bytes = await doc.save();
    const out = await annotateDimensions(bytes, [
      item({ page: 1, left: 50, top: 40, right: 400, bottom: 90 }),
    ]);
    const loaded = await PDFDocument.load(out);
    expect(loaded.getPage(0).getRotation().angle).toBe(90);
    expect(await extractText(out)).toContain('1');
  });

  it('refuses an empty selection or a missing page', async () => {
    const { bytes } = await buildPdf([['Drawing']]);
    await expect(annotateDimensions(bytes, [item({ included: false })])).rejects.toThrow(
      'Select at least one dimension',
    );
    await expect(annotateDimensions(bytes, [item({ page: 2 })])).rejects.toThrow(
      'missing page',
    );
  });
});
