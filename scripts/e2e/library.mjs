// The made up test library. Every title, poster and plot here is invented for testing.
export const MOVIES = [
  { title: 'Neon Harbor', year: 2024, genres: ['Thriller', 'Crime'], minutes: 118, hue: [292, 190], plot: 'A night shift harbor pilot finds a ship that is not on any list.' },
  { title: 'The Last Lighthouse', year: 2023, genres: ['Drama', 'Mystery'], minutes: 104, hue: [210, 35], plot: 'A keeper counts the ships that never arrive.' },
  { title: 'Paper Moons', year: 2022, genres: ['Romance', 'Comedy'], minutes: 96, hue: [330, 45], plot: 'Two rival stationery shops, one street, one summer.' },
  { title: 'Orbit of Glass', year: 2025, genres: ['Science Fiction', 'Adventure'], minutes: 131, hue: [250, 175], plot: 'The crew of a slow ship wakes up a century early.' },
  { title: 'Midnight Bakery', year: 2021, genres: ['Comedy', 'Family'], minutes: 92, hue: [25, 320], plot: 'A bakery that only opens after midnight, and the regulars who keep it alive.' },
  { title: 'Salt and Thunder', year: 2024, genres: ['Adventure', 'Action'], minutes: 124, hue: [195, 15], plot: 'A storm chaser and a fisherman race the same hurricane.' },
  { title: 'Quiet Signals', year: 2025, genres: ['Science Fiction', 'Thriller'], minutes: 109, hue: [160, 270], plot: 'A radio telescope picks up a voice that sounds like home.' },
  { title: 'The Copper Garden', year: 2020, genres: ['Fantasy', 'Drama'], minutes: 112, hue: [28, 140], plot: 'A clockmaker grows a garden that tells time.' },
  { title: 'Low Tide Radio', year: 2023, genres: ['Comedy', 'Drama'], minutes: 99, hue: [185, 330], plot: 'The smallest radio station on the coast has one listener left.' },
  { title: 'Ember Road', year: 2025, genres: ['Action', 'Thriller'], minutes: 116, hue: [8, 280], plot: 'One road out of a burning valley and three cars on it.' },
  { title: 'A Map of Small Things', year: 2022, genres: ['Animation', 'Family'], minutes: 88, hue: [140, 50], plot: 'A beetle sets out to map the whole backyard.' },
  { title: 'Northern Static', year: 2024, genres: ['Horror', 'Mystery'], minutes: 101, hue: [220, 300], plot: 'The weather station keeps reporting a storm nobody can see.' }
];

export const SHOWS = [
  { title: 'Starfall Station', year: 2024, genres: ['Science Fiction', 'Drama'], seasons: [6, 6], minutes: 47, hue: [265, 200], plot: 'Life on the last trading post before deep space.' },
  { title: 'The Night Kitchen', year: 2023, genres: ['Comedy'], seasons: [8], minutes: 23, hue: [35, 345], plot: 'A late night diner staff who never agree on the menu.' },
  { title: 'Harbor Lights', year: 2025, genres: ['Crime', 'Mystery'], seasons: [6], minutes: 52, hue: [200, 50], plot: 'A port town detective and the cases the tide brings in.' },
  { title: 'Wild Coast', year: 2022, genres: ['Documentary'], seasons: [5], minutes: 44, hue: [150, 195], plot: 'One year on a stretch of coastline, season by season.' },
  { title: 'Tiny Robots', year: 2024, genres: ['Animation', 'Comedy'], seasons: [8], minutes: 12, hue: [310, 170], plot: 'Very small robots with very big plans.' }
];

export const EPISODE_NAMES = ['Arrival', 'Small Hours', 'The Long Way', 'Undertow', 'Open Water', 'Signal Fire', 'Second Sunrise', 'Homecoming'];

export const safe = (s) => s.replace(/[^A-Za-z0-9 ]/g, '').trim();
export const pad = (n) => String(n).padStart(2, '0');

export function movieFolder(m) { return `movies/${safe(m.title)} (${m.year})`; }
export function movieFile(m) { return `${movieFolder(m)}/${safe(m.title)} (${m.year}).mkv`; }
export function showFolder(s) { return `shows/${safe(s.title)} (${s.year})`; }
export function episodeFile(s, season, ep) {
  return `${showFolder(s)}/Season ${pad(season)}/${safe(s.title)} S${pad(season)}E${pad(ep)}.mkv`;
}
