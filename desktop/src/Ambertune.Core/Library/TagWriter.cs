using TagLib;
using Ambertune.Core.Covers;
using File = System.IO.File;

namespace Ambertune.Core.Library;

/// <summary>Why a file's tags could not be written.</summary>
public enum TagWriteFailure
{
    /// <summary>Another program, or Ambertune's own player, has the file open. Worth trying again later.</summary>
    InUse,

    /// <summary>The file is not there (deleted, or its drive is unplugged). Worth trying again later.</summary>
    Missing,

    /// <summary>The file is read-only, or Windows denied write access.</summary>
    ReadOnly,

    /// <summary>The file's format or contents could not be updated.</summary>
    Failed,
}

public sealed class TagWriteException(TagWriteFailure reason, string message, Exception? inner = null)
    : IOException(message, inner)
{
    public TagWriteFailure Reason { get; } = reason;
}

/// <summary>
/// Changes to a song's tags. A null field is left as it is; an empty text (or 0 for a number) removes the field.
/// </summary>
public sealed record TagChanges
{
    public string? Title { get; init; }

    public string? Artist { get; init; }

    public string? Album { get; init; }

    public string? AlbumArtist { get; init; }

    public int? TrackNumber { get; init; }

    public int? DiscNumber { get; init; }

    public int? Year { get; init; }

    /// <summary>One genre, or several apart by ";" ("Rock; Pop"): each is written as a genre of its own.</summary>
    public string? Genre { get; init; }

    /// <summary>The star rating, 1 to 5; 0 removes it.</summary>
    public int? Rating { get; init; }

    /// <summary>The lyrics (plain, or time-stamped LRC lines); empty removes them, along with ID3 SYLT time-stamped lyrics.</summary>
    public string? Lyrics { get; init; }

    /// <summary>Also rename the file after its info, by the file name pattern (after the new info is written).</summary>
    public bool RenameFile { get; init; }

    /// <summary>
    /// Rename the file to this name (without folder or extension; it stays in its folder), instead of by the pattern:
    /// undo gives a renamed file its old name back.
    /// </summary>
    public string? FileName { get; init; }

    /// <summary>At least one tag changes.</summary>
    public bool HasFieldChanges => Title is not null || Artist is not null || Album is not null || AlbumArtist is not null
                                   || TrackNumber is not null || DiscNumber is not null || Year is not null || Genre is not null
                                   || Lyrics is not null || Rating is not null;

    /// <summary>Nothing to do: no tag changes and no renaming.</summary>
    public bool IsEmpty => !HasFieldChanges && !RenameFile && FileName is null;

    /// <summary>
    /// The changes that take these back on a file whose tags were <paramref name="before"/>: every field these change
    /// gets its old value (an empty one is cleared again).
    /// </summary>
    public TagChanges Undoing(SongTags before) => new()
    {
        Title = Title is null ? null : before.Title ?? "",
        Artist = Artist is null ? null : before.Artist ?? "",
        Album = Album is null ? null : before.Album ?? "",
        AlbumArtist = AlbumArtist is null ? null : before.AlbumArtist ?? "",
        TrackNumber = TrackNumber is null ? null : before.TrackNumber,
        DiscNumber = DiscNumber is null ? null : before.DiscNumber,
        Year = Year is null ? null : before.Year,
        Genre = Genre is null ? null : before.Genre ?? "",
        Lyrics = Lyrics is null ? null : before.Lyrics ?? "",
        Rating = Rating is null ? null : before.Rating,
    };

    /// <summary>These changes with a newer set applied on top.</summary>
    public TagChanges MergedWith(TagChanges newer) => new()
    {
        Title = newer.Title ?? Title,
        Artist = newer.Artist ?? Artist,
        Album = newer.Album ?? Album,
        AlbumArtist = newer.AlbumArtist ?? AlbumArtist,
        TrackNumber = newer.TrackNumber ?? TrackNumber,
        DiscNumber = newer.DiscNumber ?? DiscNumber,
        Year = newer.Year ?? Year,
        Genre = newer.Genre ?? Genre,
        Lyrics = newer.Lyrics ?? Lyrics,
        Rating = newer.Rating ?? Rating,
        // A rename to a given name (undo) replaces a rename by the pattern still waiting, and the other way round.
        RenameFile = newer.FileName is null && (newer.RenameFile || RenameFile && FileName is null),
        FileName = newer.FileName ?? (newer.RenameFile ? null : FileName),
    };

