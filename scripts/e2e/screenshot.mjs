// Screenshots the Wrapped page and exports share cards through the real download buttons.
// Usage: node scripts/e2e/screenshot.mjs <session.json> <outDir>
import fs from 'node:fs';
import path from 'node:path';
import { chromium } from 'playwright-core';

const session = JSON.parse(fs.readFileSync(process.argv[2] || '.test/out/session.json', 'utf8'));
const OUT = path.resolve(process.argv[3] || 'docs/screenshots');
fs.mkdirSync(OUT, { recursive: true });
const BASE = session.base;
const PAGE = `${BASE}/Wrapped/Web/`;

const problems = [];
let strict = true; // jellyfin-web itself is noisy; only the Wrapped page is held to no errors
const report = (msg) => { if (strict) problems.push(msg); };
const pngSize = (file) => {
  const b = fs.readFileSync(file);
  if (b.readUInt32BE(0) !== 0x89504e47) throw new Error(`${file} is not a PNG`);
  return [b.readUInt32BE(16), b.readUInt32BE(20)];
};

const serverId = (await (await fetch(`${BASE}/System/Info/Public`)).json()).Id;
const browser = await chromium.launch({ headless: true });

async function open(token, userId, viewport, scale = 1) {
  const context = await browser.newContext({ viewport, deviceScaleFactor: scale, acceptDownloads: true, colorScheme: 'dark' });
  await context.addInitScript(([t, u, base, id]) => {
    localStorage.setItem('jellyfin_credentials', JSON.stringify({
      Servers: [{ Id: id, Name: 'Home Theater', AccessToken: t, UserId: u, ManualAddress: base, LocalAddress: base, LastConnectionMode: 2, DateLastAccessed: Date.now() }]
    }));
  }, [token, userId, BASE, serverId]);
  const page = await context.newPage();
  page.on('pageerror', (e) => report(`page error: ${e.message}`));
  page.on('console', (m) => { if (m.type() === 'error') report(`console: ${m.text()}`); });
  page.on('requestfailed', (r) => report(`request failed: ${r.url()}`));
  // The page must only talk to this server.
  page.on('request', (r) => { if (!r.url().startsWith(BASE) && !r.url().startsWith('data:') && !r.url().startsWith('blob:')) report(`outside request: ${r.url()}`); });
  return { context, page };
}

async function waitCards(page) {
  await page.waitForSelector('body[data-ready]', { timeout: 30000 });
  await page.waitForFunction(() => {
    const r = document.body.getAttribute('data-ready');
    const tiles = document.querySelectorAll('.tile').length;
    return tiles === 0 || document.body.getAttribute('data-cards-ready') === r;
  }, null, { timeout: 60000 });
  await page.evaluate(() => Promise.all([...document.images].map((i) => i.complete ? null : new Promise((r) => { i.onload = i.onerror = r; }))));
  await page.waitForTimeout(300);
}

async function goto(page, hash) {
  await page.goto(`${PAGE}${hash || ''}`, { waitUntil: 'domcontentloaded' });
  if (hash) await page.reload({ waitUntil: 'domcontentloaded' });
  await waitCards(page);
}

async function downloadCard(page, id, file) {
  const btn = page.locator(`.tile[data-card="${id}"] [data-dl]`);
  if (!(await btn.count())) { problems.push(`no ${id} card`); return; }
  const [dl] = await Promise.all([page.waitForEvent('download', { timeout: 60000 }), btn.click()]);
  const target = path.join(OUT, file);
  await dl.saveAs(target);
  const [w, h] = pngSize(target);
  console.log(`card ${file}: ${w}x${h} (${dl.suggestedFilename()})`);
  return [w, h];
}

async function setFormat(page, fmt) {
  await page.click(`.seg button[data-fmt="${fmt}"]`);
  await page.waitForFunction(() => document.querySelectorAll('.tile canvas').length === document.querySelectorAll('.tile').length, null, { timeout: 60000 });
}

