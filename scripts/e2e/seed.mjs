// Sets up a fresh Jellyfin through its API, adds the test library and fakes a year of playback.
// Usage: node scripts/e2e/seed.mjs <baseUrl> <outDir>
import fs from 'node:fs';
import path from 'node:path';
import { MOVIES, SHOWS } from './library.mjs';

const BASE = (process.argv[2] || 'http://127.0.0.1:8096').replace(/\/$/, '');
const OUT = path.resolve(process.argv[3] || '.test/out');
fs.mkdirSync(OUT, { recursive: true });

const YEAR = new Date().getFullYear();
const ADMIN = { name: 'alex', pw: 'wrapped-test-alex' };
const USERS = [{ name: 'maya', pw: 'wrapped-test-maya' }, { name: 'sam', pw: 'wrapped-test-sam' }];

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const authHeader = (device, token) =>
  `MediaBrowser Client="Wrapped Test", Device="${device}", DeviceId="wrapped-test-${device}", Version="1.0.0"` + (token ? `, Token="${token}"` : '');

async function api(method, url, { token, device = 'seed', body, ok = [200, 204] } = {}) {
  const res = await fetch(BASE + url, {
    method,
    headers: { Authorization: authHeader(device, token), 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body)
  });
  const text = await res.text();
  if (!ok.includes(res.status)) {
    throw new Error(`${method} ${url} -> ${res.status} ${text.slice(0, 300)}`);
  }
  try { return text ? JSON.parse(text) : null; } catch { return text; }
}

async function waitForServer() {
  for (let i = 0; i < 180; i++) {
    try {
      const r = await fetch(BASE + '/System/Info/Public');
      if (r.ok) {
        const info = await r.json();
        if (info.StartupWizardCompleted !== undefined) return info;
      }
    } catch { /* not up yet */ }
    await sleep(1000);
  }
  throw new Error('Jellyfin did not start within 3 minutes');
}

const login = async (u, device) =>
  api('POST', '/Users/AuthenticateByName', { device, body: { Username: u.name, Pw: u.pw } });

// ---------------------------------------------------------------- startup wizard
const info = await waitForServer();
console.log(`server up: ${info.ServerName} ${info.Version}`);
if (!info.StartupWizardCompleted) {
  await api('POST', '/Startup/Configuration', { body: { UICulture: 'en-US', MetadataCountryCode: 'US', PreferredMetadataLanguage: 'en' } });
  await api('GET', '/Startup/User');
  await api('POST', '/Startup/User', { body: { Name: ADMIN.name, Password: ADMIN.pw } });
  await api('POST', '/Startup/RemoteAccess', { body: { EnableRemoteAccess: true, EnableAutomaticPortMapping: false } });
  await api('POST', '/Startup/Complete');
  console.log('startup wizard done');
}

let auth;
for (let i = 0; i < 30; i++) {
  try { auth = await login(ADMIN, 'admin'); break; } catch (e) { if (i === 29) throw e; await sleep(1000); }
}
const T = auth.AccessToken;
const adminId = auth.User.Id;

// Friendlier server name for the cards.
const sysConf = await api('GET', '/System/Configuration', { token: T });
sysConf.ServerName = 'Home Theater';
await api('POST', '/System/Configuration', { token: T, body: sysConf });

// ---------------------------------------------------------------- users
const existing = await api('GET', '/Users', { token: T });
const ids = { [ADMIN.name]: adminId };
for (const u of USERS) {
  const found = existing.find((x) => x.Name === u.name);
  ids[u.name] = found ? found.Id : (await api('POST', '/Users/New', { token: T, body: { Name: u.name, Password: u.pw } })).Id;
}
console.log('users:', Object.keys(ids).join(', '));

// ---------------------------------------------------------------- libraries (local metadata only)
const typeOptions = (types) => types.map((Type) => ({ Type, MetadataFetchers: [], ImageFetchers: [], MetadataFetcherOrder: [], ImageFetcherOrder: [] }));
const folders = await api('GET', '/Library/VirtualFolders', { token: T });
const addLib = async (name, type, p, types) => {
  if (folders.some((f) => f.Name === name)) return;
  const q = new URLSearchParams({ name, collectionType: type, refreshLibrary: 'false' });
  await api('POST', `/Library/VirtualFolders?${q}`, {
    token: T,
    body: {
      LibraryOptions: {
        PathInfos: [{ Path: p }],
        EnableRealtimeMonitor: false,
        EnableInternetProviders: false,
        SaveLocalMetadata: false,
        MetadataSavers: [],
        TypeOptions: typeOptions(types)
      }
    }
  });
};
await addLib('Movies', 'movies', '/media/movies', ['Movie']);
await addLib('Shows', 'tvshows', '/media/shows', ['Series', 'Season', 'Episode']);
await api('POST', '/Library/Refresh', { token: T });

