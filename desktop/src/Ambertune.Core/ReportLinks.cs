using Ambertune.Core.Lookup;

namespace Ambertune.Core;

/// <summary>
/// Where people tell us about Ambertune: a new problem report (a GitHub issue, with the details filled in for them to
/// look over before they send it) and feedback (the repository's Discussions). Both need a free GitHub account.
/// </summary>
public static class ReportLinks
{
    public const string Repository = MusicBrainzClient.Contact;

    public const string Feedback = Repository + "/discussions";

    /// <summary>Longer links are cut by some browsers and refused by GitHub: the oldest warnings go first.</summary>
    public const int MostLength = 7000;

    public const string Title = "Problem: ";

    /// <summary>A new issue, its text asking what happened and holding <paramref name="details"/> folded away.</summary>
    public static string NewProblem(string details)
    {
        var lines = details.Replace("\r\n", "\n").TrimEnd('\n').Split('\n').ToList();
        // The warnings and errors come after "Latest warnings and errors (N):"; the lines before say which versions.
        var first = lines.FindIndex(l => l.StartsWith("Latest warnings and errors", StringComparison.Ordinal)) + 1;
        var cut = false;
        while (true)
        {
            var url = Link(lines, cut);
            if (url.Length <= MostLength || first <= 0 || first >= lines.Count)
            {
                return url;
            }

            lines.RemoveAt(first);
            cut = true;
        }
    }

    private static string Link(List<string> details, bool cut)
    {
        var body = string.Join("\n",
            "**What happened?**", "", "",
            "**What were you doing when it went wrong?**", "", "",
            "**What did you expect to happen?**", "", "",
            "<details><summary>Problem details</summary>", "",
            "```",
            string.Join("\n", details) + (cut ? "\n(older warnings and errors left out)" : ""),
            "```",
            "</details>");
        return $"{Repository}/issues/new?title={Uri.EscapeDataString(Title)}&body={Uri.EscapeDataString(body)}";
    }
}
