import { defineConfig } from 'vite';
import { cpSync, mkdirSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
let workerDevelopmentUrl;
export default defineConfig({
  base: './',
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
      },
      configureServer(server) {
        server.middlewares.use('/pdfjs', async (req, res, next) => {
          const { createReadStream, existsSync } = await import('node:fs');
          const { resolve, sep } = await import('node:path');
          const root = resolve('node_modules/pdfjs-dist');
          const path = resolve(root, '.' + (req.url || '').split('?')[0]);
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
