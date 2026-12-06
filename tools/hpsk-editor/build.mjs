// Bygger textredigeraren till en enda fil som sajten laddar: src/HpskSite/wwwroot/js/hpsk-editor.js. Kör: npm run build (i den här mappen).
import { build } from 'esbuild';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const here = path.dirname(fileURLToPath(import.meta.url));
await build({
  entryPoints: [path.join(here, 'src', 'index.js')],
  outfile: path.join(here, '..', '..', 'src', 'HpskSite', 'wwwroot', 'js', 'hpsk-editor.js'),
  bundle: true, minify: true, format: 'iife', target: ['es2020', 'chrome90', 'safari14'], legalComments: 'none',
  banner: { js: '/* Textredigerare (Tiptap/ProseMirror, MIT). Byggd ur tools/hpsk-editor, redigera inte här. */' },
});
console.log('Klar: wwwroot/js/hpsk-editor.js');
