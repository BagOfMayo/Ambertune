namespace Ambertune.Core;

/// <summary>
/// The open-source works Ambertune uses and their licences, read from notices/THIRD-PARTY-NOTICES.txt (shared with the
/// phone app, embedded here): each work after a line of dashes, its name, then "Used in:", "Copyright:", "Licence:",
/// "Website:" and maybe "Note:" lines; the licence texts after "LICENCE TEXTS", each after "=== " and its name.
/// </summary>
public static class ThirdPartyNotices
{
    public const string Windows = "Ambertune for Windows";

    /// <summary>One work: a library (or a group of them) or a set of icons.</summary>
    public sealed record Work(string Name, string UsedIn, string Copyright, string Licence, string Website, string? Note);

    /// <summary>The works and the licence texts (by licence name) in <paramref name="text"/>.</summary>
    public static (IReadOnlyList<Work> Works, IReadOnlyDictionary<string, string> Licences) Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var works = new List<Work>();
        var licences = new Dictionary<string, string>(StringComparer.Ordinal);
        var i = 0;
        // The works.
        while (i < lines.Length && lines[i].Trim() != "LICENCE TEXTS")
        {
            if (lines[i].StartsWith("-----", StringComparison.Ordinal) && i + 1 < lines.Length)
            {
                var name = lines[++i].Trim();
                var fields = new Dictionary<string, string>(StringComparer.Ordinal);
                while (++i < lines.Length && lines[i].Length > 0 && !lines[i].StartsWith("-----", StringComparison.Ordinal))
                {
                    var colon = lines[i].IndexOf(": ", StringComparison.Ordinal);
                    if (colon > 0)
                    {
                        fields[lines[i][..colon]] = lines[i][(colon + 2)..].Trim();
                    }
                }
                works.Add(new Work(name, Field(fields, "Used in"), Field(fields, "Copyright"), Field(fields, "Licence"),
                    Field(fields, "Website"), fields.GetValueOrDefault("Note")));
                continue;
            }
            i++;
        }
        // The licence texts.
        string? current = null;
        var body = new List<string>();
        void Finish()
        {
            if (current is not null)
            {
                licences[current] = string.Join("\n", body).Trim('\n', ' ');
            }
        }
        for (; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("=== ", StringComparison.Ordinal))
            {
                Finish();
                current = lines[i][4..].Trim();
                body.Clear();
            }
            else if (current is not null)
            {
                body.Add(lines[i]);
            }
        }
        Finish();
        return (works, licences);
    }

    private static string Field(Dictionary<string, string> fields, string name) => fields.GetValueOrDefault(name) ?? "";

    /// <summary>The embedded notices file.</summary>
    public static string Text()
    {
        using var stream = typeof(ThirdPartyNotices).Assembly.GetManifestResourceStream("THIRD-PARTY-NOTICES.txt")
            ?? throw new InvalidOperationException("The third-party notices aren't in Ambertune.Core.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>The works the Windows app uses, and every licence text.</summary>
    public static (IReadOnlyList<Work> Works, IReadOnlyDictionary<string, string> Licences) ForWindows()
    {
        var (works, licences) = Parse(Text());
        return (works.Where(w => w.UsedIn.Contains(Windows, StringComparison.Ordinal)).ToList(), licences);
    }

    /// <summary>A work's licence as shown under it: its copyright line, then the licence text.</summary>
    public static string LicenceFor(Work work, IReadOnlyDictionary<string, string> licences) =>
        work.Copyright + "\n\n" + (licences.TryGetValue(work.Licence, out var text) ? text : work.Licence);
}
