# Pairing and sending between the PC and the phone

Ambertune on the PC and Ambertune on an Android phone pair once, then send their libraries to each other over the
home Wi-Fi: no cloud, no account. A send copies the songs the other side doesn't have, and then the library itself
(playlists, likes, pictures, plays, songs' own sound settings) in the same file a backup uses (see
[library-format.md](library-format.md)).

## What travels

**The song files**, into the other side's music folder, at the same place relative to the music folder (for example
`Neon Harbor/Night Signals/01 - Harbor Lights.mp3`). Song info (title, artist, album, album artist, track and disc
number, year, genre, lyrics, star rating) and song covers are inside the files, because Ambertune always writes them
there, so they travel with the files.

**Ambertune's own data**, from the sending side's library, as chosen on the phone:

| What | On the PC | Keyed by |
|---|---|---|
| When each song was added | `tracks.date_added` | song |
| Liked songs | `liked_songs` (path, liked_utc) | song |
| Liked albums | `liked_albums` (group_key, liked_utc) | album key |
| Playlists, their songs, order, likes, covers and smart rules | `playlists`, `playlist_entries` | playlist uid |
| Album, artist, genre and year pictures | `artwork` (kind, group_key, cover_id) and the pictures in `covers` | group key |
| Plays and short listening | `plays`, `short_listening` | song |
| Songs' own sound settings | `song_sound` | song |

**Not sent**, because it only makes sense on the device that has it: file sizes and dates, loudness measurements,
writes still waiting for a file that was in use, cover cleanup state, the settings, and anything about hidden songs.

## How the two sides recognise a song

The PC points at files by absolute path (`C:\Music\...`) and the phone by its own addresses, so a song travels as:

1. **Its path relative to the music folder**, with `/` separators.
2. **Its audio fingerprint**: a SHA-256 of the audio data only, leaving out the tags, so the same recording in the same
   encoding matches whatever its tags say or what the file is called. The rules for each format (MP3, AAC, FLAC, WAV,
   AIFF, M4A, WMA) are in `desktop/src/Ambertune.Core/Library/AudioHash.cs` (rules version 1, stored as
   `library_info.audio_hash_version`); the phone computes them the same way (`android/.../library/AudioHash.kt`,
   checked against the PC's results). Each side works its fingerprints out once, in the background at low priority, and
   again when a file changes; tag and cover edits leave them as they are.

Albums are keyed by name: the normalized album artist (or artist), U+001F, then the normalized album title (see
`LibraryIndex`); artists by their normalized name. Both apps group albums by the same rules (checked against the PC's
results), and the songs keep their folders, so both sides get the same keys.

`playlists.uid` (made when a playlist is created, never changed) is a playlist's id on every device, so sending again
updates a playlist instead of adding a copy; `library_info.library_id` names the library a file came from.

## Pairing

The PC and the phone pair first (Settings › Your phone on the PC, Settings › Your PC on the phone). The rules are in
`desktop/src/Ambertune.Core/Pairing/PairingProtocol.cs` (and the phone's `pairing/PairingProtocol.kt`, checked against
the PC's results):

- The PC shows a QR code: `ambertune:pair?v=1&a=ADDRESSES&p=PORT&c=CODE&f=FINGERPRINT&n=NAME`. The code is 16 letters
  and digits (80 bits; no I, O, 0 or 1), works once, for 10 minutes, and stops after 5 wrong tries. The fingerprint is
  the SHA-256 of the PC's certificate (ECDSA P-256, self-signed, made once per PC).
- The phone connects with TLS (port 47321, or another free one) and checks the certificate against the fingerprint.
  Typed by hand (address and code, no fingerprint), both sides prove they know the code for the certificate the phone
  saw (HMAC-SHA256 with the code as key), so someone in between with another certificate can't pair.
- Pairing gives the phone a secret token; the PC keeps only its SHA-256. Later connections: the phone checks the PC's
  certificate and sends its id and token (`hello`); `forget` unpairs from the phone.
- Each connection is one line of JSON each way. A phone that can't reach the PC's last address asks the Wi-Fi (UDP
  broadcast to port 47322, `AMBERTUNE-FIND 1 <pc id>`); only that PC answers, with its port.
- The PC listens only while a code is shown or phones are paired. On Android 17 the phone asks for "nearby devices"
  (local network access) before it connects.

## Sending

A send is a restore of the other side's library, straight from it. The phone always starts it, on the same TLS
connection as pairing: `send` (phone → PC) or `get` (PC → phone), with the phone's id, token and the options. The rules
are in `Ambertune.Core/Pairing/PhoneTransfer.cs` and `PairingServer.Transfer.cs` (the phone's `pairing/Transfer.kt`).

- **Options** (chosen on the phone each time, kept for next time): songs, playlists, liked songs, albums (liked albums
  and album pictures), pictures (artist, genre, year), plays (merged: a play at the same time on both counts once),
  songs' own sound; and **only add** or **make it the same** (restore's "replace": what isn't on the sending side goes,
  so a like or a playlist taken away there goes here too; the library as it was is backed up first). Song files are
  never deleted. Parts left out stay as they are on the receiving side, also when making it the same
  (`RestoreOptions.Albums`, `LikedSongs`, `OtherPictures`).
- **Messages**: a line of JSON (a header), sometimes followed by exactly `size` bytes. Send: phone `send` → PC
  `ready` + its song list → phone `plan` (files, bytes), `file` (path, size, offset) + bytes for each, `library` + the
  library file (the usual `.ambertune`, without songs) → PC `working` every 3 s while it restores, then `done` with
  the restore result. Get: phone `get` + its song list → PC `plan`, the `file`s, `library`, `end`; the phone puts the
  songs into its music folder and restores the library file.
- **A song list** is `{"hashVersion", "songs": [{"path", "hash", "size"}], "partial": [{"path", "have"}]}`. Only songs
  the other side hasn't go: not at the same place (case doesn't matter), nor the same audio fingerprint elsewhere
  (when both make fingerprints by the same rules). Hidden songs count as had on the receiving side and aren't sent.
- **Resume**: songs that come wait in a staging folder on the receiving side (the PC's `pairing\incoming\<phone>`,
  the phone's `files/incoming/<pc>`) until the send is done; "partial" tells the sender how much of each is there, and
  it goes on from there. Stopping (on either side) or a lost connection keeps them.
- **Errors**: `unknown` (the PC doesn't know the phone), `busy` (one send at a time), `no-folder`, `no-library`,
  `cancelled` (stopped on the PC), `library`/`failed`. The other side may stay quiet for 60 s at most, except while it
  restores.
