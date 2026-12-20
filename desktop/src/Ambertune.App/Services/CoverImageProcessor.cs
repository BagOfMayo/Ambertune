using Ambertune.Core;
using Ambertune.Core.Import;

namespace Ambertune.App.Services;

/// <summary>Covers for new songs (a video's own picture), made the same way as covers the user sets.</summary>
public sealed class CoverImageProcessor : ICoverImageProcessor
{
    public byte[]? MakeCover(byte[] image, bool cropToSquare)
    {
        try
        {
            return CoverImages.Prepare(cropToSquare ? CoverImages.CropToSquare(image) : image).Data;
        }
        catch (CoverImageException ex)
        {
            Log.Warn($"Skipped a cover for a new song: {ex.Message}");
            return null;
        }
    }
}
