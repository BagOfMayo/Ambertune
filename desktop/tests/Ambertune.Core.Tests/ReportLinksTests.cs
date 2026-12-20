using Ambertune.Core;
using Xunit;

namespace Ambertune.Core.Tests;

public class ReportLinksTests
{
    private const string Header = "Ambertune problem details\nAmbertune: 1.0.0\nWindows: 10\n\n";

    [Fact]
    public void TheDetailsGoIntoANewIssueOnTheRepository()
    {
        var url = ReportLinks.NewProblem(Header + "Latest warnings and errors (1):\n2026-12-17 10:00:00.000 [WARN] Could not read a cover");

        Assert.StartsWith("https://github.com/BagOfMayo/Ambertune/issues/new?title=Problem%3A%20&body=", url);
        var body = Uri.UnescapeDataString(url[(url.IndexOf("&body=", StringComparison.Ordinal) + 6)..]);
        Assert.Contains("**What happened?**", body);
        Assert.Contains("Ambertune: 1.0.0", body);
        Assert.Contains("[WARN] Could not read a cover", body);
        Assert.DoesNotContain("left out", body);
    }

    [Fact]
    public void ALongLogLosesItsOldestWarningsFirst()
    {
        var problems = Enumerable.Range(1, 200).Select(i => $"2026-12-17 10:00:00.000 [ERROR] Problem number {i:000} with a long description of what went wrong");
        var url = ReportLinks.NewProblem(Header + "Latest warnings and errors (200):\n" + string.Join("\n", problems));

        Assert.True(url.Length <= ReportLinks.MostLength);
        var body = Uri.UnescapeDataString(url[(url.IndexOf("&body=", StringComparison.Ordinal) + 6)..]);
        Assert.Contains("Windows: 10", body); // the versions always stay
        Assert.Contains("Problem number 200", body); // the newest stays
        Assert.DoesNotContain("Problem number 001", body);
        Assert.Contains("(older warnings and errors left out)", body);
    }

    [Fact]
    public void FeedbackGoesToTheDiscussions() =>
        Assert.Equal("https://github.com/BagOfMayo/Ambertune/discussions", ReportLinks.Feedback);
}
