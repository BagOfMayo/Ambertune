using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

/// <summary>Metadata read from a file's tags. Null/0 means the tag is missing.</summary>
public sealed record TrackMetadata(
    string? Title,
    string? Artist,
    string? Album,
    string? AlbumArtist,
    int TrackNumber,
    int DiscNumber,
    int Year,
    string? Genre,
    TimeSpan Duration,
    byte[]? CoverData)
{
    /// <summary>The ReplayGain track gain in dB (from taggers like foobar2000 or MusicBrainz Picard), if the file has one.</summary>
    public double? ReplayGainTrackGain { get; init; }

    /// <summary>The ReplayGain track peak (1.0 = full scale), if the file has one.</summary>
    public double? ReplayGainTrackPeak { get; init; }

    /// <summary>The song's star rating, 0 (none) to 5 (see <see cref="SongRating"/>).</summary>
    public int Rating { get; init; }
}

/// <summary>A song's info tags exactly as stored in the file (no fallbacks). Null/0 means the tag is missing.</summary>
public sealed record SongTags(
    string? Title,
    string? Artist,
    string? Album,
    string? AlbumArtist,
    int TrackNumber,
    int DiscNumber,
    int Year,
    string? Genre)
{
    public static SongTags Empty { get; } = new(null, null, null, null, 0, 0, 0, null);

    /// <summary>The lyrics stored in the file ("\n" line breaks; time-stamped ones as LRC text), or null.</summary>
    public string? Lyrics { get; init; }

    /// <summary>The song's star rating, 0 (none) to 5.</summary>
    public int Rating { get; init; }

    /// <summary>What the library shows for a song (for a file whose tags can't be read).</summary>
    public static SongTags From(Track track) => new(
        track.Title,
        track.Artist == Track.UnknownArtist ? null : track.Artist,
        track.Album == Track.UnknownAlbum ? null : track.Album,
        track.AlbumArtist,
        track.TrackNumber,
        track.DiscNumber,
        track.Year,
        track.Genre)
    {
        Rating = track.Rating,
    };
}

/// <summary>Reads tags with TagLib# (ID3v1/v2, MP4, FLAC/Vorbis comments, ASF, RIFF...).</summary>
public static class TagReader
{
    /// <summary>The info tags as stored, for editing (the artist is not filled in from the album artist).</summary>
    public static SongTags ReadTags(string path)
    {
        using var file = TagLib.File.Create(path);
        var tag = file.Tag;
        return new SongTags(
            Clean(tag.Title),
            JoinNames(tag.Performers),
            Clean(tag.Album),
            JoinNames(tag.AlbumArtists),
            (int)Math.Min(tag.Track, 9999u),
            (int)Math.Min(tag.Disc, 999u),
            (int)Math.Min(tag.Year, 9999u),
            SongGenres.Join(tag.Genres))
        {
            Lyrics = LyricsReader.ReadEmbedded(file),
            Rating = SongRating.Read(file),
        };
    }

    /// <summary>
    /// Reads tags and audio properties. Throws if the file cannot be parsed. A blank artist stays blank (shown as
    /// "Unknown Artist"); it is never filled in from the album artist.
    /// </summary>
    public static TrackMetadata Read(string path)
    {
        using var file = TagLib.File.Create(path);
        var tag = file.Tag;
        var duration = file.Properties?.Duration ?? TimeSpan.Zero;
        if (file is TagLib.Mpeg.AudioFile)
        {
            duration = MeasuredMp3Length(path) ?? duration; // TagLib's length of some MP3s is a guess
        }

        return new TrackMetadata(
            Title: Clean(tag.Title),
            Artist: JoinNames(tag.Performers),
            Album: Clean(tag.Album),
            AlbumArtist: JoinNames(tag.AlbumArtists),
            TrackNumber: (int)Math.Min(tag.Track, 9999u),
            DiscNumber: (int)Math.Min(tag.Disc, 999u),
            Year: (int)Math.Min(tag.Year, 9999u),
            Genre: SongGenres.Join(tag.Genres),
            Duration: duration,
            CoverData: SelectCover(tag.Pictures))
        {
            Rating = SongRating.Read(file),
            ReplayGainTrackGain = Finite(tag.ReplayGainTrackGain),
            ReplayGainTrackPeak = Finite(tag.ReplayGainTrackPeak),
        };
    }

    // An MP3's length from its header or counted (TagLib's is a guess for many); null when TagLib's is right.
    private static TimeSpan? MeasuredMp3Length(string path)
    {
        try
        {
            return MpegLength.CheckFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Couldn't measure the length of '{path}'.", ex);
            return null;
        }
    }

    private static double? Finite(double value) => double.IsNaN(value) || double.IsInfinity(value) ? null : value;

    private static byte[]? SelectCover(TagLib.IPicture[]? pictures)
    {
        if (pictures is null || pictures.Length == 0)
        {
            return null;
        }

        var picture = pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover && p.Data?.Count > 0)
                      ?? pictures.FirstOrDefault(p => p.Data?.Count > 0);
        return picture?.Data.Data;
    }

    // ID3v2.3 uses "/" between multiple artists and TagLib# splits on it, so join with "/" again
    // (this also restores names such as "AC/DC").
    private static string? JoinNames(string[]? names)
    {
        if (names is null)
        {
            return null;
        }

        var parts = names.Select(Clean).Where(n => n is not null).ToArray();
        return parts.Length == 0 ? null : string.Join("/", parts);
    }

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var cleaned = value.Replace("\0", "", StringComparison.Ordinal).Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }
}