    /// <summary>What a file's info tags look like with these changes made (for the editor).</summary>
    public SongTags ApplyTo(SongTags tags) => tags with
    {
        Title = Title is null ? tags.Title : Clean(Title),
        Artist = Artist is null ? tags.Artist : Clean(Artist),
        Album = Album is null ? tags.Album : Clean(Album),
        AlbumArtist = AlbumArtist is null ? tags.AlbumArtist : Clean(AlbumArtist),
        TrackNumber = TrackNumber ?? tags.TrackNumber,
        DiscNumber = DiscNumber ?? tags.DiscNumber,
        Year = Year ?? tags.Year,
        Genre = Genre is null ? tags.Genre : Clean(Genre),
        Lyrics = Lyrics is null ? tags.Lyrics : SongLyrics.Normalize(Lyrics),
        Rating = Rating ?? tags.Rating,
    };

    /// <summary>What the tags read from a file look like with these changes made.</summary>
    public TrackMetadata ApplyTo(TrackMetadata tags)
    {
        return tags with
        {
            Title = Title is null ? tags.Title : Clean(Title),
            Artist = Artist is null ? tags.Artist : Clean(Artist),
            Album = Album is null ? tags.Album : Clean(Album),
            AlbumArtist = AlbumArtist is null ? tags.AlbumArtist : Clean(AlbumArtist),
            TrackNumber = TrackNumber ?? tags.TrackNumber,
            DiscNumber = DiscNumber ?? tags.DiscNumber,
            Year = Year ?? tags.Year,
            Genre = Genre is null ? tags.Genre : Clean(Genre),
            Rating = Rating ?? tags.Rating,
        };
    }