const expectEpisodes = SHOWS.reduce((n, s) => n + s.seasons.reduce((a, b) => a + b, 0), 0);
let items = [];
for (let i = 0; i < 240; i++) {
  const r = await api('GET', `/Items?Recursive=true&IncludeItemTypes=Movie,Episode&Fields=Path,RunTimeTicks,ParentId&userId=${adminId}`, { token: T });
  items = r.Items;
  const movies = items.filter((x) => x.Type === 'Movie').length;
  const eps = items.filter((x) => x.Type === 'Episode').length;
  if (movies >= MOVIES.length && eps >= expectEpisodes && items.every((x) => x.RunTimeTicks > 0)) break;
  if (i % 10 === 0) console.log(`scanning... ${movies}/${MOVIES.length} movies, ${eps}/${expectEpisodes} episodes`);
  await sleep(1000);
}
console.log(`library ready: ${items.length} playable items`);

const movie = (title) => {
  const it = items.find((x) => x.Type === 'Movie' && x.Name === title);
  if (!it) throw new Error('missing movie ' + title);
  return it;
};
const episode = (show, season, ep) => {
  const it = items.find((x) => x.Type === 'Episode' && x.SeriesName === show && x.ParentIndexNumber === season && x.IndexNumber === ep);
  if (!it) throw new Error(`missing episode ${show} S${season}E${ep}`);
  return it;
};
const eps = (show, season, from, to) => Array.from({ length: to - from + 1 }, (_, i) => episode(show, season, from + i));

// ---------------------------------------------------------------- a year of history
// Each entry: [user, item, 'MM-DD', hour]. Dates are in this year; nothing after yesterday.
const plan = [];
const at = (user, list, md, hour = 20, stepMin = 0) => {
  (Array.isArray(list) ? list : [list]).forEach((item, i) => plan.push([user, item, md, hour, i * stepMin]));
};

// alex: sci fi fan, one big binge day in March
at('alex', movie('Neon Harbor'), '01-03', 21);
at('alex', eps('Starfall Station', 1, 1, 2), '02-21', 20, 50);
at('alex', eps('Starfall Station', 1, 3, 6), '03-14', 14, 50);
at('alex', eps('The Night Kitchen', 1, 1, 4), '03-14', 19, 25);
at('alex', movie('Orbit of Glass'), '03-28', 20);
at('alex', movie('The Last Lighthouse'), '04-19', 21);
at('alex', movie('Quiet Signals'), '05-30', 22);
at('alex', eps('The Night Kitchen', 1, 5, 8), '06-12', 19, 25);
at('alex', movie('Salt and Thunder'), '07-04', 20);
at('alex', movie('Ember Road'), '08-16', 21);
at('alex', eps('Starfall Station', 2, 1, 3), '09-26', 20, 50);
at('alex', eps('Starfall Station', 2, 4, 6), '09-27', 20, 50);
at('alex', movie('Northern Static'), '10-31', 22);
at('alex', eps('Harbor Lights', 1, 1, 3), '11-08', 20, 55);
at('alex', eps('Harbor Lights', 1, 4, 6), '11-22', 20, 55);
at('alex', movie('The Copper Garden'), '12-06', 19);

// maya: comfort comedies and animation
at('maya', movie('Paper Moons'), '01-11', 20);
at('maya', eps('Tiny Robots', 1, 2, 8), '02-07', 10, 13);
at('maya', movie('A Map of Small Things'), '02-14', 18);
at('maya', eps('Wild Coast', 1, 1, 5), '04-05', 15, 45);
at('maya', movie('Midnight Bakery'), '05-09', 21);
at('maya', eps('The Night Kitchen', 1, 1, 6), '07-19', 19, 25);
at('maya', movie('The Copper Garden'), '09-13', 20);
at('maya', movie('Low Tide Radio'), '11-29', 20);

// sam: action nights
at('sam', movie('Ember Road'), '01-24', 22);
at('sam', movie('Salt and Thunder'), '03-07', 21);
at('sam', eps('Starfall Station', 1, 1, 3), '06-20', 21, 50);
at('sam', movie('Neon Harbor'), '08-02', 22);
at('sam', eps('Harbor Lights', 1, 1, 2), '10-10', 21, 55);

const today = new Date();
let marked = 0;
for (const [user, item, md, hour, offsetMin] of plan) {
  const d = new Date(`${YEAR}-${md}T${String(hour).padStart(2, '0')}:00:00Z`);
  d.setUTCMinutes(d.getUTCMinutes() + offsetMin);
  if (d >= today) continue;
  const q = new URLSearchParams({ userId: ids[user], datePlayed: d.toISOString() });
  await api('POST', `/UserPlayedItems/${item.Id}?${q}`, { token: T });
  marked++;
}
console.log(`marked ${marked} titles played with their dates`);

