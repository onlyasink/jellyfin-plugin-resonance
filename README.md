# wave.form for Jellyfin

wave.form was called Resonance until now. Inside Jellyfin the plugin, its catalog entry, its URLs (`/Resonance/...`) and its channel keep the old name, so existing installs, saved songs and the apps carry on working.

wave.form turns a Jellyfin server into a Spotify-style music service for everyone on it:

- **Discover and stream.** Search, artist pages, albums, charts, moods and new releases come from YouTube Music. Songs stream on demand, with no download needed.
- **Your Library without downloading.** Save streaming songs and albums, follow artists and like songs. Saved songs become real Jellyfin items: they show up in favourites and playlists, and they play in every Jellyfin app, not only the wave.form player.
- **Recommendations and radio.**
  - "Made for you" mixes: Daily Mixes, Discover Weekly, Release Radar, On Repeat, Repeat Rewind.
  - "Because you listened to…" and home recommendations.
  - Endless radio seeded from a song, artist, album, playlist, genre or your likes.
  - Autoplay when the queue ends.
- **Playlists, mixing and sharing.**
  - Create, reorder by drag and drop, edit, duplicate and export (M3U, CSV, TXT, JSON).
  - Make a playlist public on the server, or share it with specific users as listen-only or collaborative.
  - The **Mix studio** combines playlists (smart shuffle, interleave, random or append), with an optional share of new discoveries.
  - **Blend** builds a shared playlist from several users' tastes.
