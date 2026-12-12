// Builds dist/reader.js, dist/reader.css, and Desktop Book-Lyrics bundle
// (dist/caption.js, dist/caption.css, dist/caption.html).
// `node scripts/build.mjs --watch` rebuilds on change.
import * as esbuild from 'esbuild';
import fs from 'node:fs';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const watch = process.argv.includes('--watch');

// Android System WebView ships Chrome 58+ on the oldest devices we keep; Apple builds
// target iOS/macOS with Safari 18.
const target = ['es2017', 'chrome58', 'safari18'];

const common = {
  absWorkingDir: root,
  bundle: true,
  minify: !watch,
  target,
  logLevel: 'info',
  legalComments: 'none',
};

const configs = [
  {
    ...common,
    entryPoints: ['src/main.ts'],
    outfile: 'dist/reader.js',
    format: 'iife',
    sourcemap: false,
  },
  {
    ...common,
    entryPoints: ['src/reader.css'],
    outfile: 'dist/reader.css',
    loader: { '.css': 'css' },
  },
  {
    ...common,
    entryPoints: ['src/caption/index.ts'],
    outfile: 'dist/caption.js',
    format: 'iife',
    sourcemap: false,
  },
  {
    ...common,
    entryPoints: ['src/caption/caption.css'],
    outfile: 'dist/caption.css',
    loader: { '.css': 'css' },
  },
];

const CAPTION_HTML = `<!DOCTYPE html>
<html lang="zh-CN">
<head>
  <meta charset="UTF-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0, maximum-scale=1.0, user-scalable=no" />
  <title>语阅 · 桌面书词</title>
  <link rel="stylesheet" href="./caption.css" />
</head>
<body>
  <div id="caption-root" data-lit="false">
    <div id="caption-host" data-vertical="false"></div>
  </div>
  <script src="./caption.js"></script>
</body>
</html>
`;

function writeCaptionHtml() {
  const distDir = path.join(root, 'dist');
  fs.mkdirSync(distDir, { recursive: true });
  fs.writeFileSync(path.join(distDir, 'caption.html'), CAPTION_HTML, 'utf8');
}

if (watch) {
  writeCaptionHtml();
  for (const c of configs) {
    const ctx = await esbuild.context(c);
    await ctx.watch();
  }
  console.log('watching src/ ...');
} else {
  await Promise.all(configs.map((c) => esbuild.build(c)));
  writeCaptionHtml();
}
