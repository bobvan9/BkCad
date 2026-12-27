import { describe, expect, it } from 'vitest';
import {
  DIMENSION_SHEET_HEADERS,
  DIMENSION_SHEET_NAME,
  DIMENSION_XLSX_MIME,
  buildDimensionSheetRows,
  buildDimensionWorkbook,
} from '../src/core/dimension-xlsx.js';

const decoder = new TextDecoder();

function readStoredZip(bytes) {
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  let eocd = -1;
  for (let i = bytes.length - 22; i >= 0; i--) {
    if (view.getUint32(i, true) === 0x06054b50) {
      eocd = i;
      break;
    }
  }
  expect(eocd).toBeGreaterThanOrEqual(0);
  const count = view.getUint16(eocd + 10, true);
  let pos = view.getUint32(eocd + 16, true);
  const entries = new Map();
  for (let i = 0; i < count; i++) {
    expect(view.getUint32(pos, true)).toBe(0x02014b50);
    expect(view.getUint16(pos + 10, true)).toBe(0);
    const size = view.getUint32(pos + 24, true);
    const nameLength = view.getUint16(pos + 28, true);
    const extraLength = view.getUint16(pos + 30, true);
    const commentLength = view.getUint16(pos + 32, true);
    const localOffset = view.getUint32(pos + 42, true);
    const name = decoder.decode(bytes.subarray(pos + 46, pos + 46 + nameLength));
    expect(view.getUint32(localOffset, true)).toBe(0x04034b50);
    const localName = view.getUint16(localOffset + 26, true);
    const localExtra = view.getUint16(localOffset + 28, true);
    const start = localOffset + 30 + localName + localExtra;
    entries.set(name, bytes.subarray(start, start + size));
    pos += 46 + nameLength + extraLength + commentLength;
  }
  return entries;
}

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

describe('QC dimension Excel workbook', () => {
  it('maps included dimensions to BKERP PartQcDimension fields in drawing order', () => {
    const rows = buildDimensionSheetRows([
      item({
        id: 1,
        top: 300,
        seqNo: 2,
        nominalValue: '30',
        upperTolerance: '-0.1',
        lowerTolerance: '0.05',
        importance: 2,
        remarks: '关键尺寸',
      }),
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
    ]);

    expect(rows).toEqual([
      {
        seqNo: 1,
        type: '表面粗糙度',
        isNumeric: '否',
        nominalValue: '',
        upperTolerance: '',
        lowerTolerance: '',
        nominalText: 'Ra3.2',
        inspectTool: '粗糙度仪',
        importance: '一般',
        isActive: '是',
        remarks: '',
      },
      {
        seqNo: 2,
        type: '长度',
        isNumeric: '是',
        nominalValue: 30,
        upperTolerance: 0.1,
        lowerTolerance: 0.05,
        nominalText: '长度',
        inspectTool: '卡尺',
        importance: '关键',
        isActive: '是',
        remarks: '关键尺寸',
      },
    ]);
  });

  it('writes a valid stored xlsx package with the dimension sheet', () => {
    const workbook = buildDimensionWorkbook([
      item({
        id: 1,
        top: 300,
        seqNo: 2,
        importance: 2,
        remarks: 'A<&>"B',
      }),
      item({
        id: 2,
        top: 100,
        seqNo: 1,
        type: 1,
        isNumeric: false,
        nominalText: 'Ra3.2',
        nominalValue: '0',
        upperTolerance: '0',
        lowerTolerance: '0',
        inspectTool: 502,
        importance: 0,
      }),
    ]);

    expect(DIMENSION_XLSX_MIME).toBe(
      'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
    );
    const entries = readStoredZip(workbook);
    expect([...entries.keys()]).toEqual([
      '[Content_Types].xml',
      '_rels/.rels',
      'xl/workbook.xml',
      'xl/_rels/workbook.xml.rels',
      'xl/styles.xml',
      'xl/worksheets/sheet1.xml',
    ]);

    const contentTypes = decoder.decode(entries.get('[Content_Types].xml'));
    expect(contentTypes).toContain('spreadsheetml.sheet.main+xml');
    expect(contentTypes).toContain('/xl/worksheets/sheet1.xml');
    expect(contentTypes).toContain('/xl/styles.xml');

    const workbookXml = decoder.decode(entries.get('xl/workbook.xml'));
    expect(workbookXml).toContain(`name="${DIMENSION_SHEET_NAME}"`);
    expect(workbookXml).toContain('r:id="rId1"');
    const workbookRels = decoder.decode(entries.get('xl/_rels/workbook.xml.rels'));
    expect(workbookRels).toContain('Target="worksheets/sheet1.xml"');
    expect(workbookRels).toContain('Target="styles.xml"');

    const sheet = decoder.decode(entries.get('xl/worksheets/sheet1.xml'));
    for (const header of DIMENSION_SHEET_HEADERS) expect(sheet).toContain(`>${header}</t>`);
    expect(sheet).toContain('<dimension ref="A1:K3"/>');
    expect(sheet).toContain('<autoFilter ref="A1:K3"/>');

    expect(sheet).toContain('<c r="A2" s="4"><v>1</v></c>');
    expect(sheet).toContain('<c r="B2" s="2" t="inlineStr"><is><t xml:space="preserve">表面粗糙度</t></is></c>');
    expect(sheet).toContain('<c r="C2" s="4" t="inlineStr"><is><t xml:space="preserve">否</t></is></c>');
    expect(sheet).toContain('<c r="D2" s="3"/>');
    expect(sheet).toContain('<c r="E2" s="3"/>');
    expect(sheet).toContain('<c r="F2" s="3"/>');
    expect(sheet).toContain('<c r="H2" s="2" t="inlineStr"><is><t xml:space="preserve">粗糙度仪</t></is></c>');
    expect(sheet).toContain('<c r="A3" s="4"><v>2</v></c>');
    expect(sheet).toContain('<c r="D3" s="3"><v>30</v></c>');
    expect(sheet).toContain('<c r="E3" s="3"><v>0.1</v></c>');
    expect(sheet).toContain('<c r="F3" s="3"><v>0.05</v></c>');
    expect(sheet).toContain('<c r="I3" s="4" t="inlineStr"><is><t xml:space="preserve">关键</t></is></c>');
    expect(sheet).toContain(
      '<c r="K3" s="5" t="inlineStr"><is><t xml:space="preserve">A&lt;&amp;&gt;&quot;B</t></is></c>',
    );
  });
});
