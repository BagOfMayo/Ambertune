# Ambertune for Windows: how it's built

For what Ambertune is and how to install it, see the [front page](../README.md). This document is for working on the
code: how to build and test it, and how it's put together.

An offline-first desktop music player for Windows that turns a folder of local audio files
into an organised library. Several people can share it, each with a profile of their own (music folder, library, likes,
playlists, play history and settings). Written in C# with WPF on .NET 10.

The repo holds two apps: the Windows app in `desktop/` (this document) and the Android app in `android/` (Kotlin and
Jetpack Compose; what it does and how to build it are in [android/README.md](../android/README.md)).

## Build, run, test

Prerequisite: the **.NET 10 SDK** (`dotnet --list-sdks` should show `10.0.x`). Ambertune runs on Windows 10
version 2004 or later (the app targets `net10.0-windows10.0.19041.0` for Windows' media controls).

```bash
cd desktop
dotnet build Ambertune.sln
dotnet run --project src/Ambertune.App
dotnet test Ambertune.sln
```

**Visual Studio:** open `desktop/Ambertune.sln` in **Visual Studio 2026** (the free Community edition works).
Visual Studio 2022 cannot load .NET 10 projects: the .NET 10 SDK needs MSBuild 18. VS Code with the
C# Dev Kit and JetBrains Rider work too.

### The setup file (installer)

`desktop/installer/build-installer.ps1` publishes the app (Release, x64, framework-dependent) and builds
`desktop/installer/Output/Ambertune-Setup-<version>.exe` with **Inno Setup 7** (free, from
[jrsoftware.org](https://jrsoftware.org/isdl.php)). The version comes from `<Version>` in
`desktop/Directory.Build.props`; `-Version 1.2.3` builds another one (handy for trying out updates).

```powershell
powershell -ExecutionPolicy Bypass -File desktop\installer\build-installer.ps1
```

The setup (`desktop/installer/Ambertune.iss`) installs for the current user without an administrator prompt
(the wizard offers "all users" too), adds Start menu and desktop shortcuts and an uninstall entry, and needs
Microsoft's **.NET 10 Desktop Runtime**, which it doesn't include. Without it, setup offers **Install it for
me** (downloads Microsoft's latest .NET 10 Desktop Runtime, about 55 MB, runs it only if it's signed by Microsoft,
and installs it quietly before Ambertune: one administrator prompt, since the runtime is for the whole PC) or
**I'll do it myself** (opens Microsoft's download page). If the download or the install doesn't work out, setup
says so and offers that page. Uninstalling leaves the libraries, settings and music alone.

**Updates:** Settings › Updates (on by default) checks GitHub's releases once a day, a little after Ambertune
starts, and has a Check now button. A release counts when its tag is a version (`v1.2.0`) and it has an
`Ambertune-Setup-*.exe` asset; drafts and pre-releases are skipped. "Update now" downloads the setup, checks its
size and SHA-256 (GitHub's `digest`), closes Ambertune and runs the setup with `/SILENT /UPDATE /WAITPID=<pid>`:
it waits for Ambertune to end, installs and opens it again. Tests can point the check elsewhere with
`AMBERTUNE_UPDATE_URL` (plain http only for this PC's own address).

## Architecture

Two projects plus tests. The Core library has no UI code, so the logic is testable on its own.

```
Ambertune.App  (WPF, MVVM)                         Ambertune.Core  (no UI)
──────────────────────────                         ──────────────────────────────────────────────────
View              ViewModel
MainWindow        MainViewModel                    LibraryService ──► LibraryScanner ──► TagReader (TagLib#)
SongsView         SongsViewModel      ┐              in-memory library    │              FileNameParser (fallback)
ArtistsView       ArtistsViewModel    ├ share        FileSystemWatcher    ├──► CoverStore  (covers\<hash>.jpg)
AlbumDetailView   AlbumDetailViewModel┘ TrackList-                        └──► TrackRepository ──► SQLite (library.db)
AlbumsView        AlbumsViewModel        ViewModel  LibraryIndex  (albums, artists, genres, years; rebuilt by LibraryBrowser)
TagBrowseView     GenresViewModel, YearsViewModel  TagGroup (a genre, year or decade: its albums and songs)
DuplicatesView    DuplicatesViewModel              DuplicateFinder (exact + likely copies), DuplicateRemover ──► IFileRecycler
                                                     (RecycleBin), KeptDuplicateRepository (groups kept whole) ──► SQLite
QueueView         QueueViewModel                   PlayerService ──► PlaybackQueue  (shuffle / repeat / play next / up next)
MiniPlayerWindow  NowPlayingViewModel, MiniPlayerOptions  SleepTimer, PlaybackSessionStore (playback.json: the queue and spot to pick up)
WindowsMediaControls (Windows' media keys, volume pop-up, lock screen), TaskbarButtons, MiniPlayerSwitcher
PlaylistView      PlaylistViewModel                PlaylistService ──► PlaylistRepository ──► SQLite (same file)
PlaylistsView     PlaylistsViewModel               (the same PlaylistService: a tile per playlist, opened by PLAYLISTS)
LikedView         LikedViewModel                   LikeService ──► LikeRepository (songs by path, albums by key) ──► SQLite
StatsView         StatsViewModel                   PlayHistoryService (counts plays) ──► PlayRepository ──► SQLite; PlayStats (rankings)
SongPageView      SongPageViewModel                MoreByArtist (the artist's other songs, the most played first)
SleepTimerWindow  (the sleep timer's own time)     SleepTimes (reads "1 h 20 min", "23:30", "11:30 pm")
ConvertView       ConvertViewModel,  ImportJob,    VideoConverter ──► IMp3Encoder: MediaFoundationMp3Encoder / FfmpegMp3Encoder
                  ImportQueue
                  ToolsViewModel, ImportOptions      NewSongSaver (tags the MP3, places it, adds it to the library)
                                                   ToolLocator, ToolInstaller (FFmpeg: found or downloaded on request)
SettingsWindow                                     CoverService ──► TagWriter (TagLib#: temp copy, then atomic replace)
SongInfoWindow                                     TagEditService ──► TagWriter, then LibraryScanner reads the file back
                                                   CoverCleanupService (unused pictures; album/artist/genre/year ones kept N days)
                                                                └──► PendingCoverWriteRepository (writes waiting for a file)
                                                   ArtworkService ──► ArtworkRepository (album, genre, year covers, artist pictures)
                                                   AudioHashService ──► AudioHash (audio fingerprints, for the phone app)
NowPlayingBar     NowPlayingViewModel                            └──► IAudioEngine ──► NAudioEngine (NAudio 3: Media Foundation + WaveOut)
Controls: TrackDataGrid (shared song list + menu), CoverArt, CoverGlow (the cover-colour gradient), MediaSlider, LikeButton (heart), CrossedGlyph (an icon with a
          slash through it: Hide song's crossed eye)
DialogWindow (name prompt / confirm / cover preview), SongInfoWindow (song info editor), SettingsWindow
Behaviors: AlbumTiles (album grid clicks + menu), EditableList (drag, Alt+arrows, Delete for queue and playlists),
           CoverDrop (drop a picture on songs, albums and the player bar), AutomationTree (screen-reader refresh),
           TrimmedToolTip (a list cell cut off with "…" shows its whole text on hover), SongDrag + SongDrop (songs
           dragged onto playlists; music files dropped on playlists or anywhere on the window), DropOutline (the outline
           over the drop target)
Menus: SongMenu builds "Play next", "Add to queue ▸", "Add to playlist ▸", "Set cover ▸" and the groups every song menu ends
       with, the same way everywhere; MiniPlayerMenu builds the mini player's (on it and on its button in the player bar)
Theme: Themes/Dark.xaml + Themes/Light.xaml (the same colour keys), swapped at run time by Infrastructure/Theme
Services: SongActions, CoverActions (choose/paste/drop, preview, progress), LikeActions, CoverImages (decode + normalize pictures),
          DropActions (what a drop of songs or files does),
          SongInfoActions + SongInfoForm (song info editing), CoverCleanup (runs the cleanup after scans),
          LibraryBrowser, NavigationService, TrackListServices, CoverImageCache, Dialogs, Toasts, RecycleBin
```

```
desktop/                       the Windows app (WPF, .NET 10)
  Ambertune.sln
  Directory.Build.props        shared settings (target framework, nullable, ...)
  src/
    Ambertune.Core/
      Models/        Track, Playlist + PlaylistEntry, RepeatMode
      Library/       LibraryService, PlaylistService, LibraryScanner, TagReader, TagWriter, TagEditService, FileNamePattern, FileNameParser,
                     TextSearch, AudioFormats, AudioHash + AudioHashService (audio fingerprints),
                     PlayStats (most played songs / artists / albums and the history for a period),
                     TagGroup (Genres and Years pages), DuplicateFinder + DuplicateRemover (Find duplicates),
                     RenameFinder (files renamed or moved outside Ambertune, found by a scan), GroupPlays ("Most played"),
                     MoreByArtist ("More by ARTIST" on a song's page)
      Data/          LibraryDatabase (schema + migrations), TrackRepository, PlaylistRepository, PendingCoverWriteRepository,
                     PendingTagWriteRepository, ArtworkRepository, LikeRepository, PlayRepository, KeptDuplicateRepository
      Covers/        CoverStore, CoverService, ArtworkService, CoverCleanupService, CoverColor (a cover's main colour)
      Import/        VideoConverter, NewSongSaver, FileImporter (dropped files and folders), SongFiles, VideoFormats, ImportException
        Conversion/  IMp3Encoder: MediaFoundationMp3Encoder, FfmpegMp3Encoder; StereoDownmixSampleProvider
        Tools/       ToolLocator, ToolInstaller, ToolRunner (processes tied to Ambertune's lifetime)
      Playback/      PlayerService, PlaybackQueue, QueuePosition, IAudioEngine, NAudioEngine, TrackSampleSource (gain + limiter),
                     LoudnessService (background measuring), Loudness (BS.1770 meter, target and gains),
                     SleepTimer + SleepTimes, PlaybackSession + PlaybackSessionStore (picking up where you left off),
                     PlayHistoryService (play counts), SilenceFinder (silence at a song's two ends) + ChainedSource
                     (one song straight into the next: "Skip silence between songs"), SilenceLevel + LevelPreview + WindowsVolume (the
                     silence level, its test sound, and Windows' volume)
      Backup/        LibraryPackage (the .ambertune file), LibraryBackup (backing up), LibraryRestore (restoring)
      Settings/      AppSettings, SettingsStore
    Ambertune.App/
      Views/  ViewModels/  Controls/  Converters/  Services/  Infrastructure/  Themes/
  tests/
    Ambertune.Core.Tests/        unit tests + integration tests on real MP3, M4A, FLAC, WAV, AIFF and WMA files
android/                       the Android app (see android/README.md)
docs/
  phone-transfer.md            how the PC and the phone pair, and send their libraries to each other
  library-format.md            the Ambertune library file (.ambertune): backups, and the library part of a send
```

### Key design decisions

- **One `Track` object per file.** Every view (songs, albums, queue, playlists) shares the same
  instances, so a tag or cover change shows up everywhere at once.
- **Fast startup.** The library loads from SQLite first. A background scan then compares every file's
  size and modification time with the cache, and re-reads tags only for new or changed files (in
  parallel, in batches that appear in the list as they finish).
- **Live updates.** A `FileSystemWatcher` triggers an incremental rescan two seconds after files in the
  music folder change.
- **Renamed and moved files are followed.** When a file is renamed or moved outside Ambertune (in File Explorer, or by
  another app), its song keeps its like, playlist places, plays, sound settings, hidden mark, own cover and the day it
  was added: the scan pairs the file that went with the one that came by size and modification time (a rename or move
  keeps both), first one of the same name. A file another app renamed after changing its song info is recognised by
  its audio fingerprint, once Ambertune has worked that out in the background (only new files of the same type and
  about the same length are fingerprinted, as that reads the whole file). It's the same song object, so the queue and
  the player keep it. Changing the music folder to a copy of it (a new drive, say) keeps everything the same way. Not
  followed: a file moved out of the music folder and back later under another name, or a copy whose original is
  deleted in a later scan (each is a new song; what the old one had waits for its file, as for any song that left).
- **Safe with removable drives.** If the music folder is missing (unplugged drive), nothing is removed
  from the library.
- **Filename fallback.** Untagged files get artist/title from names like `Artist - Title.mp3`,
  `01 - Artist - Title.mp3` or `03. Title.mp3`. Suffixes such as "(Official Video)" are stripped. The "Artist - "
  part only counts when the rest of the name is the song's tagged title (or there's no title tag): a file called
  "Song - Game OST Soundtrack.mp3" titled "Song" has no artist, and an artist you cleared stays cleared.
- **Covers are content-addressed.** Embedded artwork is stored once per unique image in
  `covers\<hash>.<ext>`, decoded at display size off the UI thread, and kept in an in-memory LRU cache.
- **Glitch-free playback threading.** Decoders open on a background thread. Seek, volume and dispose are
  applied under the same lock the audio thread reads with. The output uses the default device (it follows
  Windows when you switch devices). Unplayable files are skipped with a message.
- **Queue rules.** Shuffle keeps the current song and shuffles the rest; turning it off restores the
  original order. "Repeat one" only replays when a song ends by itself (Next still skips). Previous
  restarts the song if it has played for more than 3 seconds; on the queue's first song it goes to the last one.
- **Albums are grouped by album artist + title.** Untagged compilations count as one "Various Artists" album
  when their track numbers don't clash; two different "Greatest Hits" albums in one flat folder stay separate.
  Albums split into `CD1`/`CD2` folders are merged. Songs without album info share one "Unknown Album".
- **An artist's page lists every album they're on.** There, albums are the artist's own songs grouped by album
  name, whoever the album is credited to: songs on a game soundtrack credited to the game, or spread over two
  albums of the same name, show up as one album of theirs. An album credited to them that holds all those songs is
  shown whole (other artists' songs included). Such an album can have its own picture; otherwise it shows the
  album's picture. Their songs without an album come last, as an **Unknown Album**.
- **Colour from the cover** (Settings › Appearance, a tick for each place, all on unless you untick them). The player
  bar glows in the main colour of the playing song's cover, strongest at the cover and gone by the middle of the bar;
  song, album, playlist and artist pages have a stronger glow in a rounded rectangle around their cover (an artist's
  picture), title and buttons, which stops above what follows (From the album, the songs, the artist's search). A
  playlist's page is laid out as an album's: the same 200 px cover, spacing and rectangle. The colour
  is the one most of the cover has, colourful parts counting more than black, white or grey ones (a red sleeve on black
  glows red; an all-grey cover glows grey), made bright enough to see on the dark theme and deep enough on the light
  one. Each cover is read once, at 48 px, on a background thread; a new song's colour fades in. A song without a cover
  has no glow. The playing song's row glows faintly too (from its cover across, in the song lists, playlists and the
  queue's Now playing box; only that row reads a colour), and so does the mini player (see-through with its background).
  In list rows the colour changes at once, without the fade: rows are reused for other songs while scrolling, and a fade
  would show the playing song's colour on another song for a moment.
- **A song's own page.** A click on the playing song's name in the player bar opens it: the song's cover big at the
  top (drop a picture on it to change it), the name (selectable, to copy), the artist and album (links to their pages),
  the year, length and how many times it was played to the right of it, then the song's **waveform** (a bar for each
  slice of the song, as high as it is loud; the played part gold while it plays; hovering shows the time there, a click
  or drag jumps there, and a song that isn't playing starts from there), and under them **Play** (it goes on with the
  song when it's the one playing, Pause while it plays; another song plays from the start, all the artist's other songs
  after it), the heart, the cover button, Edit song info and ⋯ (the song's menu, as in a song list). The waveform is
  read once per song on a background thread (the whole song decoded, a fraction of a second) and kept while Ambertune runs. Then **From the album**,
  the album's tile, the whole album (songs with its title in its folder are on it even when each song's album artist
  is its own artist, which makes several albums of it elsewhere; a click opens it scrolled to the song, its play
  button plays it), with **More like it** to its right: every album the artist is on (their own, ones they're
  featured on with "feat." in the artist or the title, ones credited to them), each whole as on the album's own page,
  the most played first (albums played as often: newest first), in one row with a scroll bar under it when they don't fit (the mouse wheel
  scrolls the page, Shift+wheel the row). Back on an album opened from here returns to the song's page.
  Under them, **More songs by ARTIST**: their other songs, the 10 most played first (songs played as often: the newest album first, in its own
  order), with **Show all N songs** opening the artist's page; a song played from the list queues every song by the
  artist (the page's song first), not only the ones listed. A song with no album has no album part, and an
  Unknown Artist has no other albums or songs. **Back** returns to the page it was opened from (the queue or lyrics opened from
  the song's page go back to it); when the song is removed or hidden meanwhile, the page goes back by itself. The song menus' **Go to album**
  still opens the album.
- **Featured artists.** A song counts for every artist on it: the main artist and the ones featured, written as
  "feat.", "ft.", "featuring", "featured" or "starring", in the artist ("Justice starring Tame Impala") or in brackets
  in the title ("Neverender (Starring Tame Impala)"). On a featured artist's page, an album where they're only
  featured (no song of it has them as the main artist, and it isn't credited to them) is under **Featured on**, below
  their albums, showing who it's by and just the songs they're on; a single song as the main artist makes it one of
  their albums instead. Featured songs without an album are in an Unknown Album at the end of Featured on. The album
  count ("3 albums · 20 songs") counts only their albums, never an Unknown Album or Featured on.
- **The Artists list puts the artists with the most songs first** (the same number: A to Z; Unknown Artist always
  last). The **A–Z** chip above the search box lists them by name instead ("The" doesn't count); **Most songs** goes back.
  **Most played** (between them, and second on the Albums page too) puts the artists or albums whose songs were played
  the most first, all their songs' plays together, the same plays as on the Stats page (played as often: the most songs,
  then A to Z; for albums, by name). A new play moves them while the page shows.
  An artist's page has its own search box: it finds their albums (by title) and songs (by title or album) and shows
  "3 of 12" next to Songs; Play and Shuffle then play the songs found. Esc clears it, and another artist starts afresh.
- **A blank artist is "Unknown Artist".** A song shows exactly the artist in its tags; an empty artist is never
  filled in from the album artist. Only a file with no song info at all (no title or artist tag) gets its artist and
  title from its file name ("Artist - Title.mp3"), so clearing an artist in the editor sticks, even for a file that
  **Save and rename file** named "Artist - Title".
- **Featured artists count.** "A feat. B", "A ft. B & C" and "Song (feat. B)" list the song under every
  artist. Names like "AC/DC" or "Simon & Garfunkel" are not split.
- **Pages stay alive.** Switching tabs keeps scroll positions and open albums. Album grids are virtualized:
  only the tiles on screen are created and their covers decoded.
- **Album tiles open on mouse-down.** Clicks are handled once by the grid (not per tile), and the round play
  button only accepts clicks while it is visible, so a refresh or a quick click can't swallow "open album".
- **Queue.** "Play next" inserts right after the current song. "Add to queue" opens a submenu: *At the
  beginning* (same as Play next), *At the end*, or *Mixed in randomly*, where every song lands at its own
  random spot among the upcoming songs without disturbing their order. All of them work on songs (including
  multi-selections, in list order), whole albums and playlists. Songs queued while shuffle is on keep their
  place when shuffle is turned off. **Clear queue** removes every song but the one playing now: the songs coming
  up and the ones played before it, so Next afterwards doesn't bring old songs back. It never stops the song that
  is playing. The player bar's queue button opens the **queue panel**: it slides in from the right, as wide as from
  the queue button to the window's edge, down to the player bar, and the page moves aside for it. It holds the song
  playing now and Next up (drag to reorder, double-click to play, Delete or ✕ to remove, right-click for the same menu
  as on the Queue page), Clear queue and a button for the whole Queue page. It stays open while you play, skip, like or
  go to other pages; the queue button again, its ✕ or Esc (when nothing else on the page wanted the key) closes it.
  While the Queue page itself shows, the queue button goes back from it (the sidebar's Queue still opens the page).
  Songs dragged onto the panel from a song list (an album's, an artist's, Liked…) or a playlist join the queue: on Next
  up they go in where the line shows (below the last song: at the end).
- **Playlists are stored by file path.** A playlist keeps a song even when its file disappears (moved,
  deleted, drive unplugged): it is shown dimmed as "Missing file", skipped when playing, and linked again
  automatically when the file comes back. A playlist holds each song once: adding songs that are already in it
  skips them (the message says how many), and copies saved by older versions are removed when it loads. Every change
  is saved immediately; deleting a playlist never touches the music files.
- **Likes.** A heart next to every song (in song lists, the queue, playlists and the player bar) and on each album's
  and playlist's page likes it; liked albums get a small heart on their tile. The **Liked** tab shows liked playlists
  and albums as one row of tiles and liked songs as a list, most recently liked first (a column header sorts; a third
  click goes back to that order). Like playlist songs, a song's like is stored by file path: it waits while a file is
  away and applies again when the file is back, and it follows the file when it's renamed or moved (in Ambertune or
  outside it). An album's like is stored
  by its key (like its own cover) and follows it when all its songs are renamed together. Likes live in Ambertune's
  library only; nothing is written into the music files.
- **Playlist covers.** A playlist shows its first song's cover until it gets one of its own: drop a picture on the
  playlist's cover (or on it in the sidebar, on its tile on the Playlists page or on its Liked tile), or use **Set
  playlist cover ▸**. Like an album's own cover, it lives in Ambertune only and the songs keep theirs. It's kept as
  long as the playlist exists.
- **Playlists page.** A click on **PLAYLISTS** in the sidebar opens a page with every playlist as a tile (its cover,
  name, number of songs and a heart if it's liked), A to Z like the sidebar, with a search box and **New playlist**.
  A click on a tile opens the playlist, its round button plays it, right-click gives the playlist menu (with **Open
  playlist** first), F2 renames and Delete deletes the playlist whose tile has the focus. PLAYLISTS stays lit while
  the page is shown.
- **Song covers always go into the music files, safely.** The new picture is written to a temporary copy next
  to the song, which then replaces the original in one step, so an interrupted write can't damage a song. Only
  the front cover is replaced: other pictures (back cover, artist photo) and all other tags stay. MP3s without
  tags get an ID3v2.3 tag (read by every player and Windows Explorer) and no extra ID3v1 tag. M4A, FLAC, WAV,
  AIFF and WMA are supported too. A song's cover is never kept only in Ambertune: the file is where it lives.
- **Nothing is replaced without a preview.** Setting a picture on songs that have no cover is instant. If any
  of them already has a cover, a dialog shows the current and the new picture first.
- **Covers show at once, files follow.** The new cover appears everywhere immediately, and files are written one
  by one in the background. A file that's in use (the song playing, even paused) gets its cover as soon as the
  player moves on or the app closes. Waiting writes are remembered, so they still finish on the next start, even
  after a crash.
  A read-only (or damaged) file can't be changed, so it keeps its old cover, and the toast says so. After writing, the cache is
  updated, so the next scan doesn't read those files again.
- **Albums and artists have pictures of their own.** Dropping a picture on an album (its tile or the cover on
  its page) sets that album's cover, and dropping one on an artist sets that artist's picture. The songs stay as
  they are, so an album's songs can keep different covers, which the album page shows next to each song. These
  pictures live in Ambertune's library (an album or artist has no file of its own to hold them); "Remove album
  cover" goes back to the songs' cover.
  **Set cover for all songs** is the separate, explicit way to put one cover into every song of an album or artist.
- **Pictures are kept small.** JPEG or PNG pictures up to 1600 px and 1.5 MB are stored exactly as they are.
  Anything larger, or another format (BMP, GIF, WebP, TIFF), is scaled down to at most 1000 px and saved as
  JPEG (PNG if it has transparency), so a cover copied into every song of an album doesn't bloat your files.
  Pictures up to 250 MB are accepted: an 8K photo (7680×4320) becomes a 1000×562 JPEG of about 40–130 KB, in
  about half a second. The original file is only read.
- **Song info is edited in the files.** "Edit info…" (or F2) opens an editor for one song or for every selected
  song at once. With several songs, a field where they differ shows "Several values" and is left alone unless you
  type into it, so you can give 12 songs the same album without touching their titles. Saving makes each file match
  what the editor shows (a title or artist Ambertune had guessed from an untagged file's name gets written in too); files
  that already match are not touched. Files are written safely (temporary copy, then one-step replace) and read
  back afterwards, so the library shows exactly what's in them. A file that's playing gets its new info as soon
  as the player moves on (until then, the editor shows the waiting changes); a read-only file keeps its old info.
  An album's own cover and an artist's own picture follow when you rename the album or artist. **Save and rename
  file** also renames each file after its info, by the pattern set in ⚙ Settings › Renaming song files ("Artist -
  Title" by default; "(2)" if the name is taken); the song stays in its playlists and in the queue, and a file in
  use is renamed once it's free.
- **File name patterns.** A pattern is text with fields in braces: `{artist}`, `{title}`, `{album}`, `{albumartist}`
  (the artist when there's none), `{track}` (two digits), `{disc}`, `{year}`, `{genre}`; it must have `{title}`. A
  field a song doesn't have is left out together with the separator before it and brackets around it:
  `{track}. {artist} - {title}` gives "03. Kai Rivers - Ocean Drive", "Kai Rivers - Ocean Drive" without a track
  number, or "03 - Ocean Drive" without an artist; `{title} ({year})` without a year gives just the title. Settings
  says as you type when a pattern won't work, and buttons put each field where the cursor is.
- **Reordering by dragging** (the queue's Up next, a playlist). Drag a song (or several selected ones: a click on one of
  them keeps them all selected, and they move as a block, in their order, staying selected) to where the line shows.
  Past the list's top or bottom (over the page's header or the player bar) the list keeps scrolling that way, faster
  the further you go, and dropping there puts the songs at the top or bottom of what shows. Beside the list (the
  sidebar) the drag is for the playlists there. Alt+Up/Down moves one selected song.
- **Drag songs onto playlists.** Songs dragged from any song list (all the selected ones, when you drag one of them),
  from the queue or from a playlist can be dropped on a playlist in the sidebar, on its tile on the Playlists page or
  on its open page, which then adds them (each song once); dropped on **+** next to PLAYLISTS, they go into a new
  playlist, named first. The playlist under the pointer is outlined.
- **Drop files to add them.** Music files and folders dragged from File Explorer onto Ambertune are added to the
  library: copied into the folder for new songs (the one Video to MP3 uses; a dropped folder keeps
  its name and subfolders there), while files already in the music folder are just picked up. A song already there
  (the same name and size) isn't copied again. Dropped on a playlist (or **+**), the songs also go into it. Video
  files open in Video to MP3; other files are skipped. The page is outlined while files are dragged over it.
- **Lyrics live in the song file.** Edit song info (one song) has a Lyrics box; what's typed there is saved into the
  file (ID3 USLT in MP3s, ©lyr in M4As, LYRICS in FLAC/Ogg, WM/Lyrics in WMAs), so other players and phones show it
  too. Lines that start with a time (`[01:23.45]`, the .lrc format; `[offset:]`, several times on one line and
  word times are understood) make the lyrics follow the song: the Lyrics page lights the line being sung, glides to
  keep it a little above the middle (your own scrolling wins for a few seconds), and a click on a line goes there.
  Plain lyrics are text to read and copy. Time-stamped lyrics stored the older ID3 way (SYLT) are shown too, and
  replaced by what's typed when saved. A song with no lyrics in its file shows the .lrc file next to it, if there
  is one (same name), without changing the file. Lyrics saved for the playing song show at once and reach the file
  when it's free, like other edits.
- **Find song info online.** Edit song info › **Find online…** looks the song up (for several songs, their album) on
  [MusicBrainz](https://musicbrainz.org), the free, open music encyclopedia, searching with what the Title (or
  Album) and Artist fields say. MusicBrainz scores every release with the right words alike, so Ambertune ranks them
  itself: title, artist and length first, then the original album or single before compilations, live and remix
  releases, official releases before bootlegs, and for an album the editions with as many tracks as your songs. The
  chosen release's tracks are matched to your songs by title (or file name), track number and length; each song gets
  its own title, artist and track number, and all of them the album, album artist, first year (the album's first
  release, not a reissue's) and genre (the one most chosen on MusicBrainz). Every part of a result is labelled (Song,
  Album, Single, by, On the album, Released, Length, Country, Format, Tracks), and the chosen release says what kind it
  is and where your song is on it ("the only track on this single", "track 5 of 8 on this album"). The album's front cover comes from the
  [Cover Art Archive](https://coverartarchive.org). Untick the fields to keep; nothing is saved until **Save**, so
  Undo, **Save and rename** and files in use work as for any edit (the cover, like other covers, can't be undone).
  Lookups happen only when you ask, never in the background or for the whole library; Ambertune asks at most once a
  second (MusicBrainz's limit), waits and asks again when it's busy, and remembers answers while it runs.
  **What goes online:** only what's in the search boxes and the ids of the releases you pick, with
  "Ambertune/version" naming the app (MusicBrainz asks programs to say who they are); no account, no key, nothing
  about you or the rest of your library.
- **Most changes can be undone.** The message after a change that can be taken back has an **Undo** button, and
  Ctrl+Z takes back the newest change, then the one before it (up to 50, while Ambertune runs). Removed songs go back
  where they were in the playlist or queue (in the queue after the song that was before them, even if the queue has
  moved on; Clear queue comes back whole, also the songs played before and the shuffle order). Likes come back with
  their old time, so the Liked list keeps its order. Song info edits put the old info back into the files, and a file
  renamed by **Save and rename** gets its old name back (a file in use gets it once it's free). A deleted playlist
  comes back as it was: its songs, like, cover and id (so the phone still knows it). Undoing an "Add to
  playlist" takes the songs out again, and deletes a playlist made for them. Not undoable: covers, Find duplicates
  (the copies are in the Recycle Bin), files added by dropping them, and clearing the play history (it asks first).
- **Keyboard shortcuts page.** F1 (or the keyboard button next to the Settings gear) shows every shortcut, grouped
  by where it works, with a box to find one; F1 again goes back. Shortcuts don't apply while you type in a box,
  where Ctrl+Z, Ctrl+C and Space work on the text.
- **Backup and restore.** Settings › Backup and restore › **Back up…** saves your playlists (with their covers and
  likes), liked songs and albums, the play history, the pictures you gave albums, artists, genres and years, songs'
  own sound settings and when each song was added into one `.ambertune` file; tick **Also the songs** to put the song
  files in too. Your settings aren't in it: they belong to your profile. Nothing about hidden songs is in it either: not the songs, their playlist places,
  likes or plays, nor which songs are hidden. **Restore…** shows what's in a backup and lets you choose what to bring back. Songs are found in your music
  folder by their place in it, or by their sound when they were moved or renamed; songs that aren't there are copied
  from the backup when it has them, and otherwise wait: their playlist places, likes and plays come back as soon as
  the file is there. **Add to what's in Ambertune now** removes nothing (a playlist in both gets the songs it's
  missing); **Replace what's in Ambertune now** makes the chosen parts exactly as in the backup, after saving what
  was there into the data folder's `Backups` folder (the newest five are kept; restore one to go back); what's kept
  about hidden songs stays. Your settings stay as they are. Undo forgets what came before a restore. The file's format is
  in `docs/library-format.md`; the phone app uses it too.
- **Profiles.** Each profile is someone's own Ambertune: its own music folder, library, likes, playlists, play history,
  pictures, hidden songs and every setting (theme, equalizer, shortcuts, mini player...). Only where the windows were,
  the downloaded FFmpeg and the log are shared. The open profile is at the bottom left of the sidebar: its picture (or
  initial on its colour), its name and, under it, its music folder and song count. A click opens **Switch profile…**
  (the profiles window shows, in the same Ambertune), **Rename profile…** and **Change picture ▸**
  (**Choose image…**, **Paste image**, **Remove picture**). The profiles window has a tile per profile and **New
  profile** (a name, a colour, then its music folder); a tile's menu renames it, changes its picture or deletes it (its
  folder goes to the Recycle Bin, the music stays). Ambertune opens the profile used last without asking; the profiles
  window shows at the very first start, after **Switch profile**, and instead of a profile that can't be opened. How profiles are stored: see Data locations.
- **Hidden songs.** **Hide song**, the last item of a song's menu (after Show in File Explorer; select several songs to
  hide them all), takes a song out of Ambertune as if its file had been deleted, but the file stays in the music
  folder: it leaves the song lists, albums, artists, genres and years, playlists, the queue (a song playing plays to
  its end), search, Stats and backups, and scans keep it hidden. Its likes, plays, sound settings and places in
  playlists wait for it. The **eye button** at the bottom left of the sidebar (right of the music folder and song
  count, lit while the page shows) opens **Hidden songs**: each with when it was hidden and **Unhide**, and **Unhide
  all**; a song brought back returns to its places in playlists. Undo works both ways. A hidden song whose file is
  gone is forgotten after the same time as what's kept about other songs that left.
- **Volume is evened out between songs.** Each song's loudness is measured once (ITU-R BS.1770 / EBU R128, the
  method streaming services use), on a low-priority background thread, songs about to play first; files with
  ReplayGain tags (from foobar2000, MusicBrainz Picard...) don't need measuring. Playback then brings every song to
  -14 LUFS (at most +12 dB louder or 15 dB quieter), a measurement arriving mid-song fades in, and a limiter keeps a
  boosted song from clipping. Files are never changed; converted videos are measured while
  they're made and get ReplayGain tags, so other players can even them out too. Settings › Playback turns it off.
- **Skip silence between songs** (Settings › Playback, off unless you turn it on). A song ends where its sound ends and
  the next one starts where its sound starts (quieter than -60 dB counts as silence, or the level you type under the
  option, -90 to -20; its speaker button plays a soft chord peaking at that level at your volume, so you can hear where silence
  begins for you; silences shorter than half a second stay, and a little is kept on both sides so no fade or echo is
  cut), with no gap: the next song is opened while
  the current one plays and the sound goes straight on into it in the same audio output (when its sample rate differs,
  there's a very short pause). Only a song's two ends are decoded to find the silence, a few milliseconds per song on a
  background thread. A song with a hidden track after a long silence plays to its end; jumping into the cut silence
  with the position bar plays it after all. Files are never changed. The level is how quiet a sound is at full volume:
  with the volume turned down in Ambertune or Windows, quiet fade-ins and fade-outs you couldn't hear anyway are
  skipped too (never anything louder than -15 dB in the file); a volume change counts within 2 seconds.
- **Names can be copied.** Ctrl+C copies the selected songs ("Artist - Title", one per line) in every song list,
  the queue and playlists; right-click › **Copy** copies titles, artists or albums; album, artist and playlist
  names on their pages (and a job's title or error on the import pages) can be selected with the mouse.
- **Unused cover pictures are cleaned up.** Ambertune keeps a working copy of each song's cover (read from the
  file, for fast display) only while the song is in the library: when the song leaves the music folder, the copy
  is deleted right away. If it comes back, the cover is read from its file again. An album's or artist's own
  picture exists only in Ambertune, so after its album or artist leaves it is kept for 30 days (adjustable in
  Settings, or deleted right away) in case it comes back, then deleted. Settings shows how much space covers take
  and has a "Delete unused now" button. The cleanup only runs after a complete scan of the music folder, so an
  unplugged drive never counts as "songs gone", and covers stored inside song files are never affected.
- **Pictures from anywhere, and back out.** Drop a picture file from Explorer, picture data from an image editor,
  or a picture dragged out of a web browser. You can also choose a file, or paste a copied picture. **Save cover**
  saves a cover exactly as stored, as a file or onto the clipboard (as a bitmap and as PNG).
- **Video to MP3 works offline, with nothing to install.** Windows' own Media Foundation decoders and MP3 encoder
  convert MP4, M4V, MOV and WMV (and most AVI and MKV files) at about 200 times real speed. Surround sound is mixed
  down to stereo, other sample rates are converted, and the MP3 gets the video's own title, artist and cover, or
  else what its file name says ("Artist - Title.mp4"). When FFmpeg is installed (on the PATH, or downloaded from the
  page), it's used instead: it reads nearly every format and its LAME encoder is the reference MP3 encoder.
- **New songs never appear half-written.** Converting happens in a scratch folder; the finished MP3
  is copied into the music folder under a temporary name the library ignores, then renamed, then added to the
  library right away. Names never overwrite anything ("Song (2).mp3"). A crash leaves nothing behind: the scratch
  folder is emptied at the next start, and helper programs run in a Windows job object, so they end with Ambertune.
- **Failures stay contained and are explained.** Each conversion is a job in the page's list, running in the
  background one after another; the sidebar shows how many are in progress, and a toast reports results while
  you're on another page. A missing file, a video without sound or one Windows can't read each get their own
  message (with a pointer to FFmpeg where it would help), and **Try again** where it can help. Cancel stops the
  conversion immediately and leaves no files behind.
- **Dark, light, or the same as Windows.** Settings › Appearance. Every colour comes from a theme dictionary
  (`Themes/Dark.xaml` or `Themes/Light.xaml`, the same keys in both) that is swapped while Ambertune runs, so choosing
  a theme shows it at once; Cancel goes back. Title bars follow the theme. **Same as Windows** follows the app mode
  chosen in Windows Settings › Personalization › Colors, also when it changes while Ambertune is open. The light
  theme's gold is darker than the dark theme's, so text on white stays readable (WCAG AA contrast).
- **Song menus have four groups.** Playing (Play, Play next, Add to queue ▸, Add to playlist ▸) │ the song (Set
  cover ▸, Save cover ▸, Copy ▸, Like, Edit info…, and Remove from playlist / queue where it applies) │ Go to artist,
  Go to album │ Show in File Explorer, Hide song. It's the same menu in song lists, playlists, the queue and the player bar
  (built in one place, `SongMenu.AddSongGroups`); album, artist and playlist menus keep the same order.
- **Audio fingerprints.** Each song's audio fingerprint (a SHA-256 of the audio data only, so tag and cover edits
  don't change it) is worked out once, in the background in Windows' background mode (lowest CPU and disk priority),
  and stored; a file that changes gets a new one. They find songs that were moved or renamed, identical copies in Find
  duplicates, and which songs the phone already has when the two send to each other (see
  [docs/phone-transfer.md](phone-transfer.md)). Playlists and the library have ids that are the same on every device.
- **Pairs with the phone app.** Settings › Your phone › **Pair a phone…** shows a QR code for Ambertune on an
  Android phone to scan (or an address and code to type), and lists the paired phones, each with Remove. They talk
  over the home Wi-Fi only, encrypted (TLS with this PC's own certificate, which the phone checks against the QR code's
  fingerprint; a typed code is checked by both sides instead), one-time codes that work for 10 minutes, and a secret
  token per phone (only its SHA-256 is kept here). Ambertune listens for phones (port 47321, and 47322 for phones
  looking for this PC on the Wi-Fi) only while a code is shown or phones are paired; the first time, Windows may ask
  whether Ambertune may use networks (allow private networks). **Sending** is started on the phone (Send to PC, Get
  from PC): only the songs the other side doesn't have travel (by their place in the music folder, or the same audio
  elsewhere), into the music folder at the same places, then the library file, restored there with the options chosen
  on the phone (songs, playlists, liked songs, albums' likes and pictures, other pictures, play history merged, songs'
  own sound; "only add" or "make it the same", which keeps the library as it was in Backups first). A window here shows
  how it's going, with Cancel; a send that's cut off picks up where it got to (songs that came wait in
  `pairing\incoming` until it's done).
- **Works with Windows' media controls.** Ambertune registers with Windows (the same as Spotify or a browser), so
  the keyboard's media keys work while it's in the background, and the volume pop-up and the lock screen show the
  song, its cover, play/pause, previous and next (Windows 11 also shows the position, shuffle and repeat). Hovering
  Ambertune in the taskbar shows previous / play-pause / next buttons. (This needs Windows 10 version 2004 or later.)
- **Picks up where you left off.** The queue (in play order, with shuffle's original order), the current song and
  the spot in it are saved in `playback.json` a moment after they change, when you pause, and when Ambertune closes.
  At the next start they come back, paused; the song's file isn't opened until you press Play, so covers and song
  info can still be written to it. Songs that are gone since are left out. Settings › Playback turns it off.
- **Sleep timer.** The moon button in the player bar: pause in 15, 30, 45 minutes, 1 hour, 1½ or 2 hours, at the
  end of the song playing now, or **Set a time…**: after the hours and minutes you type (up to 23 h 59 min), or at a
  time of day ("23:30", "7:05", "11:30 pm"; tomorrow if that time has passed today). The window says when the music
  will pause and remembers what you typed until Ambertune closes. The time left shows next to the button (its tooltip
  says the clock time too). The last 10 seconds fade out with the time left, and the music pauses the moment the
  time left reaches zero (both follow the clock, so a busy computer can't make it late). The volume setting doesn't
  change, so Play continues at the usual volume; changing the volume or pausing during the fade doesn't stop it.
- **Play counts and history, on the Stats page only.** A song counts as played once you've really listened to half of
  it, or 4 minutes of a long one (paused time and jumping ahead don't count; a song played again, by repeat or by
  Previous to restart it, counts again). Each play is stored with when it started and how long it was listened to,
  by file path like likes (plays wait while a file is away and follow the file when it's renamed or moved). The counts are
  shown nowhere else: the **Stats** tab has the most played songs (with plays, when last played and the rank; the #
  column fits hundreds and the Plays column thousands), artists
  (featured guests count for the main artist) and albums, and the listening history, newest first, for the last 7
  days, the last 30 days, this year or all time. A click on a column header (Title, Artist, Album, Plays, Last
  played; in the history Title, Artist, Album, Played) sorts by it: names A to Z first, numbers and dates biggest /
  newest first; a click again turns the order around, a third click on a name column goes back to the list's own
  order (most plays first; newest first in the history). The order stays while Ambertune runs. Play / Shuffle play
  the list's songs in the order shown, a click on an artist or album opens it, song rows have the usual menu, and
  **Clear history** (after asking) forgets every play. The search box at the top right finds songs, artists or albums
  in the list shown. The playing song's time listened goes up live (its row and the total), while the order is worked
  out again when a play counts or the song ends.
- **Genres and Years pages.** They work like the Artists page: a list on the left, the albums and songs of the one
  selected on the right, with Play / Shuffle, a search box, and a menu on each entry (play, queue, add to a playlist,
  edit the info of all its songs). Genres are joined however they're spelled ("Hip-Hop", "hip hop" and "Hip Hop" are
  one genre, named the way most songs spell it); songs without one are under **No genre**, at the end. An album shows
  under the genre of most of its songs, while every song is listed under its own. The Years page lists decades, newest
  first, each followed by its years (a decade holds all its years' songs); **No year** comes last. A genre, decade or
  year shows its first album's cover until it gets one of its own: drop a picture on it (in the list or on its page's
  cover), or use **Set genre cover ▸** / **Set decade cover ▸** / **Set year cover ▸** (right-click it, or the picture
  button on its page). Like an album's own cover, it lives in Ambertune only, the songs keep theirs, it follows when
  you change the genre or year of all its songs at once, and it's kept while the genre or year is in the library.
- **Find duplicates (TOOLS).** Finds songs that are in the music folder more than once: **identical copies** (exactly
  the same sound by audio fingerprint, only the tags or file name differ) and **likely copies** (the same title and
  main artist, lengths within 3 seconds; "(Official Video)", "[Lyrics]" and the like don't count, "(Live)" or
  "(Remix)" do). Each group shows its copies with format, estimated bitrate, length, size, song info, likes and
  playlists, and suggests one to keep: lossless first, then the better sound (copies that sound the same, or whose
  bitrates are within 15%, count as equal, so a cover or long tags can't decide), then more song info, liked, in more
  playlists, added first. Tick one or more copies; **Keep selected** (after asking) moves the rest to the Windows Recycle Bin, so
  nothing is lost for good (on a drive without one, Windows asks first), and moves their likes, playlist places and plays to a kept copy (the suggested one if it's kept); the song in the player
  isn't removed. **Remove every identical extra copy** does that for all identical groups at once. **Keep all** hides a
  group of different songs that only look alike; it isn't offered again while its files stay the same (**Show the N
  groups you kept** brings them back). The page searches again when it's opened after the library changed; songs still
  being fingerprinted are counted, and **Search again** includes them later.
- **Mini player.** A small window that stays on top: the song, like, previous / play-pause / next, the volume and the
  position. The button next to the queue button (or Ctrl+M) switches to it, its ⤢ button (or a double-click on
  the cover) switches back, and it remembers where you put it. Minimizing Ambertune goes to the taskbar as usual. Closing it (Alt+F4, the taskbar) closes Ambertune. Its volume button (next to the position
  bar) opens the volume above it, outside the window, with mute and the percentage; scrolling over the button changes
  the volume too. Right-click the mini player (or its button in the player bar) to hide the cover, the artist, the like
  button, the volume button or the position bar: it gets smaller (from 400×98 down to 298×52 with all of them hidden;
  without the position bar, the volume button moves next to the other buttons), and to make its background 25%, 50% or
  75% see-through (the song and the buttons stay solid). These choices are remembered.
- **The seek and volume bars fill to the very end.** The filled part is the value's share of the whole bar.
- **Cut-off text shows on hover.** A cell in any list (song lists, Stats, the queue, playlists) that's too narrow
  for its text ends in "…"; hovering it shows the whole text. Text that fits shows no tooltip.
- **Accessible.** Buttons have screen-reader names, and the UI Automation tree is refreshed when pages
  switch or lists re-filter (WPF caches it and would otherwise expose stale items).

### Data locations

Everything Ambertune stores lives in `%LOCALAPPDATA%\Ambertune`. Your music files are only changed when you set a song's
cover, edit song info (and rename files with **Save and rename**) or remove copies in Find duplicates (they go to the
Recycle Bin); converting videos and dropping files on Ambertune only add new files to the music folder.

**Profiles.** Each profile has a folder of its own, `Profiles\<id>\`, named by an id that never changes (so renaming a
profile moves nothing). Only one Ambertune runs at a time: starting it again brings the open one to the front, as the full window (also from the mini
player or minimized). The profiles window shows at the very first start (to make your profile), and when the profile that was going to open can't be (its library is damaged, say): then it says why, and
you can open another profile or delete that one. Closing it closes Ambertune. **Switch profile** (click your profile at
the bottom left of the sidebar) closes the profile and shows the profiles window, in the same Ambertune. Two profiles may use the same music
folder (or one inside the other's): Ambertune warns first, since editing song info, covers, renaming files and
removing duplicates change the files for both, while likes, playlists and settings stay each profile's own.

In each profile's folder:

| File | Contents |
| --- | --- |
| `profile.json` | the profile's name, colour and picture, when it was made and last opened |
| `picture-*.jpg` | the profile's picture (the middle square of the one chosen, 256×256; `.png` when it's see-through), when it has one |
| `settings.json` | music folder, volume, shuffle/repeat, theme, picking up where you left off, skipping silence between songs, global shortcuts, what the mini player shows and how see-through it is, how long album and artist pictures are kept after they leave, MP3 quality and the folder for new songs, when and where the last backup was saved |
| `playback.json` | the queue, the current song and the spot in it, for picking up where you left off |
| `library.db` | SQLite: track cache (with each song's loudness and audio fingerprint), playlists (with their likes, own covers and ids), liked songs and albums, play counts (each play: file, when, how long), duplicate groups you chose to keep, album, genre and year covers and artist pictures, covers and song info waiting for a file that was in use, songs and albums that left the library (to forget what's kept about them later), hidden songs (and when each was hidden), the library's id (upgraded automatically; schema 20) |
| `covers\` | cover images (from tags, and pictures you set) |
| `Backups\` | the library as it was before a restore replaced parts of it (`Before restore <date> <time>.ambertune`, the newest five) |

Shared by all profiles, in the data folder itself:

| File | Contents |
| --- | --- |
| `profiles.json` | which profile was opened last (it opens at the next start) |
| `app.json` | where the main window and the mini player were |
| `tools\` | FFmpeg, when you downloaded it from Video to MP3 (delete the folder to remove it) |
| `work\` | scratch space for conversions in progress (emptied at startup) |
| `ambertune.log` | warnings and errors |
| `pairing\` | this PC's id and certificate for paired phones (`pc.json`), the paired phones (`phones.json`: each one's name, when it paired and was last seen, and only a hash of its token), and songs from a phone's send that isn't done yet (`incoming\`) |

Set the `AMBERTUNE_DATA_DIR` environment variable to use a different data folder (handy for testing: an Ambertune with
another data folder runs next to yours). Start Ambertune with `--profile NAME` (or set `AMBERTUNE_PROFILE`) to open
that profile; it's made when there's none by that name. Start it with `--choose-profile` to see the profiles window
first.

## Libraries

| Library | Used for | Why |
| --- | --- | --- |
| [NAudio 3](https://github.com/naudio/NAudio) | Decoding and playback | Mature, MIT-licensed. Uses Windows Media Foundation, so MP3, M4A/AAC, FLAC, WMA, WAV and AIFF play with no extra codecs |
| [TagLib#](https://github.com/mono/taglib-sharp) | Reading and writing tags and cover art | The standard .NET tag library: ID3v1/v2, MP4, FLAC/Vorbis, ASF and RIFF, including embedded pictures |
| [Microsoft.Data.Sqlite](https://learn.microsoft.com/dotnet/standard/data/sqlite/) | Library cache and playlists | Small, fast, a single file, no server |
| [CommunityToolkit.Mvvm](https://learn.microsoft.com/dotnet/communitytoolkit/mvvm/) | MVVM plumbing | Source generators for observable properties and commands |
| Microsoft.Extensions.DependencyInjection | Wiring services | Standard DI container; keeps view models testable |
| [VirtualizingWrapPanel](https://github.com/sbaeumlisberger/VirtualizingWrapPanel) | Album cover grid | WPF has no virtualizing wrap panel; this MIT library keeps grids of hundreds of albums fast |
| [QRCoder](https://github.com/codebude/QRCoder) | The pairing QR code | Small, MIT-licensed, no other dependencies |
| xUnit | Tests | |

Helper program (not bundled; found on the PC or downloaded when you ask):

| Program | Used for | Needed? |
| --- | --- | --- |
| [FFmpeg](https://ffmpeg.org) (gyan.dev builds) | Converting formats Windows can't read (WebM, FLV, Opus...) | Optional |

Online services (no key or account; nothing about you or your library is sent):

| Service | Used for | Terms |
| --- | --- | --- |
| [GitHub releases](https://github.com/BagOfMayo/Ambertune/releases) | The update check (once a day; Settings › Updates turns it off) and the setup it downloads; Report a problem and Send feedback open this repository's pages in the browser | Public pages and API, no account |
| [gyan.dev](https://www.gyan.dev/ffmpeg/builds/) | FFmpeg for Video to MP3, only when you ask for it (checked against its SHA-256) | FFmpeg's own licence; it isn't bundled with Ambertune |
| [MusicBrainz](https://musicbrainz.org/doc/MusicBrainz_API) | **Find online**: song and album info: titles, artists, track numbers, years, genres | At most one request a second, naming Ambertune in the User-Agent. The core data is CC0 (public domain); genres come from tags, which are CC BY-NC-SA 3.0: fine for a free app, with credit (shown in the Find online window) |
| [Cover Art Archive](https://coverartarchive.org) | **Find online**: album front covers | The pictures belong to their owners; fetched one album at a time, for your own library |

## Keyboard and mouse

| Action | Shortcut |
| --- | --- |
| Choose a profile, or make one | In the profiles window: click a tile (or move with the arrow keys and press Enter); **New profile** for another one |
| Rename a profile, give it a picture, delete it | In the profiles window: right-click its tile, or its ⋯ button (or the menu key): **Change picture ▸ Choose image…** or **Paste image** (a picture copied from a web page, say), or **Remove picture**; F2 renames and Delete deletes the selected tile |
| Switch profile, rename yours or change its picture | Click your profile at the bottom left of the sidebar (or right-click it): **Change picture ▸ Choose image…**, **Paste image** or **Remove picture** |
| Play a song | Double-click it, or select it and press Enter |
| Select several songs | Ctrl+click songs (with others in between), Shift+click a range (another Shift+click stretches it), Ctrl+A for all; works in song lists, the queue and playlists |
| Deselect a song | Click it again (when it's the only one selected) |
| Sort a song list by title or by artist | Click the **Title** or the **Artist** header over the title column (again: the other way round) |
| Sort a playlist | Click a column header above its songs (Title, Artist, Album, Time): A to Z, then Z to A, then back to your order; **Back to your order** under its name. Dragging to reorder works in your order only |
| Add songs to the queue by dragging | Drag them onto the queue panel: on Next up where the line shows (below the last song: the end) |
| Scroll while dragging to reorder | Hold the song near the list's top or bottom edge, or past it: the further out, the faster |
| See the queue without leaving the page | The queue button in the player bar (right of the position bar): the queue panel slides in from the right; the button again, Esc or a click beside it closes it |
| Song menu (Play, Play next, Add to queue ▸, Add to playlist ▸ │ Set cover ▸, Save cover ▸, Copy ▸, Like / Remove from Liked, Edit info…, Remove from playlist / queue │ Go to artist, Go to album │ Show in File Explorer, Hide song) | Right-click a song (select several first to act on all of them), or the playing song's title in the player bar |
| Like a song | Click the ♡ on its row (it shows on hover; filled once liked), the ♡ in the player bar, or right-click › **Like** |
| Like an album | The ♡ on the album's page, or right-click its tile › **Like album** |
| Like a playlist | The ♡ on the playlist's page, or right-click it in the sidebar › **Like playlist** |
| See what you liked | **Liked** in the sidebar (below Albums): liked playlists and albums on top, liked songs below; click a heart there to unlike |
| Copy songs as text | Ctrl+C ("Artist - Title" per line), or right-click › Copy ▸ Titles / Artists / Albums |
| Album menu (Open │ Play, Play next, Add to queue ▸, Add to playlist ▸ │ Set album cover ▸, Set cover for all songs ▸, Save cover ▸, Copy album name, Like album, Edit info of all songs…) | Right-click an album tile, or the picture button on the album page |
| Back from an album to the album grid | Click **Albums** in the sidebar again (or the ← button) |
| Back from an album to the artist's page | Click the selected artist again, or **Artists** in the sidebar (or the ← button) |
| Artist menu (Play, Play next, Add to queue ▸, Add to playlist ▸ │ Set artist picture ▸, Set cover for all songs ▸, Save picture ▸, Copy name, Edit info of all songs…) | Right-click an artist in the Artists list, or the picture button on the artist page |
| Add to the queue at the beginning, at the end or mixed in randomly | Hover **Add to queue** in any song, album or playlist menu |
| Play an album straight from the grid | Hover its tile and click the round play button |
| Show / hide the queue | Queue in the sidebar, or the list button next to the volume |
| Reorder the queue | Drag a song (☰), or select it and press Alt+↑ / Alt+↓ |
| Remove from the queue | Hover a song and click ✕, or select songs and press Delete |
| Play a queued song now | Double-click it (or Enter) |
| New playlist | **+** next to PLAYLISTS in the sidebar, or **Add to playlist ▸ New playlist…** in a song/album menu |
| Open a playlist | Click it in the sidebar, or its tile on the Playlists page |
| See all playlists | Click **PLAYLISTS** in the sidebar (search, open, play or right-click a tile) |
| Playlist menu (Play, Shuffle, Play next, Add to queue ▸ │ Set playlist cover ▸, Save cover ▸, Like playlist │ Rename…, Delete…) | Right-click a playlist in the sidebar, or its tile on the Playlists or Liked page |
| Rename / delete a playlist | F2 / Delete on the selected sidebar playlist, or the ✎ / 🗑 buttons on its page |
| Put playlists in your own order | Drag a playlist up or down the sidebar list (an accent line shows where it lands), or Alt+↑ / Alt+↓ on the selected one; the Playlists page and backups keep the order. Until you do, they're sorted by name (new ones take their place by name); afterwards a new playlist goes to the end, and **Sort playlists A–Z** (right-click **PLAYLISTS** in the sidebar) puts them back in name order |
| Use playlists in other players | **Export as .m3u file…** in a playlist's right-click menu (sidebar or Playlists page) or the export button on its page: an extended M3U in UTF-8, with paths relative to the file when the songs are in its folder or below |
| Bring in playlists from other players | **Import .m3u** on the Playlists page, **Import playlists from .m3u files…** (right-click **PLAYLISTS**), or drop .m3u / .m3u8 files on the window. Each becomes a new playlist ("Name (2)" if the name is taken). Songs are found by path, else by file name, else by "Artist - Title" (a playlist from another PC); files elsewhere on this PC join the library first, like dropped files. Web addresses are skipped |
| Equalizer | The equalizer button in the player bar (lit while it's on) slides up the equalizer panel at the bottom right (left of the queue panel when that's open): 10 bands from 32 Hz to 16 kHz, −12 to +12 dB, 15 presets, Reset to flat; changes are heard at once, Save keeps them; Cancel, ✕, Esc or the equalizer button again put back what was there. A boost lowers the whole sound by half of it first, and the limiter catches the rest, so it doesn't clip. Part of your profile's settings (backups don't have them) |
| Mono | In the equalizer panel, next to "Equalizer on": both ears hear everything, for songs with instruments only on the left or the right (old stereo recordings). Works with the equalizer on or off; untick it to get the stereo back |
| A song's own sound settings | In the equalizer panel, "Save for every song / Save only for this song". A song with its own settings (equalizer, preset and mono) gets a yellow equalizer mark right of its heart, in song lists, playlist and queue rows and the player bar; the player switches to them while it plays and back afterwards. Click the mark to change them (heard at once when it's the song playing) or "Remove this song's own settings". Kept in Ambertune (not in the file), they follow a rename, move to the copy kept in Find duplicates, and come back from a backup (Restore › **Songs' own sound settings**) |
| Reorder a playlist | Drag a song (☰), or select it and press Alt+↑ / Alt+↓ |
| Add songs to a playlist by dragging | Drag them (from any song list, the queue or a playlist) onto the playlist in the sidebar, its tile, or its open page; onto **+** for a new playlist |
| Add music files or folders to the library | Drag them from File Explorer onto Ambertune (onto a playlist: they go into it too) |
| Remove from a playlist | Hover a song and click ✕, or select songs and press Delete |
| Play a playlist from a song | Double-click it (or Enter) |
| Set a song's cover | Drop a picture on the song (on several selected songs: all of them), or **Set cover ▸ Choose image… / Paste image** |
| Set an album's own cover (its songs keep theirs) | Drop a picture on the album tile or the album page's cover, or **Set album cover ▸** |
| Set an artist's own picture | Drop a picture on the artist in the list or on their page, or **Set artist picture ▸** |
| Set a playlist's own cover (its songs keep theirs) | Drop a picture on the playlist page's cover (or the playlist in the sidebar, or its tile on the Playlists page), or the picture button on its page › **Set playlist cover ▸** |
| Set a genre's, decade's or year's own cover (its songs keep theirs) | Drop a picture on it in the Genres / Years list or on its page's cover, or right-click it (or the picture button on its page) › **Set genre / decade / year cover ▸** |
| Put one cover into every song of an album or artist | **Set cover for all songs ▸** in the album or artist menu |
| Set the playing song's cover | Drop a picture on the cover in the player bar |
| Save a cover as a file, or copy it | **Save cover ▸ Save as file… / Copy to clipboard** in any song, album or artist menu |
| Edit song info (one song, or all selected songs) | **F2**, or right-click › **Edit info…**; **Save and rename file** also renames it after its info ("Artist - Title" unless set otherwise) |
| How Save and rename names files | ⚙ Settings › Renaming song files: a pattern like `{track}. {title}` (**Default** goes back to `{artist} - {title}`) |
| Fill in song info from the internet | **F2** (or Edit info…) › **Find online…**: pick the right release (the best first), untick fields to keep, **Use this**, then **Save**; for a whole album, select its songs first (or **Edit info of all songs…** on the album) |
| See the playing song's lyrics | The microphone button in the player bar, or Ctrl+L (again to go back); click a time-stamped line to go there |
| Add or edit a song's lyrics | **Edit lyrics** on the Lyrics page (or **Add lyrics** when it has none), or F2 › click **Lyrics** to fold the box out; start lines with a time like `[01:23.45]` to make them follow the song |
| Close Settings without saving | **Cancel**, Esc, or click the Ambertune window behind it |
| Close Edit song info or Find online without saving | **Cancel**, Esc, or click outside it (outside Find online: back to Edit song info) |
| Undo a change | **Undo** on its message, or Ctrl+Z (again for the change before it) |
| See every keyboard shortcut | F1, or the keyboard button next to the Settings gear (F1 again goes back) |
| Back up playlists, likes, play history and pictures | ⚙ Settings › Backup and restore › **Back up…** (tick **Also the songs** to put the song files in too; your settings and hidden songs are never in it) |
| Restore from a backup | ⚙ Settings › Backup and restore › **Restore…**: choose what to bring back, and whether to add it to what's there or replace it |
| Hide a song (its file stays) | Right-click it › **Hide song**, the last item (select several songs first to hide them all); **Undo** on the message takes it back |
| See hidden songs, bring them back | The eye button at the bottom left of the sidebar, right of the song count (again to go back): **Unhide** on a song, or **Unhide all** |
| Even out the volume between songs (on by default) | ⚙ Settings › Playback |
| Light or dark theme | ⚙ Settings › Appearance: Dark, Light or Same as Windows |
| Sleep timer | The moon button in the player bar: pause in 15 minutes to 2 hours, at the end of this song, or **Set a time…** (after hours and minutes, or at a time of day); click it again to turn it off |
| Most played songs, artists, albums; listening history | **Stats** in the sidebar (the chips pick the list, the button on the right the period, a column header sorts, the search box at the top right finds songs, artists or albums in the list shown) |
| Forget every play counted so far | **Stats › Clear history** |
| Browse by genre or by year (decades too) | **Genres** / **Years** in the sidebar; right-click one to play, queue or edit all its songs |
| Artists by name instead of most songs first | The **A–Z** chip above the Artists search box (**Most songs** goes back) |
| Artists or albums you listen to the most first | The **Most played** chip on the Artists or Albums page |
| The glow in the cover's colour | ⚙ Settings › Appearance › **Colour from the cover**: tick or untick Player bar, Mini player, Playing song (its row in lists), Song pages, Albums, Playlists, Artists |
| Empty a search box | The **X** at its right end (it shows while there's text) |
| Jump within a song from its page | Click or drag on the waveform right of its cover (a song that isn't playing starts from there) |
| See a cut-off value in full (a "…" at the end) | Hover it |
| Find songs that are in the library more than once | **Find duplicates** in the sidebar (TOOLS): tick the copies to keep, then **Keep selected** (they go to the Recycle Bin); **Keep all** if they're different songs |
| Empty the queue (also the songs played before) | **Clear queue** on the Queue page; the song playing now stays |
| Mini player | The button next to the queue button, or Ctrl+M; back with its ⤢ button or a double-click on its cover. It has no keyboard shortcuts of its own: use the global shortcuts |
| Mini player volume | Its volume button (click it, or scroll over it) |
| Global shortcuts | Work from any app, also while Ambertune is in the background, minimized or in the mini player: Ctrl+Alt+P play/pause, Ctrl+Alt+→ / ← next / previous, Ctrl+Alt+↑ / ↓ volume, plus Like (off by default). Change or turn them off in ⚙ Settings › Global shortcuts (click a box, press the keys; Delete = off). Keys another program already uses are pointed out; the Shortcuts page (F1) lists them as set |
| Hide parts of the mini player, or make it see-through | Right-click the mini player, or the mini player button in the player bar › **Show cover / artist / like button / volume button / position bar**, **Background transparency ▸** |
| Find an album or song of an artist | The search box on the artist's page (Esc clears it) |
| Pick up where you left off (on by default) | ⚙ Settings › Playback |
| Skip the silence at the end and start of songs, no gap between them | ⚙ Settings › Playback › **Skip silence between songs**; type how quiet counts as silence in its dB box, the speaker next to it plays that level |
| Convert videos to MP3 | **Video to MP3** in the sidebar (TOOLS): drop video files on the page, or **Choose videos…** |
| Stop, retry, play, edit or find a new song | The buttons on its row in the page's list (✕, ↻, ▶, ✎, folder) |
| MP3 quality, folder for new songs | The chips and **Change…** on the Video to MP3 page (inside the music folder) |
| Edit the info of a whole album or artist | **Edit info of all songs…** in the album or artist menu, or the ✎ button on the album page |
| Clean up unused pictures | ⚙ Settings (next to the Ambertune logo) › Album and artist pictures (keep for N days / delete right away / Delete unused now) |
| Open the playing song's own page / its artist | Click its title / artist name in the player bar. On the song's page: Play, the heart, cover, edit and ⋯ buttons; its album's tile (opens the album scrolled to the song); More like it (every album the artist is on, whole, the most played first, in a row that scrolls sideways); More songs by ARTIST (Show all opens the artist's page); Back returns |
| Open a song's album | Right-click the song › **Go to album** (it opens scrolled to the song), or the album's name or tile on the song's page |
| Play / pause | Space, or the media Play/Pause key (also while Ambertune is in the background), or the taskbar thumbnail's buttons |
| Next / previous | Ctrl+→ / Ctrl+←, or the media keys (previous on the queue's first song goes to its last) |
| Search | Ctrl+F |
| Volume | Drag the slider, or use the mouse wheel over it |
| Seek | Click or drag anywhere on the progress bar |

## License

Ambertune (the PC app and the phone app) is licensed under the [Apache License 2.0](../LICENSE). Anyone may use it, and
use, change and share its code, also in their own apps, as long as they keep the [NOTICE](../NOTICE) file (Ambertune's
name, BagOfMayo and a link to this repository) and show it in their product, and say which files they changed.

The "Ambertune" name and logo are not covered by the License: they mark the original app, so please don't use them for
your own product.
