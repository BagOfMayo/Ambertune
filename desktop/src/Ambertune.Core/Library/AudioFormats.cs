namespace Ambertune.Core.Library;

/// <summary>File types the library picks up. All of them play through Windows Media Foundation.</summary>
public static class AudioFormats
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".m4a", ".aac", ".flac", ".wav", ".wma", ".aif", ".aiff",
    };

    public static IReadOnlyCollection<string> Extensions => SupportedExtensions;

    public static bool IsSupported(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path))
        // macOS "._name.mp3" resource-fork files are not audio.
        && !Path.GetFileName(path).StartsWith("._", StringComparison.Ordinal);
}
