# Ambertune for Android

The phone version of Ambertune. It plays the music on the phone, and shares the library with Ambertune on the PC
directly over Wi-Fi: no cloud, no account, and phones pair by QR code. Transfers go both ways, in the same library
format as the desktop app's backups (see [docs/phone-transfer.md](../docs/phone-transfer.md) and
[docs/library-format.md](../docs/library-format.md)).

- **Built with:** Kotlin and Jetpack Compose (Material 3, in the desktop app's colours). Playback uses Media3 (ExoPlayer
  and its media session).
- **Runs on:** Android 8.0 and newer (`minSdk` 26), made for Android 17 (`targetSdk` 37). It compiles against API 37.2,
  because the Compose libraries need that.
- **App id:** `io.github.bagofmayo.ambertune`.
- **Look:** the desktop app's dark and light colours, following the phone's dark mode setting. The launcher icon is
  the desktop logo as an adaptive icon: the gold tile behind, the amber and note in front, and a one-colour version
  for Android 13+ themed icons. `tools/make_icons.py` makes the icon drawables from `docs/logo/ambertune-icon.svg`.

## What it does

### Your music

- **The music folder:** the first screen's "Choose music folder" opens Android's folder picker at the phone's Music
  folder. Ambertune gets access to the chosen folder only (no permission to all the phone's files or music), and keeps
  it after restarts; ⋮ › Change music folder picks another. An empty folder is fine: the Songs tab says how to add
  songs, or get them from the PC.
- **Reading the songs:** every song file in the folder and the folders inside it: MP3, M4A, AAC, FLAC, WAV, OGG and
  Opus (phones can't play the PC's .wma and .aiff files). Song info comes from the files' tags, or, as on the PC, from
  the file name ("Artist - Title") when a file has no tags; a blank artist is "Unknown Artist". Covers are the pictures
  inside the song files, as on the PC.
- **A fast start:** the songs are kept in a library database (`library.db` in the app's own storage), so the lists are
  there at once. Each start looks through the folder again quietly and reads only new and changed files (by size and
  date, like the PC). Pull a list down, or ⋮ › Rescan music folder, to look now. What's kept about songs, album likes
  and pictures that left the library is forgotten 30 days after they left, as on the PC.

### Browsing

- **The tabs:** Songs, Albums, Artists, Playlists and More along the bottom, with the mini player above them. Pages open
  on top (an album, an artist, a playlist); Back goes back a page. Each tab keeps its place and the page opened on it;
  tapping the tab you're on goes back to its start. Every ⋮ menu ends with Settings.
- **Songs:** cover, title, artist and album, length. The search box works like the PC's: every word must be in the
  title, artist, album or album artist, and case and accents don't matter ("zuolu" finds "Ąžuolų"). Sort by title,
  artist, album, date added or length; picking the current order again turns it round (an arrow shows which way). A
  scrollbar handle drags through long lists, with a bubble showing where you are.
- **Albums:** every album as a cover tile, grouped by the PC's rules (album artist and title; without an album
  artist, the songs with that title in one folder decide, and several artists with distinct track numbers make a
  "Various Artists" album; CD1/CD2 folders join up; songs without an album share "Unknown Album", always last). Sort by
  title, artist, year, recently added or most played, either way round.
- **Artists:** everyone the songs name, featured artists too ("A feat. B", "Song (ft. C)"); the most songs first, by
  name, or most played, either way round; "Unknown Artist" last.
- Under the search box of Songs, Albums and Artists: the order on the left; the count with Play and Shuffle on the right
  (Albums plays the albums shown one after another, Artists each artist's songs). Hold a tile or a row for Play,
  Shuffle, Play next, Add to queue and Add to playlist.
- **An album's page:** cover, title (in the accent colour), the artist (tap for their page), year, songs and length;
  Play, Shuffle and a heart; the songs by disc and track number, each with its own cover centred under the album's.
- **An artist's page:** their picture (their first album's cover, or one of your own), their albums and the albums
  they're only featured on in sideways rows, as on the PC, then all their songs, with a search button.
- **A song's own page** (tap the song name in the full player): its cover, title, artist, year, length and plays, a
  waveform to jump around in, Play and the heart; From the album and More like it (the artist's other albums, the most
  played first; with under three, up to two albums of the same genre); More songs by the artist (the 10 most played,
  then Show all); and Details (album, track, year, genre, length, plays, time listened, first and last played, added,
  file type, size, file name, folder). The PC's rules (`library/MoreByArtist.kt`).
- **Your own pictures, as on the PC:** an album's, artist's, genre's, decade's or year's ⋮ › Change picture… picks one
  from the phone's photos (Android's photo picker: no permission needed); Remove picture goes back to the usual one.
  They're kept in the app, not in the song files.

