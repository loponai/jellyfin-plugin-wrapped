# Wrapped for Jellyfin

A year in review for your Jellyfin server. Every user gets their own year, administrators also get the whole server's year, and every highlight can be saved as a share card made right in the browser.

![The Wrapped page](docs/screenshots/page-hero.png)

| Story cards (1080 x 1920) | | |
|---|---|---|
| ![Time watched](docs/screenshots/card-time-story.png) | ![Top movies](docs/screenshots/card-movies-story.png) | ![Summary](docs/screenshots/card-summary-story.png) |

| Wide cards (1200 x 630) | |
|---|---|
| ![Top shows](docs/screenshots/card-shows-wide.png) | ![Summary](docs/screenshots/card-summary-wide.png) |

## What you get

* **Your year:** hours watched, number of titles, movies and episodes, days with something on and the longest streak of days in a row.
* **Top 5 movies and top 5 shows,** with posters from your own library.
* **Top genres,** the busiest month, the longest binge day, your favorite day of the week, and the first and latest thing you watched this year.
* **The whole server:** administrators see server wide totals and a leaderboard of who watched the most. Regular users can be allowed to see the server totals too, without the leaderboard.
* **A year picker** that starts on the current year (in January it opens last year, if there is anything to show).
* **Friendly empty states** for new or quiet servers.
* **Share cards:** up to ten cards, each one in a story size (1080 x 1920) and a wide size (1200 x 630). Cards are drawn on your device and saved as PNG files. A small "made with Wrapped for Jellyfin" line can be turned off in the settings.
* **Works on phones,** tablets and desktops.

## Private by design

* Wrapped makes no outside network calls. The page only talks to your own Jellyfin server.
* Share cards are drawn in the browser from your server's own data and posters. Nothing is uploaded anywhere.
* A user only ever sees their own year. Other users' years and the per person leaderboard are for administrators only.

## Install

1. In Jellyfin, open **Dashboard > Plugins > Repositories** and add a repository with this URL:

   ```
   https://raw.githubusercontent.com/loponai/jellyfin-plugin-wrapped/main/manifest.json
   ```
2. Open **Catalog**, find **Wrapped** and install it.
3. Restart Jellyfin.

To install by hand instead, unzip the release for your Jellyfin version into a folder named `Wrapped_1.0.0.0` inside your server's `plugins` folder and restart.

| Jellyfin | Release |
|---|---|
| 12.x | `wrapped_12.0.0.0_1.0.0.0.zip` |
| 10.11 | `wrapped_10.11.0.0_1.0.0.0.zip` |

## Open it

* Administrators: **Dashboard > Wrapped** has the settings, a preview and an **Open Wrapped** button.
* Everyone: Wrapped lives at `https://your.server/Wrapped/Web/`. Users who are signed in to the Jellyfin web app are signed in to Wrapped too.

To give every user a link in the side menu, add this to the web client's `config.json` (in the `jellyfin-web` folder, or `/jellyfin/jellyfin-web/config.json` in the official Docker image):

```json
"menuLinks": [
  { "name": "Wrapped", "icon": "auto_awesome", "url": "/Wrapped/Web/" }
]
```

## Where the numbers come from

Wrapped uses the best history your server has, per year:

1. **The Playback Reporting plugin,** if it is installed. Wrapped reads its database (read only) for the years it covers.
2. **Wrapped's own playback log.** From the moment Wrapped is installed it keeps a small log of what was played and for how long, stored in `wrapped/plays.jsonl` in the server's data folder. It can be turned off in the settings.
3. **What was marked as played.** For anything older, Wrapped estimates from the last played date Jellyfin keeps for each title. The page says so when a year is estimated.

## Settings

| Setting | Default | What it does |
|---|---|---|
| Show "made with Wrapped for Jellyfin" on share cards | On | Adds a small footer line to every card. |
| Let every user see the whole server year | Off | Users can view server totals, top titles and genres. The leaderboard stays admin only. |
| Record playback time | On | Keeps Wrapped's own playback log. |
| Use Playback Reporting history when it is installed | On | Reads the Playback Reporting database for years it covers. |

## API

All endpoints need a signed in user.

* `GET /Wrapped/Me` tells the page who is signed in and what they may see.
* `GET /Wrapped/Stats?year=2026&userId=me` returns a year. `userId` can be `me`, `server` or (for administrators) any user id.
* `GET /Wrapped/Web/` serves the page.

## Build and test

Everything runs in Docker, so the only things you need are Docker, Node 20 and Bash.

```sh
bash scripts/build.sh   # builds for Jellyfin 12.x and 10.11, writes the release zips to artifacts/
bash scripts/test.sh    # full end to end test
```

`scripts/test.sh` builds the plugin, starts a real Jellyfin server in a container on a network with no internet access, runs the startup wizard through the API, adds a small library of made up movies and shows, creates three users with a year of playback history, checks the stats endpoint, and then uses headless Chrome to screenshot the page and export share cards into `docs/screenshots`. To test against Jellyfin 10.11:

```sh
JF_IMAGE=jellyfin/jellyfin:10.11 TFM=net9.0 bash scripts/test.sh
```

To make a release, run `scripts/build.sh`, upload the two zips from `artifacts/` to a release named `v1.0.0.0`, and commit the updated `manifest.json` (the build writes the zip checksums into it).

The project layout follows the official [jellyfin-plugin-template](https://github.com/jellyfin/jellyfin-plugin-template). `build.yaml` describes the plugin and `manifest.json` is the plugin repository file.

## How it was made

This plugin was built mostly with AI coding tools (Claude). It is tested end to end on real Jellyfin 10.11 and 12.4 servers by `scripts/test.sh`, and all of the code is here to read.

## License

MIT. See [LICENSE](LICENSE). The Inter font in `Web/fonts` is under the SIL Open Font License (see `OFL.txt` next to it).

Built by the team behind SparkBox ([tomsparkbox.com](https://tomsparkbox.com)).