    internal static string? Clean(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// Writes into an audio file's own tags: song info (title, artist, album...) and the front cover. Each change is
/// made on a temporary copy next to the file, which then replaces the original in one step, so an interrupted write
/// never leaves a damaged song. Only what is asked for changes; other tags and pictures are kept. Tag formats: ID3v2
/// for MP3, WAV, AIFF and AAC, MP4 atoms for M4A, Vorbis comments and picture blocks for FLAC, and ASF for WMA.
/// </summary>
public static class TagWriter
{
    /// <summary>Extension of the temporary copy. It is not an audio extension, so library scans ignore it.</summary>
    public const string TempExtension = ".ambertune-tmp";

    static TagWriter()
    {
        // A new ID3v2 tag is written as v2.3, which every player and Windows Explorer read. Existing tags keep their version.
        TagLib.Id3v2.Tag.DefaultVersion = 3;
        TagLib.Id3v2.Tag.ForceDefaultVersion = false;
    }

    /// <summary>Writes <paramref name="image"/> as the file's front cover. Throws <see cref="TagWriteException"/>.</summary>
    public static void WriteCover(string path, byte[] image)
    {
        ArgumentNullException.ThrowIfNull(image);
        Modify(path, pictures: true, file =>
        {
            // Replace the front cover (and untyped pictures, which players also show as the cover); keep the rest.
            var tag = Target(file, pictures: true);
            var cover = new Picture(new ByteVector(image)) { Type = PictureType.FrontCover, MimeType = ImageMimeType(image), Description = "" };
            tag.Pictures = (tag.Pictures ?? [])
                .Where(p => p.Type is not (PictureType.FrontCover or PictureType.Other))
                .Prepend(cover)
                .ToArray();
        });
    }

    /// <summary>Writes song info into the file's tags. Throws <see cref="TagWriteException"/>.</summary>
    public static void WriteTags(string path, TagChanges changes)
    {
        if (!changes.HasFieldChanges)
        {
            return;
        }

        Modify(path, pictures: false, file =>
        {
            // The combined tag keeps every tag the file has (e.g. an old ID3v1 tag) in step; the target makes sure the
            // main tag exists even in a file that had none.
            Apply(file.Tag, changes);
            Apply(Target(file, pictures: false), changes);
            if (changes.Rating is { } stars)
            {
                SongRating.Write(file, stars);
            }
        });
    }

    /// <summary>MIME type of an image, from its first bytes.</summary>
    public static string ImageMimeType(ReadOnlySpan<byte> image) => CoverStore.DetectExtension(image) switch
    {
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".webp" => "image/webp",
        _ => "image/jpeg",
    };

    private static void Apply(TagLib.Tag tag, TagChanges changes)
    {
        if (changes.Title is { } title)
        {
            tag.Title = TagChanges.Clean(title);
        }

        if (changes.Artist is { } artist)
        {
            tag.Performers = Names(artist);
        }

        if (changes.AlbumArtist is { } albumArtist)
        {
            tag.AlbumArtists = Names(albumArtist);
        }

        if (changes.Album is { } album)
        {
            tag.Album = TagChanges.Clean(album);
        }

        if (changes.TrackNumber is { } track)
        {
            tag.Track = (uint)Math.Clamp(track, 0, 9999);
        }

        if (changes.DiscNumber is { } disc)
        {
            tag.Disc = (uint)Math.Clamp(disc, 0, 999);
        }

        if (changes.Year is { } year)
        {
            tag.Year = (uint)Math.Clamp(year, 0, 9999);
        }

        if (changes.Genre is { } genre)
        {
            tag.Genres = SongGenres.Split(genre).ToArray();
        }

        if (changes.Lyrics is { } lyrics)
        {
            // What was typed replaces every kind of lyrics the file had, so it's what players show.
            tag.Lyrics = SongLyrics.Normalize(lyrics);
            switch (tag)
            {
                case TagLib.Id3v2.Tag id3:
                    id3.RemoveFrames("SYLT");
                    break;
                case TagLib.Ogg.XiphComment xiph:
                    xiph.RemoveField("UNSYNCEDLYRICS");
                    break;
            }
        }
    }

    private static string[] Names(string value) => TagChanges.Clean(value) is { } name ? [name] : [];

    private static void Modify(string path, bool pictures, Action<TagLib.File> change)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new TagWriteException(TagWriteFailure.Missing, "The file is not there.");
        }

        if (info.IsReadOnly)
        {
            throw new TagWriteException(TagWriteFailure.ReadOnly, "The file is read-only.");
        }

        EnsureReplaceable(path);
        var temp = path + TempExtension;
        try
        {
            File.Copy(path, temp, overwrite: true);
            using (var file = TagLib.File.Create(new TagLib.File.LocalFileAbstraction(temp), "taglib/" + info.Extension.TrimStart('.').ToLowerInvariant(), ReadStyle.Average))
            {
                var onDisk = file.TagTypesOnDisk;
                change(file);

                // TagLib# adds tags a file doesn't have (an ID3v1 tag on every MP3, for example); don't write those.
                var added = file.TagTypes & ~onDisk & ~TargetType(file, pictures);
                if (added != TagTypes.None)
                {
                    file.RemoveTags(added);
                }

                file.Save();
            }

            File.Replace(temp, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
        }
        catch (Exception ex)
        {
            TryDelete(temp);
            throw Classify(ex);
        }
    }

    private static TagTypes TargetType(TagLib.File file, bool pictures) => file switch
    {
        TagLib.Mpeg4.File => TagTypes.Apple,
        TagLib.Flac.File => pictures ? TagTypes.FlacMetadata : TagTypes.Xiph,
        TagLib.Asf.File => TagTypes.Asf,
        _ => TagTypes.Id3v2, // MP3, WAV, AIFF, AAC
    };

    private static TagLib.Tag Target(TagLib.File file, bool pictures) =>
        file.GetTag(TargetType(file, pictures), create: true)
        ?? throw new TagWriteException(TagWriteFailure.Failed, "This kind of file can't hold tags.");

    // Fails fast, before copying a large file, when the original can't be replaced: open in another program, or the
    // song Ambertune is playing right now.
    private static void EnsureReplaceable(string path)
    {
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Classify(ex);
        }
    }

    private static TagWriteException Classify(Exception ex) => ex switch
    {
        TagWriteException written => written,
        FileNotFoundException or DirectoryNotFoundException => new(TagWriteFailure.Missing, "The file is not there.", ex),
        UnauthorizedAccessException => new(TagWriteFailure.ReadOnly, "Windows denied write access to the file.", ex),
        IOException io when (io.HResult & 0xFFFF) is 32 or 33 => new(TagWriteFailure.InUse, "The file is in use.", ex),
        _ => new(TagWriteFailure.Failed, ex.Message, ex),
    };

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not delete the temporary file '{path}'.", ex);
        }
    }
}
