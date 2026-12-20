using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ambertune.Core.Lookup;

/// <summary>
/// Asks MusicBrainz (song info) and the Cover Art Archive (covers), only when the user asks for it. MusicBrainz answers
/// one question a second from each address, so questions wait their turn; a "busy" answer is asked again after the
/// pause it asks for (longer each time), and answers are remembered while Ambertune runs, so nothing is asked twice.
/// Every question names Ambertune (and how to reach its maker), as MusicBrainz asks of the programs using it.
/// </summary>
public sealed class MusicBrainzClient
{
    /// <summary>
    /// How MusicBrainz can reach Ambertune's maker if Ambertune misbehaves: the project's email address or web page,
    /// sent with every question. MusicBrainz asks for it. (The project's GitHub page; never a personal email.)
    /// </summary>
    public const string Contact = "https://github.com/BagOfMayo/Ambertune";

    private const int RememberedAnswers = 200;
    private const int RememberedCovers = 20;
    private const long MaxCoverBytes = 30_000_000;

    private static readonly JsonSerializerOptions Json = new() { NumberHandling = JsonNumberHandling.AllowReadingFromString };

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Dictionary<string, string> _answers = new(StringComparer.Ordinal);
    private readonly Queue<string> _answerOrder = new();
    private readonly Dictionary<string, byte[]?> _covers = new(StringComparer.Ordinal);
    private readonly Queue<string> _coverOrder = new();
    private long _lastAsked;

    public MusicBrainzClient(HttpClient http)
    {
        _http = http;
    }

    /// <summary>"Ambertune/0.1.0", with the contact in brackets once there is one.</summary>
    public static string UserAgent { get; } = MakeUserAgent();

    /// <summary>Where MusicBrainz's web service is (tests point it at a local server).</summary>
    public Uri MusicBrainzAddress { get; set; } = new("https://musicbrainz.org/ws/2/");

    /// <summary>Where the Cover Art Archive is (tests point it at a local server).</summary>
    public Uri CoverArtAddress { get; set; } = new("https://coverartarchive.org/");

    /// <summary>The least time between two questions to MusicBrainz (it allows one a second).</summary>
    public TimeSpan MinimumInterval { get; set; } = TimeSpan.FromSeconds(1.1);

