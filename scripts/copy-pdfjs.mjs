// Copies the runtime files of the pinned pdfjs-dist package into
// TinyTools.Web/wwwroot/lib/pdfjs, where the app serves them as static
// assets: wwwroot/js/pdf-editor.js imports ../lib/pdfjs/pdf.min.mjs and
// points pdf.js at cmaps/, standard_fonts/ and wasm/ under the same prefix.
// Runs automatically via the npm postinstall hook (`npm ci` / `npm install`).
//
// The min bundles are fully self-contained (no sibling imports), but the
// asset directories are copied whole on purpose: the wasm/ directory ships
// the decoder LICENSE files next to the binaries, so keeping them together
// keeps the license story intact.
import { cp, mkdir, rm } from 'node:fs/promises';
import { createRequire } from 'node:module';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const pkgJsonPath = createRequire(import.meta.url).resolve('pdfjs-dist/package.json');
const srcDir = path.dirname(pkgJsonPath);
const destDir = path.join(repoRoot, 'TinyTools.Web', 'wwwroot', 'lib', 'pdfjs');

// npm ships the bundles under build/; the app serves them from the top of
// the pdfjs directory (that's the layout pdf-editor.js and PDFJS_OPTIONS
// reference), so the two bundle files are renamed on the way across.
const files = [
    ['build/pdf.min.mjs', 'pdf.min.mjs'],
    ['build/pdf.worker.min.mjs', 'pdf.worker.min.mjs'],
    ['LICENSE', 'LICENSE'],
];
const dirs = ['cmaps', 'standard_fonts', 'wasm'];

// Rebuild from scratch so a version bump can't leave stale files behind.
await rm(destDir, { recursive: true, force: true });
await mkdir(destDir, { recursive: true });

for (const [from, to] of files) {
    await cp(path.join(srcDir, from), path.join(destDir, to));
}
for (const dir of dirs) {
    await cp(path.join(srcDir, dir), path.join(destDir, dir), { recursive: true });
}

console.log(`pdf.js copied to ${path.relative(repoRoot, destDir)}`);
