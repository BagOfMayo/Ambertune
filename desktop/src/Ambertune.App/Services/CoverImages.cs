using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ambertune.Core.Covers;

namespace Ambertune.App.Services;

/// <summary>A picture ready to become a cover: the bytes to store, and a small preview.</summary>
public sealed record PreparedCover(byte[] Data, BitmapSource Preview)
{
    public string CoverId { get; } = CoverStore.IdFor(Data);
}

/// <summary>A picture that can't be used as a cover; the message is meant for the user.</summary>
public sealed class CoverImageException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Gets pictures from files, drag-and-drop (including pictures dragged out of a web browser) and the clipboard, and
/// prepares them as covers. Pictures that are already a sensible size (JPEG or PNG, up to 1600 px and 1.5 MB) are used
/// exactly as they are; others are scaled down to at most 1000 px and saved as JPEG (PNG if they have transparency),
/// so a cover copied into every song of an album stays small.
/// </summary>
public static class CoverImages
{
    public const string FileFilter = "Pictures|*.jpg;*.jpeg;*.jfif;*.png;*.bmp;*.gif;*.webp;*.tif;*.tiff|All files|*.*";

    private const int MaxKeptSize = 1600;
    private const long MaxKeptBytes = 1_500_000;
    private const int ScaledSize = 1000;
    private const long MaxInputBytes = 250_000_000; // room for an 8K PNG even with transparency (~133 MB)
    private const int PreviewSize = 280;
    private const int ProfilePictureSize = 256;

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff",
    };

    public static bool IsImageFile(string path) => Extensions.Contains(Path.GetExtension(path));

    /// <summary>Whether dragged or copied data offers a picture. Cheap: called on every mouse move of a drag.</summary>
    public static bool ContainsImage(IDataObject data)
    {
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop))
            {
                return data.GetData(DataFormats.FileDrop) is string[] files && files.Any(IsImageFile);
            }

            return (data.GetDataPresent("FileContents") && VirtualFileName(data) is { } name && IsImageFile(name))
                   || data.GetDataPresent("PNG")
                   || data.GetDataPresent(DataFormats.Bitmap);
        }
        catch (Exception ex) when (ex is COMException or ExternalException or InvalidOperationException or OutOfMemoryException)
        {
            return false; // some programs offer formats they then fail to render
        }
    }

    /// <summary>
    /// The picture in dragged or copied data, or null if there is none. A picture file is only named here (it is read
    /// later, off the UI thread); picture data has to be taken now, while the drop or the clipboard still holds it.
    /// </summary>
    public static PictureSource? ReadPicture(IDataObject data)
    {
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop))
            {
                return data.GetData(DataFormats.FileDrop) is string[] files && files.FirstOrDefault(IsImageFile) is { } file
                    ? new PictureSource(file, null)
                    : null;
            }

            // A picture dragged out of a web browser arrives as a "virtual file", not a file on disk.
            if (data.GetDataPresent("FileContents") && data.GetData("FileContents") is MemoryStream contents && contents.Length > 0)
            {
                return new PictureSource(null, contents.ToArray());
            }

            if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream png && png.Length > 0)
            {
                return new PictureSource(null, png.ToArray());
            }

            return data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource bitmap
                ? new PictureSource(null, Encode(new PngBitmapEncoder(), bitmap))
                : null;
        }
        catch (Exception ex) when (ex is COMException or ExternalException or InvalidOperationException or OutOfMemoryException)
        {
            return null;
        }
    }

    public static bool ClipboardHasImage()
    {
        try
        {
            return Clipboard.GetDataObject() is { } data && ContainsImage(data);
        }
        catch (Exception ex) when (ex is COMException or ExternalException)
        {
            return false; // another program has the clipboard open
        }
    }

    public static PictureSource? ReadClipboard()
    {
        try
        {
            return Clipboard.GetDataObject() is { } data ? ReadPicture(data) : null;
        }
        catch (Exception ex) when (ex is COMException or ExternalException)
        {
            return null;
        }
    }

    /// <summary>Checks and normalizes a picture. Throws <see cref="CoverImageException"/>. Safe on a background thread.</summary>
    public static PreparedCover Prepare(byte[] raw)
    {
        if (raw.Length > MaxInputBytes)
        {
            throw new CoverImageException("That picture is too large (more than 250 MB).");
        }

        int width, height;
        try
        {
            var frame = BitmapDecoder.Create(new MemoryStream(raw), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            width = frame.PixelWidth;
            height = frame.PixelHeight;
        }
        catch (Exception ex) when (IsDecodeError(ex))
        {
            throw new CoverImageException("That file isn't a picture Ambertune can read. Try a JPG or PNG image.", ex);
        }

        var format = CoverStore.DetectExtension(raw);
        var keep = format is ".jpg" or ".png" && Math.Max(width, height) <= MaxKeptSize && raw.Length <= MaxKeptBytes;
        byte[] data;
        try
        {
            if (keep)
            {
                data = raw;
            }
            else
            {
                var scaled = Decode(raw, width, height, Math.Min(ScaledSize, Math.Max(width, height)));
                data = HasTransparency(scaled)
                    ? Encode(new PngBitmapEncoder(), scaled)
                    : Encode(new JpegBitmapEncoder { QualityLevel = 90 }, new FormatConvertedBitmap(scaled, PixelFormats.Bgr24, null, 0));
            }

            return new PreparedCover(data, Decode(data, width, height, PreviewSize));
        }
        catch (Exception ex) when (IsDecodeError(ex))
        {
            throw new CoverImageException("Ambertune couldn't read that picture. Try saving it as a JPG or PNG first.", ex);
        }
    }

    /// <summary>
    /// The largest centred square of a picture, as a JPEG: a 16:9 video thumbnail becomes a square cover showing its
    /// middle. A square picture is returned as it is. Throws <see cref="CoverImageException"/>. Safe on a background thread.
    /// </summary>
    public static byte[] CropToSquare(byte[] raw)
    {
        try
        {
            var frame = BitmapDecoder.Create(new MemoryStream(raw), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            if (width == height)
            {
                return raw;
            }

            var side = Math.Min(width, height);
            var square = new CroppedBitmap(frame, new Int32Rect((width - side) / 2, (height - side) / 2, side, side));
            return Encode(new JpegBitmapEncoder { QualityLevel = 92 }, new FormatConvertedBitmap(square, PixelFormats.Bgr24, null, 0));
        }
        catch (Exception ex) when (IsDecodeError(ex))
        {
            throw new CoverImageException("Ambertune couldn't read that picture.", ex);
        }
    }

    /// <summary>
    /// A profile's picture: the largest centred square of the image, 256 pixels wide at most, as JPEG (PNG when it's
    /// see-through). Throws <see cref="CoverImageException"/>. Safe on a background thread.
    /// </summary>
    public static (byte[] Data, string Extension) MakeProfilePicture(byte[] raw)
    {
        try
        {
            var probe = BitmapDecoder.Create(new MemoryStream(raw), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (Math.Min(probe.PixelWidth, probe.PixelHeight) > ProfilePictureSize)
            {
                // Windows' high-quality scaler, at decoding: the shorter side becomes 256.
                if (probe.PixelWidth >= probe.PixelHeight)
                {
                    image.DecodePixelHeight = ProfilePictureSize;
                }
                else
                {
                    image.DecodePixelWidth = ProfilePictureSize;
                }
            }

            image.StreamSource = new MemoryStream(raw);
            image.EndInit();
            image.Freeze();
            var side = Math.Min(image.PixelWidth, image.PixelHeight);
            var square = new CroppedBitmap(image, new Int32Rect((image.PixelWidth - side) / 2, (image.PixelHeight - side) / 2, side, side));
            square.Freeze();
            return HasTransparency(square)
                ? (Encode(new PngBitmapEncoder(), square), ".png")
                : (Encode(new JpegBitmapEncoder { QualityLevel = 90 }, new FormatConvertedBitmap(square, PixelFormats.Bgr24, null, 0)), ".jpg");
        }
        catch (Exception ex) when (IsDecodeError(ex))
        {
            throw new CoverImageException("That file isn't a picture Ambertune can read. Try a JPG or PNG image.", ex);
        }
    }

    /// <summary>
    /// Clipboard data for a cover: as a bitmap (every program can paste that) and as PNG (lossless, keeps transparency;
    /// browsers, image editors and Ambertune itself prefer it).
    /// </summary>
    public static DataObject ToClipboardData(byte[] image)
    {
        BitmapSource bitmap;
        try
        {
            var decoded = new BitmapImage();
            decoded.BeginInit();
            decoded.CacheOption = BitmapCacheOption.OnLoad;
            decoded.StreamSource = new MemoryStream(image);
            decoded.EndInit();
            decoded.Freeze();
            bitmap = decoded;
        }
        catch (Exception ex) when (IsDecodeError(ex))
        {
            throw new CoverImageException("Ambertune couldn't read this cover.", ex);
        }

        var data = new DataObject();
        data.SetImage(bitmap);
        var png = CoverStore.DetectExtension(image) == ".png" ? image : Encode(new PngBitmapEncoder(), bitmap);
        data.SetData("PNG", new MemoryStream(png));
        return data;
    }

    /// <summary>A file name made from a song or album name: characters Windows doesn't allow become "_".</summary>
    public static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (cleaned.Length > 120)
        {
            cleaned = cleaned[..120].Trim();
        }

        return cleaned.Length == 0 ? "Cover" : cleaned;
    }

    /// <summary>A stored cover, decoded small for a preview; null if it can't be read.</summary>
    public static BitmapSource? LoadPreview(string path)
    {
        try
        {
            var raw = File.ReadAllBytes(path);
            var frame = BitmapDecoder.Create(new MemoryStream(raw), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            return Decode(raw, frame.PixelWidth, frame.PixelHeight, PreviewSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException || IsDecodeError(ex))
        {
            return null;
        }
    }

    /// <summary>Reads a picture file. Throws <see cref="CoverImageException"/> with a message for the user.</summary>
    public static byte[] ReadFile(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxInputBytes)
            {
                throw new CoverImageException("That picture is too large (more than 250 MB).");
            }

            return File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CoverImageException($"Couldn't open \"{Path.GetFileName(path)}\": {ex.Message}", ex);
        }
    }

    // Decoding at the target size uses Windows' high-quality scaler; the result is frozen so any thread can use it.
    private static BitmapSource Decode(byte[] data, int width, int height, int maxSize)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (width >= height)
        {
            image.DecodePixelWidth = Math.Min(maxSize, width);
        }
        else
        {
            image.DecodePixelHeight = Math.Min(maxSize, height);
        }

        image.StreamSource = new MemoryStream(data);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static bool HasTransparency(BitmapSource image)
    {
        var format = image.Format;
        var hasAlpha = format == PixelFormats.Bgra32 || format == PixelFormats.Pbgra32 || format == PixelFormats.Rgba64
                       || format == PixelFormats.Prgba64 || format == PixelFormats.Rgba128Float || format == PixelFormats.Prgba128Float
                       || image.Palette?.Colors.Any(c => c.A < 255) == true;
        if (!hasAlpha)
        {
            return false;
        }

        // Many PNGs carry an alpha channel without using it; only real transparency needs PNG.
        var pixels = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var stride = pixels.PixelWidth * 4;
        var buffer = new byte[stride * pixels.PixelHeight];
        pixels.CopyPixels(buffer, stride, 0);
        for (var i = 3; i < buffer.Length; i += 4)
        {
            if (buffer[i] < 255)
            {
                return true;
            }
        }

        return false;
    }

    private static byte[] Encode(BitmapEncoder encoder, BitmapSource image)
    {
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    // The file name in a FILEGROUPDESCRIPTORW (cItems, then FILEDESCRIPTORW with cFileName at offset 72).
    private static string? VirtualFileName(IDataObject data)
    {
        if (data.GetData("FileGroupDescriptorW") is not MemoryStream descriptor || descriptor.Length < 4 + 72 + 2)
        {
            return null;
        }

        var bytes = descriptor.ToArray();
        var name = Encoding.Unicode.GetString(bytes, 4 + 72, Math.Min(520, bytes.Length - 76));
        var end = name.IndexOf('\0');
        return end >= 0 ? name[..end] : name;
    }

    private static bool IsDecodeError(Exception ex) =>
        ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException
            or COMException or OverflowException or OutOfMemoryException;
}