// Live playback sessions through the session API, so the Wrapped recorder sees real start and stop events.
const sessions = [
  ['alex', movie('Midnight Bakery')],
  ['maya', episode('Tiny Robots', 1, 1)],
  ['sam', movie('Orbit of Glass')]
];
for (const [user, item] of sessions) {
  const u = user === 'alex' ? ADMIN : USERS.find((x) => x.name === user);
  const a = await login(u, `player-${user}`);
  const psid = `wrapped-${user}-${Date.now()}`;
  const opt = { token: a.AccessToken, device: `player-${user}` };
  await api('POST', '/Sessions/Playing', { ...opt, body: { ItemId: item.Id, PositionTicks: 0, PlaySessionId: psid, CanSeek: true, PlayMethod: 'DirectPlay' } });
  await sleep(300);
  await api('POST', '/Sessions/Playing/Progress', { ...opt, body: { ItemId: item.Id, PositionTicks: Math.floor(item.RunTimeTicks / 2), PlaySessionId: psid, EventName: 'timeupdate' } });
  await api('POST', '/Sessions/Playing/Stopped', { ...opt, body: { ItemId: item.Id, PositionTicks: item.RunTimeTicks, PlaySessionId: psid } });
}
console.log(`reported ${sessions.length} playback sessions`);
await sleep(1500);

// ---------------------------------------------------------------- check the Wrapped API
const me = await api('GET', '/Wrapped/Me', { token: T });
const mine = await api('GET', `/Wrapped/Stats?year=${YEAR}`, { token: T });
const server = await api('GET', `/Wrapped/Stats?year=${YEAR}&userId=server`, { token: T });
const mayaAuth = await login(USERS[0], 'maya-check');
const maya = await api('GET', `/Wrapped/Stats?year=${YEAR}`, { token: mayaAuth.AccessToken, device: 'maya-check' });
const mayaServer = await fetch(`${BASE}/Wrapped/Stats?year=${YEAR}&userId=server`, { headers: { Authorization: authHeader('maya-check', mayaAuth.AccessToken) } });
const anon = await fetch(`${BASE}/Wrapped/Stats?year=${YEAR}`);
const empty = await api('GET', `/Wrapped/Stats?year=${YEAR - 5}`, { token: T });

fs.writeFileSync(path.join(OUT, 'stats-me.json'), JSON.stringify(mine, null, 2));
fs.writeFileSync(path.join(OUT, 'stats-server.json'), JSON.stringify(server, null, 2));
fs.writeFileSync(path.join(OUT, 'stats-maya.json'), JSON.stringify(maya, null, 2));
fs.writeFileSync(path.join(OUT, 'session.json'), JSON.stringify({ base: BASE, token: T, userId: adminId, year: YEAR, ids, maya: mayaAuth.AccessToken }, null, 2));

const checks = [
  ['admin sees itself as admin', me.isAdmin === true],
  ['admin has hours', mine.totals.minutes > 600],
  ['admin top movies filled', mine.topMovies.length >= 5],
  ['admin top shows filled', mine.topShows.length >= 3],
  ['admin genres filled', mine.topGenres.length >= 3],
  ['binge day is March 14', mine.bingeDay && mine.bingeDay.date === `${YEAR}-03-14`],
  ['first watch is Neon Harbor', mine.first && mine.first.name === 'Neon Harbor'],
  ['recorder caught the live session', mine.sources.includes('recorder') && mine.last && mine.last.name === 'Midnight Bakery'],
  ['played flags were used', mine.sources.includes('userdata')],
  ['server totals cover 3 users', server.totals.viewers === 3 && server.users.length === 3],
  ['server minutes add up', server.totals.minutes === server.users.reduce((a, u) => a + u.minutes, 0) || Math.abs(server.totals.minutes - server.users.reduce((a, u) => a + u.minutes, 0)) <= 3],
  ['maya sees only maya', maya.userName === 'maya' && maya.totals.minutes > 0 && maya.totals.minutes < server.totals.minutes],
  ['maya cannot see server totals', mayaServer.status === 403],
  ['no sign in, no stats', anon.status === 401],
  ['empty year is empty', empty.totals.minutes === 0 && empty.topMovies.length === 0]
];
let failed = 0;
for (const [name, pass] of checks) {
  console.log(`${pass ? 'PASS' : 'FAIL'}  ${name}`);
  if (!pass) failed++;
}
console.log(`admin: ${Math.round(mine.totals.minutes / 60)} h, ${mine.totals.titles} titles; server: ${Math.round(server.totals.minutes / 60)} h; sources: ${mine.sources.join(',')}`);
if (failed) {
  console.error(`${failed} check(s) failed`);
  process.exit(1);
}