- **Download to the music library.** Downloads are tagged, get cover art and `.lrc` lyrics, and are filed with a configurable naming template. Jellyfin then scans them, and they replace the streaming copies in every playlist, keeping likes and play counts.
- **Import** from:
  - Spotify links (playlists, albums, artists' top tracks)
  - Spotify account-data exports (`Playlist1.json`, `YourLibrary.json`)
  - Exportify, TuneMyMusic and Soundiiz CSV files
  - Apple Music links and Apple Music / iTunes `Library.xml`
  - Apple Music text exports
  - YouTube Music playlists
  - M3U and M3U8 files
  - Plain text, one song per line in almost any format

  Every song is matched against your own library first and streams otherwise. You can review the matches and fix them before the playlist is created.
- **Its own scrobbler.** wave.form keeps a Last.fm-style record of everything you listen to, on your server only:
  - It counts plays in the wave.form player and its apps, and in your other Jellyfin apps (Jellyfin Web, Finamp, Symfonium and others). A song counts once you've played half of it or four minutes, and songs under 30 seconds don't count.
  - **Stats** shows top artists, albums and tracks for the last 7, 30 or 90 days, 12 months or all time. It also charts your scrobbles over time and by hour of day, lists every scrobble, and shows what you're playing now.
  - Other players can scrobble into it through a **ListenBrainz-compatible endpoint** at `https://your-server/Resonance/ListenBrainz`, using the personal token on the Stats page. This works with Pano Scrobbler, Web Scrobbler, multi-scrobbler and others.
  - **Import your history** from a Last.fm CSV export, a ListenBrainz export, or your Spotify data download. Already-recorded listens are skipped.
  - **Export** everything as ListenBrainz-style JSON Lines, delete single scrobbles or all of them, or pause recording with a private session.
- **Lyrics.** Time-synced lyrics come from local `.lrc` files, LRCLIB or YouTube Music.
- **Playlist covers.** Upload a photo, or pick the artwork of one of the playlist's songs.
- **Looks and feels like a music app.** A Spotify-style layout. Pick a theme from the account menu (**Theme**):
  - **wave.form** (the default): the look of the wave.form apps. It uses ink black, warm paper text and one signal colour (orange, violet, mint, gold, one from the playing song's artwork, or your own), set in Nexys Sans. The player, the phone tab bar and the toolbar buttons float over the content as liquid glass. The glass is frosted and lit at the rim, and in Chrome, Edge and other Chromium browsers it also bends what's behind it at the edges. The seek bar is a waveform.
  - **Artwork**: colours follow the cover of the song that's playing.
  - Fixed colour themes (Material 3 Expressive): Classic green, Ocean, Violet, Rose, Ember, Gold and Mono, plus a Custom theme with a colour picker that builds a matching tonal palette.
  - **Skyline**, the original look of [aquahuskywx.me](https://aquahuskywx.me). It has square glass panels over greyscale photos tinted by an accent "fog", Selawik and italic Cascadia Code type, and Fluent's Reveal glow. The accent can follow the artwork of what's playing or be a custom colour of your choice. There are also quick picks from the site's sky palette and one that follows the time of day. The wallpaper can be the bundled Skyline photos (a different one each day), the playing song's artwork, or a photo of your own.
- **Full-window player (desktop).** The button on the right of the player bar opens an Apple Music-style Now Playing. It shows large artwork over a drifting, blurred version of it, with time-synced lyrics or what's up next beside it. It can go full screen, and Esc closes it.
- **On phones it works like a native app:**
  - bottom navigation and a floating mini player (tap it for the full-screen player, swipe it to skip)
  - bottom sheets for menus
  - the Back button or gesture closes sheets and the player
  - "Add to Home screen" runs it full screen
- **Desktop and phone apps.** The wave.form apps for Windows, macOS, Linux, Android and iOS ([poliberry/resonance-apps](https://github.com/poliberry/resonance-apps)) open this web app from your server. They add background playback with lock-screen controls on phones and Discord Rich Presence on computers, and their account menu gains **App settings** and **Change server**. Scrobbles from them are credited to the app (`resonance:desktop`, `resonance:android`, `resonance:ios`).

  Fonts and wallpapers ship inside the plugin, so nothing is loaded from outside your server. Skyline's fonts are under the SIL Open Font License; see `Web/fonts/LICENSE.txt`.

## Privacy

Everything stays on your server. Your listening history and scrobbles (a SQLite database, `scrobbles.db`), likes, playlists and imports are stored in the plugin's data folder and never leave it. Sharing and Blends only involve users of your own Jellyfin server, and there is no telemetry.

To work, the plugin does make some outgoing requests:

| Host | Why |
|---|---|
| `music.youtube.com`, `*.googlevideo.com` | Search, browse and stream music, with no account and no user data |
| `lrclib.net` | Lyrics lookups (artist and title only) |
| `github.com` | Downloading and updating yt-dlp (and Deno, if no JavaScript runtime is installed) |
| `open.spotify.com`, `api.spotify.com`, `music.apple.com` | Only when you import a playlist link from those services |

## Requirements

- Jellyfin 12.x (the plugin targets `Jellyfin.Controller` 12.4 and .NET 10)
- ffmpeg: Jellyfin's own ffmpeg is used automatically
- yt-dlp: installed and updated automatically. You can also point the settings at your own copy.
- A JavaScript runtime for yt-dlp (Deno, Node or Bun), which YouTube needs for its stream signatures. If none is found, Deno is downloaded automatically into the plugin folder.

## Install

### From this repository (recommended)

Jellyfin installs plugins from a *plugin repository*, which is a `manifest.json` URL rather than the GitHub page itself. This repository publishes its own:

1. In Jellyfin, open **Dashboard → Plugins → Repositories** (on older versions, the **Repositories** tab in **Plugins**) and add:
   - Name: `Resonance`
   - URL: `https://raw.githubusercontent.com/onlyasink/jellyfin-plugin-resonance/main/manifest.json`
2. Open **Catalog**, find **Resonance** under *Music*, and install it.
3. Restart Jellyfin.

New releases then appear as updates in Jellyfin. Jellyfin downloads the manifest and the release zip without signing in to GitHub, so the repository has to be public. Nothing on your server is shared: only the plugin's code is published.

### Publishing a release

Releases are kept in the repository itself: each version's zip is in `releases/`, and `manifest.json` points at its raw GitHub URL. To publish a new version:

```bash
./publish.sh 1.0.1 "What changed"
```

It runs the tests, builds the plugin, writes `releases/resonance_1.0.1.0.zip` and adds that version to `manifest.json`. Commit both and push to `main`, and Jellyfin offers the update.

### By hand

```bash
dotnet build Jellyfin.Plugin.Resonance/Jellyfin.Plugin.Resonance.csproj -c Release
```

Copy `Jellyfin.Plugin.Resonance/bin/Release/net10.0/Jellyfin.Plugin.Resonance.dll` into a new folder `plugins/Resonance_1.0.0.0/` inside your Jellyfin data directory, then restart Jellyfin. The data directory is, for example, `/config` in Docker or `/var/lib/jellyfin` on Debian.

## Setup

1. **Dashboard → Plugins → Resonance.** Click **Test search & streaming**. The first run installs yt-dlp (and Deno if needed), so give it a minute. Search and stream should both report `ok`.
2. **Downloads (optional).** Set a *Download folder* that is inside one of your Jellyfin **music** libraries, for example `/media/music/Resonance`. Without one, downloads are disabled and everything still streams.
3. **Spotify (optional).** Add a Spotify client id and secret from a free app at developer.spotify.com. Without them, Spotify links only expose the first 100 songs of a playlist. File exports always work.
4. **Open the player** at `https://<your-server>/Resonance/App/`. Users who are already signed in to Jellyfin in the same browser are signed in automatically. You can install it to a phone's home screen as an app.

   To put a link in Jellyfin's own side menu, add this to the web client's `config.json`:
   ```json
   "menuLinks": [{ "name": "wave.form", "icon": "graphic_eq", "url": "/Resonance/App/" }]
   ```
5. **Other Jellyfin apps.** Saved streaming songs appear under **Channels → Resonance** (Saved songs, Saved albums, All streaming songs). Playlists that mix local and streaming songs play in any client. If streaming songs fail in other apps but work in the Resonance player, set *Server URL for streams* to the address those apps use.

## When songs fail to play

YouTube sometimes refuses to serve a song's stream URL (HTTP 403). When that happens, wave.form has yt-dlp download the song and plays that copy instead, which adds a few seconds before it starts. It does this ahead of time for the next song in the queue. These copies are kept in the plugin's data folder (`stream-cache`), up to 1 GB and for at most two days. Stream URLs are also always fetched over the same IP family (IPv4 or IPv6) they were issued for, since YouTube refuses them otherwise.

The player skips a song only when that fails too. To find out why, open **Dashboard → Plugins → Resonance**:

- **Recent playback failures** lists each song that failed since Jellyfin started, with yt-dlp's or YouTube's error and the likely cause. The cause says whether cookies would help ("Cookies problem: …") or not ("Not cookies: …"), or whether yt-dlp needs updating.
- **Status → Cookies** shows whether the cookies file is found, has YouTube sign-in cookies, and when they expire.

The same failures are written to Jellyfin's log (**Dashboard → Logs**) as `Could not play <video id> (resolve|stream|download, cookies on|off): <error> -> <cause>`. Songs that were refused but then played from a yt-dlp copy are logged as information: `YouTube refused the stream for <video id>: … (client …, format …, issued to an IPv4/IPv6 address)`. Add `"Jellyfin.Plugin.Resonance": "Debug"` under `Serilog → MinimumLevel → Override` in Jellyfin's `config/logging.json` and restart to also see yt-dlp's warnings for songs that did play, and its error from the first (music.youtube.com) attempt.

To use cookies, export a Netscape-format `cookies.txt` from music.youtube.com while signed in, ideally from a private browser window that you then close, since YouTube rotates cookies that stay in use in a browser. Put it somewhere the Jellyfin server can read (inside the container, for Docker) and enter that path under *Cookies file*.

## How it works

| Piece | What it does |
|---|---|
| `YouTubeMusic/` | A small InnerTube client (the web API YouTube Music itself uses) with a tolerant parser. It is tested against real responses from the ytmusicapi test suite. |
| `Streaming/` | Resolves an audio URL with yt-dlp only when a song is played, caches it, and proxies it through `/Resonance/Stream/{id}`. That endpoint supports HTTP range requests, and its URLs are HMAC-signed and expire. |
| `Library/ResonanceChannel` | A Jellyfin channel that turns saved streaming songs into real library items, so favourites, playlists, play counts and every Jellyfin client work with them. |
| `Discovery/` | Recommendations, radio and lyrics. They combine your Jellyfin play history and favourites with YouTube Music's related-music graph. The radio and mix source can be set to *library only*, *hybrid* or *streaming first*. |
| `Playlists/` | Jellyfin playlists with sharing, mixing, Blends and export. |
| `Import/` | Source readers, plus a matcher that scores title, artist, duration, album and version tags ("live", "remix", "karaoke"…). |
| `Scrobbling/` | The scrobble log in SQLite (using the copy Jellyfin ships), recording from Jellyfin's playback reports, stats, and the import readers. `Api/ListenBrainzController` is the ListenBrainz-compatible endpoint. |
| `Downloads/` | Queue, yt-dlp download, ffmpeg tagging and transcoding, library scan, and swapping streaming copies for downloads in playlists. |
| `Web/` | The wave.form player: a single-page app with no external dependencies. |

The HTTP API lives under `/Resonance/*`. All of it needs a Jellyfin token except the signed stream URLs, the player's static files, and `/Resonance/ListenBrainz`, which takes the user's scrobbling token instead.

## Development

```bash
dotnet test
```

The tests cover:
- text matching and match scoring
- every import format, including scrobble history from Last.fm, ListenBrainz and Spotify
- the scrobble rules, de-duplication, charts and tokens
- the playlist mixing algorithms
- yt-dlp error and cookies-file diagnostics, and stream-URL details (client, format, IP family)
- the YouTube Music parser, against real API responses (`Jellyfin.Plugin.Resonance.Tests/Fixtures`, from [ytmusicapi](https://github.com/sigma67/ytmusicapi), MIT)

## Limitations

- YouTube Music has no public API. Its responses change from time to time, and yt-dlp needs regular updates; the *Update yt-dlp* scheduled task runs daily. If YouTube starts asking to "confirm you're not a bot", give the plugin a cookies file in the settings.
- Streaming quality is whatever YouTube offers, typically AAC at about 128 kbps or Opus at about 160 kbps.
- Use the plugin in line with the laws and terms that apply to you.
