# The Ambertune library file (`.ambertune`), version 1

**In use** for backups (Settings › Backup and restore), on the PC and in the Android app, and as the library part of a
send between them (see `phone-transfer.md`). The code is in `desktop/src/Ambertune.Core/Backup/`: `LibraryPackage.cs`
(the format), `LibraryBackup.cs` (writing it) and `LibraryRestore.cs` (reading it back). The Android app's is in
`android/app/src/main/java/io/github/bagofmayo/ambertune/library/`: `LibraryPackage.kt` (the format, reading and
writing) and `LibraryRestore.kt`, with the same restore rules. The phone writes songs, playlists (with their own
pictures, likes and order; smart playlists with their rules), likes, liked albums, album, artist, genre and year
pictures, plays and short listens, kept duplicates and songs' own sound settings (`createdBy` "Ambertune for Android
…"), and reads all of it; its backups don't hold the song files themselves.

A library file is a **zip** holding a library's own data, and optionally its song files:

| Entry | What it holds |
|---|---|
| `manifest.json` | What's inside: format, version, kind, when, counts. Small, read first to show a backup before restoring it. |
| `library.json` | The songs, playlists, likes, pictures, plays and songs' own sound settings. Never the settings (they belong to the profile), and nothing about hidden songs. |
| `pictures/<cover id>` | The pictures Ambertune keeps itself: album, artist, genre and year pictures, and playlist covers. |
| `music/<path>` | The song files, at their place in the music folder (only when "Also the songs" was ticked). |

