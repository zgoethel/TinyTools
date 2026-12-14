// Copies the runtime files of the pinned bootstrap package into
// TinyTools.Web/wwwroot/lib/bootstrap, where _Layout.cshtml serves them:
// ~/lib/bootstrap/dist/css/bootstrap.min.css and
// ~/lib/bootstrap/dist/js/bootstrap.bundle.min.js (the BUNDLE variant — it
// carries Popper, which _Layout relies on for dropdowns/tooltips), plus the
// MIT license as LICENSE.txt (the filename the licenses modal links to).
// Only the minified assets are copied: the package's unminified builds,
// sourcemaps and RTL variants are build-time artifacts this app never
// serves. Runs automatically via the npm postinstall hook (`npm ci` /
// `npm install`), after copy-pdfjs.mjs.
import { cp, mkdir, rm } from 'node:fs/promises';
import { createRequire } from 'node:module';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const pkgJsonPath = createRequire(import.meta.url).resolve('bootstrap/package.json');
const srcDir = path.dirname(pkgJsonPath);
const destDir = path.join(repoRoot, 'TinyTools.Web', 'wwwroot', 'lib', 'bootstrap');

// [from (relative to the package root), to (relative to destDir)]
const files = [
    ['dist/css/bootstrap.min.css', 'dist/css/bootstrap.min.css'],
    ['dist/js/bootstrap.bundle.min.js', 'dist/js/bootstrap.bundle.min.js'],
    ['LICENSE', 'LICENSE.txt'],
];

// Rebuild from scratch so a version bump can't leave stale files behind.
await rm(destDir, { recursive: true, force: true });
await mkdir(path.join(destDir, 'dist', 'css'), { recursive: true });
await mkdir(path.join(destDir, 'dist', 'js'), { recursive: true });

for (const [from, to] of files) {
    await cp(path.join(srcDir, from), path.join(destDir, to));
}

console.log(`bootstrap copied to ${path.relative(repoRoot, destDir)}`);