    /// <summary>The pause before asking again after the first "busy" answer; it doubles each time.</summary>
    public TimeSpan FirstRetryPause { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest pause before asking again, whatever MusicBrainz asks for.</summary>
    public TimeSpan LongestRetryPause { get; set; } = TimeSpan.FromSeconds(8);

    /// <summary>How many times a question is asked before giving up on a busy MusicBrainz.</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>Songs called <paramref name="title"/> (by <paramref name="artist"/>), each on its albums, best match first.</summary>
    /// <param name="length">The song's length, which tells the original from remixes and live versions.</param>
    public async Task<IReadOnlyList<LookupCandidate>> FindSongsAsync(string title, string? artist, TimeSpan? length,
        IProgress<LookupStatus>? status = null, CancellationToken cancellationToken = default)
    {
        var titleCore = SearchText(title);
        var artistCore = SearchText(artist);
        if (titleCore.Length == 0)
        {
            return [];
        }

        // The exact words first; when nothing has them, any of them.
        var exact = $"recording:{Phrase(titleCore)}" + (artistCore.Length == 0 ? "" : $" AND artist:{Phrase(artistCore)}");
        var list = await GetAsync<MbRecordingList>(SearchPath("recording", exact), status, cancellationToken);
        if (list.Recordings.Count == 0)
        {
            var loose = $"recording:({Terms(titleCore)})" + (artistCore.Length == 0 ? "" : $" AND artist:({Terms(artistCore)})");
            list = await GetAsync<MbRecordingList>(SearchPath("recording", loose), status, cancellationToken);
        }

        return LookupMatcher.RankSongs(list.Recordings, title, artist, length);
    }

    /// <summary>Releases (albums) called <paramref name="album"/> (by <paramref name="artist"/>), best match first.</summary>
    /// <param name="songCount">How many songs are being looked up: editions with that many tracks come first.</param>
    public async Task<IReadOnlyList<LookupCandidate>> FindAlbumsAsync(string album, string? artist, int songCount,
        IProgress<LookupStatus>? status = null, CancellationToken cancellationToken = default)
    {
        var albumCore = SearchText(album);
        var artistCore = SearchText(artist);
        if (albumCore.Length == 0)
        {
            return [];
        }

        var exact = $"release:{Phrase(albumCore)}" + (artistCore.Length == 0 ? "" : $" AND artist:{Phrase(artistCore)}");
        var list = await GetAsync<MbReleaseList>(SearchPath("release", exact), status, cancellationToken);
        if (list.Releases.Count == 0)
        {
            var loose = $"release:({Terms(albumCore)})" + (artistCore.Length == 0 ? "" : $" AND artist:({Terms(artistCore)})");
            list = await GetAsync<MbReleaseList>(SearchPath("release", loose), status, cancellationToken);
        }

        return LookupMatcher.RankAlbums(list.Releases, album, artist, songCount);
    }

    /// <summary>A release with its tracks, artists, first year and genre.</summary>
    public async Task<AlbumInfo> GetAlbumAsync(string releaseId, IProgress<LookupStatus>? status = null, CancellationToken cancellationToken = default)
    {
        var path = $"release/{Uri.EscapeDataString(releaseId)}?inc=recordings+artist-credits+release-groups+genres&fmt=json";
        return LookupMatcher.ToAlbum(await GetAsync<MbRelease>(path, status, cancellationToken));
    }

    /// <summary>
    /// The album's front cover from the Cover Art Archive (about 1200 pixels, else 500), or null when it has none: the
    /// release's own, else the one the archive picks for the album's other editions.
    /// </summary>
    public async Task<byte[]?> GetFrontCoverAsync(AlbumInfo album, CancellationToken cancellationToken = default)
    {
        lock (_covers)
        {
            if (_covers.TryGetValue(album.ReleaseId, out var known))
            {
                return known;
            }
        }

        var paths = new List<string>();
        if (album.HasFrontCover)
        {
            paths.Add($"release/{Uri.EscapeDataString(album.ReleaseId)}/front-1200");
            paths.Add($"release/{Uri.EscapeDataString(album.ReleaseId)}/front-500");
        }

        if (album.ReleaseGroupId is { Length: > 0 } group)
        {
            paths.Add($"release-group/{Uri.EscapeDataString(group)}/front-1200");
            paths.Add($"release-group/{Uri.EscapeDataString(group)}/front-500");
        }

        byte[]? cover = null;
        foreach (var path in paths)
        {
            cover = await DownloadCoverAsync(new Uri(CoverArtAddress, path), cancellationToken);
            if (cover is not null)
            {
                break;
            }
        }

        lock (_covers)
        {
            if (_covers.TryAdd(album.ReleaseId, cover))
            {
                _coverOrder.Enqueue(album.ReleaseId);
                if (_coverOrder.Count > RememberedCovers)
                {
                    _covers.Remove(_coverOrder.Dequeue());
                }
            }
        }

        return cover;
    }

    // A search for MusicBrainz: Lucene syntax, up to 50 results.
    private static string SearchPath(string entity, string query) => $"{entity}?query={Uri.EscapeDataString(query)}&limit=50&fmt=json";

    // What to search for: the title or name without "(…)" parts and "feat. …" (they rarely match MusicBrainz's spelling).
    private static string SearchText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        var core = LookupMatcher.Core(text);
        return (core.Length > 0 ? core : text).Trim();
    }

