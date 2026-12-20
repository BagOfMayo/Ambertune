<p align="center">
  <img src="docs/logo/ambertune-icon.svg" alt="Ambertune logo" width="120">
</p>

<h1 align="center">Ambertune</h1>

<p align="center">
  <b>Your own music, beautifully organised. On your PC and your phone, no account and no cloud.</b><br>
  A free music player for Windows and Android that turns a folder of music files into a library you'll enjoy browsing.
</p>

<p align="center">
  <a href="https://github.com/BagOfMayo/Ambertune/releases/latest"><b>Download</b></a> ·
  <a href="#install-it">Install</a> ·
  <a href="#what-it-does">Features</a> ·
  <a href="https://github.com/BagOfMayo/Ambertune/issues/new">Report a problem</a> ·
  <a href="https://github.com/BagOfMayo/Ambertune/discussions">Feedback</a>
</p>

<p align="center"><img src="docs/screenshots/pc-main.png" alt="Ambertune on Windows" width="900"></p>

## What it does

Ambertune plays the music files you already have (MP3, M4A/AAC, FLAC and WAV; also WMA and AIFF on the PC, OGG and
Opus on the phone) and builds a library from them: albums with their covers, artists, genres and years, all
searchable. Nothing is streamed and nothing needs an account; your music and your library stay on your devices.

- **Browse your way:** Songs, Albums, Artists, Genres and Years, each with its own page; a page for every song, with
  its waveform, its album and more like it.
- **Playlists, likes and stars:** playlists you arrange by dragging, smart playlists that fill themselves by rules
  ("liked rock from the 90s", "not played for a year"), hearts, and star ratings saved into the music files.
- **Sounds great:** gapless playback, crossfade, even volume between songs, skip silence between songs, and an
  equalizer, for every song or just one.
- **Takes care of your files:** edit song info (saved in the files, so other players see it too), find the right
  info and covers online on MusicBrainz, find duplicates, tidy up capitals and missing covers, and sort files into
  artist and album folders. Everything can be undone.
- **Video to MP3** (PC): turn the sound of your own video files into MP3s in your library, on your PC.
- **Your listening:** play counts, time listened and a Stats page with your top songs, artists and albums.
- **Lyrics** from the files or .lrc files, lit line by line while the song plays.
- **Profiles:** everyone in the house gets their own library, likes and settings on the same PC.
- **Backups:** your playlists, likes and play history in one file, with the songs if you like.
- **Looks the way you like:** dark or light, your accent colour, and the colour of the playing song's cover glowing
  through the app.
- **Fits into Windows:** media keys, the lock screen and the taskbar buttons, a mini player, an icon by the clock, and
  "now listening" on Discord if you want it.

<p align="center"><img src="docs/screenshots/pc-song-page.png" alt="A song's page on Windows" width="430"> <img src="docs/screenshots/pc-album.png" alt="Albums on Windows" width="430"> <img src="docs/screenshots/pc-stats.png" alt="Stats on Windows" width="430"></p>

### On your phone

The Android app has the same library, playlists, smart playlists, stats, equalizer, lyrics and tidy-up tools, and it
works in the car with Android Auto. Pair it with Ambertune on your PC once (scan a QR code), and send your music,
playlists, likes and play history between them over your home Wi-Fi, in either direction. Nothing goes through the
internet.

<p align="center"><img src="docs/screenshots/phone-albums.png" alt="An album on Android" width="200"> <img src="docs/screenshots/phone-player.png" alt="The player on Android" width="200"> <img src="docs/screenshots/phone-song.png" alt="A song's page on Android" width="200"> <img src="docs/screenshots/phone-stats.png" alt="Stats on Android" width="200"></p>

## Install it

