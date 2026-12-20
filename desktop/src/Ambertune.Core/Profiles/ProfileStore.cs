using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Ambertune.Core.Settings;

namespace Ambertune.Core.Profiles;

/// <summary>
/// The profiles in a data folder. Each one is a folder in Profiles: its profile.json (name, colour, picture) next to
/// its settings, library and pictures. profiles.json in the data folder remembers which one was opened last. A folder
/// whose profile.json is lost or damaged still counts when there's a library or settings in it.
/// </summary>
public sealed partial class ProfileStore
{
    public const int MaxNameLength = 40;

    private const string ProfileFileName = "profile.json";

    /// <summary>
    /// The colours a profile can have; a new one gets the first that no other profile has. The first is Ambertune's own
    /// gold (its accent), and the others are as light and as colourful as it (the same OKLCH lightness and chroma), so
    /// they look like one family. These are the dark theme's; the app shows each one's light-theme partner there.
    /// </summary>
    public static readonly IReadOnlyList<string> Colors =
        ["#E8B04B", "#8BBEFF", "#FF9B93", "#77D38C", "#CFA4FF", "#FFA069", "#49D1D8", "#FA96C7"];

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public ProfileStore(string dataDirectory)
    {
        DataDirectory = dataDirectory;
    }

    /// <summary>The data folder (by default %LOCALAPPDATA%\Ambertune).</summary>
    public string DataDirectory { get; }

    public string ProfilesDirectory => Path.Combine(DataDirectory, "Profiles");

    private string StateFile => Path.Combine(DataDirectory, "profiles.json");

