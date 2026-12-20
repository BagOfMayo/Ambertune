using TagLib;
using Ambertune.Core.Import.Conversion;
using Ambertune.Core.Import.Tools;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Settings;

namespace Ambertune.Core.Import;

/// <summary>
/// Video to MP3, offline: converts a video's sound into an MP3 in the music folder, with the video's title, artist and
/// cover when it has them (otherwise guessed from the file name), and adds it to the library.
/// </summary>
public sealed class VideoConverter
{
    private readonly NewSongSaver _saver;
    private readonly ToolLocator _tools;
    private readonly IToolRunner _runner;
    private readonly AppSettings _settings;
    private readonly AppPaths _paths;
    private readonly ICoverImageProcessor _covers;

    public VideoConverter(NewSongSaver saver, ToolLocator tools, IToolRunner runner, AppSettings settings, AppPaths paths, ICoverImageProcessor covers)
    {
        _saver = saver;
        _tools = tools;
        _runner = runner;
        _settings = settings;
        _paths = paths;
        _covers = covers;
    }

    /// <summary>FFmpeg when it's installed (it reads more formats), otherwise Windows' own converter.</summary>
    public IMp3Encoder ChooseEncoder() =>
        _tools.Find(ToolKind.Ffmpeg) is { } ffmpeg ? new FfmpegMp3Encoder(ffmpeg, _runner) : new MediaFoundationMp3Encoder();

    /// <summary>
    /// Converts the video and returns the new song. Call on the UI thread. Throws <see cref="ImportException"/> with a
    /// message for the user, or <see cref="OperationCanceledException"/>; nothing is left behind either way.
    /// </summary>
    public async Task<Track> ConvertAsync(string videoPath, IProgress<ImportProgress>? progress, CancellationToken cancellationToken)
    {
        if (!System.IO.File.Exists(videoPath))
        {
            throw new ImportException(ImportFailure.SourceMissing, "The video isn't there any more.");
        }

        _saver.TargetFolder(); // no music folder: fail before doing any work
        var work = WorkFolders.Create(_paths);
        try
        {
            var mp3 = Path.Combine(work, "song.mp3");
            var encoder = ChooseEncoder();
            progress?.Report(new ImportProgress(ImportStage.Converting, 0));
            var loudness = await encoder.EncodeAsync(videoPath, mp3, _settings.Mp3Kbps,
                new ImmediateProgress<double>(f => progress?.Report(new ImportProgress(ImportStage.Converting, f))), cancellationToken);

            progress?.Report(new ImportProgress(ImportStage.Saving));
            var tags = await Task.Run(() => ReadTags(videoPath), cancellationToken) with { Loudness = loudness };
            return await _saver.SaveAsync(mp3, Path.GetFileNameWithoutExtension(videoPath), tags, cancellationToken);
        }
        finally
        {
            await Task.Run(() => WorkFolders.Delete(work), CancellationToken.None);
        }
    }

    // The video's own tags (MP4, MKV and WMV files can have them); the file name fills in what's missing.
    private NewSongTags ReadTags(string videoPath)
    {
        var (guessedArtist, guessedTitle) = FileNameParser.Parse(videoPath);
        try
        {
            using var file = TagLib.File.Create(videoPath, ReadStyle.Average);
            var tag = file.Tag;
            var cover = tag.Pictures?.FirstOrDefault(p => p.Type == PictureType.FrontCover) ?? tag.Pictures?.FirstOrDefault();
            return new NewSongTags(
                Title: Text(tag.Title) ?? guessedTitle,
                Artist: Text(tag.JoinedPerformers) ?? Text(tag.JoinedAlbumArtists) ?? guessedArtist,
                Album: Text(tag.Album),
                Year: tag.Year is > 0 and < 10000 ? (int)tag.Year : null,
                Genre: Text(tag.JoinedGenres),
                Cover: cover?.Data?.Data is { Length: > 0 } data ? _covers.MakeCover(data, cropToSquare: false) : null);
        }
        catch (Exception ex) when (ex is UnsupportedFormatException or CorruptFileException or IOException or UnauthorizedAccessException)
        {
            return new NewSongTags(guessedTitle, guessedArtist); // tags are a bonus; the sound was converted fine
        }
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
