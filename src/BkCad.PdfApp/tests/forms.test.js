import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { PDFDocument } from 'pdf-lib';
import { fillFields, listFields } from '../src/core/document.js';
import { stubFontFetch } from './helpers/pdf.js';

let restoreFetch;
beforeAll(() => {
  restoreFetch = stubFontFetch();
});
afterAll(() => restoreFetch?.());

async function formPdf() {
  const doc = await PDFDocument.create();
  const page = doc.addPage([400, 500]);
  const form = doc.getForm();
  const name = form.createTextField('name');
  name.addToPage(page, { x: 40, y: 420, width: 240, height: 24 });
  const agree = form.createCheckBox('agree');
  agree.addToPage(page, { x: 40, y: 380, width: 18, height: 18 });
  return doc.save();
}

describe('form fields', () => {
  it('lists fields with their types and current values', async () => {
    const doc = await PDFDocument.load(await formPdf());
    expect(listFields(doc).map((field) => [field.name, field.type, field.value])).toEqual([
      ['name', 'text', ''],
      ['agree', 'checkbox', false],
    ]);
  });

  it('fills and persists text and checkbox values', async () => {
    const doc = await PDFDocument.load(await formPdf());
    await fillFields(doc, { name: 'Zhang San', agree: true });
    const saved = await doc.save();

    const reopened = await PDFDocument.load(saved);
    expect(listFields(reopened).map((field) => [field.name, field.value])).toEqual([
      ['name', 'Zhang San'],
      ['agree', true],
    ]);
  });

  it('rejects values for fields that do not exist', async () => {
    const doc = await PDFDocument.load(await formPdf());
    await expect(fillFields(doc, { missing: 'x' })).rejects.toThrow(/missing/);
  });
});
