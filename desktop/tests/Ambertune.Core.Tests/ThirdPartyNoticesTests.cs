using Ambertune.Core;

namespace Ambertune.Core.Tests;

public class ThirdPartyNoticesTests
{
    [Fact]
    public void EveryWorkHasItsFieldsAndItsLicenceText()
    {
        var (works, licences) = ThirdPartyNotices.Parse(ThirdPartyNotices.Text());
        Assert.True(works.Count >= 20);
        foreach (var work in works)
        {
            Assert.False(string.IsNullOrWhiteSpace(work.Name));
            Assert.False(string.IsNullOrWhiteSpace(work.UsedIn), work.Name);
            Assert.False(string.IsNullOrWhiteSpace(work.Copyright), work.Name);
            Assert.StartsWith("http", work.Website);
            Assert.True(licences.ContainsKey(work.Licence), $"{work.Name}: no text for {work.Licence}");
        }
        Assert.StartsWith("Permission is hereby granted", licences["MIT License"].Split("\n\n")[1]);
        Assert.Contains("Version 2.0, January 2004", licences["Apache License 2.0"]);
        Assert.Contains("Version 2.1, February 1999", licences["GNU Lesser General Public License 2.1"]);
        Assert.EndsWith("END OF TERMS AND CONDITIONS", licences["Apache License 2.0"]);
    }

    [Fact]
    public void TheWindowsListHasTheLibrariesAmbertuneShips()
    {
        var (works, licences) = ThirdPartyNotices.ForWindows();
        var names = string.Join("\n", works.Select(w => w.Name));
        // Every library in Ambertune's folder (Ambertune.Core's own references and what they bring).
        foreach (var library in new[] { "NAudio", "TagLib#", "Microsoft.Data.Sqlite", "SQLitePCLRaw", "SQLite", "QRCoder", "VirtualizingWrapPanel",
                     "CommunityToolkit.Mvvm", "Microsoft.Extensions.DependencyInjection", "System.Numerics.Tensors", "WinRT.Runtime", "Microsoft.Windows.SDK.NET" })
        {
            Assert.Contains(library, names);
        }
        Assert.DoesNotContain(works, w => w.Name.Contains("Compose")); // the phone's
        var taglib = works.Single(w => w.Name == "TagLib#");
        Assert.Contains("TagLibSharp.dll", taglib.Note);
        Assert.StartsWith(taglib.Copyright, ThirdPartyNotices.LicenceFor(taglib, licences));
    }
}
