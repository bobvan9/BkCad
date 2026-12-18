import { describe, expect, it } from 'vitest';
import {
  bundledFontName,
  findFontInfo,
  fontInfoByKey,
  fontKey,
  genericFallback,
  isStandardFont,
  localFontSources,
  resolveFontSubstitution,
} from '../src/core/font-substitution.js';

const HELVETICA = {
  css: '"Helvetica",g_d0_f1,sans-serif',
  src: 'local(Helvetica),local(Helvetica Neue),local(Arial),url(https://pdf.bkcad.local/pdfjs/standard_fonts/LiberationSans-Regular.ttf)',
};

describe('font substitution', () => {
  it('matches the candidate faces in the order PDF.js tries them', async () => {
    const tried = [];
    const hit = await resolveFontSubstitution(HELVETICA, async (token) => {
      tried.push(token);
      return token === 'local(Arial)';
    });
    expect(hit).toEqual({ kind: 'local', name: 'Arial' });
    expect(tried).toEqual(['local(Helvetica)', 'local(Helvetica Neue)', 'local(Arial)']);
  });

  it('names the bundled font when no local face matches', async () => {
    expect(await resolveFontSubstitution(HELVETICA, async () => false)).toEqual({
      kind: 'bundled',
      name: 'Liberation Sans',
    });
    expect(bundledFontName('local(Arial),url(https://x/pdfjs/standard_fonts/LiberationSans-Bold.ttf)')).toBe(
      'Liberation Sans Bold',
    );
  });

  it('falls back to the browser generic family when nothing is bundled', async () => {
    const info = { css: '"STSong-Light",g_d0_f1,serif', src: 'local(STSong),local(SimSun)' };
    expect(await resolveFontSubstitution(info, async () => false)).toEqual({
      kind: 'generic',
      name: 'serif',
    });
    expect(await resolveFontSubstitution({ css: '"X",y', src: 'local(X)' }, async () => false)).toBeNull();
    expect(genericFallback('"X",y,sans-serif')).toBe('sans-serif');
  });

  it('names the bundled Noto Sans SC when a CJK standard font has no local face', async () => {
    const info = {
      css: '"STSong-Light",g_d0_f1,serif',
      src: 'local(STSong),local(SimSun),url(https://pdf.bkcad.local/pdfjs/standard_fonts/cjk/NotoSansSC-Regular.ttf)',
    };
    expect(await resolveFontSubstitution(info, async () => false)).toEqual({
      kind: 'bundled',
      name: 'Noto Sans SC',
    });
    expect(bundledFontName('url(https://x/pdfjs/standard_fonts/cjk/NotoSansSC-Regular.ttf)')).toBe('Noto Sans SC');
  });

  it('matches a font by its descriptor name when PDF.js names it differently', () => {
    const song = { baseFontName: 'STSongStd-Light', src: 'local(STSong)' };
    const infos = fontInfoByKey([
      ['g_d1_f1', { name: 'Helvetica', systemFontInfo: HELVETICA }],
      ['g_d1_f2', { name: 'STSongStd-Light', systemFontInfo: song }],
      ['g_d1_i1', { bitmap: {} }],
    ]);
    expect(findFontInfo(infos, ['STSong-Light', 'STSongStd-Light'])).toBe(song);
    expect(findFontInfo(infos, ['Helvetica'])).toBe(HELVETICA);
    expect(findFontInfo(infos, ['Missing'])).toBeNull();
  });

  it('recognises the standard 14 fonts and their PDF.js aliases', () => {
    for (const name of [
      'Helvetica',
      'ABCDEF+Helvetica-Bold',
      'Helvetica-Oblique',
      'Arial',
      'Arial-BoldMT',
      'ArialNarrow',
      'Times-Roman',
      'TimesNewRomanPSMT',
      'Courier',
      'CourierNew-Bold',
      'Symbol',
      'ZapfDingbats',
    ])
      expect(isStandardFont(name), name).toBe(true);
    for (const name of ['STSong-Light', 'Calibri', 'Arial Rounded MT Bold', 'HelveticaClone', ''])
      expect(isStandardFont(name), name).toBe(false);
  });

  it('reads quoted and spaced local faces, and matches names the way PDF.js does', () => {
    expect(localFontSources('local("Arial Black"),local( STSong )')).toEqual([
      { token: 'local("Arial Black")', name: 'Arial Black' },
      { token: 'local(STSong)', name: 'STSong' },
    ]);
    expect(fontKey('ABCDEF+Helvetica-Bold')).toBe(fontKey('Helvetica,Bold'));
    expect(fontKey('Source_Han,Serif')).toBe(fontKey('Source-Han-Serif'));
    expect(fontKey('Helvetica Bold')).toBe('helveticabold');
  });
});
