using TagLib;

namespace Ambertune.Core.Library;

/// <summary>
/// A song's star rating (0 to 5, 0 = none) in its file, the way other players keep it:
/// <list type="bullet">
/// <item>MP3, WAV, AIFF, AAC (ID3v2): a POPM frame, as Windows and Windows Media Player write it (1, 64, 128, 196, 255).</item>
/// <item>FLAC, Ogg (Vorbis comments): RATING = 1–5.</item>
/// <item>M4A (MP4): the iTunes RATING field = 1–5.</item>
/// <item>WMA (ASF): WM/SharedUserRating = 1, 25, 50, 75, 99.</item>
/// </list>
/// Reading also understands a 0–100 scale (RATING=80 is 4 stars) and POPM frames from other players.
/// </summary>
public static class SongRating
{
    /// <summary>The POPM "email" Windows and Windows Media Player use; Explorer shows the stars from this one.</summary>
    public const string WindowsPopmUser = "Windows Media Player 9 Series";

    private static readonly byte[] PopmValues = [0, 1, 64, 128, 196, 255];
    private static readonly uint[] AsfValues = [0, 1, 25, 50, 75, 99];

    /// <summary>The stars in the file's tags (0 when it has none).</summary>
    public static int Read(TagLib.File file)
    {
        if (file.GetTag(TagTypes.Id3v2) is TagLib.Id3v2.Tag id3)
        {
            var frames = id3.GetFrames<TagLib.Id3v2.PopularimeterFrame>().ToList();
            var frame = frames.FirstOrDefault(f => f.User == WindowsPopmUser) ?? frames.FirstOrDefault(f => f.Rating > 0);
            if (frame is not null)
            {
                return FromPopm(frame.Rating);
            }
        }

        if (file.GetTag(TagTypes.Xiph) is TagLib.Ogg.XiphComment xiph && Scale(xiph.GetFirstField("RATING")) is var fromXiph and > 0)
        {
            return fromXiph;
        }

        if (file.GetTag(TagTypes.Apple) is TagLib.Mpeg4.AppleTag apple && Scale(apple.GetDashBox("com.apple.iTunes", "RATING")) is var fromApple and > 0)
        {
            return fromApple;
        }

        if (file.GetTag(TagTypes.Asf) is TagLib.Asf.Tag asf)
        {
            var descriptor = asf.GetDescriptors("WM/SharedUserRating").FirstOrDefault();
            if (descriptor is not null)
            {
                var value = descriptor.Type == TagLib.Asf.DataType.DWord ? descriptor.ToDWord() : uint.TryParse(descriptor.ToString(), out var parsed) ? parsed : 0;
                return value switch { 0 => 0, < 13 => 1, < 38 => 2, < 63 => 3, < 87 => 4, _ => 5 };
            }
        }

        return 0;
    }

    /// <summary>Puts <paramref name="stars"/> (0 removes the rating) into the file's tags of the kind it uses.</summary>
    public static void Write(TagLib.File file, int stars)
    {
        stars = Math.Clamp(stars, 0, 5);
        if (file.GetTag(TagTypes.Id3v2) is TagLib.Id3v2.Tag id3)
        {
            var frames = id3.GetFrames<TagLib.Id3v2.PopularimeterFrame>().ToList();
            if (stars == 0)
            {
                foreach (var frame in frames)
                {
                    id3.RemoveFrame(frame);
                }
            }
            else
            {
                TagLib.Id3v2.PopularimeterFrame.Get(id3, WindowsPopmUser, true).Rating = PopmValues[stars];
                foreach (var other in frames.Where(f => f.User != WindowsPopmUser))
                {
                    other.Rating = PopmValues[stars]; // other players' frames say the same
                }
            }
        }

        if (file.GetTag(TagTypes.Xiph) is TagLib.Ogg.XiphComment xiph)
        {
            if (stars == 0)
            {
                xiph.RemoveField("RATING");
            }
            else
            {
                xiph.SetField("RATING", stars.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        if (file.GetTag(TagTypes.Apple) is TagLib.Mpeg4.AppleTag apple)
        {
            apple.SetDashBox("com.apple.iTunes", "RATING", stars == 0 ? null : stars.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (file.GetTag(TagTypes.Asf) is TagLib.Asf.Tag asf)
        {
            if (stars == 0)
            {
                asf.RemoveDescriptors("WM/SharedUserRating");
            }
            else
            {
                asf.SetDescriptors("WM/SharedUserRating", new TagLib.Asf.ContentDescriptor("WM/SharedUserRating", AsfValues[stars]));
            }
        }
    }

    /// <summary>Stars for a POPM rating byte (as Windows reads them).</summary>
    public static int FromPopm(byte rating) => rating switch
    {
        0 => 0,
        < 32 => 1,
        < 96 => 2,
        < 160 => 3,
        < 224 => 4,
        _ => 5,
    };

    // "4" is 4 stars; "80" (a 0–100 scale) is 4 stars too.
    private static int Scale(string? text)
    {
        if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            return 0;
        }

        return value <= 5 ? (int)Math.Round(value) : (int)Math.Clamp(Math.Round(value / 20), 1, 5);
    }
}
