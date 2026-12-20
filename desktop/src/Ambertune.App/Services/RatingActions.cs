using Ambertune.Core;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.App.Services;

/// <summary>
/// Star ratings: a click on a star rates the song (the same star again clears it). The stars show at once; the rating
/// goes into the song's file (for the song playing, once the player lets go of the file, like other info edits).
/// </summary>
public sealed class RatingActions(TagEditService tags, NotificationService notifications)
{
    /// <summary>What a click on star <paramref name="stars"/> gives a song rated <paramref name="current"/>: the same star clears it.</summary>
    public static int Next(int current, int stars) => stars == current ? 0 : Math.Clamp(stars, 0, 5);

    /// <summary>Star <paramref name="stars"/> (1 to 5) was clicked for <paramref name="track"/>.</summary>
    public async void Rate(Track track, int stars) => await RateAsync(track, stars);

    public async Task RateAsync(Track track, int stars)
    {
        var before = track.Rating;
        var rating = Next(before, stars);
        track.Rating = rating;
        try
        {
            var result = await tags.SaveAsync([(track, new TagChanges { Rating = rating })]);
            if (result.NotWritable > 0)
            {
                track.Rating = before;
                notifications.Show($"Couldn't save the rating: \"{track.Title}\" can't be changed (read-only?)", isError: true);
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            track.Rating = before;
            Log.Warn("Saving a rating failed.", ex);
            notifications.Show($"Couldn't save the rating of \"{track.Title}\"", isError: true);
        }
    }
}
