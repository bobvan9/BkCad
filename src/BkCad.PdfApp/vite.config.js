import { defineConfig } from 'vite';
import { cpSync, mkdirSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { patchCjkFallbackSource } from './scripts/cjk-fallback.mjs';
let workerDevelopmentUrl;
export default defineConfig({
  base: './',
  build: {
    rollupOptions: {
      input: {
        main: fileURLToPath(new URL('./index.html', import.meta.url)),
        dimension: fileURLToPath(new URL('./dimension.html', import.meta.url)),
      },
    },
  },
  // The worker entry is loaded as a source module in dev; keep it out of the pre-bundler so
  // the pdf-cjk-fallback transform below rewrites it there too.
  optimizeDeps: { exclude: ['pdfjs-dist/build/pdf.worker.mjs'] },
  plugins: [
    {
      // Keep the worker's module export: PDF.js imports WorkerMessageHandler on the main
      // thread when native workers are unavailable. Vite's ?worker bundles drop exports.
      name: 'pdf-worker-entry',
      configResolved(config) {
        workerDevelopmentUrl = `${config.base}src/pdf-worker.js`;
      },
      resolveId(id) {
        if (id === 'virtual:pdf-worker-url') return '\0pdf-worker-url';
      },
      load(id) {
        if (id !== '\0pdf-worker-url') return;
        if (this.environment.mode === 'dev')
          return `export default ${JSON.stringify(workerDevelopmentUrl)}`;
        const ref = this.emitFile({
          type: 'chunk',
          id: fileURLToPath(new URL('./src/pdf-worker.js', import.meta.url)),
          preserveSignature: 'strict',
        });
        return `export default import.meta.ROLLUP_FILE_URL_${ref}`;
      },
    },
    {
      // Give PDF.js's unembedded CJK standard fonts a bundled Noto Sans SC face to fall back
      // to on machines that have none of the named local fonts (see scripts/cjk-fallback.mjs).
      name: 'pdf-cjk-fallback',
      transform(code, id) {
        const file = id.split('?')[0].replace(/\\/g, '/');
        if (file.startsWith('\0') || !file.endsWith('pdfjs-dist/build/pdf.worker.mjs')) return;
        return { code: patchCjkFallbackSource(code), map: null };
      },
    },
    {
      name: 'pdf-assets',
      closeBundle() {
        for (const dir of ['cmaps', 'standard_fonts', 'wasm', 'iccs']) {
          mkdirSync(`dist/pdfjs/${dir}`, { recursive: true });
          cpSync(`node_modules/pdfjs-dist/${dir}`, `dist/pdfjs/${dir}`, { recursive: true });
        }
        // Four of the standard fonts are Liberation Sans 1.07.4, licensed under the GPL v2 with
        // a font exception, so the build ships their corresponding source and license beside
        // them (see vendor/liberation-fonts and docs/ENGINE_AND_LICENSES.md).
        cpSync('vendor/liberation-fonts', 'dist/pdfjs/standard_fonts/liberation-source', {
          recursive: true,
        });
        // The display face for unembedded CJK fonts (scripts/cjk-display.mjs), requested as
        // pdfjs/standard_fonts/cjk/NotoSansSC-Regular.ttf.
        cpSync('vendor/cjk-display', 'dist/pdfjs/standard_fonts/cjk', { recursive: true });
      },
      configureServer(server) {
        server.middlewares.use('/pdfjs', async (req, res, next) => {
          const { createReadStream, existsSync } = await import('node:fs');
          const { resolve, sep } = await import('node:path');
          const url = (req.url || '').split('?')[0];
          const cjkPrefix = '/standard_fonts/cjk/';
          const [root, relative] = url.startsWith(cjkPrefix)
            ? [resolve('vendor/cjk-display'), '.' + url.slice(cjkPrefix.length - 1)]
            : [resolve('node_modules/pdfjs-dist'), '.' + url];
          const path = resolve(root, relative);
          if (!path.startsWith(root + sep) || !existsSync(path)) return next();
          if (path.endsWith('.wasm')) res.setHeader('Content-Type', 'application/wasm');
          createReadStream(path).on('error', next).pipe(res);
        });
      },
    },
  ],
  // Tests that render through PDF.js need longer than the default five seconds on a busy machine.
  test: { include: ['tests/**/*.test.js'], testTimeout: 20000 },
});