Download from the [latest release](https://github.com/BagOfMayo/Ambertune/releases/latest).

### Windows

**Needs:** Windows 10 (version 2004 or newer) or Windows 11, 64-bit.

1. Download **`Ambertune-Setup-<version>.exe`** and run it. It installs for you only, without asking for an
   administrator.
2. Ambertune needs Microsoft's free **.NET 10 Desktop Runtime**. If it isn't on your PC, the setup offers to install
   it for you (Windows asks for permission once, because it's for the whole PC), or opens Microsoft's page to do it
   yourself.
3. Windows may say **"Windows protected your PC"**, because the setup isn't signed with a paid certificate. Choose
   **More info** › **Run anyway**.
4. Open Ambertune and choose the folder your music is in. That's it.

Ambertune keeps itself up to date: when a new version is out, it offers **Update now** (Settings › Updates).

When you first pair a phone, Windows asks whether Ambertune may use your networks. Allow it for **private networks**
(your home Wi-Fi). Ambertune only listens for your paired phones; everything else works either way.

### Android

**Needs:** Android 8.0 or newer.

1. On the phone, download **`Ambertune-<version>.apk`** from the release and open it.
2. Android asks whether your browser (or file app) may **install unknown apps**: allow it for that app. Google Play
   Protect may also ask you to confirm; choose to install anyway.
3. Open Ambertune and choose the folder your music is in (such as Music).

To pair it with the PC: on the PC, Settings › **Your phone** › Pair a phone; on the phone, Settings › **Your PC** ›
Pair with a PC, and scan the code. Both need to be on the same Wi-Fi.

Updates on the phone: download the new .apk from the releases page and open it; it installs over the old one and keeps
your library.

## Privacy

Ambertune works offline and has no account, ads or tracking. It only goes online when:

- you use **Find online** (it asks MusicBrainz and the Cover Art Archive about that song or album);
- it **checks for updates** (once a day, on GitHub; you can turn it off in Settings › Updates);
- you press **Report a problem** or **Send feedback**, which open this repository's pages in your browser;
- you ask Video to MP3 to download **FFmpeg** (for formats Windows can't read), from gyan.dev, once.

Phone and PC talk to each other only on your own Wi-Fi, encrypted, and only once paired. The Discord status (off
unless you turn it on) goes only to the Discord app on your PC.

## Problems and ideas

- **Something wrong?** In Ambertune: Settings › Report a problem › **Report a problem**. It opens a new issue here with
  the details filled in (versions and recent errors; check it before sending). Or [open an
  issue](https://github.com/BagOfMayo/Ambertune/issues/new) yourself.
- **An idea or a question?** Settings › Report a problem › **Send feedback**, or go to
  [Discussions](https://github.com/BagOfMayo/Ambertune/discussions).
- **A security problem?** Please report it privately: [Security › Report a
  vulnerability](https://github.com/BagOfMayo/Ambertune/security/advisories/new), not as a public issue.

## For developers

The repository holds both apps:

- `desktop/`: the Windows app (C#, WPF on .NET 10). How to build, test and package it, and how it's put together:
  [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).
- `android/`: the Android app (Kotlin, Jetpack Compose, Media3): [android/README.md](android/README.md).
- `docs/`: the library format they share ([library-format.md](docs/library-format.md),
  [phone-transfer.md](docs/phone-transfer.md)).
- Making a release: [RELEASING.md](RELEASING.md).

Ambertune is built with the help of AI coding tools.

## License

Ambertune (the PC app and the phone app) is licensed under the [Apache License 2.0](LICENSE). Anyone may use it, and
use, change and share its code, also in their own apps, as long as they keep the [NOTICE](NOTICE) file (Ambertune's
name, BagOfMayo and a link to this repository) and show it in their product, and say which files they changed.

The "Ambertune" name and logo are not covered by the License: they mark the original app, so please don't use them for
your own product.

Ambertune is built with open-source libraries, each under its own licence; they're listed with their licences in
[notices/THIRD-PARTY-NOTICES.txt](notices/THIRD-PARTY-NOTICES.txt), and in the apps (PC: Settings › Report a problem ›
Open-source licences; phone: Settings › Help › Open-source licences).
