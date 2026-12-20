namespace Ambertune.Core.Import;

/// <summary>Video files the converter accepts. MP4, M4V, MOV, WMV and most AVI and MKV files work with Windows alone.</summary>
public static class VideoFormats
{
    private static readonly string[] Ordered =
    [
        ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm", ".flv", ".3gp", ".3g2", ".mpg", ".mpeg", ".ts", ".mts",
        ".m2ts", ".asf", ".ogv", ".vob",
    ];

    private static readonly HashSet<string> Extensions = new(Ordered, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> All => Ordered;

    public static bool IsVideo(string path) => Extensions.Contains(Path.GetExtension(path));
}
