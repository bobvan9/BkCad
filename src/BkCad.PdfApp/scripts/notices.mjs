import { readFileSync, writeFileSync, existsSync } from 'node:fs';
const dependencies = [
  'pdfjs-dist',
  'pdf-lib',
  '@pdf-lib/fontkit',
  '@xmldom/xmldom',
  '@pdf-lib/standard-fonts',
  '@pdf-lib/upng',
  'pako',
  'tslib',
  'lucide',
  'regenerator-runtime',
];
const texts = [
  'PDF Editor: third-party notices\n\nThese licenses apply to their respective dependencies, not to the application as a whole.\n',
];
for (const name of dependencies) {
  const dir = `node_modules/${name}`;
  const pkg = JSON.parse(readFileSync(`${dir}/package.json`));
  const file = ['LICENSE', 'LICENSE.md', 'LICENSE.txt', 'LICENSE-MIT', 'CopyrightNotice.txt'].find(
    (p) => existsSync(`${dir}/${p}`),
  );
  const fallback = name === '@pdf-lib/fontkit' ? 'docs/fontkit-LICENSE' : null;
  if (!file && !fallback) throw new Error(`Missing license: ${name}`);
  texts.push(
    `${'='.repeat(72)}\n${name} ${pkg.version} (${pkg.license})\n${'='.repeat(72)}\n\n${readFileSync(file ? `${dir}/${file}` : fallback, 'utf8')}`,
  );
}
const bundle = readFileSync('node_modules/@pdf-lib/fontkit/dist/fontkit.es.js', 'utf8');
const embeddedNotices = [...bundle.matchAll(/\/\*[\s\S]*?\*\//g)]
  .map((m) => m[0])
  .filter((t) => /copyright|license/i.test(t));
const nodeNotice = bundle.match(/  \/\/ Copyright Joyent,[\s\S]*?  \/\/ SOFTWARE\./)?.[0];
texts.push(
  'Fontkit embedded notices\n\n' + [...new Set(embeddedNotices), nodeNotice || ''].join('\n\n'),
);
texts.push(
  'TypeScript runtime attribution\n' +
    readFileSync('node_modules/tslib/CopyrightNotice.txt', 'utf8'),
);
texts.push('Noto Sans font\n\n' + readFileSync('public/fonts/OFL.txt', 'utf8'));
texts.push(
  'Noto Sans CJK fonts\n\n' +
    readFileSync('public/fonts/NotoSansCJK-SOURCE.txt', 'utf8') +
    '\n' +
    readFileSync('public/fonts/NotoSansCJK-OFL.txt', 'utf8'),
);
texts.push(
  'Noto Sans SC display fallback font (pdfjs/standard_fonts/cjk/)\n\n' +
    readFileSync('vendor/cjk-display/SOURCE.txt', 'utf8'),
);
texts.push('Great Vibes font\n\n' + readFileSync('public/fonts/GreatVibes-OFL.txt', 'utf8'));

// The PDF.js standard-font substitutes bundled under pdfjs/standard_fonts/ include Liberation
// Sans 1.07.4 (GPL v2 with a font exception) and Foxit fonts (a permissive BSD-3-Clause-style
// license). The GPL requires the corresponding source to accompany the fonts, so the build
// ships it and these notices point to it.
const fontDir = 'node_modules/pdfjs-dist/standard_fonts';
texts.push(
  [
    `${'='.repeat(72)}`,
    'Bundled PDF.js standard fonts (pdfjs/standard_fonts/)',
    `${'='.repeat(72)}`,
    '',
    'PDF.js substitutes the standard 14 PDF fonts with these font files, shipped',
    'under pdfjs/standard_fonts/ in the build:',
    '',
    '  - Liberation Sans 1.07.4 (LiberationSans-Regular/Bold/Italic/BoldItalic.ttf)',
    '    Copyright (C) 2007-2011 Red Hat, Inc., original design by Steve Matteson',
    '    (Ascender Corp.). Licensed under the GNU General Public License version 2',
    '    with a font exception (full text below). The font exception lets you embed',
    '    the font in a document without that document becoming GPL; distributing the',
    '    font files themselves is governed by the GPL v2.',
    '  - Foxit fonts (Foxit*.pfb) under a permissive BSD-3-Clause-style license',
    '    (full text below); no source-redistribution obligation applies to them.',
    '',
    'Corresponding source for the GPL fonts. As required by GPL v2 section 3, the',
    'complete corresponding source for Liberation Sans 1.07.4 accompanies the fonts:',
    '',
    '  - In the build: pdfjs/standard_fonts/liberation-source/',
    '    (liberation-fonts-ttf-1.07.4.tar.gz, the upstream fontforge-buildable source).',
    '  - In this repository: vendor/liberation-fonts/.',
    '  - Upstream download:',
    '    https://releases.pagure.org/liberation-fonts/liberation-fonts-ttf-1.07.4.tar.gz',
    '    (SHA-256 61a7e2b6742a43c73e8762cdfeaf6dfcf9abdd2cfa0b099a9854d69bc4cfee5c);',
    '    project home https://github.com/liberationfonts/liberation-fonts.',
    '',
    'The distributed .ttf files are the Liberation Sans 1.07.4 fonts as vendored and',
    'byte-optimized by the PDF.js project (same typeface, version 1.07.4, and font',
    'revision; PDF.js re-compiles them, so a few bytes differ from the upstream',
    'release). Their optimization tooling is part of PDF.js (Apache-2.0), whose',
    'source is at https://github.com/mozilla/pdf.js (external/standard_fonts).',
    '',
    'Written offer. For three years from the date you received this software, the',
    'maintainers will, on request, provide the complete corresponding machine-',
    'readable source for the bundled Liberation Sans 1.07.4 fonts on a medium',
    'customarily used for software interchange, for no more than the cost of',
    'performing the distribution, by opening an issue at',
    'https://github.com/HeyPuter/pdf-editor.',
    '',
    `${'-'.repeat(72)}`,
    'Liberation Sans license (GNU GPL v2 with the font exception)',
    `${'-'.repeat(72)}`,
    '',
    readFileSync(`${fontDir}/LICENSE_LIBERATION`, 'utf8').trim(),
    '',
    `${'-'.repeat(72)}`,
    'Foxit fonts license',
    `${'-'.repeat(72)}`,
    '',
    readFileSync(`${fontDir}/LICENSE_FOXIT`, 'utf8').trim(),
  ].join('\n'),
);


texts.push(
  'Additional PDF.js notices are shipped alongside its CMaps, fonts, ICC profiles, and WebAssembly assets under pdfjs/.',
);
writeFileSync(
  'public/THIRD_PARTY_NOTICES.txt',
  texts
    .join('\n\n')
    .replace(/\r\n/g, '\n')
    .replace(/[ \t]+$/gm, ''),
);