### Playing

- **Playing:** tap a song to play the list as it's shown, from that song. It keeps playing with the app closed or the
  phone locked; the notification, the lock screen, and headphone and Bluetooth buttons control it. Pulling the
  headphones out pauses it, and so does a call. Songs follow each other with no gap. Swiping Ambertune away from the
  recent apps keeps the music going; paused, it closes. The playing song is in gold in every list, its row glowing in its
  cover's colour (Settings › Appearance: Titles in the accent colour; Use colour from the cover › Playing song).
- **The mini player:** cover, title, artist, Previous, Play/Pause, Next and the queue, with a thin line showing where in
  the song it is. A tap or a swipe up opens the full player.
- **The full player:** the big cover with its colour glowing behind it, the title, the artist and album (links to their
  pages), a seek bar, and shuffle, previous, play/pause, next and repeat (off, all songs, this song). Previous goes back
  to the start after 3 seconds into a song, else to the song before; at the first song it goes to the last, as on the
  PC. Shuffle keeps the playing song and shuffles the rest. Its ⋮ menu holds what's about the playing song: stars,
  Lyrics, Edit song info, the Equalizer and the Sleep timer.
- **The queue:** the songs in the order they play, the played ones dimmed and the playing one in gold. Tap to play, ×
  to take out, drag the handle to move. Clear queue keeps only the playing song, with Undo.
- **Pick up where you left off:** the queue, the song, the place in it, shuffle and repeat come back, paused, the next
  time Ambertune opens. A headset's play button with Ambertune closed picks up there too.