// ---------------------------------------------------------------- admin, own year, desktop
{
  const { context, page } = await open(session.token, session.userId, { width: 1440, height: 1000 });
  await goto(page);
  await page.screenshot({ path: path.join(OUT, 'page-hero.png') });
  await page.screenshot({ path: path.join(OUT, 'page-full.png'), fullPage: true });
  const titles = await page.$$eval('.tile .row span', (els) => els.map((e) => e.textContent));
  console.log('cards on page:', titles.join(', '));

  const sizes = [];
  sizes.push(await downloadCard(page, 'time', 'card-time-story.png'));
  sizes.push(await downloadCard(page, 'movies', 'card-movies-story.png'));
  sizes.push(await downloadCard(page, 'summary', 'card-summary-story.png'));
  await setFormat(page, 'wide');
  await page.screenshot({ path: path.join(OUT, 'page-wide-cards.png'), fullPage: true });
  sizes.push(await downloadCard(page, 'summary', 'card-summary-wide.png'));
  sizes.push(await downloadCard(page, 'shows', 'card-shows-wide.png'));
  sizes.push(await downloadCard(page, 'binge', 'card-binge-wide.png'));
  for (const [i, s] of sizes.entries()) {
    const want = i < 3 ? '1080x1920' : '1200x630';
    if (!s || `${s[0]}x${s[1]}` !== want) problems.push(`card ${i} is ${s && s.join('x')}, expected ${want}`);
  }

  // Full size viewer.
  await setFormat(page, 'story');
  await page.click('.tile[data-card="shows"] .frame');
  await page.waitForSelector('#vFigure canvas', { timeout: 30000 });
  await page.screenshot({ path: path.join(OUT, 'page-viewer.png') });
  await page.keyboard.press('Escape');

  // Whole server view, with the per person leaderboard.
  await goto(page, `#year=${session.year}&who=server`);
  await page.screenshot({ path: path.join(OUT, 'page-server.png'), fullPage: true });
  await downloadCard(page, 'people', 'card-people-story.png');
  await downloadCard(page, 'genres', 'card-genres-story.png');

  // A year with nothing in it.
  await goto(page, `#year=${session.year - 5}`);
  await page.screenshot({ path: path.join(OUT, 'page-empty.png') });
  const emptyText = await page.textContent('#hero');
  if (!/blank page/i.test(emptyText)) problems.push('empty state text missing');

  // The plugin's dashboard page inside jellyfin-web.
  strict = false;
  try {
    await page.goto(`${BASE}/web/#/configurationpage?name=Wrapped`, { waitUntil: 'domcontentloaded' });
    await page.waitForSelector('#WrappedConfigPage #ShowCardFooter', { timeout: 45000 });
    await page.waitForTimeout(2500);
    await page.screenshot({ path: path.join(OUT, 'dashboard.png') });
    console.log('dashboard page ok');
  } catch (e) {
    console.log('dashboard page screenshot skipped:', e.message.split('\n')[0], 'at', page.url());
    await page.screenshot({ path: path.join(path.dirname(process.argv[2] || '.test/out/x'), 'dashboard-debug.png') }).catch(() => {});
  }
  strict = true;
  await context.close();
}

// ---------------------------------------------------------------- regular user, phone
{
  const mayaId = session.ids.maya;
  const { context, page } = await open(session.maya, mayaId, { width: 390, height: 844 }, 2);
  await goto(page);
  await page.screenshot({ path: path.join(OUT, 'mobile.png') });
  await page.screenshot({ path: path.join(OUT, 'mobile-full.png'), fullPage: true });
  const who = await page.isVisible('#whoWrap');
  if (who) problems.push('a regular user should not get the person picker');
  await context.close();
}

await browser.close();

const real = problems.filter((p) => !/favicon/.test(p));
if (real.length) {
  console.error('problems:\n  ' + real.join('\n  '));
  process.exit(1);
}
console.log('screenshots ok');