    /// <summary>Every profile, the oldest first.</summary>
    public IReadOnlyList<Profile> GetAll()
    {
        if (!Directory.Exists(ProfilesDirectory))
        {
            return [];
        }

        return Directory.EnumerateDirectories(ProfilesDirectory)
            .Select(Read)
            .OfType<Profile>()
            .OrderBy(p => p.CreatedUtc)
            .ThenBy(p => p.Id, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The profile with this id, or else with this name (in any case); null when there's none.</summary>
    public Profile? Find(string idOrName)
    {
        var all = GetAll();
        var text = idOrName.Trim();
        return all.FirstOrDefault(p => string.Equals(p.Id, text, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(p => SameName(p.Name, text));
    }

    /// <summary>What's wrong with <paramref name="name"/> as a profile's name, or null when it can be used.</summary>
    public static string? CheckName(string name, IEnumerable<Profile> others)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            return "Type a name.";
        }

        if (trimmed.Length > MaxNameLength)
        {
            return $"Use at most {MaxNameLength} letters.";
        }

        if (trimmed.Any(char.IsControl))
        {
            return "Use letters, digits and spaces.";
        }

        return others.FirstOrDefault(p => SameName(p.Name, trimmed)) is { } taken ? $"There's a profile called {taken.Name.Trim()} already." : null;
    }

    /// <summary>A new profile, with its own empty folder, in <paramref name="color"/> (or the first colour no other profile has).</summary>
    public Profile Create(string name, DateTime nowUtc, string? color = null)
    {
        var all = GetAll();
        if (CheckName(name, all) is { } problem)
        {
            throw new ArgumentException(problem, nameof(name));
        }

        var profile = NewProfile(name.Trim(), all, nowUtc);
        if (color is not null && IsColor(color))
        {
            profile.Color = color;
        }

        Directory.CreateDirectory(profile.Folder);
        Save(profile);
        return profile;
    }

    /// <summary>Gives a new profile its music folder (its first settings.json).</summary>
    public static void SetMusicFolder(Profile profile, string musicFolder) =>
        new SettingsStore(Path.Combine(profile.Folder, "settings.json")).Save(new AppSettings { MusicFolder = musicFolder });

    /// <summary>Renames the profile; returns what's wrong with the name instead when it can't be used (nothing changes then).</summary>
    public string? Rename(Profile profile, string name)
    {
        if (CheckName(name, GetAll().Where(p => p.Id != profile.Id)) is { } problem)
        {
            return problem;
        }

        profile.Name = name.Trim();
        Save(profile);
        return null;
    }

    /// <summary>The profile's picture file; null when it has none (or the file is gone).</summary>
    public static string? PicturePath(Profile profile) =>
        profile.Picture is { Length: > 0 } file && file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && File.Exists(Path.Combine(profile.Folder, file))
            ? Path.Combine(profile.Folder, file)
            : null;

    /// <summary>Gives the profile a picture (made square and small already, as <paramref name="extension"/>); the old one goes.</summary>
    public void SetPicture(Profile profile, byte[] image, string extension)
    {
        var old = PicturePath(profile);
        var file = $"picture-{Guid.NewGuid().ToString("N")[..8]}{extension}";
        File.WriteAllBytes(Path.Combine(profile.Folder, file), image);
        profile.Picture = file;
        Save(profile);
        DeleteQuietly(old);
    }

    /// <summary>The profile shows its initial on its colour again.</summary>
    public void RemovePicture(Profile profile)
    {
        var old = PicturePath(profile);
        profile.Picture = null;
        Save(profile);
        DeleteQuietly(old);
    }

    /// <summary>
    /// Deletes the profile: <paramref name="recycleFolder"/> takes its folder (to the Recycle Bin), with its library,
    /// settings and pictures. Music files are never in it.
    /// </summary>
    public void Delete(Profile profile, Action<string> recycleFolder)
    {
        SqliteConnection.ClearAllPools(); // a pooled connection would keep its library file open
        recycleFolder(profile.Folder);
        var state = LoadState();
        if (state.Last == profile.Id)
        {
            state.Last = null;
            SaveState(state);
        }
    }

    /// <summary>The profile's own settings (its settings.json; defaults when there's none).</summary>
    public static AppSettings ReadSettings(Profile profile) => new SettingsStore(Path.Combine(profile.Folder, "settings.json")).Load();

    /// <summary>What the profile's tile shows: its music folder and how many songs its library has.</summary>
    public static ProfileSummary ReadSummary(Profile profile) =>
        new(ReadSettings(profile).MusicFolder, CountSongs(Path.Combine(profile.Folder, "library.db")));

    /// <summary>Saves the profile's name, colour, picture and times (its profile.json).</summary>
    public void Save(Profile profile) =>
        AtomicFile.WriteAllText(Path.Combine(profile.Folder, ProfileFileName), JsonSerializer.Serialize(profile, JsonOptions));

    public ProfileState LoadState()
    {
        try
        {
            if (File.Exists(StateFile))
            {
                return JsonSerializer.Deserialize<ProfileState>(File.ReadAllText(StateFile), JsonOptions) ?? new ProfileState();
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Warn($"Could not read '{StateFile}'; the profile opened last is forgotten.", ex);
        }

        return new ProfileState();
    }

    public void SaveState(ProfileState state) => AtomicFile.WriteAllText(StateFile, JsonSerializer.Serialize(state, JsonOptions));

    /// <summary>The profile is open: it's the one that opens next time.</summary>
    public void MarkOpened(Profile profile, DateTime nowUtc)
    {
        profile.LastOpenedUtc = nowUtc;
        Save(profile);
        var state = LoadState();
        state.Last = profile.Id;
        SaveState(state);
    }

    public static bool IsColor(string text) => ColorPattern().IsMatch(text);

    /// <summary>Where <paramref name="color"/> is in <see cref="Colors"/> (any case), or -1 for a colour of its own.</summary>
    public static int IndexOfColor(string? color) => IndexOf(Colors, color);

    private static int IndexOf(IReadOnlyList<string> colors, string? color)
    {
        for (var i = 0; i < colors.Count; i++)
        {
            if (string.Equals(colors[i], color, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    // A profile not saved yet: a free id and the first colour no other profile has.
    internal Profile NewProfile(string name, IReadOnlyList<Profile> all, DateTime nowUtc)
    {
        string id;
        do
        {
            id = Guid.NewGuid().ToString("N")[..8];
        }
        while (all.Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) || Path.Exists(Path.Combine(ProfilesDirectory, id)));

        return new Profile { Id = id, Folder = Path.Combine(ProfilesDirectory, id), Name = name, Color = FreeColor(all), CreatedUtc = nowUtc };
    }

    /// <summary>The first colour no profile in <paramref name="all"/> has (they take turns when all are taken).</summary>
    public static string FreeColor(IReadOnlyCollection<Profile> all) =>
        Colors.FirstOrDefault(c => !all.Any(p => string.Equals(p.Color, c, StringComparison.OrdinalIgnoreCase)))
        ?? Colors[all.Count % Colors.Count];

    // The folder has its own profile.json (it isn't only a library whose name was lost).
    internal static bool HasProfileFile(string folder) => File.Exists(Path.Combine(folder, ProfileFileName));

    private static bool SameName(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    // The number of songs in a library (read-only, so the file isn't held); null when it can't be read.
    private static int? CountSongs(string databasePath)
    {
        if (!File.Exists(databasePath))
        {
            return 0;
        }

        try
        {
            var connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
            using var connection = new SqliteConnection(connectionString.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM tracks";
            return Convert.ToInt32(command.ExecuteScalar());
        }
        catch (SqliteException ex)
        {
            Log.Warn($"Couldn't count the songs in '{databasePath}'.", ex);
            return null;
        }
    }

    private static void DeleteQuietly(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"The old profile picture '{path}' couldn't be deleted.", ex);
        }
    }

    private static Profile? Read(string folder)
    {
        var file = Path.Combine(folder, ProfileFileName);
        Profile? profile = null;
        try
        {
            if (File.Exists(file))
            {
                profile = JsonSerializer.Deserialize<Profile>(File.ReadAllText(file), JsonOptions);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Warn($"Could not read the profile in '{folder}'.", ex);
        }

        if (profile is null)
        {
            // Without its name, a folder with a library in it is still a profile; anything else isn't one.
            if (!File.Exists(Path.Combine(folder, "settings.json")) && !File.Exists(Path.Combine(folder, "library.db")))
            {
                return null;
            }

            profile = new Profile { CreatedUtc = Directory.GetCreationTimeUtc(folder) };
        }

        profile.Id = Path.GetFileName(folder);
        profile.Folder = folder;
        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            profile.Name = "Unnamed profile";
        }

        if (string.IsNullOrWhiteSpace(profile.Color) || !IsColor(profile.Color))
        {
            profile.Color = Colors[0];
        }

        return profile;
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex ColorPattern();
}