- **The song menu** (hold a song anywhere), in the PC's order: Play next, Add to queue, Add to playlist; Set cover…,
  Like, Edit info… (and Remove from playlist on a playlist's page); Go to artist, Go to album; Hide song.
- **Sleep timer:** in 15, 30 or 45 minutes, 1 hour, 1½ or 2 hours, at the end of this song, or at a time you set. The
  last 10 seconds fade out, then the music pauses; the time left shows at the full player's bottom left.
- **The equalizer:** on/off, 10 bands from 32 Hz to 16 kHz (−12 to +12 dB), the PC's presets, Reset, and Mono; for
  every song, or saved for one song only (it switches to them while that song plays). A boost lowers the whole sound by
  half the largest boost and a limiter keeps it from clipping.
- **Settings › Playback:** *Even out the volume between songs* (on by default: each song's loudness is measured once,
  as on the PC; the files aren't changed); *Skip silence between songs* (a song ends where its sound ends and the next
  starts where its sound starts; the level that counts as silence can be set and heard with the speaker button);
  *Crossfade* (0 to 12 seconds, only when a song ends by itself; songs of the same album aren't faded, unless you
  untick it).

### Playlists, likes and listening

- **Liked:** the heart in the full player, on a page or Like in the song menu. Playlists › Liked shows the liked
  playlists and albums as a sideways row, as on the PC, then the liked songs, the latest first.
- **Playlists:** New playlist on the Playlists tab (or New playlist… when adding songs); + on a playlist's page picks
  songs in a list, with Undo. A playlist holds each song once. Its page: Play, Shuffle, drag a song's handle to move it,
  hold it for Remove from playlist; ⋮ adds it all to the queue or another playlist, sets its picture, exports it as an
  `.m3u` file, renames it or deletes it. A song that left the music folder keeps its place, dimmed, until it comes back.
  Drag a playlist's handle on the Playlists tab to put them in your own order.
- **Smart playlists, as on the PC** (Playlists › ⋮ › New smart playlist): songs that match all the rules or any rule
  (title, artist, album, genre, year, liked, rating, play count, time played, last played, date added, length, file
  type), in an order, optionally only the first N. They fill themselves and keep up with new songs, likes and plays.
  The rules are the PC's, checked against the PC's own engine (`tools/desktop-reference`, 24 rule sets).
- **.m3u files:** Playlists › ⋮ › Import .m3u takes `.m3u`/`.m3u8` files (from the PC, another player or a phone):
  songs are found by their path, the end of their path, their file name or "Artist - Title"; web addresses are skipped.
  Export writes the PC's kind of `.m3u8` (UTF-8, `#EXTINF`, paths inside the music folder).
- **Play counts:** a song counts as played once it has really been listened to for half its length or 4 minutes,
  whichever comes first, as on the PC. Listening that doesn't become a play (from 10 seconds up) counts in the time
  played, not in plays.
- **The More tab:** Liked songs, Stats, Genres, Years and the tools below.
  - *Stats:* the most played songs, artists and albums, and the history, for the last 7 or 30 days, this year or all
    time, by plays or by time played, with a search. The playing song's time played goes up live. ⋮ › Clear history
    forgets every play, after asking.
  - *Genres:* each genre with its albums and songs. A song can have several genres ("Rock; Pop"); spellings that differ
    only in case, spaces or signs are one genre. *Years:* each decade, newest first, followed by its years. Both are
    the PC's rules, checked against the PC's results (`tools/desktop-reference`).

### Your files

- **Song info in the files, as on the PC:** Edit info… changes the title, artist, album, album artist, track and disc
  numbers, year, genres and lyrics, written into the music file so other players see them too; for an album, artist or
  other group, all its songs at once ("Several values (kept)" where they differ). Save and rename file also names the
  file by Settings › Renaming song files (the PC's pattern). Set cover… puts a picture from the phone's photos into the
  files, as on the PC. A file is written beside the old one, read back, and only then swapped in, so a failure leaves
  the song as it was. Ambertune reads and writes the tags itself (`library/tags/`: ID3v2.3/2.4 and ID3v1, FLAC Vorbis
  comments and pictures, MP4 items, WAV), the way the PC's TagLib# does, checked against files the PC made
  (`tools/desktop-reference -- tags`). Ogg and Opus files are read but, as on the PC, not changed.
- **Star ratings:** saved in the file as the PC saves them, so both show the same stars.
- **Lyrics:** the song's own lyrics, or a `.lrc` file next to it. Lyrics with times ("[01:23.45] …") follow the song:
  the line being sung is lit and kept in view; tap a line to go there.
- **Find online** (in Edit song info): searches MusicBrainz for the song, or for several songs their album, ranked by
  the PC's rules, with covers from the Cover Art Archive; Use this fills in the ticked fields, and nothing is saved
  until Save. It asks only when you search, one question a second, naming Ambertune and its project page as
  MusicBrainz asks. It's the only thing Ambertune uses the internet for.
- **Tools** (More): *Find duplicates* (identical copies by their sound, and likely copies; the ones not kept go to the
  phone's trash where it has one), *Tidy up* (capitals, missing covers and Artist/Album folders), and *Hidden songs*
  (Hide song takes a song out of Ambertune while its file stays; it comes back from here). Changes like these can be
  undone from their message.
- **Sound fingerprints, as on the PC:** each song's fingerprint (a SHA-256 of its sound only, not its tags: the PC's
  rules version 1, `library/AudioHash.kt`) is worked out once, in the background at low priority, and again when the
  file changes. Album and artist keys use the PC's exact text rules too (.NET's lower case and spaces, e.g. "İ" and a
  Greek word's last "Σ"). Both are checked against the PC's own results: `tools/desktop-reference` runs the desktop
  code on the made-up files from `tools/make_audiohash_fixtures.py` and on the songs in its `library-cases.json`, and
  writes the expected values (and a PC-made backup) into `app/src/test/resources/desktop-reference`.

### With the PC, and the rest

- **Backup and restore** (Settings): Back up writes playlists, likes, pictures, plays and songs' own sound settings
  into an `.ambertune` file, in the PC's format (`docs/library-format.md`), so the PC can restore it, and the other
  way round. Restore shows what's in a file; the chosen parts are added, or replace what's here (the library as it was
  is kept first in the app's own Backups folder, the newest five). Songs are found by their place in the music folder,
  else by their sound.
- **Pairing with your PC** (Settings › Your PC): **Pair with a PC** scans the QR code that Ambertune on the PC shows in
  Settings › Your phone › Pair a phone (the camera is used only for that), or takes its address and code typed in.
  Paired PCs are listed with **Check connection** and **Forget**. They talk over the home Wi-Fi only, encrypted, with
  the PC's certificate checked every time. On Android 17 the phone asks for "nearby devices" (local network access).
- **Sending with your PC** (Settings › Your PC › **Send to PC** / **Get from PC**): choose what (songs the other side
  hasn't, playlists, liked songs, albums, pictures, play history, songs' own sound) and how (**Only add**, or **Make it
  the same**); songs are never deleted, and a send that's stopped or cut off picks up where it got to. See
  `docs/phone-transfer.md`.
- **Android Auto (in the car):** Ambertune shows up in the car screen's app list, and in cars with Android built in
  (Android Automotive), in their music screen, drawn in the car's own style: Songs, Albums, Artists and Playlists (with
  Liked songs, Recently played and Most played), and the car's search. "Hey Google, play … on Ambertune" plays an
  artist, album, playlist or song by name, in the car or on the phone; "play music on Ambertune" shuffles everything.
  An app installed from an .apk (not the Play Store) shows in Android Auto only after turning on Android Auto's
  developer settings › "Unknown sources" once.
- **Settings › Appearance:** the theme (dark, light or the same as the phone), the accent colour (the PC's, the phone's
  own, or any colour), Use colour from the cover (a tick per place), and Titles in the accent colour (song lists, song
  page, album page).
- **Settings › Help:** Take the tour again, Report a problem and Send feedback (GitHub pages in the browser), Copy
  problem details and Share the log, and Open-source licences.
- **No notification permission is asked for:** Android lets a music player's playing notification show without it.

## Building

You need the Android SDK (build tools 37, platforms 37.0 and 37.2) and JDK 17 or newer in `JAVA_HOME`. Android
Studio brings both; open this `android` folder in it. `local.properties` (not in git) tells the build where the SDK
is; Android Studio writes it, or set `ANDROID_HOME`. From this folder:

```
gradlew assembleDebug            the app: app\build\outputs\apk\debug\app-debug.apk
gradlew assembleRelease          the one to publish: app\build\outputs\apk\release\app-release.apk
gradlew testDebugUnitTest        the tests
gradlew recordRoborazziDebug     the tests, and pictures of the screens and the icon in app\build\outputs\roborazzi
```

The tests run on the PC (Robolectric draws the real screens off-screen, Roborazzi saves them as pictures), so no phone
is needed for them.

**The release signing key.** The release .apk is smaller (shrunk by R8) and signed with Ambertune's own key. Android
installs an update only when it's signed with the same key as the installed app, so every release must use this one.
The key is never in git: the build looks for it in `%USERPROFILE%\Ambertune-signing` (or the folder in
`AMBERTUNE_SIGNING`), holding `ambertune-release.jks` and `signing.properties` (its file name, alias and password).
Without that folder the release build comes out unsigned (`app-release-unsigned.apk`, with a warning); to make your
own build, sign it with a key of your own. The debug .apk is signed with Android's per-PC test key instead, so it
can't update a release install (or the other way round).

## Trying it

- **On a phone:** copy `app-debug.apk` to the phone and open it (Android asks to allow installing apps from that
  place), or connect the phone with USB or Wi-Fi debugging and run `gradlew installDebug`.
- **On a virtual phone:** make one in Android Studio's Device Manager (Android 8.0 or newer) and run the app on it.
  To reach Ambertune on the same PC from it, use the address `10.0.2.2`: in Ambertune on the PC, Settings › Your
  phone › Pair a phone; on the virtual phone, Settings › Your PC › Pair with a PC › Type the code instead, with that
  address and the code. (A virtual phone's camera can't read the screen, so scanning is for a real phone.)
- **Sending without the PC app:** `tools/desktop-reference` (`dotnet run -c Release -- pair-server <data folder>
  <music folder>`) runs the PC's own pairing and sending code with a library of its own (the music folder you give
  it). Pair with the code it prints, then Send to PC or Get from PC.
- **In a car:** Android Auto reads Ambertune's lists, search and play actions. To try it on the PC, use Google's
  Desktop Head Unit (in the SDK Manager: Android Auto Desktop Head Unit Emulator) with your phone over USB: on the
  phone, open Android Auto's settings, tap **Version** ten times to turn on its developer settings, tick **Unknown
  sources** (so an .apk-installed Ambertune is allowed) and **Start head unit server**, then run `desktop-head-unit`
  from the SDK's `extras/google/auto` folder. An Android Automotive virtual car (Device Manager › Automotive) shows
  the same music screens. In a real car: install the .apk, tick Unknown sources as above, and connect as usual.
