import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { PDFDocument } from 'pdf-lib';
import { blankPdf } from '../src/core/document.js';
import {
  addReply,
  addTextBox,
  exportCommentSummary,
  listAnnotations,
  setReviewState,
} from '../src/core/annotations.js';
import {
  PasswordError,
  documentAccess,
  protectPdf,
  requireDocumentAccess,
  unlockPdf,
} from '../src/core/security.js';
import { stubFontFetch } from './helpers/pdf.js';

let restoreFetch;
beforeAll(() => {
  restoreFetch = stubFontFetch();
});
afterAll(() => restoreFetch?.());

describe('comments and summary export', () => {
  it('adds a Chinese text box, reply and review state, then exports a Chinese summary', async () => {
    const doc = await PDFDocument.load(await blankPdf());
    const id = await addTextBox(doc, 0, {
      rect: { x: 72, y: 640, width: 248, height: 60 },
      text: '请复核此处尺寸',
      author: '张三',
    });
    addReply(doc, 0, id, { text: '已确认，等待更新。', author: '李四' });
    setReviewState(doc, 0, id, { state: 'Accepted', author: '李四' });

    const comments = listAnnotations(doc, 0);
    expect(comments).toHaveLength(1);
    expect(comments[0]).toMatchObject({
      id,
      kind: 'Text box',
      contents: '请复核此处尺寸',
      author: '张三',
      state: 'Accepted',
    });
    expect(comments[0].replies).toHaveLength(1);
    expect(comments[0].replies[0]).toMatchObject({
      contents: '已确认，等待更新。',
      author: '李四',
    });

    const summary = exportCommentSummary(doc);
    expect(summary).toContain('批注摘要：共 1 条批注');
    expect(summary).toContain('第 1 页');
    expect(summary).toContain('1. 文本框 | 张三 |');
    expect(summary).toContain('状态：已接受');
    expect(summary).toContain('   请复核此处尺寸');
    expect(summary).toContain('回复 | 李四 |');
    expect(summary).toContain('     已确认，等待更新。');
  });

  it('reports an empty summary and rejects unknown review states in Chinese', async () => {
    const doc = await PDFDocument.load(await blankPdf());
    expect(exportCommentSummary(doc).trim()).toBe('批注摘要：无批注');
    const id = await addTextBox(doc, 0, { rect: { x: 72, y: 640, width: 248, height: 60 }, text: 'Note' });
    expect(() => setReviewState(doc, 0, id, { state: 'Unknown' })).toThrow(
      '请选择以下状态之一：已接受、已拒绝、已取消、已完成、无。',
    );
  });
});

describe('PDF protection', () => {
  it('describes reader access from permission flags and refuses restricted actions in Chinese', () => {
    const printOnly = { owner: false, original: { security: { P: 0x4, R: 4 } } };
    expect(documentAccess(printOnly)).toMatchObject({
      owner: false,
      print: true,
      printHighQuality: false,
      copy: false,
      edit: false,
      annotate: false,
    });
    expect(() => requireDocumentAccess(printOnly, 'print')).not.toThrow();
    expect(() => requireDocumentAccess(printOnly, 'copy')).toThrow(
      '此 PDF 不允许在未输入权限密码的情况下复制或提取内容。',
    );
    expect(documentAccess({ owner: true, original: printOnly.original }).edit).toBe(true);
  });

  it('uses a Chinese default password error', () => {
    expect(new PasswordError().message).toBe('密码错误。');
    expect(new PasswordError().code).toBe('password');
  });

  it('unlocks a protected document and rejects a wrong password in Chinese', async () => {
    const doc = await PDFDocument.create();
    doc.addPage([300, 400]);
    const plain = await doc.save();
    const locked = await protectPdf(plain, { open: 'open-pass', permissions: 'owner-pass' });
    await expect(unlockPdf(locked, 'wrong')).rejects.toThrow('密码错误。');
    const opened = await unlockPdf(locked, 'open-pass');
    const restored = await PDFDocument.load(opened.bytes);
    expect(restored.getPageCount()).toBe(1);
  });
});
