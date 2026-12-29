import { describe, expect, it } from 'vitest';
import { PDFDocument, degrees } from 'pdf-lib';
import {
  DEFAULT_INCREMENT,
  DEFAULT_START_NUMBER,
  DIMENSION_TYPE_NAMES,
  MAX_INCREMENT,
  MAX_START_NUMBER,
  applyDimensionType,
  annotateDimensions,
  appendDimensionChangeLog,
  badgeArrowShape,
  badgeLabelFontSize,
  badgeRadius,
  buildContentMap,
  buildPartQcDimensions,
  combineRecognizedDimensions,
  createManualDimension,
  defaultInspectTool,
  dimensionIssues,
  dimensionTypeName,
  formatChangeLogTime,
  formatElapsedTime,
  inspectToolName,
  isNumericDimensionType,
  isValidIncrement,
  isValidStartNumber,
  layoutBadges,
  manualBadgeSpot,
  moveDimensionBox,
  newDimensionChangeLog,
  nextDimensionNumber,
  normalizeManualDimensionNumbers,
  normalizeRecognizedDimensions,
  orderedDimensions,
  parseDecimalInput,
  placeBadge,
  renumberDimensions,
  sortDimensions,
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
  it('lists all 46 BKERP dimension types', () => {
    expect(DIMENSION_TYPE_NAMES).toHaveLength(46);
    expect(dimensionTypeName(0)).toBe('材料型号');
    expect(dimensionTypeName(9)).toBe('直径');
    expect(dimensionTypeName(44)).toBe('镀层厚度');
    expect(dimensionTypeName(45)).toBe('数量');
    expect(dimensionTypeName(46)).toBe('');
    expect([0, 1, 40, 42, 43].every(isNumericDimensionType)).toBe(false);
    expect([2, 9, 44, 45].every(isNumericDimensionType)).toBe(true);
  });

  it('derives the same default inspection tool as the server', () => {
    expect(defaultInspectTool(1, false)).toBe(502);
    expect(defaultInspectTool(42, false)).toBe(501);
    expect(defaultInspectTool(44, true)).toBe(505);
    expect(defaultInspectTool(9, true)).toBe(101);
    expect(defaultInspectTool(40, false)).toBe(601);
    expect(defaultInspectTool(45, true)).toBe(601);
    expect(defaultInspectTool(45, false)).toBe(601);
  });

  it('creates a manual dimension targeting the clicked point with an offset badge', () => {
    const manual = createManualDimension({ id: 8, page: 2, x: 250, y: 400 });
    expect(manual).toMatchObject({
      id: 8,
      page: 2,
      left: 245,
      top: 395,
      right: 255,
      bottom: 405,
      type: 2,
      isNumeric: true,
      nominalText: '长度',
      nominalValue: '0',
      upperTolerance: '0',
      lowerTolerance: '0',
      inspectTool: 101,
      importance: 0,
      remarks: '',
      rawText: '',
      included: true,
      seqNo: 0,
      badgeU: 275,
      badgeV: 625,
    });
    expect(dimensionIssues([manual])).toEqual([]);
  });

  it('keeps manual dimension boxes and offset badges inside the page near its edges', () => {
    expect(createManualDimension({ id: 1, page: 1, x: 0, y: 0 })).toMatchObject({
      left: 0,
      top: 0,
      right: 10,
      bottom: 10,
      badgeU: 25,
      badgeV: 975,
    });
    expect(createManualDimension({ id: 2, page: 1, x: 1000, y: 1000 })).toMatchObject({
      left: 990,
      top: 990,
      right: 1000,
      bottom: 1000,
      badgeU: 975,
      badgeV: 25,
    });
    expect(createManualDimension({ id: 3, page: 1, x: -50, y: 1200 })).toMatchObject({
      left: 0,
      top: 990,
      right: 10,
      bottom: 1000,
      badgeU: 25,
      badgeV: 25,
    });
  });

  it('moves dimension boxes without resizing and clamps them to the page', () => {
    const box = { left: 100, top: 200, right: 300, bottom: 250 };
    expect(moveDimensionBox(box, 50, -20)).toEqual({
      left: 150,
      top: 180,
      right: 350,
      bottom: 230,
    });
    expect(moveDimensionBox(box, -500, 1500)).toEqual({
      left: 0,
      top: 950,
      right: 200,
      bottom: 1000,
    });
    expect(moveDimensionBox(box, 1000, -1000)).toEqual({
      left: 800,
      top: 0,
      right: 1000,
      bottom: 50,
    });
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

    expect(items.map((entry) => entry.id)).toEqual([2, 1, 3, 4]);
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
    expect(clamped).toMatchObject({ right: 1000, top: 50, bottom: 80, seqNo: 4 });
    expect(clamped.rawText).toBe('Ø25.4 +0.05/-0.02');

    const fallback = items.find((entry) => entry.nominalValue === '12');
    expect(fallback.type).toBe(2);
    expect(fallback.nominalText).toBe('长度');
    expect(fallback.inspectTool).toBe(101);
    expect(fallback.seqNo).toBe(5);
  });

  it('numbers by category in returned order and honours a custom start number', () => {
    const items = normalizeRecognizedDimensions([
      rawDimension({ type: 2, rawText: '30', top: 400, bottom: 430 }),
      rawDimension({ type: 11, rawText: 'Ø8', top: 300, bottom: 330 }),
      rawDimension({ type: 28, rawText: '▱0.02', top: 200, bottom: 230 }),
      rawDimension({ type: 0, isNumeric: false, nominalText: '45钢', rawText: '45钢', top: 100 }),
      rawDimension({ type: 43, isNumeric: false, nominalText: '发黑', rawText: '发黑', top: 90, bottom: 120 }),
      rawDimension({ type: 36, rawText: 'M8底孔', top: 310, bottom: 340 }),
      rawDimension({ type: 1, isNumeric: false, nominalText: 'Ra3.2', rawText: 'Ra3.2', top: 150, bottom: 180 }),
      rawDimension({ type: 5, rawText: 'Ø20', top: 250, bottom: 280 }),
      rawDimension({ type: 44, rawText: '镀层8μm', top: 350, bottom: 380 }),
      rawDimension({ type: 31, rawText: '⊥0.05', top: 180, bottom: 210 }),
    ]);

    expect(items.map((entry) => entry.type)).toEqual([
      0, 43, 1, 28, 31, 11, 36, 5, 2, 44,
    ]);
    expect(items.map((entry) => entry.seqNo)).toEqual([2, 3, 4, 5, 6, 7, 8, 9, 10, 11]);

    const custom = normalizeRecognizedDimensions(
      [
        rawDimension({ type: 43, isNumeric: false, nominalText: '发黑' }),
        rawDimension({ type: 0, isNumeric: false, nominalText: '45钢' }),
        rawDimension({ type: 2 }),
      ],
      { startNumber: 100 },
    );
    expect(custom.map((entry) => [entry.type, entry.seqNo])).toEqual([
      [0, 100],
      [43, 101],
      [2, 102],
    ]);

    const fromOne = normalizeRecognizedDimensions(
      [
        rawDimension({ type: 43, isNumeric: false, nominalText: '发黑' }),
        rawDimension({ type: 0, isNumeric: false, nominalText: '45钢' }),
      ],
      { startNumber: 1 },
    );
    expect(fromOne.map((entry) => [entry.type, entry.seqNo])).toEqual([
      [0, 1],
      [43, 2],
    ]);

    const stepped = normalizeRecognizedDimensions(
      [
        rawDimension({ type: 2 }),
        rawDimension({ type: 43, isNumeric: false, nominalText: '发黑' }),
        rawDimension({ type: 0, isNumeric: false, nominalText: '45钢' }),
      ],
      { startNumber: 100, increment: 5 },
    );
    expect(stepped.map((entry) => [entry.type, entry.seqNo])).toEqual([
      [0, 100],
      [43, 105],
      [2, 110],
    ]);
  });

  it('validates numbering start and increment bounds and falls back safely in normalization', () => {
    expect([DEFAULT_START_NUMBER, MAX_START_NUMBER]).toEqual([2, 999]);
    expect([DEFAULT_INCREMENT, MAX_INCREMENT]).toEqual([1, 10]);
    expect([1, 2, 999].every(isValidStartNumber)).toBe(true);
    expect([0, -1, 1000, 1.5, '5', Number.NaN].some(isValidStartNumber)).toBe(false);
    expect([1, 5, 10].every(isValidIncrement)).toBe(true);
    expect([0, -1, 11, 1.5, '2', Number.NaN].some(isValidIncrement)).toBe(false);

    const fallback = normalizeRecognizedDimensions(
      [rawDimension({ type: 0, isNumeric: false, nominalText: '45钢' }), rawDimension({ type: 43, isNumeric: false, nominalText: '发黑' })],
      { startNumber: 1000, increment: 11 },
    );
    expect(fallback.map((entry) => entry.seqNo)).toEqual([2, 3]);

    const max = normalizeRecognizedDimensions(
      [rawDimension({ type: 0, isNumeric: false, nominalText: '45钢' }), rawDimension({ type: 43, isNumeric: false, nominalText: '发黑' })],
      { startNumber: 999, increment: 10 },
    );
    expect(max.map((entry) => entry.seqNo)).toEqual([999, 1009]);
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

    const quantity = item({
      nominalValue: '4',
      upperTolerance: '0.2',
      lowerTolerance: '0.1',
      inspectTool: 101,
    });
    applyDimensionType(quantity, 45);
    expect(quantity).toMatchObject({
      type: 45,
      isNumeric: true,
      nominalText: '数量',
      nominalValue: '4',
      upperTolerance: '0',
      lowerTolerance: '0',
      inspectTool: 601,
    });
    applyDimensionType(quantity, 2);
    expect(quantity).toMatchObject({
      type: 2,
      isNumeric: true,
      nominalText: '长度',
      inspectTool: 101,
    });
  });

  it('forces quantity rows to numeric, visual inspection and zero tolerance', () => {
    const [normalized] = normalizeRecognizedDimensions([
      {
        left: 10,
        top: 10,
        right: 60,
        bottom: 30,
        type: 45,
        isNumeric: false,
        nominalValue: 4,
        upperTolerance: 0.2,
        lowerTolerance: 0.1,
        inspectTool: 101,
        nominalText: '4X',
        rawText: '4X',
      },
    ]);
    expect(normalized).toMatchObject({
      type: 45,
      isNumeric: true,
      nominalText: '数量',
      nominalValue: '4',
      upperTolerance: '0',
      lowerTolerance: '0',
      inspectTool: 601,
    });

    const [row] = buildPartQcDimensions([
      {
        ...normalized,
        isNumeric: false,
        inspectTool: 101,
        upperTolerance: '0.3',
        lowerTolerance: '0.2',
        seqNo: 2,
      },
    ]);
    expect(row).toMatchObject({
      type: 45,
      isNumeric: true,
      nominalText: '数量',
      nominalValue: 4,
      upperTolerance: 0,
      lowerTolerance: 0,
      inspectTool: 601,
    });
    expect(
      dimensionIssues([
        item({
          type: 45,
          isNumeric: false,
          nominalValue: '4',
          upperTolerance: 'x',
          lowerTolerance: 'x',
        }),
      ]),
    ).toEqual([]);
    expect(dimensionIssues([item({ type: 45, nominalValue: '' })])).toEqual([
      { id: 1, field: 'nominalValue' },
    ]);
  });

  it('drops near-duplicate and page-sized recognition boxes', () => {
    const base = rawDimension({
      type: 9,
      nominalValue: 8,
      rawText: 'Ø8',
      left: 100,
      top: 100,
      right: 180,
      bottom: 120,
    });
    const items = normalizeRecognizedDimensions([
      base,
      { ...base, left: 101, top: 101, right: 181, bottom: 121 },
      rawDimension({ type: 2, left: 0, top: 0, right: 1000, bottom: 1000, nominalValue: 10 }),
      rawDimension({ left: 300, top: 300, right: 380, bottom: 320, nominalValue: 12, rawText: 'Ø12' }),
      rawDimension({ type: 45, left: 100, top: 100, right: 180, bottom: 120, nominalValue: 4, rawText: '4X' }),
    ]);
    expect(items.map((entry) => [entry.type, entry.nominalValue])).toEqual([
      [9, '8'],
      [9, '12'],
      [45, '4'],
    ]);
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

describe('wait timer formatting', () => {
  it('formats elapsed milliseconds as mm:ss', () => {
    expect(formatElapsedTime(0)).toBe('00:00');
    expect(formatElapsedTime(999)).toBe('00:00');
    expect(formatElapsedTime(1000)).toBe('00:01');
    expect(formatElapsedTime(61000)).toBe('01:01');
    expect(formatElapsedTime(600000)).toBe('10:00');
    expect(formatElapsedTime(-5000)).toBe('00:00');
    expect(formatElapsedTime(Number.NaN)).toBe('00:00');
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

  it('renumbers included rows by category and returned order and clears excluded rows', () => {
    const items = [
      item({ id: 1, type: 2, top: 300, seqNo: 9 }),
      item({ id: 2, type: 28, top: 100, seqNo: 8 }),
      item({ id: 3, type: 2, top: 50, included: false, seqNo: 7 }),
    ];
    expect(renumberDimensions(items).map((entry) => entry.id)).toEqual([2, 1]);
    expect(items.map((entry) => [entry.id, entry.seqNo])).toEqual([
      [1, 3],
      [2, 2],
      [3, 0],
    ]);
    expect(orderedDimensions(items).map((entry) => entry.id)).toEqual([2, 1]);
  });

  it('supports a custom starting number when renumbering dimensions', () => {
    const items = [
      item({ id: 1, type: 43, isNumeric: false, seqNo: 0 }),
      item({ id: 2, type: 0, isNumeric: false, seqNo: 0 }),
      item({ id: 3, type: 2, seqNo: 0 }),
    ];
    const ordered = renumberDimensions(items, 100);
    expect(ordered.map((entry) => [entry.type, entry.seqNo])).toEqual([
      [0, 100],
      [43, 101],
      [2, 102],
    ]);

    const stepped = renumberDimensions(
      [
        item({ id: 1, type: 2, seqNo: 0 }),
        item({ id: 2, type: 0, isNumeric: false, seqNo: 0 }),
        item({ id: 3, type: 43, isNumeric: false, seqNo: 0 }),
      ],
      100,
      5,
    );
    expect(stepped.map((entry) => [entry.type, entry.seqNo])).toEqual([
      [0, 100],
      [43, 105],
      [2, 110],
    ]);
  });

  it('keeps returned order after deletion and closes numbering gaps', () => {
    const items = [
      item({ id: 1, top: 300 }),
      item({ id: 2, top: 100 }),
      item({ id: 3, top: 200 }),
    ];
    renumberDimensions(items);
    expect(sortDimensions(items).map((entry) => [entry.id, entry.seqNo])).toEqual([
      [1, 2],
      [2, 3],
      [3, 4],
    ]);

    const remaining = items.filter((entry) => entry.id !== 3);
    renumberDimensions(remaining);
    expect(sortDimensions(remaining).map((entry) => [entry.id, entry.seqNo])).toEqual([
      [1, 2],
      [2, 3],
    ]);
  });

  it('allocates fresh numbers when automatic numbering is off', () => {
    const items = [
      item({ id: 1, seqNo: 3 }),
      item({ id: 2, included: false, seqNo: 8 }),
      item({ id: 3, seqNo: 0 }),
    ];
    expect(nextDimensionNumber(items)).toBe(9);
    expect(nextDimensionNumber([])).toBe(2);
    expect(nextDimensionNumber([], 100)).toBe(100);
    expect(nextDimensionNumber(items, 100)).toBe(100);
    expect(nextDimensionNumber([item({ id: 1, seqNo: 150 })], 100)).toBe(151);
    expect(nextDimensionNumber([item({ id: 1, seqNo: 150 })], 100, 5)).toBe(155);
    expect(nextDimensionNumber([], 100, 5)).toBe(100);
    expect(nextDimensionNumber([item({ id: 1, seqNo: 13 }), item({ id: 2, seqNo: 8, included: false })], 2, 5)).toBe(18);
  });

  it('preserves valid manual numbers and repairs missing or duplicate included rows', () => {
    const items = [
      item({ id: 1, top: 300, seqNo: 10 }),
      item({ id: 2, top: 100, seqNo: 10 }),
      item({ id: 3, top: 200, seqNo: 0 }),
      item({ id: 4, top: 50, included: false, seqNo: 4 }),
      item({ id: 5, top: 400, seqNo: 7 }),
    ];
    normalizeManualDimensionNumbers(items);
    expect(items.map((entry) => [entry.id, entry.seqNo])).toEqual([
      [1, 10],
      [2, 11],
      [3, 12],
      [4, 4],
      [5, 7],
    ]);

    const custom = [
      item({ id: 1, type: 2, seqNo: 3 }),
      item({ id: 2, type: 2, seqNo: 0 }),
    ];
    normalizeManualDimensionNumbers(custom, 100);
    expect(custom.map((entry) => entry.seqNo)).toEqual([3, 100]);

    const stepped = [
      item({ id: 1, seqNo: 100 }),
      item({ id: 2, seqNo: 105 }),
      item({ id: 3, seqNo: 100 }),
      item({ id: 4, seqNo: 0 }),
    ];
    normalizeManualDimensionNumbers(stepped, 100, 5);
    expect(stepped.map((entry) => entry.seqNo)).toEqual([100, 105, 110, 115]);
  });

  it('builds PartQcDimension rows with camelCase fields and numeric enums', () => {
    const items = [
      item({ id: 1, top: 300, nominalValue: '30', upperTolerance: '-0.1', lowerTolerance: '0.05', importance: 2, remarks: ' 关键 ', seqNo: 2 }),
      item({
        id: 2,
        top: 100,
        seqNo: 1,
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
    expect(inspectToolName(506)).toBe('金属成分分析仪');
    expect(inspectToolName(901)).toBe('其他');
    expect(inspectToolName(9999)).toBe('其他');
  });

  it('formats per-dimension change logs like BKERP C', () => {
    const now = new Date(2026, 11, 27, 8, 5, 9);
    expect(formatChangeLogTime(now)).toBe('2026-12-27 08:05:09');
    expect(newDimensionChangeLog(3, ' alice ', now)).toBe(
      '2026-12-27 08:05:09 alice 新增尺寸3',
    );
    expect(newDimensionChangeLog(3, '', now)).toBe('2026-12-27 08:05:09 新增尺寸3');

    const item = { seqNo: 3, changeLog: '2026-12-27 08:05:09 alice 新增尺寸3  ' };
    expect(appendDimensionChangeLog(item, 'bob', new Date(2026, 11, 27, 9, 6, 7))).toBe(
      '2026-12-27 08:05:09 alice 新增尺寸3\n2026-12-27 09:06:07 bob 编辑尺寸3',
    );
    expect(item.changeLog).toBe(
      '2026-12-27 08:05:09 alice 新增尺寸3\n2026-12-27 09:06:07 bob 编辑尺寸3',
    );
  });

  it('keeps manual numbers in PartQc rows', () => {
    const rows = buildPartQcDimensions([
      item({ id: 1, top: 300, seqNo: 8 }),
      item({ id: 2, top: 100, seqNo: 3 }),
      item({ id: 3, top: 50, included: false, seqNo: 99 }),
    ]);
    expect(rows.map((row) => row.seqNo)).toEqual([8, 3]);

    const steppedRows = buildPartQcDimensions(
      [
        item({ id: 1, top: 300, seqNo: 0 }),
        item({ id: 2, top: 100, seqNo: 0 }),
      ],
      100,
      5,
    );
    expect(steppedRows.map((row) => row.seqNo)).toEqual([100, 105]);
  });

  it('carries explicit numeric, active and change log fields into PartQc rows', () => {    const manual = createManualDimension({ id: 1, page: 1, x: 500, y: 500 });
    expect(manual).toMatchObject({ isActive: true, changeLog: '' });
    const normalized = normalizeRecognizedDimensions([rawDimension()]);
    expect(normalized[0]).toMatchObject({ isActive: true, changeLog: '' });

    const rows = buildPartQcDimensions([
      item({
        type: 1,
        isNumeric: true,
        nominalValue: '12.5',
        upperTolerance: '0.1',
        lowerTolerance: '0.2',
        isActive: false,
        changeLog: '2026-12-27 08:05:09 alice 新增尺寸1\n第二行',
      }),
      item({
        id: 2,
        top: 300,
        type: 2,
        isNumeric: false,
        nominalText: ' 30±0.1 ',
        nominalValue: '0',
        upperTolerance: '0',
        lowerTolerance: '0',
        isActive: true,
        seqNo: 2,
      }),
    ]);
    expect(rows[0]).toMatchObject({
      seqNo: 1,
      type: 1,
      isNumeric: true,
      nominalText: '表面粗糙度',
      nominalValue: 12.5,
      isActive: false,
      changeLog: '2026-12-27 08:05:09 alice 新增尺寸1\n第二行',
    });
    expect(rows[1]).toMatchObject({
      seqNo: 2,
      type: 2,
      isNumeric: false,
      nominalText: '30±0.1',
      nominalValue: 0,
      isActive: true,
      changeLog: '',
    });
  });
});

describe('multi-page recognition', () => {
  it('numbers recognized dimensions continuously across pages', () => {
    const combined = combineRecognizedDimensions([
      {
        page: 1,
        result: {
          dimensions: [
            rawDimension({ left: 100, top: 100, right: 200, bottom: 130 }),
            rawDimension({ left: 300, top: 400, right: 420, bottom: 430, nominalValue: 12 }),
          ],
          elapsedMs: 1200,
          defaultTolerance: {
            kind: 'ISO2768F',
            source: 'iso2768F',
            rawText: 'ISO 2768-F',
            appliedCount: 1,
            ranges: [],
          },
        },
      },
      {
        page: 2,
        result: {
          dimensions: [rawDimension({ left: 50, top: 200, right: 160, bottom: 230 })],
          elapsedMs: 800,
          truncated: true,
          defaultTolerance: {
            kind: 'FIXED',
            source: 'drawing',
            rawText: '未注公差 ±0.2',
            appliedCount: 2,
            ranges: [],
          },
        },
      },
    ]);

    expect(combined.items.map((entry) => [entry.id, entry.page, entry.seqNo])).toEqual([
      [1, 1, 2],
      [2, 1, 3],
      [3, 2, 4],
    ]);
    expect(combined.startNumber).toBe(2);
    expect(combined.increment).toBe(1);
    expect(combined.items.every((entry) => entry.included)).toBe(true);
    expect(combined.truncated).toBe(true);
    expect(combined.elapsedMs).toBe(2000);
    expect(combined.defaultTolerance).toMatchObject({
      kind: 'FIXED',
      rawText: '未注公差 ±0.2',
      appliedCount: 3,
    });
  });

  it('falls back to the ISO 2768-F summary and handles empty input', () => {
    const combined = combineRecognizedDimensions([
      {
        page: 1,
        result: {
          dimensions: [],
          defaultTolerance: {
            kind: 'ISO2768F',
            source: 'iso2768F',
            rawText: 'ISO 2768-F',
            appliedCount: 2,
          },
        },
      },
      {
        page: 2,
        result: {
          dimensions: [rawDimension()],
          defaultTolerance: {
            kind: 'ISO2768F',
            source: 'iso2768F',
            rawText: 'ISO 2768-F',
            appliedCount: 1,
          },
        },
      },
    ]);
    expect(combined.items).toHaveLength(1);
    expect(combined.items[0]).toMatchObject({ page: 2, seqNo: 2 });
    expect(combined.defaultTolerance).toMatchObject({ kind: 'ISO2768F', appliedCount: 3 });
    expect(combineRecognizedDimensions([])).toMatchObject({
      items: [],
      truncated: false,
      elapsedMs: 0,
      defaultTolerance: null,
      startNumber: 2,
      increment: 1,
    });

    const custom = combineRecognizedDimensions(
      [
        {
          page: 1,
          result: { dimensions: [rawDimension({ type: 2 }), rawDimension({ type: 0, isNumeric: false, nominalText: '45钢' })] },
        },
        {
          page: 2,
          result: { dimensions: [rawDimension({ type: 43, isNumeric: false, nominalText: '发黑' })] },
        },
      ],
      { startNumber: 100 },
    );
    expect(custom.items.map((entry) => [entry.type, entry.seqNo])).toEqual([
      [0, 100],
      [43, 101],
      [2, 102],
    ]);
    expect(custom.startNumber).toBe(100);
    expect(custom.increment).toBe(1);

    const stepped = combineRecognizedDimensions(
      [
        {
          page: 1,
          result: { dimensions: [rawDimension({ type: 2 }), rawDimension({ type: 0, isNumeric: false, nominalText: '45钢' })] },
        },
        {
          page: 2,
          result: { dimensions: [rawDimension({ type: 43, isNumeric: false, nominalText: '发黑' })] },
        },
      ],
      { startNumber: 100, increment: 5 },
    );
    expect(stepped.items.map((entry) => [entry.type, entry.seqNo])).toEqual([
      [0, 100],
      [43, 105],
      [2, 110],
    ]);
    expect(stepped.startNumber).toBe(100);
    expect(stepped.increment).toBe(5);
  });
});

describe('manual badge placement', () => {
  it('clamps a dragged badge inside the page and stops the arrow just outside the nearest corner', () => {
    const frame = { width: 1000, height: 500 };
    const box = { u0: 100, u1: 200, vBottom: 275, vTop: 300 };
    const spot = manualBadgeSpot(box, 12, frame, 2000, -50);
    expect(spot.u).toBeCloseTo(986, 6);
    expect(spot.v).toBeCloseTo(14, 6);
    expect(spot.targetU - box.u1).toBeCloseTo(3.6, 6);
    expect(box.vBottom - spot.targetV).toBeCloseTo(1.1954, 4);
  });

  it('keeps a dragged badge position in the shared layout used by the numbered PDF', () => {
    const frame = { width: 1000, height: 500 };
    const items = [
      item({
        id: 1,
        page: 1,
        top: 400,
        left: 100,
        right: 200,
        bottom: 450,
        badgeU: 500,
        badgeV: 500,
      }),
    ];
    const [marker] = layoutBadges(items, frame);
    expect(marker.u).toBeCloseTo(500, 6);
    expect(marker.v).toBeCloseTo(250, 6);
    expect(marker.targetU - marker.box.u1).toBeCloseTo(1.725, 6);
    expect(marker.targetV).toBeCloseTo(278.558245, 5);
  });

  it('keeps the arrow aiming at the first digit from outside a horizontal value', () => {
    const frame = { width: 1000, height: 500 };
    const items = [
      item({
        id: 1,
        page: 1,
        top: 400,
        left: 100,
        right: 250,
        bottom: 430,
        rawText: 'Ø25.4 +0.05/-0.02',
      }),
    ];
    const [marker] = layoutBadges(items, frame);
    const { box, radius, targetU, targetV, u, v } = marker;
    const anchorU = 100 + (1.5 / 17) * 150;
    const anchorV = 292.5;
    const left = Math.max(box.u0 - targetU, targetU - box.u1);
    const vertical = Math.max(box.vBottom - targetV, targetV - box.vTop);
    expect(Math.max(left, vertical)).toBeCloseTo(Math.max(1, radius * 0.3), 6);
    expect(left > 0 || vertical > 0).toBe(true);
    const cross =
      (u - anchorU) * (targetV - anchorV) - (v - anchorV) * (targetU - anchorU);
    expect(Math.abs(cross)).toBeLessThan(1e-6);
    expect(Math.hypot(targetU - anchorU, targetV - anchorV)).toBeLessThan(
      Math.hypot(u - anchorU, v - anchorV),
    );
  });

  it('keeps the arrow aiming at the first digit from outside a vertical value', () => {
    const frame = { width: 1000, height: 1000 };
    const items = [
      item({
        id: 1,
        page: 1,
        top: 200,
        left: 100,
        right: 150,
        bottom: 400,
        rawText: '98,5',
      }),
    ];
    const [marker] = layoutBadges(items, frame);
    const { box, radius, targetU, targetV, u, v } = marker;
    const anchorU = 125;
    const anchorV = 625;
    const left = Math.max(box.u0 - targetU, targetU - box.u1);
    const vertical = Math.max(box.vBottom - targetV, targetV - box.vTop);
    expect(Math.max(left, vertical)).toBeCloseTo(Math.max(1, radius * 0.3), 6);
    expect(left > 0 || vertical > 0).toBe(true);
    const cross =
      (u - anchorU) * (targetV - anchorV) - (v - anchorV) * (targetU - anchorU);
    expect(Math.abs(cross)).toBeLessThan(1e-6);
    expect(Math.hypot(targetU - anchorU, targetV - anchorV)).toBeLessThan(
      Math.hypot(u - anchorU, v - anchorV),
    );
    expect(targetV).toBeLessThan((box.vBottom + box.vTop) / 2);
  });

  it('sizes badges, labels and arrowheads compactly with a clear arrow gap', () => {
    expect(badgeRadius({ width: 595, height: 841 })).toBeCloseTo(6.8425, 5);
    expect(badgeRadius({ width: 612, height: 792 })).toBeCloseTo(7.038, 5);
    expect(badgeRadius({ width: 100, height: 100 })).toBe(3.5);
    expect(badgeRadius({ width: 2000, height: 2000 })).toBe(10);
    expect(badgeLabelFontSize(7, '8')).toBeCloseTo(7, 6);
    expect(badgeLabelFontSize(7, '88')).toBeCloseTo(7, 6);
    expect(badgeLabelFontSize(7, '888')).toBeCloseTo(5.88, 6);
    expect(badgeLabelFontSize(7, '8888')).toBeCloseTo(4.2, 6);

    const radius = 7;
    const distance = radius + Math.max(4.5, radius * 1.15);
    const { arrowLength, arrowWidth } = badgeArrowShape(radius, distance);
    expect(arrowLength).toBeCloseTo(4.34, 6);
    expect(arrowWidth).toBeCloseTo(1.9964, 6);
    expect(distance - arrowLength - radius).toBeGreaterThan(3);
  });

  it('prefers the side of the box nearest the value start and stops outside the text', () => {
    const frame = { width: 600, height: 800 };
    const box = { u0: 100, u1: 200, vBottom: 600, vTop: 630 };
    const target = { u: 106, v: 615 };
    const spot = placeBadge(box, 10, frame, [], null, target);
    expect(box.u0 - spot.targetU).toBeCloseTo(3, 6);
    expect(spot.targetV).toBeGreaterThan(box.vBottom);
    expect(spot.targetV).toBeLessThan(box.vTop);
    expect(spot.u).toBeLessThan(box.u0);
  });

  it('falls back to pointing inside the text only when the badge itself is dragged inside it', () => {
    const frame = { width: 600, height: 800 };
    const box = { u0: 100, u1: 200, vBottom: 600, vTop: 650 };
    const target = { u: 120, v: 620 };
    const spot = manualBadgeSpot(box, 10, frame, (150 / 600) * 1000, (640 / 800) * 1000, target);
    expect(spot.u).toBeCloseTo(150, 6);
    expect(spot.v).toBeCloseTo(640, 6);
    expect(spot.targetU).toBe(120);
    expect(spot.targetV).toBe(620);
  });

  it('lays out badges against each page frame', () => {
    const frames = {
      1: { width: 600, height: 800 },
      2: { width: 1000, height: 400 },
    };
    const items = [
      item({ id: 1, page: 1, top: 100, left: 100, right: 200, bottom: 130 }),
      item({ id: 2, page: 2, top: 100, left: 100, right: 200, bottom: 130, seqNo: 2 }),
    ];
    const markers = layoutBadges(items, (page) => frames[page], () => null);
    expect(markers.map((marker) => marker.seqNo)).toEqual([1, 2]);
    expect(markers[0].frame).toBe(frames[1]);
    expect(markers[1].frame).toBe(frames[2]);
  });

  it('draws numbers on every included dimension page', async () => {
    const { bytes } = await buildPdf([['First sheet 30±0.1'], ['Second sheet 50±0.2']]);
    const items = [
      item({ id: 1, page: 1, top: 160, left: 150, right: 320, bottom: 200 }),
      item({
        id: 2,
        page: 2,
        seqNo: 2,
        top: 260,
        left: 180,
        right: 360,
        bottom: 300,
        badgeU: 500,
        badgeV: 500,
      }),
    ];
    const out = await annotateDimensions(bytes, items, { occupancy: () => null });
    const drawn = await textItems(out);
    expect(drawn[0]).toContain('1');
    expect(drawn[1]).toContain('2');
  });
});

describe('badge layout and numbered copy', () => {
  it('estimates gray paper background instead of treating it as ink', () => {
    const frame = { width: 595, height: 841 };
    const cols = 100;
    const rows = 100;
    const data = new Uint8ClampedArray(cols * rows * 4);
    for (let y = 0; y < rows; y++) {
      for (let x = 0; x < cols; x++) {
        const i = (y * cols + x) * 4;
        let value = 236;
        if (x >= 10 && x < 20 && y >= 10 && y < 20) value = 40;
        else if (x >= 40 && x < 60 && y >= 40 && y < 60) value = 222;
        data[i] = value;
        data[i + 1] = value;
        data[i + 2] = value;
        data[i + 3] = 255;
      }
    }

    const map = buildContentMap({ data, width: cols, height: rows }, frame);

    expect(map).not.toBeNull();
    expect(map.sums[map.sums.length - 1]).toBe(100);
  });

  it('ignores an occupancy map when too much of the page looks occupied', () => {
    const frame = { width: 595, height: 841 };
    const cols = 100;
    const rows = 100;
    const data = new Uint8ClampedArray(cols * rows * 4);
    for (let y = 0; y < rows; y++) {
      for (let x = 0; x < cols; x++) {
        const i = (y * cols + x) * 4;
        const value = x < 70 ? 0 : 255;
        data[i] = value;
        data[i + 1] = value;
        data[i + 2] = value;
        data[i + 3] = 255;
      }
    }

    expect(buildContentMap({ data, width: cols, height: rows }, frame)).toBeNull();
  });

  it('keeps fallback badges near the box when no whitespace is available', () => {
    const frame = { width: 600, height: 800 };
    const box = { u0: 200, u1: 300, vBottom: 350, vTop: 400 };
    const cols = 60;
    const rows = 80;
    const data = new Uint8ClampedArray(cols * rows * 4);
    for (let y = 0; y < rows; y++) {
      for (let x = 0; x < cols; x++) {
        const i = (y * cols + x) * 4;
        const u = ((x + 0.5) / cols) * frame.width;
        const v = frame.height - ((y + 0.5) / rows) * frame.height;
        const lattice = x % 2 === 0 && y % 2 === 0;
        const nearBox = u >= 150 && u <= 350 && v >= 300 && v <= 450;
        const value = lattice || nearBox ? 30 : 255;
        data[i] = value;
        data[i + 1] = value;
        data[i + 2] = value;
        data[i + 3] = 255;
      }
    }
    const map = buildContentMap({ data, width: cols, height: rows }, frame);

    const spot = placeBadge(box, 10, frame, [], map);

    expect(map).not.toBeNull();
    expect(spot.u).toBeGreaterThan(box.u0 - 40);
    expect(spot.u).toBeLessThan(box.u1 + 40);
    expect(spot.v).toBeGreaterThan(box.vBottom - 40);
    expect(spot.v).toBeLessThan(box.vTop + 40);
  });

  it('places a badge outside the dimension box and avoids other badges', () => {
    const frame = { width: 600, height: 800 };
    const box = { u0: 100, u1: 200, vBottom: 600, vTop: 650 };
    const first = placeBadge(box, 10, frame, []);
    expect(first.u + 10 <= box.u0 || first.u - 10 >= box.u1 || first.v + 10 <= box.vBottom || first.v - 10 >= box.vTop).toBe(true);
    const outsideBox =
      first.targetU <= box.u0 ||
      first.targetU >= box.u1 ||
      first.targetV <= box.vBottom ||
      first.targetV >= box.vTop;
    expect(outsideBox).toBe(true);
    expect(
      Math.max(
        box.u0 - first.targetU,
        first.targetU - box.u1,
        box.vBottom - first.targetV,
        first.targetV - box.vTop,
      ),
    ).toBeGreaterThan(0);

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
        const dark =
          (u >= 60 && u <= 240 && v >= 652 && v <= 680) ||
          (u >= 60 && u < box.u0 && v >= 550 && v <= 680) ||
          (u > box.u1 && u <= 240 && v >= 550 && v <= 680);
        const value = dark ? 0 : 255;
        data[i] = value;
        data[i + 1] = value;
        data[i + 2] = value;
        data[i + 3] = 255;
      }
    }
    const map = buildContentMap({ data, width: cols, height: rows }, frame);

    expect(map).not.toBeNull();
    const spot = placeBadge(box, 10, frame, [], map);

    expect(spot.v + 10).toBeLessThanOrEqual(box.vBottom);
    expect(spot.u - 10).toBeGreaterThanOrEqual(box.u0);
    expect(spot.u + 10).toBeLessThanOrEqual(box.u1);
    expect(spot.targetV).toBeCloseTo(box.vBottom - 3, 6);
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
      item({ id: 2, top: 110, left: 100, right: 200, bottom: 130, seqNo: 2 }),
    ];
    const markers = layoutBadges(items, frame);
    expect(markers.map((marker) => marker.seqNo)).toEqual([1, 2]);
    expect(markers[0].box.u0).toBeCloseTo(61.2, 6);
    expect(markers[0].box.u1).toBeCloseTo(122.4, 6);
    expect(markers[0].box.vBottom).toBeCloseTo(696.96, 6);
    expect(markers[0].box.vTop).toBeCloseTo(712.8, 6);
    expect(markers[0].radius).toBeCloseTo(7.038, 5);
    expect(Math.hypot(markers[0].u - markers[1].u, markers[0].v - markers[1].v)).toBeGreaterThan(
      markers[0].radius * 2,
    );
  });

  it('uses manual dimension numbers for badges and numbered PDFs', async () => {
    const frame = { width: 612, height: 792 };
    const items = [
      item({ id: 1, top: 100, seqNo: 8 }),
      item({ id: 2, top: 200, bottom: 230, seqNo: 3 }),
    ];
    const markers = layoutBadges(items, frame);
    expect(markers.map((marker) => marker.seqNo)).toEqual([8, 3]);

    const { bytes } = await buildPdf([['Manual numbering']]);
    const out = await annotateDimensions(bytes, items, { occupancy: () => null });
    const drawn = await textItems(out);
    expect(drawn[0]).toContain('8');
    expect(drawn[0]).toContain('3');
    expect(drawn[0]).not.toContain('1');
    expect(drawn[0]).not.toContain('2');
  });

  it('writes a new PDF with numbered marks and leaves the source untouched', async () => {
    const { bytes } = await buildPdf([['Drawing 30±0.1'], ['Second sheet']]);
    const snapshot = bytes.slice();
    const items = [
      item({ id: 1, page: 1, top: 100, left: 80, right: 300, bottom: 140 }),
      item({ id: 2, page: 1, top: 240, left: 120, right: 280, bottom: 275, seqNo: 2, type: 1, isNumeric: false, nominalText: 'Ra3.2', rawText: 'Ra3.2', nominalValue: '0', upperTolerance: '0', lowerTolerance: '0', inspectTool: 502 }),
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
