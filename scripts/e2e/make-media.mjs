// Writes the made up test library: NFO metadata, generated posters, and a list of clips for ffmpeg.
// Usage: node scripts/e2e/make-media.mjs <mediaDir>
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright-core';
import { MOVIES, SHOWS, EPISODE_NAMES, movieFolder, movieFile, showFolder, episodeFile, pad } from './library.mjs';

const mediaDir = path.resolve(process.argv[2] || '.test/media');
const here = path.dirname(fileURLToPath(import.meta.url));
const fontPath = path.resolve(here, '../../Jellyfin.Plugin.Wrapped/Web/fonts/inter.woff2');
const fontData = fs.readFileSync(fontPath).toString('base64');

const esc = (s) => String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
const write = (rel, text) => {
  const p = path.join(mediaDir, rel);
  fs.mkdirSync(path.dirname(p), { recursive: true });
  fs.writeFileSync(p, text);
};

const clips = []; // [minutes, relPath]

for (const m of MOVIES) {
  write(`${movieFolder(m)}/movie.nfo`, `<?xml version="1.0" encoding="utf-8" standalone="yes"?>
<movie>
  <title>${esc(m.title)}</title>
  <year>${m.year}</year>
  <plot>${esc(m.plot)}</plot>
  <runtime>${m.minutes}</runtime>
${m.genres.map((g) => `  <genre>${esc(g)}</genre>`).join('\n')}
  <lockdata>true</lockdata>
</movie>
`);
  clips.push([m.minutes, movieFile(m)]);
}

for (const s of SHOWS) {
  write(`${showFolder(s)}/tvshow.nfo`, `<?xml version="1.0" encoding="utf-8" standalone="yes"?>
<tvshow>
  <title>${esc(s.title)}</title>
  <year>${s.year}</year>
  <plot>${esc(s.plot)}</plot>
${s.genres.map((g) => `  <genre>${esc(g)}</genre>`).join('\n')}
  <lockdata>true</lockdata>
</tvshow>
`);
  s.seasons.forEach((count, si) => {
    for (let e = 1; e <= count; e++) {
      const rel = episodeFile(s, si + 1, e);
      write(rel.replace(/\.mkv$/, '.nfo'), `<?xml version="1.0" encoding="utf-8" standalone="yes"?>
<episodedetails>
  <title>${esc(EPISODE_NAMES[(e - 1 + si * 3) % EPISODE_NAMES.length])}</title>
  <season>${si + 1}</season>
  <episode>${e}</episode>
  <runtime>${s.minutes}</runtime>
  <lockdata>true</lockdata>
</episodedetails>
`);
      clips.push([s.minutes, rel]);
    }
  });
}

fs.writeFileSync(path.join(mediaDir, 'clips.txt'), clips.map(([min, rel]) => `${min}\t${rel}`).join('\n') + '\n');

// Posters: simple generated art, one of four layouts per title.
function posterHtml(item, kind, index) {
  const [h1, h2] = item.hue;
  const layout = index % 4;
  const shapes = [
    `<div style="position:absolute;width:420px;height:420px;border-radius:50%;left:90px;top:150px;background:radial-gradient(circle at 35% 35%, hsl(${h2} 95% 72%), hsl(${h2} 85% 45%) 60%, transparent 61%);filter:drop-shadow(0 0 60px hsl(${h2} 90% 55% / .6))"></div>
     <div style="position:absolute;left:0;right:0;top:470px;height:2px;background:hsl(${h2} 90% 80% / .7)"></div>
     <div style="position:absolute;left:0;right:0;top:490px;height:1px;background:hsl(${h2} 90% 80% / .4)"></div>`,
    Array.from({ length: 9 }, (_, i) => `<div style="position:absolute;left:${-200 + i * 110}px;top:-100px;width:40px;height:1300px;transform:rotate(28deg);background:hsl(${(h2 + i * 8) % 360} 90% ${55 + i * 2}% / ${0.15 + i * 0.05})"></div>`).join(''),
    Array.from({ length: 7 }, (_, i) => `<div style="position:absolute;left:${300 - (i + 1) * 45}px;top:${360 - (i + 1) * 45}px;width:${(i + 1) * 90}px;height:${(i + 1) * 90}px;border-radius:50%;border:3px solid hsl(${h2} 90% ${80 - i * 6}% / ${0.9 - i * 0.11})"></div>`).join(''),
    `<div style="position:absolute;left:60px;top:120px;width:480px;height:480px;background:conic-gradient(from 200deg, hsl(${h2} 95% 60%), hsl(${h1} 90% 55%), hsl(${h2} 95% 60%));clip-path:polygon(50% 0, 100% 100%, 0 100%);opacity:.9"></div>`
  ][layout];
  const words = item.title.toUpperCase().split(' ');
  const size = item.title.length > 16 ? 58 : 74;
  return `<!doctype html><html><head><style>
@font-face{font-family:Inter;src:url(data:font/woff2;base64,${fontData}) format('woff2');font-weight:100 900}
html,body{margin:0;width:600px;height:900px;overflow:hidden}
body{position:relative;font-family:Inter,sans-serif;background:linear-gradient(165deg,hsl(${h1} 70% 16%),hsl(${h1} 60% 7%) 70%);color:#fff}
.grain{position:absolute;inset:0;background:radial-gradient(ellipse at 50% 120%,hsl(${h2} 90% 50% / .35),transparent 60%)}
.t{position:absolute;left:44px;right:44px;bottom:110px;font-weight:900;font-size:${size}px;line-height:.92;letter-spacing:-2px}
.k{position:absolute;left:46px;top:44px;font-weight:600;font-size:18px;letter-spacing:6px;opacity:.75}
.y{position:absolute;left:46px;bottom:56px;font-weight:500;font-size:20px;letter-spacing:4px;opacity:.7}
</style></head><body><div class="grain"></div>${shapes}
<div class="k">${kind === 'show' ? 'A SERIES' : 'A FILM'}</div>
<div class="t">${words.map(esc).join('<br>')}</div>
<div class="y">${item.year}</div></body></html>`;
}

const browser = await chromium.launch({ headless: true });
const page = await browser.newPage({ viewport: { width: 600, height: 900 } });
let i = 0;
for (const m of MOVIES) {
  await page.setContent(posterHtml(m, 'movie', i++));
  await page.screenshot({ path: path.join(mediaDir, movieFolder(m), 'poster.jpg'), type: 'jpeg', quality: 88 });
}
for (const s of SHOWS) {
  await page.setContent(posterHtml(s, 'show', i++));
  await page.screenshot({ path: path.join(mediaDir, showFolder(s), 'poster.jpg'), type: 'jpeg', quality: 88 });
}
await browser.close();
console.log(`media: ${MOVIES.length} movies, ${SHOWS.length} shows, ${clips.length} video files to make`);
