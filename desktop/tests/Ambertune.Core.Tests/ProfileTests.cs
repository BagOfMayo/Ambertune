using Microsoft.Data.Sqlite;
using Ambertune.Core.Profiles;
using Ambertune.Core.Settings;

namespace Ambertune.Core.Tests;

/// <summary>
/// Profiles: each one in a folder of its own; what opens at start (a profile, or the profiles to choose from);
/// renaming, pictures and deleting; music folders two profiles share; where the windows were, shared.
/// </summary>
public sealed class ProfileTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
    private readonly TempDirectory _temp = new();
    private readonly string _data;
    private readonly ProfileStore _store;

    public ProfileTests()
    {
        _data = Directory.CreateDirectory(_temp.Combine("Ambertune")).FullName;
        _store = new ProfileStore(_data);
    }

    public void Dispose() => _temp.Dispose();

    private string Data(params string[] parts) => Path.Combine([_data, .. parts]);

    private StartPlan Plan(string? asked = null, bool choose = false) => ProfileStartup.Plan(_store, asked, choose, Now);

    // A library with this many songs (what a profile's tile counts).
    private static void Library(string folder, int songs)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "library.db"), Pooling = false }.ToString());
        connection.Open();
        Execute(connection, "CREATE TABLE tracks (path TEXT);");
        for (var i = 0; i < songs; i++)
        {
            Execute(connection, $"INSERT INTO tracks VALUES ('{i}.mp3');");
        }
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void WhatOpens_TheProfilesFirstTime_ThenTheLastOne_OrTheOneAskedFor()
    {
        Assert.Equal(new StartPlan(null, PickerReason.FirstStart), Plan()); // nothing to open yet: make the first one
        Assert.Empty(_store.GetAll());
        Assert.False(Directory.Exists(Data("Profiles")));

        var kids = Plan("Kids").Profile!; // the test switch makes it
        Assert.Equal("Kids", kids.Name);
        Assert.True(Directory.Exists(kids.Folder));
        _store.MarkOpened(kids, Now);
        var mom = _store.Create("Mom", Now);
        Assert.NotEqual(kids.Color, mom.Color);

        Assert.Equal(new StartPlan(kids, PickerReason.None).Picker, Plan().Picker);
        Assert.Equal(kids.Id, Plan().Profile!.Id); // the last one
        Assert.Equal(mom.Id, Plan("mom").Profile!.Id); // any case
        Assert.Equal(kids.Id, Plan(kids.Id).Profile!.Id); // or its id
        Assert.Equal(new StartPlan(null, PickerReason.Asked), Plan(choose: true)); // Switch profile
        Assert.Equal(2, _store.GetAll().Count);

        Assert.Equal("Kids", ProfileStartup.Asked(["--profile", "Kids"], null));
        Assert.Equal("Mom", ProfileStartup.Asked(["--minimized", "--profile=Mom"], "Dad"));
        Assert.Equal("Dad", ProfileStartup.Asked([], " Dad "));
        Assert.Null(ProfileStartup.Asked(["--profile"], "  "));
        Assert.True(ProfileStartup.WantsPicker(["--Choose-Profile"]));
        Assert.False(ProfileStartup.WantsPicker(["--profile", "Kids"]));
    }

    [Fact]
    public void ProfileNames_AreChecked_AndRenamingKeepsThemApart()
    {
        var kids = _store.Create("Kids", Now);
        var mom = _store.Create("Mom", Now);
        Assert.NotNull(ProfileStore.CheckName(" ", []));
        Assert.NotNull(ProfileStore.CheckName(new string('x', ProfileStore.MaxNameLength + 1), []));
        Assert.NotNull(ProfileStore.CheckName(" KIDS ", [kids]));
        Assert.Null(ProfileStore.CheckName("Ąžuolas", [kids]));
        Assert.Throws<ArgumentException>(() => _store.Create("kids", Now));
        Assert.Equal("Dad", _store.Create("  Dad ", Now).Name);

        Assert.Equal("There's a profile called Kids already.", _store.Rename(mom, "kids"));
        Assert.Equal("Mom", _store.Find(mom.Id)!.Name); // unchanged
        Assert.Null(_store.Rename(kids, " KIDS ")); // its own name in other letters
        Assert.Equal("KIDS", _store.Find(kids.Id)!.Name);
        Assert.Null(_store.Rename(mom, "Mama"));
        Assert.Equal("Mama", _store.Find(mom.Id)!.Name);
        Assert.Equal(mom.Id, _store.Find("mama")!.Id);
    }

    [Fact]
    public void AProfilesColour_IsOneOfTheFamily_OrAColourOfItsOwn()
    {
        Assert.Equal("#E8B04B", ProfileStore.Colors[0]); // Ambertune's own gold (the dark theme's accent)
        _store.Create("Ernest", Now, ProfileStore.Colors[3]);
        _store.Create("Own", Now, "#123456");
        _store.Create("Broken", Now, "gold");
        Assert.Equal(ProfileStore.Colors[3], _store.Find("Ernest")!.Color);
        Assert.Equal("#123456", _store.Find("Own")!.Color);
        Assert.Equal(ProfileStore.Colors[0], _store.Find("Broken")!.Color); // not a colour: the gold
        Assert.Equal(3, ProfileStore.IndexOfColor("#77d38c"));
        Assert.Equal(-1, ProfileStore.IndexOfColor("#123456"));
    }

    [Fact]
    public void AProfile_GetsItsColour_APicture_AndGoesToTheRecycleBin()
    {
        var kids = _store.Create("Kids", Now, ProfileStore.Colors[3]);
        Assert.Equal("#77D38C", _store.Find("Kids")!.Color);
        Assert.Equal(ProfileStore.Colors[0], _store.Create("Mom", Now, "red").Color); // not a colour: the first free one
        Assert.Equal(ProfileStore.Colors[1], ProfileStore.FreeColor(_store.GetAll()));

        Assert.Null(ProfileStore.PicturePath(kids));
        _store.SetPicture(kids, [1, 2, 3], ".jpg");
        var first = ProfileStore.PicturePath(kids)!;
        Assert.Equal([1, 2, 3], File.ReadAllBytes(first));
        Assert.Equal(Path.GetFileName(first), _store.Find("Kids")!.Picture);
        _store.SetPicture(kids, [4, 5], ".png");
        var second = ProfileStore.PicturePath(kids)!;
        Assert.NotEqual(first, second);
        Assert.False(File.Exists(first)); // the old one goes
        Assert.EndsWith(".png", second);
        _store.RemovePicture(kids);
        Assert.False(File.Exists(second));
        Assert.Null(_store.Find("Kids")!.Picture);

        _store.MarkOpened(kids, Now);
        var recycled = new List<string>();
        _store.Delete(kids, folder =>
        {
            recycled.Add(folder);
            Directory.Move(folder, _temp.Combine("recycled-" + Path.GetFileName(folder)));
        });
        Assert.Equal([kids.Folder], recycled);
        Assert.Null(_store.Find("Kids"));
        Assert.Null(_store.LoadState().Last); // it was the last one
        Assert.Single(_store.GetAll());
    }

    [Fact]
    public void AProfilesTile_ShowsItsMusicFolderAndSongs()
    {
        var kids = _store.Create("Kids", Now);
        Assert.Equal(new ProfileSummary(null, 0), ProfileStore.ReadSummary(kids)); // nothing yet

        ProfileStore.SetMusicFolder(kids, @"D:\Music\Kids");
        Library(kids.Folder, songs: 3);
        Assert.Equal(new ProfileSummary(@"D:\Music\Kids", 3), ProfileStore.ReadSummary(kids));
        Assert.Equal(@"D:\Music\Kids", ProfileStore.ReadSettings(kids).MusicFolder);
        File.Delete(Path.Combine(kids.Folder, "settings.json"));
        File.Delete(Path.Combine(kids.Folder, "library.db"));

        File.WriteAllText(Path.Combine(kids.Folder, "library.db"), "not a database");
        Assert.Null(ProfileStore.ReadSummary(kids).Songs); // can't be read
    }

    [Fact]
    public void MusicFoldersThatOverlap_AreFound_AndExplained()
    {
        Assert.Equal(FolderOverlap.Same, FolderSharing.Overlap(@"D:\Music", @"d:\music\"));
        Assert.Equal(FolderOverlap.Inside, FolderSharing.Overlap(@"D:\Music\Kids", @"D:\Music"));
        Assert.Equal(FolderOverlap.Contains, FolderSharing.Overlap(@"D:\Music", @"D:\Music\Kids\Songs"));
        Assert.Equal(FolderOverlap.Contains, FolderSharing.Overlap(@"D:\", @"D:\Music"));
        Assert.Null(FolderSharing.Overlap(@"D:\Music", @"D:\Music2"));
        Assert.Null(FolderSharing.Overlap(@"D:\Music", @"E:\Music"));

        var kids = _store.Create("Kids", Now);
        var mom = _store.Create("Mom", Now);
        var shared = FolderSharing.With(@"D:\Music", [(kids, @"D:\Music"), (mom, @"D:\Other"), (kids, null)]);
        Assert.Equal([new SharedFolder(kids, FolderOverlap.Same)], shared);
        Assert.StartsWith("\"Kids\" uses this folder too. Editing song info, setting covers, renaming files and removing duplicates change the files for both profiles.",
            FolderSharing.Describe(shared));
        Assert.StartsWith("This folder is inside the music folder of \"Kids\".", FolderSharing.Describe([new SharedFolder(kids, FolderOverlap.Inside)]));
        Assert.StartsWith("The music folder of \"Kids\" is inside this folder.", FolderSharing.Describe([new SharedFolder(kids, FolderOverlap.Contains)]));
        Assert.StartsWith("\"Kids\" and \"Mom\" use this folder too, or a folder inside it or around it.",
            FolderSharing.Describe([new SharedFolder(kids, FolderOverlap.Same), new SharedFolder(mom, FolderOverlap.Inside)]));
        Assert.Contains("for all of these profiles", FolderSharing.Describe([new SharedFolder(kids, FolderOverlap.Same), new SharedFolder(mom, FolderOverlap.Same)]));
        Assert.Null(FolderSharing.Describe([]));

        // Inside Ambertune: the open profile against the others.
        ProfileStore.SetMusicFolder(kids, @"D:\Music");
        var open = new CurrentProfile(_store, mom.Folder + Path.DirectorySeparatorChar);
        Assert.Equal(mom.Id, open.Profile?.Id);
        Assert.Equal(kids.Id, Assert.Single(open.SharingWith(@"D:\Music\Rock")).Profile.Id);
        Assert.Empty(open.SharingWith(@"E:\Songs"));
        Assert.Null(new CurrentProfile(_store, _data).Profile); // one folder for everything (tests)
        Assert.Empty(new CurrentProfile(_store, _data).SharingWith(@"D:\Music"));
    }

    [Fact]
    public void TheOpenProfile_IsRenamed_AndGetsAPicture_FromTheSidebar()
    {
        var kids = _store.Create("Kids", Now);
        var mom = _store.Create("Mom", Now);
        var open = new CurrentProfile(_store, mom.Folder);

        Assert.Null(open.CheckName("mom")); // its own name (in any case) is fine
        Assert.Equal("There's a profile called Kids already.", open.CheckName(" kids "));
        Assert.Equal("There's a profile called Kids already.", open.Rename("KIDS"));
        Assert.Equal("Mom", _store.Find(mom.Id)!.Name);
        Assert.Null(open.Rename("Mama"));
        Assert.Equal("Mama", open.Profile!.Name);
        Assert.Equal("Mama", _store.Find(mom.Id)!.Name);

        Assert.Null(open.PicturePath);
        open.SetPicture([1, 2, 3], ".jpg");
        var picture = open.PicturePath;
        Assert.True(File.Exists(picture));
        Assert.Equal(picture, ProfileStore.PicturePath(_store.Find(mom.Id)!));
        open.RemovePicture();
        Assert.Null(open.PicturePath);
        Assert.False(File.Exists(picture));
        Assert.Null(ProfileStore.PicturePath(_store.Find(kids.Id)!)); // the other profile is untouched

        var none = new CurrentProfile(_store, _data); // one folder for everything: nothing to rename
        Assert.Equal("There's no profile open.", none.Rename("X"));
        none.SetPicture([1], ".jpg");
        Assert.Null(none.PicturePath);
    }

    [Fact]
    public void AProfileWhoseNameIsLost_StillCounts_ButAnEmptyFolderDoesnt()
    {
        var mom = _store.Create("Mom", Now);
        File.WriteAllText(Path.Combine(mom.Folder, "settings.json"), "{}");
        File.Delete(Path.Combine(mom.Folder, "profile.json"));
        Directory.CreateDirectory(Data("Profiles", "empty"));
        File.WriteAllText(Data("profiles.json"), "{ damaged");

        var all = _store.GetAll();
        Assert.Equal("Unnamed profile", Assert.Single(all).Name);
        Assert.Null(_store.LoadState().Last);
        Assert.Equal(mom.Id, Plan().Profile?.Id); // no last one: the most recent
    }

    [Fact]
    public void WhereTheWindowsWere_IsTheSameForEveryProfile_AndTheRestIsTheirOwn()
    {
        var shared = Data("app.json");
        var first = Directory.CreateDirectory(Data("Profiles", "first")).FullName;
        var second = Directory.CreateDirectory(Data("Profiles", "second")).FullName;

        File.WriteAllText(Path.Combine(first, "settings.json"), """{ "Theme": "Light" }""");
        var firstStore = new SettingsStore(Path.Combine(first, "settings.json"), shared);
        var settings = firstStore.Load();
        Assert.Null(settings.Window); // nowhere yet
        Assert.Equal(AppTheme.Light, settings.Theme);
        settings.Window = new WindowPlacement { Left = 10, Top = 20, Width = 1300, Height = 820 };

        settings.MiniPlayerPlacement = new WindowPlacement { Left = 900, Top = 600 };
        firstStore.Save(settings);
        var own = File.ReadAllText(Path.Combine(first, "settings.json"));
        Assert.DoesNotContain("Window", own);
        Assert.DoesNotContain("MiniPlayerPlacement", own);
        Assert.Contains("1300", File.ReadAllText(shared));

        var other = new SettingsStore(Path.Combine(second, "settings.json"), shared).Load();
        Assert.Equal(1300, other.Window!.Width);
        Assert.Equal(900, other.MiniPlayerPlacement!.Left);
        Assert.Equal(AppTheme.Dark, other.Theme); // its own

        // Without a shared file (one folder for everything) they stay in settings.json, as before.
        var single = _temp.Combine("settings.json");
        new SettingsStore(single).Save(new AppSettings { Window = new WindowPlacement { Width = 1111, Height = 700 } });
        Assert.Contains("1111", File.ReadAllText(single));
        Assert.Equal(1111, new SettingsStore(single).Load().Window!.Width);
    }

    [Fact]
    public void AProfilesPaths_KeepItsOwnFilesInItsFolder_AndShareTheRest()
    {
        var folder = Data("Profiles", "abc12345");
        var paths = AppPaths.ForProfile(_data, folder);

        Assert.Equal(Path.Combine(folder, "settings.json"), paths.SettingsFile);
        Assert.Equal(Path.Combine(folder, "library.db"), paths.DatabaseFile);
        Assert.Equal(Path.Combine(folder, "playback.json"), paths.SessionFile);
        Assert.Equal(Path.Combine(folder, "Backups"), paths.BackupsDirectory);
        Assert.True(Directory.Exists(paths.CoversDirectory) && paths.CoversDirectory == Path.Combine(folder, "covers"));
        Assert.Equal(Data("ambertune.log"), paths.LogFile);
        Assert.Equal(Data("app.json"), paths.SharedSettingsFile);
        Assert.Equal(Data("tools"), paths.ToolsDirectory);
        Assert.Equal(Data("work"), paths.WorkDirectory);

        var single = new AppPaths(_data); // one folder for everything (tests)
        Assert.Equal(Data("library.db"), single.DatabaseFile);
        Assert.Equal(_data, single.ProfileDirectory);
    }
}