    // "Words in quotes", with quotes and backslashes escaped.
    internal static string Phrase(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    // The words, without characters that mean something to the search.
    internal static string Terms(string text)
    {
        var cleaned = new string(text.Select(c => "+-&|!(){}[]^\"~*?:\\/".Contains(c) ? ' ' : c).ToArray());
        return string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private async Task<T> GetAsync<T>(string pathAndQuery, IProgress<LookupStatus>? status, CancellationToken cancellationToken)
        where T : class
    {
        var url = new Uri(MusicBrainzAddress, pathAndQuery).AbsoluteUri;
        string? json;
        lock (_answers)
        {
            _answers.TryGetValue(url, out json);
        }

        if (json is null)
        {
            json = await AskAsync(url, status, cancellationToken);
            lock (_answers)
            {
                if (_answers.TryAdd(url, json))
                {
                    _answerOrder.Enqueue(url);
                    if (_answerOrder.Count > RememberedAnswers)
                    {
                        _answers.Remove(_answerOrder.Dequeue());
                    }
                }
            }
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json, Json) ?? throw new JsonException("The answer was empty.");
        }
        catch (JsonException ex)
        {
            Log.Warn($"Couldn't read MusicBrainz's answer to {url}.", ex);
            lock (_answers)
            {
                _answers.Remove(url); // don't keep an answer that can't be read
            }

            throw new LookupException(LookupFailure.Failed, "Ambertune couldn't read MusicBrainz's answer. Try again later.", ex);
        }
    }

    // One question at a time, at least MinimumInterval apart; "busy" answers are asked again after a growing pause.
    private async Task<string> AskAsync(string url, IProgress<LookupStatus>? status, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var wait = MinimumInterval - Stopwatch.GetElapsedTime(_lastAsked);
                if (_lastAsked != 0 && wait > TimeSpan.Zero)
                {
                    status?.Report(LookupStatus.Waiting);
                    await Task.Delay(wait, cancellationToken);
                }

                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(Request(url, "application/json"), cancellationToken);
                }
                catch (HttpRequestException ex)
                {
                    throw new LookupException(LookupFailure.NoConnection, "Couldn't reach MusicBrainz. Check your internet connection.", ex);
                }
                catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new LookupException(LookupFailure.NoConnection, "MusicBrainz didn't answer in time. Try again in a moment.", ex);
                }
                finally
                {
                    _lastAsked = Stopwatch.GetTimestamp();
                }

                using (response)
                {
                    if (response.IsSuccessStatusCode)
                    {
                        return await response.Content.ReadAsStringAsync(cancellationToken);
                    }

                    var busy = response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests;
                    if (busy && attempt < MaxAttempts)
                    {
                        status?.Report(LookupStatus.Busy);
                        var asked = response.Headers.RetryAfter?.Delta ?? TimeSpan.Zero;
                        var growing = FirstRetryPause * Math.Pow(2, attempt - 1);
                        var pause = asked > growing ? asked : growing;
                        await Task.Delay(pause < LongestRetryPause ? pause : LongestRetryPause, cancellationToken);
                        continue;
                    }

                    Log.Warn($"MusicBrainz answered {(int)response.StatusCode} to {url}.");
                    throw busy
                        ? new LookupException(LookupFailure.Busy, "MusicBrainz is busy right now. Try again in a minute.")
                        : response.StatusCode == HttpStatusCode.NotFound
                            ? new LookupException(LookupFailure.NotFound, "MusicBrainz doesn't have this album any more.")
                            : new LookupException(LookupFailure.Failed, $"MusicBrainz answered with an error ({(int)response.StatusCode}). Try again later.");
                }
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    // A cover, or null when the archive has none at this address (or it can't be had now: covers are optional).
    private async Task<byte[]?> DownloadCoverAsync(Uri address, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.SendAsync(Request(address.AbsoluteUri, "image/*"), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode != HttpStatusCode.NotFound)
                {
                    Log.Warn($"The Cover Art Archive answered {(int)response.StatusCode} to {address}.");
                }

                return null;
            }

            if (response.Content.Headers.ContentLength > MaxCoverBytes)
            {
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            return bytes.Length is > 0 and <= (int)MaxCoverBytes ? bytes : null;
        }
        catch (HttpRequestException ex)
        {
            Log.Warn($"Couldn't get the cover at {address}.", ex);
            return null;
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            Log.Warn($"The cover at {address} didn't come in time.", ex);
            return null;
        }
    }

    private static HttpRequestMessage Request(string url, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", accept);
        return request;
    }

    private static string MakeUserAgent()
    {
        var version = typeof(MusicBrainzClient).Assembly.GetName().Version;
        var number = version is null ? "0" : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        return Contact.Length == 0 ? $"Ambertune/{number}" : $"Ambertune/{number} ( {Contact} )";
    }
}
