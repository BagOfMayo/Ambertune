namespace Ambertune.Core.Profiles;

/// <summary>How another profile's music folder overlaps the one being chosen.</summary>
public enum FolderOverlap
{
    /// <summary>The same folder.</summary>
    Same,

    /// <summary>The chosen folder is inside the other profile's music folder.</summary>
    Inside,

    /// <summary>The other profile's music folder is inside the chosen one.</summary>
    Contains,
}

/// <summary>Another profile whose music folder overlaps the one being chosen.</summary>
public sealed record SharedFolder(Profile Profile, FolderOverlap Overlap);

/// <summary>
/// Profiles may share a music folder (or have one inside another's). Then editing song info, setting covers, renaming
/// files and removing duplicates change the files for each of them, so Ambertune says so when such a folder is chosen.
/// </summary>
public static class FolderSharing
{
    /// <summary>How <paramref name="other"/> overlaps <paramref name="chosen"/>; null when they're apart.</summary>
    public static FolderOverlap? Overlap(string chosen, string other)
    {
        if (Normalize(chosen) is not { } a || Normalize(other) is not { } b)
        {
            return null;
        }

        if (a == b)
        {
            return FolderOverlap.Same;
        }

        if (IsInside(a, b))
        {
            return FolderOverlap.Inside;
        }

        return IsInside(b, a) ? FolderOverlap.Contains : null;
    }

    /// <summary>The profiles among <paramref name="others"/> whose music folder overlaps <paramref name="folder"/>.</summary>
    public static IReadOnlyList<SharedFolder> With(string folder, IEnumerable<(Profile Profile, string? MusicFolder)> others) =>
        others.Where(o => !string.IsNullOrWhiteSpace(o.MusicFolder))
            .Select(o => (o.Profile, Overlap: Overlap(folder, o.MusicFolder!)))
            .Where(o => o.Overlap is not null)
            .Select(o => new SharedFolder(o.Profile, o.Overlap!.Value))
            .ToList();

    /// <summary>What Ambertune tells about the sharing; null when there's none.</summary>
    public static string? Describe(IReadOnlyList<SharedFolder> shared)
    {
        if (shared.Count == 0)
        {
            return null;
        }

        string first;
        if (shared.Count == 1)
        {
            var name = shared[0].Profile.Name;
            first = shared[0].Overlap switch
            {
                FolderOverlap.Same => $"\"{name}\" uses this folder too.",
                FolderOverlap.Inside => $"This folder is inside the music folder of \"{name}\".",
                _ => $"The music folder of \"{name}\" is inside this folder.",
            };
        }
        else
        {
            var names = shared.Select(s => $"\"{s.Profile.Name}\"").ToList();
            var list = string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
            first = shared.All(s => s.Overlap == FolderOverlap.Same)
                ? $"{list} use this folder too."
                : $"{list} use this folder too, or a folder inside it or around it.";
        }

        var whose = shared.Count == 1 ? "both profiles" : "all of these profiles";
        return $"{first} Editing song info, setting covers, renaming files and removing duplicates change the files for {whose}. "
               + "Likes, playlists and settings stay each profile's own.";
    }

    private static bool IsInside(string child, string parent)
    {
        var prefix = parent.EndsWith(Path.DirectorySeparatorChar) ? parent : parent + Path.DirectorySeparatorChar;
        return child.Length > prefix.Length && child.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static string? Normalize(string path)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Replace('/', '\\'))).ToUpperInvariant();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