Song files and pictures are stored as they are (no compression: they're compressed already); the JSON is compressed.
Entry names are UTF-8. A backup is written to `<name>.partial` and renamed when it's complete, so a stopped or failed
backup leaves nothing behind, and never a half-written file in place of an older backup.

## JSON conventions

- Property names are camelCase; properties that are `null` are left out.
- Times are UTC, ISO 8601 (`"2026-11-24T19:05:00Z"`).
- Enums are strings (`"Artist"`).
- Everything refers to a song by its `id` in `library.json`'s `songs` list (its index there).

## `manifest.json`

```json
{
  "format": "Ambertune library",
  "version": 1,
  "kind": "backup",
  "created": "2026-11-24T19:05:00Z",
  "createdBy": "Ambertune 1.0.0",
  "libraryId": "6f1c…",
  "audioHashVersion": 1,
  "counts": { "songs": 1204, "songFiles": 0, "songBytes": 0, "playlists": 12, "likedSongs": 340,
              "likedAlbums": 5, "pictures": 14, "plays": 1203, "keptDuplicates": 2,
              "songSounds": 3 }
}
```

- `format` must be exactly `Ambertune library`, or the file isn't one.
- `version` is the format version. A reader refuses a file with a **higher** version than it knows ("made by a newer
  version of Ambertune"); a lower one it reads as that version.
- `kind`: `backup` (a send between the PC and the phone carries the same kind of file).
- `libraryId` is the library it came from (`library_info.library_id`); `audioHashVersion` the rules its audio
  fingerprints were made by (`AudioHash.Version`). Fingerprints made by other rules aren't compared.
- `counts.songs` counts every song listed, also files the library didn't have but a playlist, like or play pointed at.
  `pictures` counts album, artist, genre and year pictures (playlist covers come with their playlists).

## `library.json`

```json
{
  "songs": [
    { "id": 0, "path": "Neon Harbor/Night Signals/01 Afterglow Avenue.mp3", "audioHash": "9c2e…",
      "title": "Afterglow Avenue", "artist": "Neon Harbor", "album": "Night Signals",
      "durationMs": 214000, "size": 5139210, "added": "2025-02-01T10:00:00Z",
      "file": "music/Neon Harbor/Night Signals/01 Afterglow Avenue.mp3" },
    { "id": 1, "path": "Old/Gone.mp3", "title": "Gone", "durationMs": 0, "size": 0, "missing": true }
  ],
  "playlists": [
    { "uid": "4d3b…", "name": "Road trip", "created": "…", "modified": "…", "liked": "…",
      "cover": "pictures/1f9a…", "songs": [0, 1] }
  ],
  "likes": [ { "song": 0, "liked": "…" } ],
  "albumLikes": [ { "key": "neon harbor\u001fnight signals", "liked": "…" } ],
  "pictures": [ { "kind": "Artist", "key": "neon harbor", "file": "pictures/77ab…" } ],
  "plays": [ { "song": 0, "played": "…", "listenedMs": 180000 } ],
  "keptDuplicates": [ { "songs": [3, 9], "kept": "…" } ],
  "songSounds": [ { "song": 0, "equalizerOn": true, "gains": [4, 3, 1, 0, -1, 0, 1, 2, 3, 3], "mono": false } ]
}
```

- **songs**: the library's songs first, then files something still points at (`missing: true`). `path` is relative to
  the music folder with `/` separators; a file outside the music folder keeps its full path. `audioHash` is the audio
  fingerprint when it was known (see `docs/phone-transfer.md`). Title, artist, album, length and size are there for
  people and future readers; restoring doesn't need them (the song info lives in the files). `added` is when the song
  joined the library. `file` is its entry in the zip, when the songs are included.
- **playlists**: `uid` is the playlist's id everywhere (`playlists.uid`); `songs` in order, each song once. With `"playlistsInOrder": true` (written since playlists can be dragged into an order) the array is in the user's order, and restored playlists keep it (after the ones already there, when adding); without it they're put in name order.
- **likes**, **albumLikes**: album keys are as in `LibraryIndex` (normalized album artist, U+001F, normalized title).
- **pictures**: `kind` is `Album`, `Artist`, `Genre` or `Year`; `key` is the group's key.
- **plays**: each counted play, with when it started and how long it was listened to.
- **keptDuplicates**: groups of copies the user chose to keep all of in Find duplicates.
- **songSounds**: songs with their own sound settings (the equalizer's "Only this song"): equalizer on or off, the 10
  band gains in dB (32 Hz to 16 kHz, −12 to +12; missing bands are 0), and mono. They're restored when chosen
  (**Songs' own sound settings** in the Restore window); when adding, a song that already has its own here keeps them.

## Restoring

1. **Finding each song on this PC**: by its `path` under this PC's music folder; else, when the fingerprint rules are
   the same, by its `audioHash` (the song was moved or renamed); else, when the songs are included and chosen, its file
   is copied into the music folder at its `path` (a different file already there makes it `Name (2)`). Songs still not
   found are **missing**: their playlist entries, likes and plays point at where the file would be, and come to life as
   soon as it's there.
2. **What's chosen** (playlists, likes, play history, pictures, songs' own sound settings, songs) is restored either:
   - **Added** to what's there (nothing is removed): a playlist in both (the same `uid`, else the same name) keeps its
     songs and gets the backup's ones it doesn't have, at the end; likes, pictures and kept duplicates that are there
     already stay as they are; a play already there (same song, same start) isn't added again.
   - **Replacing** what's there: the chosen parts become exactly as in the backup. Before that, the library as it was is
     backed up (without songs) into `Backups\Before restore <date time>.ambertune` in Ambertune's data folder; the newest
     five are kept. A playlist in both keeps its local id, so a playlist that's open stays open. What's kept about
     hidden songs here stays (see below).
3. **Always**: each song's date added becomes the earlier of the two; kept duplicate groups are added.
4. **Settings** are never in the file: they belong to the profile.
5. All database changes happen in one transaction. Copying songs can be stopped (the songs copied so far stay); once the
   last part starts it runs to the end.

**Safety.** A relative `path` or `file` that would lead outside the music folder (`..`, `.`, empty parts, characters
Windows doesn't allow, trailing dots or spaces) is ignored, as is anything that isn't a song file. Only `music/…`
entries are copied as songs, and never to a full path. Pictures over 64 MB and a `library.json` over 1 GB are refused.

## Hidden songs

A backup has nothing about hidden songs: not the songs or their files, their places in playlists, likes, plays, sound
settings or "keep all" groups (a group left with one song is dropped), not the likes and pictures of albums, artists,
genres and years that only hidden songs have, and not that any song is hidden. A song missing from a backup is never
reported as missing because it's hidden here. **Replacing** keeps what's kept about hidden songs on this PC: their
likes, plays and sound settings, those album likes and pictures, and their places in a playlist the backup has too (the
same `uid`), at its end.

## Not in the file

- **Un-likes and deleted playlists.** A file holds what *is* there, not what was taken away. "Replace" (and a send's
  "Make it the same") restores exactly what's in the file, so a like or playlist taken away on one side goes on the
  other too.
- Loudness, file sizes and dates, cover cleanup state, and writes waiting for a file in use: they only make sense on the
  PC that has them.

## Changing the format

Adding optional properties keeps the version (readers ignore what they don't know). Anything an older reader would get
wrong (a property's meaning changes, a required new part) raises `version`, and the reader keeps reading the old ones.
